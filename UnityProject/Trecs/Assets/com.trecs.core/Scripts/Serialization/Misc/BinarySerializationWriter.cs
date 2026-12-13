using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Trecs.Internal;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Scripting.LifecycleManagement;

namespace Trecs
{
    public sealed class BinarySerializationWriter : ISerializationWriter
    {
        [NoAutoStaticsCleanup]
        static readonly TrecsLog _log = TrecsLog.Default;

        // Initial capacity for the data buffer. Sized to keep small payloads
        // (single-frame inputs, header probes) in a single allocation while
        // still letting the buffer geometrically grow for large
        // snapshots without a slow ramp from the default 256-byte start.
        const int InitialDataBufferCapacity = 4 * 1024;

        readonly SerializerRegistry _serializerManager;

        // Data section (post-header, post-bit-fields) is accumulated into an
        // ByteBufferWriter so Complete() can flush the bytes via a
        // single span write into the outer stream. All per-call writes
        // (strings, bytes, type ids) go directly into this buffer without
        // a BinaryWriter/Stream intermediary.
        readonly ByteBufferWriter _dataBuffer;
        readonly List<DeferredRange> _deferredRanges = new();
        JobHandle _pendingCopy;
        PinnedBytes _pendingData;
        bool _hasPendingCopy;
        readonly BitWriter _bitWriter = new();
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
        readonly SerializationMemoryTracker _memoryTracker = new();
#endif
        long _flags;
        bool _includeTypeChecks;
        bool _hasStarted = false;
        int _version;

        public BinarySerializationWriter(SerializerRegistry serializerManager)
        {
            _serializerManager = serializerManager;
            _dataBuffer = new ByteBufferWriter(InitialDataBufferCapacity);
        }

        public long Flags
        {
            get
            {
                TrecsAssert.That(_hasStarted);
                return _flags;
            }
        }

        public int Version
        {
            get
            {
                TrecsAssert.That(_hasStarted);
                return _version;
            }
        }

        public IBufferWriter<byte> DataBuffer
        {
            get
            {
                TrecsAssert.That(_hasStarted);
                return _dataBuffer;
            }
        }

        public bool HasFlag(long flag)
        {
            TrecsAssert.That(_hasStarted);
            return (_flags & flag) != 0;
        }

        public string GetMemoryReport()
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            return _memoryTracker.GenerateReport();
#else
            return "Memory tracking needs ENABLE_UNITY_COLLECTIONS_CHECKS or UNITY_DOTS_DEBUG";
#endif
        }

        public void Start(
            int version,
            bool includeTypeChecks,
            long flags = 0,
            bool enableMemoryTracking = false
        )
        {
            using var _ = TrecsProfiling.Start("SerializationWriter.Start");

            TrecsAssert.That(!_hasStarted);
            CompletePendingCopy();
            _hasStarted = true;

            var reservedUnused =
                flags & SerializationFlags.ReservedMask & ~SerializationFlags.AllDefinedMask;
            TrecsAssert.That(
                reservedUnused == 0,
                "Flag bits {0:X} are reserved for Trecs and must not be set by app code. Use bits >= SerializationFlags.FirstUserBitIndex ({1}) for app-defined flags.",
                reservedUnused,
                SerializationFlags.FirstUserBitIndex
            );

            _flags = flags;
            _includeTypeChecks = includeTypeChecks;
            _version = version;
            _dataBuffer.Clear();
            _deferredRanges.Clear();
            _bitWriter.Reset();

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.Reset(enableMemoryTracking);
#else
            if (enableMemoryTracking)
            {
                _log.Warning("Memory tracking not enabled in production builds");
            }
#endif
        }

        public void BlitWriteDelta<T>(string name, in T value, in T baseValue)
            where T : unmanaged
        {
            TrecsAssert.That(_hasStarted);

            bool isChanged = !UnmanagedUtil.BlittableEquals(value, baseValue);
            _bitWriter.WriteBit(isChanged);

            if (isChanged)
            {
                MemoryBlitter.Write(value, _dataBuffer);
            }
        }

