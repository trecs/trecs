using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Trecs.Internal;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs.LowLevel.Unsafe;

namespace Trecs
{
    [Flags]
    internal enum AccessorFlags : byte
    {
        None = 0,

        // Permission to mutate deterministic simulation state — structural changes
        // (Add/Remove/Move entity, set ops) and heap mutation (Alloc/Write/Set/
        // Clone/Acquire/Dispose). Set on Fixed-role and Unrestricted-role accessors;
        // cleared on Variable-role (which includes input-system) accessors. Both
        // gates collapse into one flag because they share the same role check —
        // there is no role that can do one but not the other.
        AllowSimulationMutation = 1 << 0,

        // Permission for variable-update state: the VariableRng stream, the channels of
        // system enable state. Set on Variable-role and Unrestricted-role accessors.
        AllowVariableData = 1 << 1,
    }

    /// <summary>
    /// State of one accessor. <see cref="RuntimeJobScheduler"/> allocates it in a native block
    /// that does not move, and frees it at world dispose. All copies of the accessor share it.
    /// </summary>
    internal unsafe struct AccessorState
    {
        public AtomicNativeBags MoveQueue;
        public AtomicNativeBags RemoveQueue;
        public int AccessorId;

        // Of the accessor among the worlds of the scheduler.
        public int SchedulerIndex;
        public EntityHandleMap EntityIds;
        public AccessorFlags Flags;
        public NativeSharedPtrResolver SharedPtrResolver;
        public InputNativeSharedPtrResolver InputSharedPtrResolver;
        public InputNativeUniqueResolver InputUniqueResolver;
        public NativeHeapResolver ChunkStoreResolver;
        public NativeHashMap<SetId, NativeSetDeferredQueues> DeferredQueues;

        // The (thread, group) staging slots that the returned EntityInitializer writes into.
        public PerGroupAddBags FastAddBags;
        public NativeHashMap<int, GroupIndex> TagSetToGroup;
        public NativeTemplateLayoutHeader* LayoutHeadersPtr;
        public NativeComponentLayoutEntry* LayoutEntriesPtr;

        // (groupIndex << 32 | typeIdValue) -> component index, for the AddEntity Set<T> path.
        public UnsafeHashMap<long, int> TypeIdToCi;

        // [group]: the first row of a removed entity, which still has a handle while remove
        // callbacks run.
        public UnsafeList<int> RemovedStarts;
        public WorldTime* Time;

        // Of the role: picks the clock while systems execute.
        public byte IsFixed;

        // Group facts and the executing accessor, for the structural-change rule.
        public JobSchedulerData* Scheduler;
    }

    /// <summary>
    /// Burst-compatible handle for all non-generic ECS operations, on any thread, also in parallel
    /// jobs. Main-thread code gets one from <see cref="WorldAccessor.ToConcurrent"/>.
    /// <para>
    /// Structural and set operations from jobs are buffered with sort keys, so that concurrent jobs
    /// give a deterministic order. The next <c>Submit()</c> applies them on the main thread.
    /// </para>
    /// </summary>
    public unsafe struct ConcurrentWorld
    {
        // Behind a pointer, so the job safety walker does not see its containers: jobs complete at
        // phase boundaries, and the world writes these containers only between phases.
        [NativeDisableUnsafePtrRestriction]
        readonly AccessorState* _state;

#pragma warning disable 649
        [NativeSetThreadIndex]
        int _threadIndex;
#pragma warning restore 649

        // Main-thread code, or a job that runs on the main thread (Run). Not thread index 0: the
        // main thread also runs stolen jobs, with thread index 0.
        byte _isOnMainThread;

        internal ConcurrentWorld(AccessorState* state, bool isOnMainThread = false)
        {
            _state = state;
            _threadIndex = 0;
            _isOnMainThread = isOnMainThread ? (byte)1 : (byte)0;
        }

        internal readonly AccessorState* State => _state;

