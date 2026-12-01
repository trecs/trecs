using System;
using System.Collections.Generic;
using System.IO;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace Trecs.Internal
{
    /// <summary>
    /// Captures and restores full ECS world-state snapshots as binary
    /// snapshots. Main-thread only.
    /// </summary>
    public sealed class SnapshotSerializer : IDisposable
    {
        readonly TrecsLog _log;

        readonly IWorldStateSerializer _worldStateSerializer;
        readonly BinarySerializationWriter _writer;
        readonly BinarySerializationReader _reader;
        readonly BlobCache _blobCache;
        readonly WorldAccessor _world;
        readonly SnapshotPayloadPool _pool;

        // Used only by the in-memory save paths (out-payload and checksum).
        // The stream-only save path writes directly to the caller's stream.
        readonly MemoryStream _memoryStream;

        readonly SnapshotMetadata _metadata = new();

        bool _disposed;
        bool _hasExemptedUncopiedArrays;

        public SnapshotSerializer(
            IWorldStateSerializer worldStateSerializer,
            SerializerRegistry registry,
            World world,
            SnapshotPayloadPool pool = null
        )
        {
            if (registry == null)
                throw new ArgumentNullException(nameof(registry));
            if (world == null)
                throw new ArgumentNullException(nameof(world));

            _log = world.Log;
            _worldStateSerializer =
                worldStateSerializer
                ?? throw new ArgumentNullException(nameof(worldStateSerializer));
            _blobCache = world.BlobCache;
            _world = world.CreateAccessor(AccessorRole.Unrestricted);
            _writer = new BinarySerializationWriter(registry);
            _reader = new BinarySerializationReader(registry);
            _memoryStream = new MemoryStream(1024);
            _pool = pool;
        }

        /// <summary>
        /// Capture the current world state and write it to <paramref name="stream"/>.
        /// </summary>
        public SnapshotMetadata SaveSnapshot(
            int version,
            Stream stream,
            bool includeTypeChecks = false
        )
        {
            ThrowIfDisposed();
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));

            using var _profile = TrecsProfiling.Start("SnapshotSerializer.SaveSnapshot");

            SerializeToStream(version, includeTypeChecks, stream);
            return _metadata;
        }

        /// <summary>
        /// Capture the current world state into a pooled payload buffer and
        /// return an exact-length view over it, plus a 64-bit xxHash checksum.
        /// Requires a <see cref="SnapshotPayloadPool"/> to have been provided
        /// at construction time.
        /// </summary>
        public SnapshotMetadata SaveSnapshot(
            int version,
            out ReadOnlyMemory<byte> payload,
            out ulong checksum,
            bool includeTypeChecks = false
        )
        {
            ThrowIfDisposed();
            TrecsAssert.That(
                _pool != null,
                "SaveSnapshot with out-payload requires a SnapshotPayloadPool"
            );

            using var _profile = TrecsProfiling.Start("SnapshotSerializer.SaveSnapshot");

            payload = SerializeToPooledBuffer(version, includeTypeChecks);

            ulong checksumValue;
            using (TrecsProfiling.Start("ComputeChecksum"))
            {
                checksumValue = CollisionResistantHashCalculator.ComputeXxHash64(payload);
            }
            checksum = checksumValue;

            return _metadata;
        }

        /// <summary>
        /// Capture as <see cref="SaveSnapshot(int, out ReadOnlyMemory{byte}, out ulong, bool)"/>,
        /// but the copy of the live state and the checksum run in jobs, overlapping the rest of
        /// the frame. The copy is a global reader: every writer of an array it copies waits for
        /// it, and the next phase boundary completes it. The checksum job reads only the payload.
        /// The payload bytes and checksum are valid once <see cref="PendingSnapshot.Complete"/>
        /// returns. Requires a <see cref="SnapshotPayloadPool"/>.
        /// </summary>
        public PendingSnapshot BeginSaveSnapshot(int version, bool includeTypeChecks = false)
        {
            ThrowIfDisposed();
            TrecsAssert.That(_pool != null, "BeginSaveSnapshot requires a SnapshotPayloadPool");

            using var _profile = TrecsProfiling.Start("SnapshotSerializer.BeginSaveSnapshot");

            PrepareMetadata(version);
            try
            {
                _writer.Start(version: version, includeTypeChecks: includeTypeChecks);
                _writer.Write("Metadata", _metadata);
                _worldStateSerializer.SerializeFullState(_writer);
            }
            catch
            {
                _writer.ResetForErrorRecovery();
                throw;
            }

            int totalSize = _writer.ComputeOutputSize();
            var buffer = _pool.Rent(totalSize);
            var payload = new PinnedBytes(buffer, totalSize);
            var copy = _writer.ScheduleCompleteTo(payload.Array);
            var scheduler = _world.GetJobSchedulerForJob();
            if (!_hasExemptedUncopiedArrays)
            {
                ExemptUncopiedArrays(scheduler);
                _hasExemptedUncopiedArrays = true;
            }
            scheduler.TrackGlobalRead(copy, "SnapshotCopy");
            var checksum = new NativeReference<ulong>(Allocator.TempJob);
            var handle = new HashJob { Payload = payload.Array, Checksum = checksum }.Schedule(
                copy
            );
            JobHandle.ScheduleBatchedJobs();

            return new PendingSnapshot(
                _metadata.FixedFrame,
                new ReadOnlyMemory<byte>(buffer, 0, totalSize),
                payload,
                handle,
                checksum
            );
        }

        // A snapshot holds the count of a variable-update-only array, not its values, so the copy
        // never reads one. Their writers, all of Presentation, then run beside the copy.
        void ExemptUncopiedArrays(RuntimeJobScheduler scheduler)
        {
            var worldInfo = _world.WorldInfo;
            var copied = new HashSet<ResourceId>();
            foreach (var group in worldInfo.AllGroups)
            {
                var template = worldInfo.GetResolvedTemplateForGroup(group);

                // Two component types can share a ResourceId: exempt it only when the copy reads neither.
                copied.Clear();
                foreach (var declaration in template.ComponentDeclarations)
                {
                    if (!template.IsVariableUpdateOnly(declaration))
                    {
                        copied.Add(Resource(declaration));
                    }
                }

                foreach (var declaration in template.ComponentDeclarations)
                {
                    if (!copied.Contains(Resource(declaration)))
                    {
                        scheduler.ExemptFromGlobalRead(Resource(declaration), group);
                    }
                }
            }

            static ResourceId Resource(IResolvedComponentDeclaration declaration) =>
                ResourceId.Component(TypeId.FromType(declaration.ComponentType));
        }

        [BurstCompile]
        unsafe struct HashJob : IJob
        {
            [ReadOnly]
            public NativeArray<byte> Payload;
            public NativeReference<ulong> Checksum;

            public void Execute() =>
                Checksum.Value = XxHash64.HashInternal(
                    (byte*)Payload.GetUnsafeReadOnlyPtr(),
                    Payload.Length,
                    0
                );
        }

        /// <summary>
        /// Capture the current world state into a pooled payload buffer.
        /// Same as the checksum overload but skips the xxHash computation.
        /// Requires a <see cref="SnapshotPayloadPool"/> to have been provided
        /// at construction time.
        /// </summary>
        public SnapshotMetadata SaveSnapshot(
            int version,
            out ReadOnlyMemory<byte> payload,
            bool includeTypeChecks = false
        )
        {
            ThrowIfDisposed();
            TrecsAssert.That(
                _pool != null,
                "SaveSnapshot with out-payload requires a SnapshotPayloadPool"
            );

            using var _profile = TrecsProfiling.Start("SnapshotSerializer.SaveSnapshot");

            payload = SerializeToPooledBuffer(version, includeTypeChecks);
            return _metadata;
        }

        /// <summary>
        /// Capture the current world state and write it to <paramref name="filePath"/>.
        /// </summary>
        public SnapshotMetadata SaveSnapshot(
            int version,
            string filePath,
            bool includeTypeChecks = false
        )
        {
            ThrowIfDisposed();
            if (string.IsNullOrEmpty(filePath))
                throw new ArgumentException("filePath must be non-empty", nameof(filePath));

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var fs = File.Create(filePath);
            return SaveSnapshot(version, fs, includeTypeChecks);
        }

        /// <summary>
        /// Compute the 64-bit xxHash checksum of the current world state
        /// without producing a retained payload buffer.
        /// </summary>
        public ulong ComputeChecksum(int version, bool includeTypeChecks = false)
        {
            ThrowIfDisposed();

            using var _profile = TrecsProfiling.Start("SnapshotSerializer.ComputeChecksum");

            _memoryStream.Position = 0;
            _memoryStream.SetLength(0);
            SerializeToStream(version, includeTypeChecks, _memoryStream);

            return CollisionResistantHashCalculator.ComputeXxHash64(
                _memoryStream.GetBuffer(),
                (int)_memoryStream.Length
            );
        }

        /// <summary>
        /// Read a snapshot from <paramref name="stream"/> and restore it into the live world.
        /// </summary>
        public SnapshotMetadata LoadSnapshot(Stream stream)
        {
            ThrowIfDisposed();
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));

            using var _profile = TrecsProfiling.Start("SnapshotSerializer.LoadSnapshot");

            using var temp = new MemoryStream();
            stream.CopyTo(temp);
            if (temp.Length == 0)
            {
                throw new SerializationException(
                    "Snapshot stream is empty — cannot load an empty snapshot."
                );
            }

            return LoadFromMemory(new ReadOnlyMemory<byte>(temp.GetBuffer(), 0, (int)temp.Length));
        }

        /// <summary>
        /// Read a snapshot from in-memory bytes and restore it into the live world.
        /// </summary>
        public SnapshotMetadata LoadSnapshot(ReadOnlyMemory<byte> payload)
        {
            ThrowIfDisposed();
            if (payload.IsEmpty)
            {
                throw new SerializationException(
                    "Snapshot payload is empty — cannot load an empty snapshot."
                );
            }

            using var _profile = TrecsProfiling.Start("SnapshotSerializer.LoadSnapshot");

            return LoadFromMemory(payload);
        }

        /// <summary>
        /// Read a snapshot from <paramref name="filePath"/> and restore it into the live world.
        /// </summary>
        public SnapshotMetadata LoadSnapshot(string filePath)
        {
            ThrowIfDisposed();
            if (string.IsNullOrEmpty(filePath))
                throw new ArgumentException("filePath must be non-empty", nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Snapshot file not found", filePath);

            var bytes = File.ReadAllBytes(filePath);
            return LoadSnapshot(new ReadOnlyMemory<byte>(bytes));
        }

        /// <summary>
        /// Read just the snapshot metadata from <paramref name="stream"/> without
        /// restoring the full world state.
        /// </summary>
        public SnapshotMetadata PeekMetadata(Stream stream)
        {
            ThrowIfDisposed();
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));

            using var temp = new MemoryStream();
            stream.CopyTo(temp);
            if (temp.Length == 0)
            {
                throw new SerializationException(
                    "Snapshot stream is empty — cannot peek an empty snapshot."
                );
            }

            return PeekMetadataFromMemory(
                new ReadOnlyMemory<byte>(temp.GetBuffer(), 0, (int)temp.Length)
            );
        }

        /// <summary>
        /// Read just the snapshot metadata from <paramref name="filePath"/> without
        /// restoring the full world state.
        /// </summary>
        public SnapshotMetadata PeekMetadata(string filePath)
        {
            ThrowIfDisposed();
            if (string.IsNullOrEmpty(filePath))
                throw new ArgumentException("filePath must be non-empty", nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Snapshot file not found", filePath);

            var bytes = File.ReadAllBytes(filePath);
            return PeekMetadataFromMemory(new ReadOnlyMemory<byte>(bytes));
        }

        // -- internals -------------------------------------------------------

        void PrepareMetadata(int version)
        {
            _metadata.Version = version;
            _metadata.FixedFrame = _world.FixedFrame;
            _metadata.BlobIds.Clear();
            _blobCache.GetAllActiveBlobIds(_metadata.BlobIds);
        }

        void SerializeToStream(int version, bool includeTypeChecks, Stream target)
        {
            PrepareMetadata(version);

            try
            {
                using (TrecsProfiling.Start("SerializationWriter.Start"))
                {
                    _writer.Start(version: version, includeTypeChecks: includeTypeChecks);
                    _writer.Write("Metadata", _metadata);
                }
                _worldStateSerializer.SerializeFullState(_writer);
                using (TrecsProfiling.Start("SerializationWriter.Flush"))
                {
                    _writer.Complete(target);
                }
            }
            catch
            {
                _writer.ResetForErrorRecovery();
                throw;
            }
        }

        ReadOnlyMemory<byte> SerializeToPooledBuffer(int version, bool includeTypeChecks)
        {
            PrepareMetadata(version);

            try
            {
                using (TrecsProfiling.Start("SerializationWriter.Start"))
                {
                    _writer.Start(version: version, includeTypeChecks: includeTypeChecks);
                    _writer.Write("Metadata", _metadata);
                }
                _worldStateSerializer.SerializeFullState(_writer);

                int totalSize = _writer.ComputeOutputSize();
                var buffer = _pool.Rent(totalSize);

                using (TrecsProfiling.Start("SerializationWriter.Flush"))
                {
                    _writer.CompleteTo(buffer);
                }

                _log.Trace("Saved snapshot ({0:0.00} kb)", totalSize / 1024f);
                return new ReadOnlyMemory<byte>(buffer, 0, totalSize);
            }
            catch
            {
                _writer.ResetForErrorRecovery();
                throw;
            }
        }

        SnapshotMetadata LoadFromMemory(ReadOnlyMemory<byte> data)
        {
            // A deferred capture may still copy the live state the load overwrites.
            _writer.CompletePendingCopy();
            try
            {
                _reader.Start(data);
                var metadata = _reader.Read<SnapshotMetadata>("Metadata");
                _worldStateSerializer.DeserializeState(_reader);
                _reader.Stop(verifySentinel: true);
                return metadata;
            }
            catch
            {
                _reader.ResetForErrorRecovery();
                throw;
            }
        }

        SnapshotMetadata PeekMetadataFromMemory(ReadOnlyMemory<byte> data)
        {
            try
            {
                _reader.Start(data);
                var metadata = _reader.Read<SnapshotMetadata>("Metadata");
                _reader.Stop(verifySentinel: false);
                return metadata;
            }
            catch
            {
                _reader.ResetForErrorRecovery();
                throw;
            }
        }

        void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SnapshotSerializer));
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _writer.CompletePendingCopy();
            _memoryStream.Dispose();
        }
    }
}