        public void WriteObjectDelta(string name, object value, object baseValue)
        {
            TrecsAssert.That(_hasStarted);

            // Delta serialization doesn't support nulls yet
            TrecsAssert.IsNotNull(value, "Delta serialization doesn't support null values");
            TrecsAssert.IsNotNull(
                baseValue,
                "Delta serialization doesn't support null base values"
            );

            var concreteValueType = value.GetType();
            TrecsAssert.That(concreteValueType == baseValue.GetType());

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long startPos = _dataBuffer.WrittenCount;
            _memoryTracker.BeginTrackingField(name, concreteValueType);
#endif

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            TrecsAssert.That(
                concreteValueType.DerivesFrom(
                    typeof(IEquatable<>).MakeGenericType(concreteValueType)
                )
            );
#endif
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long typeIdStartPos = _dataBuffer.WrittenCount;
#endif
            TypeIdSerializer.Write(concreteValueType, _dataBuffer);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.TrackTypeId(
                concreteValueType,
                (int)(_dataBuffer.WrittenCount - typeIdStartPos)
            );
#endif

            // Note that we don't do equality checks here, so it's up to
            // the serializer to do delta optimization logic
            var serializer = _serializerManager.GetSerializerDelta(concreteValueType);
            serializer.SerializeObjectDelta(value, baseValue, this);

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.EndTrackingField((int)(_dataBuffer.WrittenCount - startPos));
#endif
        }

        public void WriteBit(bool value)
        {
            TrecsAssert.That(_hasStarted);

            _bitWriter.WriteBit(value);
        }

        // Advantages of Write<T> over WriteObject (apply only when T is non-abstract;
        // abstract T is auto-forwarded to the WriteObject path):
        // - Avoids boxing; the value is passed by reference down to the serializer.
        // - The type id is not part of the payload. T is statically known on
        //   read, so the type id is only emitted (when _includeTypeChecks is on)
        //   as a verification stamp, not as data the reader needs. WriteObject
        //   must always emit it so the reader knows which concrete type to
        //   instantiate.
        public void WriteDelta<T>(string name, in T value, in T baseValue)
        {
            TrecsAssert.That(_hasStarted);

            // Delta serialization doesn't support nulls yet
            TrecsAssert.That(value != null, "Delta serialization doesn't support null values");
            TrecsAssert.That(
                baseValue != null,
                "Delta serialization doesn't support null base values"
            );

            var type = typeof(T);

            // Abstract base types must use the WriteObjectDelta path to emit the
            // runtime type id; divert automatically so callers don't have to.
            if (type.IsAbstract && type != typeof(Type))
            {
                WriteObjectDelta(name, value, baseValue);
                return;
            }

            TrecsAssert.That(
                type == typeof(Type) || type.IsValueType || value.GetType() == type,
                "WriteDelta<T> requires the runtime type to match T={0} exactly; use WriteObjectDelta for polymorphic types",
                type
            );
            TrecsAssert.That(
                type == typeof(Type) || type.IsValueType || baseValue.GetType() == type,
                "WriteDelta<T> requires baseValue runtime type to match T={0} exactly",
                type
            );

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long startPos = _dataBuffer.WrittenCount;
            long typeIdBytes = 0;
#endif

            if (_includeTypeChecks)
            {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                long typeIdStartPos = _dataBuffer.WrittenCount;
#endif
                TypeIdSerializer.Write(type, _dataBuffer);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                typeIdBytes = _dataBuffer.WrittenCount - typeIdStartPos;
#endif
            }

            // Note that we don't do equality checks here, so it's up to
            // the serializer to do delta optimization logic
            var serializer = _serializerManager.GetSerializerDelta<T>();

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long dataStartPos = _dataBuffer.WrittenCount;
            _memoryTracker.BeginTrackingField(name, type);
#endif

            serializer.SerializeDelta(value, baseValue, this);

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long totalBytesWritten = _dataBuffer.WrittenCount - dataStartPos;
            _memoryTracker.TrackTypeId(type, (int)typeIdBytes);
            _memoryTracker.EndTrackingField((int)totalBytesWritten);
#endif
        }