        /// <summary>
        /// The time step for the current phase (fixed or variable), in seconds.
        /// Will be <see cref="float.NaN"/> in fixed-phase jobs when
        /// <see cref="WorldSettings.AssertNoTimeInFixedPhase"/> is enabled.
        /// </summary>
        public readonly float DeltaTime => _state->Time->DeltaTime(_state->IsFixed != 0);

        /// <summary>
        /// The total elapsed simulation time for the current phase, in seconds.
        /// Will be <see cref="float.NaN"/> in fixed-phase jobs when
        /// <see cref="WorldSettings.AssertNoTimeInFixedPhase"/> is enabled.
        /// </summary>
        public readonly float ElapsedTime => _state->Time->ElapsedTime(_state->IsFixed != 0);

        /// <summary>
        /// The frame count of the phase: <see cref="FixedFrame"/> for a fixed accessor, the
        /// variable frame for any other, while systems execute. Outside systems,
        /// <see cref="FixedFrame"/>.
        /// </summary>
        public readonly int Frame => _state->Time->Frame(_state->IsFixed != 0);

        /// <summary>
        /// Number of fixed-update frames the simulation has executed. Deterministic
        /// across record/replay; safe to read regardless of the scheduling phase, so
        /// use this as a stable time axis inside jobs.
        /// </summary>
        public readonly int FixedFrame => _state->Time->FixedFrame;

        /// <summary>
        /// Provides read-only shared pointer resolution for use in Burst jobs.
        /// Only resolves entries flushed to the native heap (not pending adds from the current frame).
        /// </summary>
        internal readonly NativeSharedPtrResolver SharedPtrResolver => _state->SharedPtrResolver;

        internal readonly int AccessorId => _state->AccessorId;

        internal readonly bool IsFixed => _state->IsFixed != 0;

        internal readonly InputNativeSharedPtrResolver InputSharedPtrResolver =>
            _state->InputSharedPtrResolver;

        internal readonly InputNativeUniqueResolver InputUniqueResolver =>
            _state->InputUniqueResolver;

        /// <summary>
        /// Job-safe resolver for <see cref="NativeHeapPtr{T}"/>,
        /// <see cref="TrecsList{T}"/>, <see cref="TrecsArray{T}"/>, and
        /// <see cref="TrecsDictionary{TKey, TValue}"/> dereferences. The per-allocation TypeId tag on the
        /// shared <see cref="NativeHeap"/> distinguishes which heap owns each slot,
        /// so a single resolver covers every native-heap pointer type.
        /// </summary>
        public readonly NativeHeapResolver ChunkStoreResolver =>
            _isOnMainThread != 0
                ? _state->ChunkStoreResolver.OnMainThread()
                : _state->ChunkStoreResolver;

        internal void MarkOnMainThread() => _isOnMainThread = 1;

        internal readonly bool IsOnMainThread => _isOnMainThread != 0;

        // Main thread outside any job, or a job explicitly running on the main thread (.Run() or
        // entity callback). A scheduled job stolen by the main thread during Complete has
        // JobsUtility.IsExecutingJob == true and _isOnMainThread == 0.
        internal readonly bool IsMainThreadContext =>
            _isOnMainThread != 0 || !JobsUtility.IsExecutingJob;

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal readonly void CheckOnMainThread()
        {
            if (!IsMainThreadContext)
                throw new InvalidOperationException("A WorldAccessor is for the main thread only");
        }

        // ── Entity Add ──────────────────────────────────────────────
        //
        // Resolves TagSet → GroupIndex natively (no managed bounce), reserves a
        // fixed-size slot in a per-(thread, group) staging buffer, writes the
        // slot header (entity handle, sortKey, accessorId, setMask=0), and
        // returns a EntityInitializer whose .Set<T> writes each component
        // at its template-defined offset within the slot's component-bytes
        // region. Drained by the parallel-fill pipeline in EntitySubmitter.

