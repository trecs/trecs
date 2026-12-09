using System;
using System.Diagnostics;
using System.Threading;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Trecs.Internal
{
    internal sealed unsafe partial class NativeHeap
    {
        /// <summary>
        /// What allocates and frees, in native memory, so Burst code outside jobs does it too.
        /// Main thread only.
        /// </summary>
        internal struct AllocationSite
        {
            public uint Handle;
            public int AccessorId;
        }

        internal struct State
        {
            public PageStore Store;

            // Side-table slots free for reuse. Stack: top is last. Slot 0 is the null slot, never in it.
            public UnsafeList<int> FreeSideTableSlots;
            public int NextFreshSideTableSlot;
            public int SideTableLength;
            public int LiveCount;

            // Dense serialization lists: maintained incrementally by Alloc/Free so
            // Serialize can blit two contiguous arrays instead of scanning the
            // entire chunked side table for live entries.
            public NativeList<NativeHeapEntryPayload> DensePayloads;
            public NativeList<int> DenseSlotIndices;
            public NativeList<int> SparseToDense;

#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            // Addresses currently registered via AllocExternal: a caller that takes ownership of
            // one pointer twice leaves two slots aliasing the same memory.
            public UnsafeHashSet<long> ExternalAddresses;

            // [side-table slot]: the last handle that an accessor allocated in it, and its id. A
            // slot that internal code reused since holds another handle.
            public UnsafeList<AllocationSite> Sites;
#endif

            // The heap's: its capacity is fixed.
            NativeArray<IntPtr> _chunkDirectory;

            public State(NativeArray<IntPtr> chunkDirectory)
            {
                this = default;
                _chunkDirectory = chunkDirectory;
                Store = PageStore.Create();
                FreeSideTableSlots = new UnsafeList<int>(64, Allocator.Persistent);
                NextFreshSideTableSlot = 1;
                DensePayloads = new NativeList<NativeHeapEntryPayload>(64, Allocator.Persistent);
                DenseSlotIndices = new NativeList<int>(64, Allocator.Persistent);
                SparseToDense = new NativeList<int>(1, Allocator.Persistent);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                ExternalAddresses = new UnsafeHashSet<long>(16, Allocator.Persistent);
                Sites = new UnsafeList<AllocationSite>(64, Allocator.Persistent);
#endif

                // Materialise slot 0 as the reserved "null" slot. ClearMemory + the
                // chunk allocator's MemClear guarantee it reads as default.
                EnsureSideTableLength(1);
            }

            public void Dispose()
            {
                Store.Dispose();
                FreeSideTableSlots.Dispose();
                DensePayloads.Dispose();
                DenseSlotIndices.Dispose();
                SparseToDense.Dispose();
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                ExternalAddresses.Dispose();
                Sites.Dispose();
#endif
            }

            [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
            [System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")]
            public void RecordSite(PtrHandle handle, int accessorId)
            {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                NativeHeapResolver.DecodeHandle(handle, out var slot, out _);
                if (Sites.Length <= (int)slot)
                {
                    Sites.Resize((int)slot + 1, NativeArrayOptions.ClearMemory);
                }

                Sites[(int)slot] = new AllocationSite
                {
                    Handle = handle.Value,
                    AccessorId = accessorId,
                };
#endif
            }

            /// <returns>0: no accessor recorded one.</returns>
            public readonly int GetSiteAccessor(int slot, uint handle)
            {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                if (slot < Sites.Length && Sites[slot].Handle == handle)
                {
                    return Sites[slot].AccessorId;
                }
#endif
                return 0;
            }

            public PtrHandle Alloc(int size, int alignment, int typeHash, out IntPtr address)
            {
                Store.AllocSlot(
                    size,
                    alignment,
                    out var pageId,
                    out var slotIdx,
                    out _,
                    out var ownsWholePage,
                    out var slotByteSize,
                    out address
                );

                // Zero the entire slot — not just the caller's requested `size` — so any tail
                // bytes (between size and slotByteSize, or past Count*ElementSize for
                // variable-size containers) are deterministic. Snapshots dump full slot bytes;
                // without this, recycled slots leak the previous tenant's contents into the
                // snapshot non-deterministically across worlds.
                UnsafeUtility.MemClear(address.ToPointer(), slotByteSize);

                return Publish(
                    address,
                    typeHash,
                    new NativeHeapEntryPayload
                    {
                        PageId = pageId,
                        SlotIndex = (ushort)slotIdx,
                        OwnsWholePage = (byte)(ownsWholePage ? 1 : 0),
                    }
                );
            }

            /// <summary>Gives an address that nothing else owns a side-table entry.</summary>
            public PtrHandle Publish(IntPtr address, int typeHash, NativeHeapEntryPayload payload)
            {
                var sideTableIdx = AcquireSideTableSlot();

                // The slot is in InUse=0 from the freelist; we own it until we write
                // InUse=1 below. AcquireSideTableSlot guarantees the slot exists, so the
                // generation read here is the slot's true last-used generation. Skip 0 on
                // wrap since 0 means "never allocated."
                var nextGen = (byte)(GetEntry(sideTableIdx).Generation + 1);
                if (nextGen == 0)
                    nextGen = 1;

                var entry = new NativeHeapEntry
                {
                    Address = address,
                    TypeHash = typeHash,
                    Generation = nextGen,
                    InUse = 1,
                };
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                entry.Safety = AtomicSafetyHandle.Create();
                AtomicSafetyHandle.SetBumpSecondaryVersionOnScheduleWrite(entry.Safety, true);
#endif

                // Write the entry to the side table directly. Safe concurrent with running
                // jobs because the slot was free (InUse=0) and no other reader holds a handle
                // for it: the handle we're about to return is the first one to exist for
                // this slot at this generation. Schedule() on any subsequent job provides
                // the ordering needed to publish the entry to that job.
                SetEntry(sideTableIdx, entry);
                LiveCount++;

                SparseToDense[sideTableIdx] = DensePayloads.Length;
                DenseSlotIndices.Add(sideTableIdx);
                DensePayloads.Add(payload);

                return new PtrHandle(
                    NativeHeapResolver.EncodeHandleValue(nextGen, (uint)sideTableIdx)
                );
            }

            /// <inheritdoc cref="NativeHeap.Reallocate"/>
            public void* Reallocate(PtrHandle handle, int newSize, int alignment, int copyBytes)
            {
                NativeHeapResolver.DecodeHandle(handle, out var idxU, out var gen);
                var idx = (int)idxU;
                ref var slot = ref GetEntry(idx);
                HeapChecks.CheckLive(slot, handle);
                ref var payload = ref DensePayloads.ElementAt(SparseToDense[idx]);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                AtomicSafetyHandle.CheckDeallocateAndThrow(slot.Safety);
                CheckNotExternal(payload, handle);
#endif
                return MoveToNewSlot(
                    ref Store,
                    ref slot,
                    ref payload,
                    newSize,
                    alignment,
                    copyBytes
                );
            }

            [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
            void CheckNotExternal(in NativeHeapEntryPayload payload, PtrHandle handle)
            {
                if (
                    payload.OwnsWholePage != 0
                    && ExternalAddresses.Contains(Store.Pages[payload.PageId].Address.ToInt64())
                )
                    throw new InvalidOperationException(
                        $"Reallocate: heap allocation {handle.Value} owns an external pointer"
                    );
            }

            /// <inheritdoc cref="NativeHeap.Free"/>
            public void Free(PtrHandle handle)
            {
                NativeHeapResolver.DecodeHandle(handle, out var idxU, out var gen);
                var idx = (int)idxU;

                var entry = GetEntry(idx);
                HeapChecks.CheckLive(entry, handle);

#if ENABLE_UNITY_COLLECTIONS_CHECKS
                // Throws InvalidOperationException if any job has this allocation scheduled
                // as a dependency. Caller is responsible for completing those jobs before
                // calling Free. Mirrors NativeList<T>.Dispose() semantics.
                AtomicSafetyHandle.CheckDeallocateAndThrow(entry.Safety);
                AtomicSafetyHandle.Release(entry.Safety);
#endif

                var denseIdx = SparseToDense[idx];
                CollectionChecks.CheckIndexInRange(denseIdx, DensePayloads.Length);
                var payload = DensePayloads[denseIdx];
                var lastDense = DensePayloads.Length - 1;
                if (denseIdx != lastDense)
                {
                    DensePayloads[denseIdx] = DensePayloads[lastDense];
                    DenseSlotIndices[denseIdx] = DenseSlotIndices[lastDense];
                    SparseToDense[DenseSlotIndices[denseIdx]] = denseIdx;
                }
                DensePayloads.Length--;
                DenseSlotIndices.Length--;
                SparseToDense[idx] = -1;

                entry.InUse = 0;
                entry.IsDetached = 0;
                entry.Address = IntPtr.Zero;
                SetEntry(idx, entry);

                bool ownsWholePage = payload.OwnsWholePage != 0;
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                // An external page may be registered again once released.
                if (ownsWholePage)
                {
                    ExternalAddresses.Remove(Store.Pages[payload.PageId].Address.ToInt64());
                }
#endif
                Store.ReturnSlot(payload.PageId, payload.SlotIndex, ownsWholePage);
                FreeSideTableSlots.Add(idx);
                LiveCount--;
            }

            int AcquireSideTableSlot()
            {
                if (FreeSideTableSlots.Length > 0)
                {
                    var top = FreeSideTableSlots.Length - 1;
                    var candidate = FreeSideTableSlots[top];
                    FreeSideTableSlots.Length = top;
                    // Materialise the side-table slot so Alloc can read its current generation
                    // (the in-table Generation byte is the source of truth for slot reuse).
                    EnsureSideTableLength(candidate + 1);
                    return candidate;
                }

                var idx = NextFreshSideTableSlot++;
                CheckIndexSpace(idx);
                EnsureSideTableLength(idx + 1);
                return idx;
            }

            [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
            static void CheckIndexSpace(int index)
            {
                if ((uint)index > NativeHeapResolver.MaxIndex)
                    throw new InvalidOperationException(
                        $"NativeHeap exhausted its side-table index space ({NativeHeapResolver.MaxIndex} max)"
                    );
            }

            public void EnsureSideTableLength(int requiredLength)
            {
                // Grow the chunked side table to cover at least `requiredLength` slots.
                // Materialise any chunks not yet allocated, zero-initialised so unused
                // slots read as default (InUse=0, Generation=0).
                while (SideTableLength < requiredLength)
                {
                    var chunkIdx = SideTableLength >> NativeHeapResolver.ChunkSizeBits;
                    if (_chunkDirectory[chunkIdx] == IntPtr.Zero)
                    {
                        AllocateChunk(chunkIdx);
                    }
                    SideTableLength++;
                }

                if (SparseToDense.Length < requiredLength)
                {
                    var oldLen = SparseToDense.Length;
                    SparseToDense.Resize(requiredLength, NativeArrayOptions.UninitializedMemory);
                    var ptr = (int*)SparseToDense.GetUnsafePtr() + oldLen;
                    UnsafeUtility.MemSet(ptr, 0xFF, (long)(requiredLength - oldLen) * sizeof(int));
                }
            }

            void AllocateChunk(int chunkIdx)
            {
                CollectionChecks.CheckIndexInRange(chunkIdx, NativeHeapResolver.MaxChunkCount);
                CheckChunkFree(_chunkDirectory[chunkIdx], chunkIdx);

                var chunkBytes = NativeHeapResolver.ChunkByteSize;
                var ptr = AllocatorManager.Allocate(
                    Allocator.Persistent,
                    chunkBytes,
                    UnsafeUtility.AlignOf<NativeHeapEntry>(),
                    items: 1
                );
                HeapChecks.CheckAllocated(ptr);
                UnsafeUtility.MemClear(ptr, chunkBytes);
                // Defense-in-depth: any handle obtained via a normal Alloc → Schedule path
                // already sees the zero-init because Unity's job-system Schedule() fences
                // main-thread writes before the worker runs. The barrier here covers the
                // resolver's contract that ANY PtrHandle (garbage, stale, synthesised) must
                // safely report "not live" — without it, a handle whose index lands in a
                // mid-materialised chunk could, on weakly-ordered hardware (ARM), see the
                // new directory pointer but read uninitialised slot bytes that happen to
                // pass InUse=1/Generation checks. Also serves as a compiler fence on x64.
                Thread.MemoryBarrier();
                _chunkDirectory[chunkIdx] = new IntPtr(ptr);
            }

            [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
            static void CheckChunkFree(IntPtr chunk, int index)
            {
                if (chunk != IntPtr.Zero)
                    throw new InvalidOperationException($"Heap chunk {index} is allocated already");
            }

            public ref NativeHeapEntry GetEntry(int idx)
            {
                CollectionChecks.CheckIndexInRange(idx, SideTableLength);
                return ref UnsafeUtility.ArrayElementAsRef<NativeHeapEntry>(
                    _chunkDirectory[idx >> NativeHeapResolver.ChunkSizeBits].ToPointer(),
                    idx & NativeHeapResolver.ChunkIndexMask
                );
            }

            public void SetEntry(int idx, in NativeHeapEntry entry) => GetEntry(idx) = entry;
        }
    }
}