        public void WriteStringDelta(string name, string value, string baseValue)
        {
            TrecsAssert.That(_hasStarted);

            // Delta serialization doesn't support nulls yet
            TrecsAssert.IsNotNull(value, "Delta serialization doesn't support null values");
            TrecsAssert.IsNotNull(
                baseValue,
                "Delta serialization doesn't support null base values"
            );

            bool isChanged = value != baseValue;
            _bitWriter.WriteBit(isChanged);

            if (isChanged)
            {
                WriteStringToBuffer(value);
            }
        }

        public void Complete(Stream outputStream)
        {
            TrecsAssert.That(_hasStarted);
            _hasStarted = false;

            // Track header bytes
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long headerStartPos = outputStream.Position;
#endif
            SerializationHeaderUtil.WriteHeader(outputStream, _version, _flags, _includeTypeChecks);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.TrackHeaderBytes(
                (int)(outputStream.Position - headerStartPos),
                "Version/Flags"
            );
#endif

            _log.Trace("Writing bit fields starting at byte {0}", outputStream.Position);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long bitFieldStartPos = outputStream.Position;
#endif
            _bitWriter.Complete(outputStream);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.TrackHeaderBytes(
                (int)(outputStream.Position - bitFieldStartPos),
                "BitFields"
            );
#endif
            _log.Trace("Completed writing bit fields at byte {0}", outputStream.Position);

            FillDeferredRanges();
            outputStream.Write(_dataBuffer.WrittenSpan);
            _log.Trace("Completed writing data buffer at byte {0}", outputStream.Position);

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long sentinelStartPos = outputStream.Position;
#endif
            outputStream.WriteByte(SerializationConstants.EndOfPayloadMarker);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.TrackHeaderBytes(
                (int)(outputStream.Position - sentinelStartPos),
                "Sentinel"
            );
#endif
            _log.Trace("Wrote sentinel value at byte {0}", outputStream.Position);
        }

        public int ComputeOutputSize()
        {
            TrecsAssert.That(_hasStarted);
            return SerializationHeaderUtil.Size
                + _bitWriter.ComputeOutputSize()
                + _dataBuffer.WrittenCount
                + 1;
        }

        public void CompleteTo(byte[] buffer)
        {
            var dest = new PinnedBytes(buffer, buffer.Length);
            try
            {
                ScheduleCompleteTo(dest.Array);
            }
            finally
            {
                CompletePendingCopy();
                dest.Dispose();
            }
        }

        /// <summary>
        /// Writes the payload as <see cref="CompleteTo"/> does, but copies the data section in
        /// jobs and returns their handle. <paramref name="dest"/> and every deferred source must
        /// stay valid and unchanged until the handle completes. The writer keeps its own buffer
        /// pinned until <see cref="CompletePendingCopy"/>, which <see cref="Start"/> calls.
        /// </summary>
        public unsafe JobHandle ScheduleCompleteTo(NativeArray<byte> dest)
        {
            TrecsAssert.That(_hasStarted);
            TrecsAssert.That(
                dest.Length >= ComputeOutputSize(),
                "ScheduleCompleteTo: destination shorter than the payload"
            );
            _hasStarted = false;

            var span = new Span<byte>(dest.GetUnsafePtr(), dest.Length);
            int offset = 0;
            SerializationHeaderUtil.WriteHeader(
                span.Slice(0, SerializationHeaderUtil.Size),
                _version,
                _flags,
                _includeTypeChecks
            );
            offset += SerializationHeaderUtil.Size;

            _bitWriter.CompleteTo(span, ref offset);

            int dataOffset = offset;
            offset += _dataBuffer.WrittenCount;
            span[offset] = SerializationConstants.EndOfPayloadMarker;

            if (_deferredRanges.Count == 0)
            {
                _dataBuffer.WrittenSpan.CopyTo(span.Slice(dataOffset, _dataBuffer.WrittenCount));
                return default;
            }

            return ScheduleCopyData(dest, dataOffset);
        }