        /// <summary>
        /// Schedule an entity add with a pre-built TagSet using a pre-reserved EntityHandle.
        /// Obtain handles via <see cref="WorldAccessor.ReserveEntityHandles"/> on the main thread
        /// before scheduling the job.
        /// </summary>
        public readonly EntityInitializer AddEntity(
            TagSet tags,
            uint sortKey,
            EntityHandle reservedRef
        )
        {
            int group = GroupOf(tags);
            CheckCanChangeStructure(group);
            return AppendAdd(group, sortKey, reservedRef, inCallOrder: false);
        }

        readonly EntityInitializer AppendAdd(
            int gIdx,
            uint sortKey,
            EntityHandle reservedRef,
            bool inCallOrder
        )
        {
            byte* slotPtr = _state->FastAddBags.AppendSlot(_threadIndex, gIdx);

            var hdr = (FastAddSlotHeader*)slotPtr;
            hdr->ReservedRef = reservedRef;
            hdr->SortKey = sortKey;
            hdr->AccessorId = _state->AccessorId;
            hdr->SetMask = default;
            hdr->InCallOrder = inCallOrder ? 1 : 0;

            byte* componentBytes = slotPtr + sizeof(FastAddSlotHeader);
            return new EntityInitializer(
                componentBytes,
                &hdr->SetMask,
                _state->LayoutEntriesPtr,
                in _state->LayoutHeadersPtr[gIdx],
                _state->TypeIdToCi,
                (long)gIdx << 32,
                reservedRef
            );
        }

        // Generic-tag AddEntity overloads. Route through TagSet.BurstableFromTags
        // rather than TagSet<T...>.Value — the latter's `static readonly` initializer
        // gets AOT-eval'd by Burst and fails BC0101 when it walks into the assert in
        // Tag<T>.Value's getter before managed Init has populated _value. See
        // TagSet.BurstableFromTags for the contract.

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly EntityInitializer AddEntity<T1>(uint sortKey, EntityHandle reservedRef)
            where T1 : struct, ITag =>
            AddEntity(TagSet.BurstableFromTags<T1>(), sortKey, reservedRef);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly EntityInitializer AddEntity<T1, T2>(uint sortKey, EntityHandle reservedRef)
            where T1 : struct, ITag
            where T2 : struct, ITag =>
            AddEntity(TagSet.BurstableFromTags<T1, T2>(), sortKey, reservedRef);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly EntityInitializer AddEntity<T1, T2, T3>(
            uint sortKey,
            EntityHandle reservedRef
        )
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag =>
            AddEntity(TagSet.BurstableFromTags<T1, T2, T3>(), sortKey, reservedRef);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly EntityInitializer AddEntity<T1, T2, T3, T4>(
            uint sortKey,
            EntityHandle reservedRef
        )
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag =>
            AddEntity(TagSet.BurstableFromTags<T1, T2, T3, T4>(), sortKey, reservedRef);

        /// <summary>
        /// Fast-path fire-and-forget add. No pre-reserved EntityHandle — the
        /// submitter claims one on the main thread after the sort runs, so the
        /// assigned id follows deterministic sort-key order rather than bag-
        /// thread arrival. The returned initializer has no .Handle property
        /// since the handle isn't known yet at the call site.
        /// </summary>
        public readonly AnonymousEntityInitializer AddEntity(TagSet tags, uint sortKey)
        {
            int gIdx = GroupOf(tags);
            CheckCanChangeStructure(gIdx);
            var layoutHeader = _state->LayoutHeadersPtr[gIdx];

            byte* slotPtr = _state->FastAddBags.AppendSlot(_threadIndex, gIdx);

            var hdr = (FastAddSlotHeader*)slotPtr;
            hdr->ReservedRef = EntityHandle.Null;
            hdr->SortKey = sortKey;
            hdr->AccessorId = _state->AccessorId;
            hdr->SetMask = default;
            hdr->InCallOrder = 0;

            byte* componentBytes = slotPtr + sizeof(FastAddSlotHeader);
            return new AnonymousEntityInitializer(
                componentBytes,
                &hdr->SetMask,
                _state->LayoutEntriesPtr,
                layoutHeader.FirstComponentIndex,
                _state->TypeIdToCi,
                (long)gIdx << 32
            );
        }

