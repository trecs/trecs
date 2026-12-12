using System;
using System.Collections.Generic;
using Trecs.Collections;
using Trecs.Internal;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs
{
    /// <summary>
    /// Tracks refcount handles for input-allocated unmanaged shared blobs
    /// (<see cref="NativeBlobRef{T}"/> with input scope). Releases handles in bulk when
    /// the allocating input frame is trimmed.
    /// </summary>
    public sealed class InputNativeSharedHeap
    {
        readonly TrecsLog _log;
        readonly BlobCache _store;

        readonly IterableDictionary<int, List<Entry>> _entriesByFrame = new();
        readonly Stack<List<Entry>> _listPool = new();
        readonly List<int> _frameRemoveBuffer = new();

        NativeHashMap<PtrHandle, InputNativeSharedHeapEntry> _resolverEntries;
        readonly Dictionary<BlobId, PtrHandle> _blobIdToHandle = new();
        readonly Dictionary<PtrHandle, BlobId> _handleToBlobId = new();
        readonly Dictionary<BlobId, int> _blobIdRefCount = new();
        InputNativeSharedPtrResolver _resolver;

        uint _nextHandleId = 1;
        bool _isDisposed;

        readonly struct Entry
        {
            public readonly PtrHandle InputHandle;
            public readonly BlobId BlobId;
            public readonly PtrHandle CacheHandle;

            public Entry(PtrHandle inputHandle, BlobId blobId, PtrHandle cacheHandle)
            {
                InputHandle = inputHandle;
                BlobId = blobId;
                CacheHandle = cacheHandle;
            }
        }

        public InputNativeSharedHeap(TrecsLog log, BlobCache store)
        {
            _log = log;
            _store = store;
            _resolverEntries = new NativeHashMap<PtrHandle, InputNativeSharedHeapEntry>(
                16,
                Allocator.Persistent
            );
            _resolver = new InputNativeSharedPtrResolver(_resolverEntries);
        }

        public int NumLiveFrames
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _entriesByFrame.Count;
            }
        }

        public ref InputNativeSharedPtrResolver Resolver
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return ref _resolver;
            }
        }

        internal BlobId GetBlobId(PtrHandle handle)
        {
            TrecsAssert.That(!_isDisposed);
            bool found = _handleToBlobId.TryGetValue(handle, out var blobId);
            TrecsAssert.That(
                found,
                "InputNativeSharedHeap: no BlobId found for handle {0}",
                handle.Value
            );
            return blobId;
        }

        internal InputNativeSharedHeapEntry ResolveEntry<T>(PtrHandle handle)
            where T : unmanaged
        {
            TrecsAssert.That(!_isDisposed);
            TrecsAssert.That(!handle.IsNull, "Attempted to resolve null NativeBlobRef handle");

            bool found = _resolverEntries.TryGetValue(handle, out var entry);
            TrecsAssert.That(
                found,
                "InputNativeSharedHeap could not resolve handle {0}",
                handle.Value
            );

            TrecsAssert.That(
                entry.TypeHash == TypeId<T>.Value.Value,
                "Type hash mismatch for handle {0}: stored {1} != requested {2}",
                handle.Value,
                entry.TypeHash,
                TypeId<T>.Value.Value
            );

            return entry;
        }

        internal NativeBlobRef<T> Alloc<T>(int frame, BlobId blobId, in T value)
            where T : unmanaged
        {
            TrecsAssert.That(!_isDisposed);
            TrecsAssert.That(frame >= 0);
            var cacheRef = _store.AllocNativeBlob<T>(blobId, in value);
            var inputHandle = AddToResolver<T>(blobId);
            TrackEntry(frame, inputHandle, blobId, cacheRef.Handle);
            _log.Trace(
                "Allocated input native shared type={0} blobId={1} handle={2} frame={3}",
                typeof(T),
                blobId,
                inputHandle.Value,
                frame
            );
            return new NativeBlobRef<T>(inputHandle);
        }

        internal bool TryAcquire<T>(int frame, BlobId blobId, out NativeBlobRef<T> ptr)
            where T : unmanaged
        {
            TrecsAssert.That(!_isDisposed);
            if (!_store.ContainsNativeBlob<T>(blobId, updateAccessTime: true))
            {
                ptr = default;
                return false;
            }
            var cacheHandle = _store.CreateHandle(blobId);
            var inputHandle = AddToResolver<T>(blobId);
            TrackEntry(frame, inputHandle, blobId, cacheHandle);
            ptr = new NativeBlobRef<T>(inputHandle);
            return true;
        }

        internal NativeBlobRef<T> Acquire<T>(int frame, BlobId blobId)
            where T : unmanaged
        {
            TrecsAssert.That(!_isDisposed);
            TrecsAssert.That(
                _store.ContainsNativeBlob<T>(blobId, updateAccessTime: false),
                "AcquireInput: no native blob exists at BlobId {0}",
                blobId
            );
            var cacheHandle = _store.CreateHandle(blobId);
            var inputHandle = AddToResolver<T>(blobId);
            TrackEntry(frame, inputHandle, blobId, cacheHandle);
            return new NativeBlobRef<T>(inputHandle);
        }

        PtrHandle AddToResolver<T>(BlobId blobId)
            where T : unmanaged
        {
            if (_blobIdRefCount.TryGetValue(blobId, out var count))
            {
                _blobIdRefCount[blobId] = count + 1;
                return _blobIdToHandle[blobId];
            }

            var inputHandle = PtrHandle.FromInput(_nextHandleId++);
            _blobIdRefCount[blobId] = 1;
            _blobIdToHandle[blobId] = inputHandle;
            _handleToBlobId[inputHandle] = blobId;

            var ptr = _store.GetNativeBlobPtr(blobId, TypeId<T>.Value.Value);
            var burstTypeHash = TypeId<T>.Value.Value;

            EnsureResolverCapacity(_resolverEntries.Count + 1);

#if ENABLE_UNITY_COLLECTIONS_CHECKS
            var safety = AtomicSafetyHandle.Create();
            AtomicSafetyHandle.SetBumpSecondaryVersionOnScheduleWrite(safety, true);
            _resolverEntries.Add(
                inputHandle,
                new InputNativeSharedHeapEntry(burstTypeHash, ptr, safety)
            );
#else
            _resolverEntries.Add(inputHandle, new InputNativeSharedHeapEntry(burstTypeHash, ptr));
#endif
            return inputHandle;
        }

        void RemoveFromResolver(BlobId blobId, PtrHandle inputHandle)
        {
            if (!_blobIdRefCount.TryGetValue(blobId, out var count))
                return;

            count -= 1;
            if (count > 0)
            {
                _blobIdRefCount[blobId] = count;
                return;
            }

            _blobIdRefCount.Remove(blobId);
            _blobIdToHandle.Remove(blobId);
            _handleToBlobId.Remove(inputHandle);

#if ENABLE_UNITY_COLLECTIONS_CHECKS
            if (_resolverEntries.TryGetValue(inputHandle, out var entry))
            {
                AtomicSafetyHandle.CheckDeallocateAndThrow(entry.Safety);
                AtomicSafetyHandle.Release(entry.Safety);
            }
#endif
            _resolverEntries.Remove(inputHandle);
        }

        void EnsureResolverCapacity(int needed)
        {
            if (_resolverEntries.Capacity >= needed)
                return;
            var newCapacity = Math.Max(needed, _resolverEntries.Capacity * 2);
            _resolverEntries.Capacity = newCapacity;
        }

        void TrackEntry(int frame, PtrHandle inputHandle, BlobId blobId, PtrHandle cacheHandle)
        {
            if (!_entriesByFrame.TryGetValue(frame, out var list))
            {
                list = _listPool.Count > 0 ? _listPool.Pop() : new List<Entry>();
                TrecsAssert.That(list.Count == 0);
                _entriesByFrame.Add(frame, list);
            }
            list.Add(new Entry(inputHandle, blobId, cacheHandle));
        }

        internal void ClearAtOrAfterFrame(int frame)
        {
            TrecsAssert.That(!_isDisposed);
            TrecsAssert.That(_frameRemoveBuffer.IsEmpty());

            foreach (var (f, _) in _entriesByFrame)
            {
                if (f >= frame)
                {
                    _frameRemoveBuffer.Add(f);
                }
            }
            foreach (var f in _frameRemoveBuffer)
            {
                ReleaseFrame(f);
            }
            _frameRemoveBuffer.Clear();
        }

        internal void ClearAtOrBeforeFrame(int frame)
        {
            TrecsAssert.That(!_isDisposed);
            TrecsAssert.That(_frameRemoveBuffer.IsEmpty());

            foreach (var (f, _) in _entriesByFrame)
            {
                if (f <= frame)
                {
                    _frameRemoveBuffer.Add(f);
                }
            }
            foreach (var f in _frameRemoveBuffer)
            {
                ReleaseFrame(f);
            }
            _frameRemoveBuffer.Clear();
        }

        internal void ClearAll()
        {
            TrecsAssert.That(!_isDisposed);
            foreach (var (_, list) in _entriesByFrame)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    _store.DisposeHandle(list[i].CacheHandle);
                }
                list.Clear();
                _listPool.Push(list);
            }
            _entriesByFrame.Clear();