        /// <summary>
        /// Waits for the copy a <see cref="ScheduleCompleteTo"/> started, and unpins the buffer.
        /// </summary>
        public void CompletePendingCopy()
        {
            if (!_hasPendingCopy)
            {
                return;
            }

            _pendingCopy.Complete();
            _pendingData.Dispose();
            _hasPendingCopy = false;
        }

        public void ResetForErrorRecovery()
        {
            CompletePendingCopy();
            _hasStarted = false;
            _flags = 0;
            _version = 0;
            _includeTypeChecks = false;
            _dataBuffer.Clear();
            _deferredRanges.Clear();
            _bitWriter.ResetForErrorRecovery();
        }

        void WriteStringToBuffer(string value)
        {
            int byteCount = Encoding.UTF8.GetByteCount(value);

            var countSpan = _dataBuffer.GetSpan(sizeof(int));
            BinaryPrimitives.WriteInt32LittleEndian(countSpan, byteCount);
            _dataBuffer.Advance(sizeof(int));

            if (byteCount > 0)
            {
                var span = _dataBuffer.GetSpan(byteCount);
                int written = Encoding.UTF8.GetBytes(value, span);
                TrecsAssert.That(
                    written == byteCount,
                    "UTF-8 encode mismatch: expected {0} bytes, wrote {1}",
                    byteCount,
                    written
                );
                _dataBuffer.Advance(byteCount);
            }
        }

        public long NumBytesWritten
        {
            get
            {
                TrecsAssert.That(_hasStarted);
                return _dataBuffer.WrittenCount + ((_bitWriter.BitCount + 7) / 8);
            }
        }

        public void BlitWrite<T>(string name, in T value)
            where T : unmanaged
        {
            TrecsAssert.That(_hasStarted);

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long startPos = _dataBuffer.WrittenCount;
#endif
            MemoryBlitter.Write(value, _dataBuffer);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.TrackDirectWrite(
                name,
                typeof(T),
                (int)(_dataBuffer.WrittenCount - startPos)
            );
#endif
        }

        public unsafe void BlitWriteArrayPtr<T>(string name, T* value, int length)
            where T : unmanaged
        {
            TrecsAssert.That(_hasStarted);

            MemoryBlitter.WriteArrayPtr(value, length, _dataBuffer);
        }

        public void WriteTypeId(string name, Type type)
        {
            TrecsAssert.That(_hasStarted);

            TypeIdSerializer.Write(type, _dataBuffer);
        }

        public void WriteObject(string name, object value)
        {
            TrecsAssert.That(_hasStarted);

            // Write null bit
            bool isNull = value == null;
            _bitWriter.WriteBit(isNull);

            if (isNull)
            {
                return;
            }

            var type = value.GetType();

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long startPos = _dataBuffer.WrittenCount;
            _memoryTracker.BeginTrackingField(name, type);
#endif

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long typeIdStartPos = _dataBuffer.WrittenCount;
#endif
            TypeIdSerializer.Write(type, _dataBuffer);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.TrackTypeId(type, (int)(_dataBuffer.WrittenCount - typeIdStartPos));
#endif

            var serializer = _serializerManager.GetSerializer(type);
            serializer.SerializeObject(value, this);

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.EndTrackingField((int)(_dataBuffer.WrittenCount - startPos));
#endif
        }

        public unsafe void BlitWriteArray<T>(string name, T[] value, int count)
            where T : unmanaged
        {
            TrecsAssert.That(_hasStarted);

            MemoryBlitter.WriteArray(value, count, _dataBuffer);
        }

