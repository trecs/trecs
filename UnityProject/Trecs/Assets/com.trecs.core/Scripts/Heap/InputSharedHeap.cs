using System.Collections.Generic;
using Trecs.Collections;
using Trecs.Internal;

namespace Trecs
{
    /// <summary>
    /// Managed-side analog of <see cref="InputNativeSharedHeap"/>. Tracks
    /// refcount handles into the shared <see cref="BlobCache"/> for managed
    /// blobs allocated through the input pipeline
    /// (<see cref="BlobRef{T}"/> allocated via <c>AllocInput</c>). Releases handles in bulk when a
    /// frame is trimmed; per-frame <see cref="List{PtrHandle}"/>s are pooled.
    /// </summary>
    public sealed class InputSharedHeap
    {
        readonly TrecsLog _log;
        readonly BlobCache _store;

        readonly IterableDictionary<int, List<Entry>> _entriesByFrame = new();
        readonly Stack<List<Entry>> _listPool = new();
        readonly List<int> _frameRemoveBuffer = new();

        readonly Dictionary<BlobId, PtrHandle> _blobIdToHandle = new();
        readonly Dictionary<PtrHandle, BlobId> _handleToBlobId = new();
        readonly Dictionary<BlobId, int> _blobIdRefCount = new();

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

        public InputSharedHeap(TrecsLog log, BlobCache store)
        {
            _log = log;
            _store = store;
        }

        public int NumLiveFrames
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _entriesByFrame.Count;
            }
        }

        internal BlobId GetBlobId(PtrHandle handle)
        {
            TrecsAssert.That(!_isDisposed);
            bool found = _handleToBlobId.TryGetValue(handle, out var blobId);
            TrecsAssert.That(
                found,
                "InputSharedHeap: no BlobId found for handle {0}",
                handle.Value
            );
            return blobId;
        }

        internal T GetBlob<T>(PtrHandle handle)
            where T : class
        {
            var blobId = GetBlobId(handle);
            return _store.GetManagedBlob<T>(blobId, updateAccessTime: true);
        }

        internal bool TryGetBlob<T>(PtrHandle handle, out T value)
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            if (!_handleToBlobId.TryGetValue(handle, out var blobId))
            {
                value = null;
                return false;
            }
            return _store.TryGetManagedBlob<T>(blobId, out value);
        }

        internal bool CanGetBlob<T>(PtrHandle handle)
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            if (!_handleToBlobId.TryGetValue(handle, out var blobId))
                return false;
            return _store.ContainsManagedBlob<T>(blobId, updateAccessTime: false);
        }

        internal BlobRef<T> Alloc<T>(int frame, BlobId blobId, T value)
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            TrecsAssert.That(frame >= 0);
            var cacheRef = _store.AllocManagedBlob<T>(blobId, value);
            var inputHandle = AddHandle(blobId);
            TrackEntry(frame, inputHandle, blobId, cacheRef.Handle);
            _log.Trace(
                "Allocated input managed shared type={0} blobId={1} handle={2} frame={3}",
                typeof(T),
                blobId,
                inputHandle.Value,
                frame
            );
            return new BlobRef<T>(inputHandle);
        }

        internal bool TryAcquire<T>(int frame, BlobId blobId, out BlobRef<T> ptr)
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            if (!_store.ContainsManagedBlob<T>(blobId, updateAccessTime: true))
            {
                ptr = default;
                return false;
            }
            var cacheHandle = _store.CreateHandle(blobId);
            var inputHandle = AddHandle(blobId);
            TrackEntry(frame, inputHandle, blobId, cacheHandle);
            ptr = new BlobRef<T>(inputHandle);
            return true;
        }

        internal BlobRef<T> Acquire<T>(int frame, BlobId blobId)
            where T : class
        {
            TrecsAssert.That(!_isDisposed);
            TrecsAssert.That(
                _store.ContainsManagedBlob<T>(blobId, updateAccessTime: false),
                "Acquire: no managed blob exists at BlobId {0}",
                blobId
            );
            var cacheHandle = _store.CreateHandle(blobId);
            var inputHandle = AddHandle(blobId);
            TrackEntry(frame, inputHandle, blobId, cacheHandle);
            return new BlobRef<T>(inputHandle);
        }

        PtrHandle AddHandle(BlobId blobId)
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
            return inputHandle;
        }

        void RemoveHandle(BlobId blobId, PtrHandle inputHandle)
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
                RemoveHandle(list[i].BlobId, list[i].InputHandle);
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
            // Defensive: callers contract is ClearAll() before Deserialize.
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
                    }
                    else
                    {
                        _blobIdRefCount[blobId] += 1;
                    }
                }
            }
            _log.Debug("Deserialized {0} frames into InputSharedHeap", _entriesByFrame.Count);
        }

        internal void Dispose()
        {
            TrecsAssert.That(!_isDisposed);
            ClearAll();
            _isDisposed = true;
        }
    }
}