#if ENABLE_UNITY_COLLECTIONS_CHECKS
            foreach (var kvp in _resolverEntries)
            {
                AtomicSafetyHandle.CheckDeallocateAndThrow(kvp.Value.Safety);
                AtomicSafetyHandle.Release(kvp.Value.Safety);
            }
#endif
            _resolverEntries.Clear();
            _blobIdRefCount.Clear();
            _blobIdToHandle.Clear();
            _handleToBlobId.Clear();
        }

        void ReleaseFrame(int frame)
        {
            var list = _entriesByFrame.RemoveAndGet(frame);
            for (int i = 0; i < list.Count; i++)
            {
                _store.DisposeHandle(list[i].CacheHandle);
                RemoveFromResolver(list[i].BlobId, list[i].InputHandle);
            }
            list.Clear();
            _listPool.Push(list);
        }

        internal void Serialize(ISerializationWriter writer)
        {
            TrecsAssert.That(!_isDisposed);

            writer.Write<uint>("IdCounter", _nextHandleId);
            writer.Write<int>("NumFrames", _entriesByFrame.Count);
            foreach (var (frame, list) in _entriesByFrame)
            {
                writer.Write<int>("Frame", frame);
                writer.Write<int>("NumEntries", list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    writer.Write<uint>("Handle", list[i].InputHandle.Value);
                    writer.Write<BlobId>("BlobId", list[i].BlobId);
                }
            }
        }

        internal void Deserialize(ISerializationReader reader)
        {
            TrecsAssert.That(!_isDisposed);
            ClearAll();

            _nextHandleId = reader.Read<uint>("IdCounter");
            var numFrames = reader.Read<int>("NumFrames");
            for (int i = 0; i < numFrames; i++)
            {
                var frame = reader.Read<int>("Frame");
                var numEntries = reader.Read<int>("NumEntries");
                for (int k = 0; k < numEntries; k++)
                {
                    var inputHandle = new PtrHandle(reader.Read<uint>("Handle"));
                    var blobId = reader.Read<BlobId>("BlobId");
                    var cacheHandle = _store.CreateHandle(blobId);
                    TrackEntry(frame, inputHandle, blobId, cacheHandle);

                    if (!_blobIdRefCount.ContainsKey(blobId))
                    {
                        _blobIdRefCount[blobId] = 1;
                        _blobIdToHandle[blobId] = inputHandle;
                        _handleToBlobId[inputHandle] = blobId;

                        var metadata = _store.GetBlobMetadata(blobId);
                        var ptr = _store.GetNativeBlobPtr(blobId, metadata.TypeId.Value);

                        EnsureResolverCapacity(_resolverEntries.Count + 1);

#if ENABLE_UNITY_COLLECTIONS_CHECKS
                        var safety = AtomicSafetyHandle.Create();
                        AtomicSafetyHandle.SetBumpSecondaryVersionOnScheduleWrite(safety, true);
                        _resolverEntries.Add(
                            inputHandle,
                            new InputNativeSharedHeapEntry(metadata.TypeId.Value, ptr, safety)
                        );
#else
                        _resolverEntries.Add(
                            inputHandle,
                            new InputNativeSharedHeapEntry(metadata.TypeId.Value, ptr)
                        );
#endif
                    }
                    else
                    {
                        _blobIdRefCount[blobId] += 1;
                    }
                }
            }
            _log.Debug("Deserialized {0} frames into InputNativeSharedHeap", _entriesByFrame.Count);
        }

        internal void Dispose()
        {
            TrecsAssert.That(!_isDisposed);
            ClearAll();
            _resolverEntries.Dispose();
            _isDisposed = true;
        }
    }
}