        // Generic-tag fire-and-forget overloads. Same Burst-safety reasoning as
        // the pre-reserved variants above.

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly AnonymousEntityInitializer AddEntity<T1>(uint sortKey)
            where T1 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1>(), sortKey);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly AnonymousEntityInitializer AddEntity<T1, T2>(uint sortKey)
            where T1 : struct, ITag
            where T2 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2>(), sortKey);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly AnonymousEntityInitializer AddEntity<T1, T2, T3>(uint sortKey)
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2, T3>(), sortKey);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly AnonymousEntityInitializer AddEntity<T1, T2, T3, T4>(uint sortKey)
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag =>
            AddEntity(TagSet.BurstableFromTags<T1, T2, T3, T4>(), sortKey);

        /// <summary>
        /// Main thread, in Burst code that is not in a job, such as a struct system or a static
        /// entity callback. Claims the handle now. These adds keep the order of the calls, across
        /// accessors, and go before the adds with a sort key.
        /// </summary>
        public readonly EntityInitializer AddEntity(TagSet tags)
        {
            int group = GroupOf(tags);
            CheckCanChangeStructure(group);
            return AddEntityOnMainThread(group);
        }

        // The caller checks the rule.
        internal readonly EntityInitializer AddEntityOnMainThread(int group)
        {
            CheckMainThread();
            int callOrder =
                _state->FastAddBags.GetCell(0, group).Length / _state->FastAddBags.SlotSize(group);
            return AppendAdd(
                group,
                (uint)callOrder,
                _state->EntityIds.ClaimId(),
                inCallOrder: true
            );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        readonly void CheckMainThread()
        {
            if (!IsMainThreadContext)
                throw new InvalidOperationException(
                    "AddEntity without a sort key runs on the main thread only"
                );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly EntityInitializer AddEntity<T1>()
            where T1 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1>());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly EntityInitializer AddEntity<T1, T2>()
            where T1 : struct, ITag
            where T2 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2>());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly EntityInitializer AddEntity<T1, T2, T3>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2, T3>());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly EntityInitializer AddEntity<T1, T2, T3, T4>()
            where T1 : struct, ITag
            where T2 : struct, ITag
            where T3 : struct, ITag
            where T4 : struct, ITag => AddEntity(TagSet.BurstableFromTags<T1, T2, T3, T4>());

        internal readonly int GroupOf(TagSet tags)
        {
            bool found = _state->TagSetToGroup.TryGetValue(tags.Id, out var group);
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            if (!found)
            {
                throw new InvalidOperationException(
                    "AddEntity: TagSet does not resolve to a unique registered group"
                );
            }
#endif
            return group.Index;
        }

        // Only main-thread code is bound to the executing accessor: a job of an earlier system can
        // still run while another system executes.
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal readonly void CheckExecutingAccessor()
        {
            var scheduler = _state->Scheduler;
            if (
                IsMainThreadContext
                && scheduler->ExecutingAccessorId != 0
                && scheduler->ExecutingAccessorId != _state->AccessorId
            )
                throw new InvalidOperationException(
                    $"Accessor {_state->AccessorId} cannot be used during Fixed-role system execute. Only the currently-executing system's own accessor may touch ECS state."
                );
        }

        // Adds, removes and moves.
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal readonly void CheckCanChangeStructure(int group)
        {
            CheckExecutingAccessor();
            if (CanMutateSimulation && CanUseVariableData)
                return;

            if (_state->Scheduler->Facts.IsVariableUpdateOnly(GroupIndex.FromIndex(group)))
            {
                if (IsFixed)
                    throw new InvalidOperationException(
                        "Cannot modify a [VariableUpdateOnly] template from a Fixed-role accessor. Structural changes (add/remove/move) on it must come from Variable-role, input-system or Unrestricted-role accessors."
                    );
                return;
            }

            if (!IsFixed)
                throw new InvalidOperationException(
                    "Structural changes on templates that are not [VariableUpdateOnly] require a Fixed-role or Unrestricted-role accessor."
                );
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal readonly void AssertStructuralChangesAllowed()
        {
            CheckExecutingAccessor();
            if ((_state->Flags & AccessorFlags.AllowSimulationMutation) == 0)
                throw new InvalidOperationException(
                    "Attempted structural change (add/remove/move) from a non-fixed context. Structural changes are only allowed from Fixed-role and Unrestricted-role accessors."
                );
        }

        internal readonly bool CanMutateSimulation =>
            (_state->Flags & AccessorFlags.AllowSimulationMutation) != 0;

        internal readonly bool CanUseVariableData =>
            (_state->Flags & AccessorFlags.AllowVariableData) != 0;

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal readonly void AssertCanUseVariableData()
        {
            if (!CanUseVariableData)
                throw new InvalidOperationException(
                    "Variable-update state needs a Variable-role or Unrestricted-role accessor"
                );
        }

        /// <summary>
        /// Burst-job-side gate for heap mutation (TrecsList Write, NativeHeapPtr
        /// Write, etc. through a resolver). Shares the same role check as
        /// <c>AssertStructuralChangesAllowed</c> — both are restricted to
        /// Fixed-role and Unrestricted-role accessors.
        /// </summary>
        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        internal readonly void AssertCanMutateHeap()
        {
            if (_state->Scheduler->Tracker.HasGlobalReader)
                throw new InvalidOperationException(
                    "Cannot mutate the heap while a snapshot copy reads its pages: from Presentation, or from a FixedUpdateCompleted handler after the capture."
                );
            if ((_state->Flags & AccessorFlags.AllowSimulationMutation) == 0)
                throw new InvalidOperationException(
                    "Attempted heap mutation (Alloc / Write / Dispose) on a heap container from a non-fixed accessor. Heap mutation is only allowed from Fixed-role and Unrestricted-role accessors."
                );
        }

        // ── Entity Remove ───────────────────────────────────────────

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void RemoveEntity(EntityIndex entityIndex)
        {
            EntityChecks.CheckNotNull(entityIndex);
            CheckCanChangeStructure(entityIndex.GroupIndex.Index);
            RemoveEntityUnchecked(entityIndex);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void RemoveEntityUnchecked(EntityIndex entityIndex)
        {
            var simpleNativeBag = _state->RemoveQueue.GetBag(_threadIndex);
            simpleNativeBag.Enqueue(_state->AccessorId);
            simpleNativeBag.Enqueue(entityIndex);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void RemoveEntity(EntityHandle entityHandle)
        {
            RemoveEntity(GetEntityIndex(entityHandle));
        }

        // ── Entity Tag Changes ──────────────────────────────────────

        /// <summary>
        /// Burst-side equivalent of <see cref="EntityIndex.SetTag{T}(in ConcurrentWorld)"/>.
        /// Enqueues a single TagOp; the submitter resolves the destination
        /// partition (using the source group's template dimensions) on the main thread.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetTag<T>(EntityIndex entityIndex)
            where T : struct, ITag
        {
            EntityChecks.CheckNotNull(entityIndex);
            CheckCanChangeStructure(entityIndex.GroupIndex.Index);
            _state
                ->MoveQueue.GetBag(_threadIndex)
                .Enqueue(
                    new TagOp
                    {
                        AccessorId = _state->AccessorId,
                        EntityIndex = entityIndex,
                        TagId = TypeId<T>.Value.Value,
                        IsSet = true,
                    }
                );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetTag<T>(EntityHandle entityHandle)
            where T : struct, ITag => SetTag<T>(GetEntityIndex(entityHandle));

        /// <summary>
        /// Burst-side equivalent of <see cref="EntityIndex.UnsetTag{T}(in ConcurrentWorld)"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void UnsetTag<T>(EntityIndex entityIndex)
            where T : struct, ITag
        {
            EntityChecks.CheckNotNull(entityIndex);
            CheckCanChangeStructure(entityIndex.GroupIndex.Index);
            _state
                ->MoveQueue.GetBag(_threadIndex)
                .Enqueue(
                    new TagOp
                    {
                        AccessorId = _state->AccessorId,
                        EntityIndex = entityIndex,
                        TagId = TypeId<T>.Value.Value,
                        IsSet = false,
                    }
                );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void UnsetTag<T>(EntityHandle entityHandle)
            where T : struct, ITag => UnsetTag<T>(GetEntityIndex(entityHandle));

        // ── Entity Reference Resolution ─────────────────────────────

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly bool TryGetEntityIndex(
            EntityHandle entityHandle,
            out EntityIndex entityIndex
        )
        {
            // A handle claimed for an entity not yet submitted maps to a null index.
            if (
                _state->EntityIds.TryGetEntityIndex(entityHandle, out entityIndex)
                && !entityIndex.IsNull
                && (
                    !_state->RemovedStarts.IsCreated
                    || entityIndex.Index < _state->RemovedStarts[entityIndex.GroupIndex.Index]
                )
            )
            {
                return true;
            }

            entityIndex = default;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly EntityIndex GetEntityIndex(EntityHandle entityHandle) =>
            _state->EntityIds.GetEntityIndex(entityHandle);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly EntityHandle GetEntityHandle(EntityIndex entityIndex) =>
            _state->EntityIds.GetEntityHandle(entityIndex);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly bool EntityExists(EntityHandle entityHandle) =>
            TryGetEntityIndex(entityHandle, out _);

        // ── Deferred Set Operations ─────────────────────────────────

        /// <summary>
        /// Returns a gateway for an entity set, for jobs: only
        /// <c>DeferredAdd</c> / <c>DeferredRemove</c> / <c>DeferredClear</c>,
        /// applied at the next submission. On the main thread,
        /// <see cref="WorldAccessor.Set{T}"/> also has <c>.Read</c> and <c>.Write</c>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly DeferredSetAccessor<TSet> Set<TSet>()
            where TSet : struct, IEntitySet
        {
            return new DeferredSetAccessor<TSet>(this);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void DeferredSetAdd<TSet>(EntityIndex entityIndex)
            where TSet : struct, IEntitySet
        {
            AssertStructuralChangesAllowed();
            // Writes to slot `_threadIndex`; for worker threads this is always
            // non-zero, so it never aliases the main-thread slot 0 used by
            // SetAccessor<T>.DeferredAdd. When this runs via .Run() or inlined
            // on the main thread, `_threadIndex == 0` — but then the main
            // thread is blocked inside the job, so the write is sequenced with
            // surrounding main-thread DeferredAdd calls. See
            // NativeSetDeferredQueues for the full slot-layout invariant.
            _state
                ->DeferredQueues[SetId<TSet>.Value]
                .AddQueue.GetBag(_threadIndex)
                .Enqueue(entityIndex);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void DeferredSetAdd<TSet>(EntityHandle entityHandle)
            where TSet : struct, IEntitySet
        {
            DeferredSetAdd<TSet>(GetEntityIndex(entityHandle));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void DeferredSetRemove<TSet>(EntityIndex entityIndex)
            where TSet : struct, IEntitySet
        {
            AssertStructuralChangesAllowed();
            // See DeferredSetAdd above and NativeSetDeferredQueues for the
            // slot-layout invariant that makes shared use of slot 0 safe.
            _state
                ->DeferredQueues[SetId<TSet>.Value]
                .RemoveQueue.GetBag(_threadIndex)
                .Enqueue(entityIndex);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void DeferredSetRemove<TSet>(EntityHandle entityHandle)
            where TSet : struct, IEntitySet
        {
            DeferredSetRemove<TSet>(GetEntityIndex(entityHandle));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void DeferredSetClear<TSet>()
            where TSet : struct, IEntitySet
        {
            AssertStructuralChangesAllowed();
            _state->DeferredQueues[SetId<TSet>.Value].RequestClear();
        }
    }
}