        // Advantages of Write<T> over WriteObject (apply only when T is non-abstract;
        // abstract T is auto-forwarded to the WriteObject path):
        // - Avoids boxing; the value is passed by reference down to the serializer.
        // - The type id is not part of the payload. T is statically known on
        //   read, so the type id is only emitted (when _includeTypeChecks is on)
        //   as a verification stamp, not as data the reader needs. WriteObject
        //   must always emit it so the reader knows which concrete type to
        //   instantiate.
        public void Write<T>(string name, in T value)
        {
            TrecsAssert.That(_hasStarted);

            var type = typeof(T);

            // Abstract base types must use the WriteObject path to emit the runtime
            // type id; divert automatically so callers don't have to.
            if (WriteTypeInfo<T>.IsAbstract)
            {
                WriteObject(name, value);
                return;
            }

            // For value types, null checking doesn't apply
            if (!WriteTypeInfo<T>.IsValueType)
            {
                // Write null bit
                bool isNull = value == null;
                _bitWriter.WriteBit(isNull);

                if (isNull)
                {
                    return;
                }
            }

            TrecsAssert.That(
                WriteTypeInfo<T>.IsValueType || type == typeof(Type) || value.GetType() == type,
                "Write<T> requires the runtime type to match T={0} exactly; use WriteObject for polymorphic types",
                type
            );

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long startPos = _dataBuffer.WrittenCount;
            _memoryTracker.BeginTrackingField(name, type);
#endif

            if (_includeTypeChecks)
            {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                long typeIdStartPos = _dataBuffer.WrittenCount;
#endif
                var idSpan = _dataBuffer.GetSpan(sizeof(int));
                BinaryPrimitives.WriteInt32LittleEndian(idSpan, CheckedTypeId<T>.Value);
                _dataBuffer.Advance(sizeof(int));
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                _memoryTracker.TrackTypeId(type, (int)(_dataBuffer.WrittenCount - typeIdStartPos));
#endif
            }

            var serializer = _serializerManager.GetSerializer<T>();
            serializer.Serialize(value, this);

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.EndTrackingField((int)(_dataBuffer.WrittenCount - startPos));
#endif
        }

        public void WriteString(string name, string value)
        {
            TrecsAssert.That(_hasStarted);

            // Write null bit
            bool isNull = value == null;
            _bitWriter.WriteBit(isNull);

            if (isNull)
            {
                return;
            }

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long startPos = _dataBuffer.WrittenCount;
#endif
            WriteStringToBuffer(value);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.TrackDirectWrite(
                name,
                typeof(string),
                (int)(_dataBuffer.WrittenCount - startPos)
            );
#endif
        }

        public unsafe void BlitWriteRawBytes(string name, void* ptr, int numBytes)
        {
            TrecsAssert.That(_hasStarted);
            MemoryBlitter.WriteRaw(ptr, numBytes, _dataBuffer);
        }

        // Reserves the range now; Complete or CompleteTo copies it in.
        public unsafe void DeferBlitWriteRawBytes(string name, void* ptr, int numBytes)
        {
            TrecsAssert.That(_hasStarted);
            if (numBytes == 0)
            {
                return;
            }

            int offset = _dataBuffer.WrittenCount;
            _dataBuffer.GetSpan(numBytes);
            _dataBuffer.Advance(numBytes);
            _deferredRanges.Add(
                new DeferredRange
                {
                    Source = (byte*)ptr,
                    Offset = offset,
                    Length = numBytes,
                }
            );
        }

        // Main thread: the stream path is for files and checksums, not the per-frame capture.
        unsafe void FillDeferredRanges()
        {
            foreach (var range in _deferredRanges)
            {
                new ReadOnlySpan<byte>(range.Source, range.Length).CopyTo(
                    _dataBuffer.Buffer.AsSpan(range.Offset, range.Length)
                );
            }

            _deferredRanges.Clear();
        }

        // Copies the data section into dest at dataOffset: the writer's own bytes around the deferred
        // ranges, and each deferred range from its source, in parallel chunks.
        JobHandle ScheduleCopyData(NativeArray<byte> dest, int dataOffset)
        {
            int written = _dataBuffer.WrittenCount;
            var chunks = new NativeList<CopyChunk>(
                written / CopyChunkBytes + 2 * _deferredRanges.Count + 1,
                Allocator.TempJob
            );

            unsafe
            {
                int cursor = 0;
                foreach (var range in _deferredRanges)
                {
                    AddCopyChunks(chunks, null, cursor, dataOffset + cursor, range.Offset - cursor);
                    AddCopyChunks(chunks, range.Source, 0, dataOffset + range.Offset, range.Length);
                    cursor = range.Offset + range.Length;
                }
                AddCopyChunks(chunks, null, cursor, dataOffset + cursor, written - cursor);
            }
            _deferredRanges.Clear();

            _pendingData = new PinnedBytes(_dataBuffer.Buffer, written);
            _pendingCopy = new CopyChunksJob
            {
                Chunks = chunks.AsArray(),
                Data = _pendingData.Array,
                Dest = dest,
            }.Schedule(chunks.Length, 1);
            chunks.Dispose(_pendingCopy);
            _hasPendingCopy = true;
            return _pendingCopy;
        }

        // external null: the source is the writer's own data at sourceOffset.
        static unsafe void AddCopyChunks(
            NativeList<CopyChunk> chunks,
            byte* external,
            int sourceOffset,
            int destOffset,
            int length
        )
        {
            for (int start = 0; start < length; start += CopyChunkBytes)
            {
                chunks.Add(
                    new CopyChunk
                    {
                        External = external,
                        SourceOffset = sourceOffset + start,
                        DestOffset = destOffset + start,
                        Length = Math.Min(CopyChunkBytes, length - start),
                    }
                );
            }
        }

        // What Write<T> checks about T, resolved once per T instead of by reflection on every call.
        static class WriteTypeInfo<T>
        {
            public static readonly bool IsAbstract =
                typeof(T).IsAbstract && typeof(T) != typeof(Type);
            public static readonly bool IsValueType = typeof(T).IsValueType;
        }

        // The id TypeIdSerializer.Write writes for T. Apart from WriteTypeInfo: only a write with
        // type checks may resolve an id.
        static class CheckedTypeId<T>
        {
            public static readonly int Value = TypeId
                .FromType(typeof(T).DerivesFrom<Type>() ? typeof(Type) : typeof(T))
                .Value;
        }

        // Large enough that a job pays for its scheduling, small enough to spread a page over workers.
        const int CopyChunkBytes = 64 * 1024;

        unsafe struct DeferredRange
        {
            public byte* Source;
            public int Offset;
            public int Length;
        }

        // A pointer only for a deferred source: live world memory, handed over as void*.
        unsafe struct CopyChunk
        {
            public byte* External;
            public int SourceOffset;
            public int DestOffset;
            public int Length;
        }

        [BurstCompile]
        unsafe struct CopyChunksJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<CopyChunk> Chunks;

            [ReadOnly]
            public NativeArray<byte> Data;

            // Chunks cover disjoint ranges.
            [NativeDisableParallelForRestriction]
            public NativeArray<byte> Dest;

            public void Execute(int index)
            {
                var chunk = Chunks[index];
                TrecsAssert.That(
                    chunk.DestOffset >= 0 && chunk.DestOffset + chunk.Length <= Dest.Length,
                    "CopyChunksJob: chunk outside the destination"
                );
                byte* source;
                if (chunk.External != null)
                {
                    source = chunk.External + chunk.SourceOffset;
                }
                else
                {
                    TrecsAssert.That(
                        chunk.SourceOffset >= 0 && chunk.SourceOffset + chunk.Length <= Data.Length,
                        "CopyChunksJob: chunk outside the writer data"
                    );
                    source = (byte*)Data.GetUnsafeReadOnlyPtr() + chunk.SourceOffset;
                }
                UnsafeUtility.MemCpy(
                    (byte*)Dest.GetUnsafePtr() + chunk.DestOffset,
                    source,
                    chunk.Length
                );
            }
        }

        public void WriteBytes(string name, byte[] buffer, int offset, int count)
        {
            TrecsAssert.That(_hasStarted);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            long startPos = _dataBuffer.WrittenCount;
#endif
            var countSpan = _dataBuffer.GetSpan(sizeof(int));
            BinaryPrimitives.WriteInt32LittleEndian(countSpan, count);
            _dataBuffer.Advance(sizeof(int));

            if (count > 0)
            {
                var dest = _dataBuffer.GetSpan(count);
                new ReadOnlySpan<byte>(buffer, offset, count).CopyTo(dest);
                _dataBuffer.Advance(count);
            }
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            _memoryTracker.TrackDirectWrite(
                name,
                typeof(byte[]),
                (int)(_dataBuffer.WrittenCount - startPos)
            );
#endif
        }
    }
}
