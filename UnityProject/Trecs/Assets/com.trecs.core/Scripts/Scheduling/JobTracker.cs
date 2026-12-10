using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;

namespace Trecs.Internal
{
    internal struct PendingJob
    {
        public JobHandle Handle;

        // 0: no name.
        public int NameId;
    }

    /// <summary>
    /// The jobs that use one resource in one group and are not known to be complete.
    /// </summary>
    internal struct PendingJobs
    {
        public PendingJob Writer;

        // Into JobTracker's readers; -1: none.
        public int FirstReader;
        public bool HasWriter;
        public bool IsExemptFromGlobalPresentationRead;
        public bool IsTouched;

        public static PendingJobs None => new() { FirstReader = -1 };
    }

    internal struct PendingReader
    {
        public PendingJob Job;

        // -1: the last reader of its resource and group.
        public int Next;
    }

    /// <summary>
    /// The pending jobs of <see cref="RuntimeJobScheduler"/>. Main thread only.
    /// </summary>
    /// <remarks>
    /// What a resource and a group have pending goes by a slot: their column in the component
    /// table, or one past those.
    /// </remarks>
    internal struct JobTracker : IDisposable
    {
        // Not created in a tracker without a world.
        ComponentTable _table;

        // [slot]
        UnsafeList<PendingJobs> _pending;

        // Sets, and what is not in the table: (resource, group) to slot. Added on first use.
        UnsafeHashMap<long, int> _otherSlots;

        // Every reader since the last phase boundary: PendingJobs links its own.
        UnsafeList<PendingReader> _readers;

        // What the schedule at hand waits for. One schedule names the same job many times, and each
        // native combine allocates a job: so each handle once, and one combine.
        UnsafeList<JobHandle> _dependencies;

        /// <summary>The slots that got a writer or a reader since the last phase boundary.</summary>
        public UnsafeList<int> Touched;

        /// <summary>Jobs that only have to complete by the next phase boundary.</summary>
        public UnsafeList<PendingJob> Untracked;

        /// <summary>[name id of a job]: around the wait for it.</summary>
        public UnsafeList<TrecsProfilerMarker> WaitMarkers;

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        // Handles of the lookups in jobs since the last phase boundary, for reuse after it.
        UnsafeList<AtomicSafetyHandle> _lookupSafeties;
        int _usedLookupSafetyCount;

        /// <summary>Of every lookup in entity callbacks: they all run on the main thread.</summary>
        public AtomicSafetyHandle CallbackLookupSafety;
#endif

        /// <summary>
        /// A job that reads every component column but the exempt ones, so every other writer
        /// waits for it.
        /// </summary>
        public PendingJob GlobalReader;

        // Bytes: a call from C# to Burst copies a ref parameter there and back if its type has a bool.
        byte _hasGlobalReader;
        byte _isSubmitting;

        public int OutstandingCount;

        public bool HasGlobalReader
        {
            readonly get => _hasGlobalReader != 0;
            set => _hasGlobalReader = (byte)(value ? 1 : 0);
        }

        public bool IsSubmitting
        {
            readonly get => _isSubmitting != 0;
            set => _isSubmitting = (byte)(value ? 1 : 0);
        }

        public JobTracker(ComponentTable table, AllocatorManager.AllocatorHandle allocator)
        {
            this = default;
            _table = table;
            _pending = new(256, allocator);
            for (int i = 0; table.IsCreated && i < table.Columns.Length; i++)
            {
                _pending.Add(PendingJobs.None);
            }

            _otherSlots = new(16, allocator);
            _readers = new(256, allocator);
            _dependencies = new(64, allocator);
            Touched = new(256, allocator);
            Untracked = new(64, allocator);
            WaitMarkers = new(256, allocator);
            WaitMarkers.Add(default);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            _lookupSafeties = new(256, allocator);
            CallbackLookupSafety = AtomicSafetyHandle.Create();
#endif
        }

        public void Dispose()
        {
            _pending.Dispose();
            _otherSlots.Dispose();
            _readers.Dispose();
            _dependencies.Dispose();
            Touched.Dispose();
            Untracked.Dispose();
            WaitMarkers.Dispose();
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            for (int i = 0; i < _lookupSafeties.Length; i++)
            {
                AtomicSafetyHandle.CheckDeallocateAndThrow(_lookupSafeties[i]);
                AtomicSafetyHandle.Release(_lookupSafeties[i]);
            }
            _lookupSafeties.Dispose();
            AtomicSafetyHandle.CheckDeallocateAndThrow(CallbackLookupSafety);
            AtomicSafetyHandle.Release(CallbackLookupSafety);
#endif
        }

        public int GetSlot(int resource, GroupIndex group)
        {
            int column = _table.IsCreated ? _table.Find(resource, group) : ComponentTable.NoColumn;
            return column == ComponentTable.NoColumn ? GetOtherSlot(resource, group) : column;
        }

        /// <summary>Valid until the next new slot.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref PendingJobs GetPending(int slot) => ref _pending.ElementAt(slot);

        public ref PendingReader GetReader(int index) => ref _readers.ElementAt(index);

        public void BeginDependencies(JobHandle first)
        {
            _dependencies.Clear();
            Include(first);
        }

        public void IncludeRead(int slot)
        {
            ref var pending = ref GetPending(slot);
            if (pending.HasWriter)
            {
                Include(pending.Writer.Handle);
            }
        }

        public void IncludeWrite(int slot)
        {
            ref var pending = ref GetPending(slot);
            if (HasGlobalReader && !pending.IsExemptFromGlobalPresentationRead)
            {
                Include(GlobalReader.Handle);
            }

            if (pending.HasWriter)
            {
                Include(pending.Writer.Handle);
            }

            for (int i = pending.FirstReader; i >= 0; i = GetReader(i).Next)
            {
                Include(GetReader(i).Job.Handle);
            }
        }

        /// <summary>
        /// Ends what several jobs wait for. Each of them then begins its own dependencies.
        /// </summary>
        /// <returns>The count of shared dependencies kept at the front (0 or 1).</returns>
        public int EndSharedDependencies()
        {
            var shared = CombineDependencies();
            _dependencies.Clear();
            if (!shared.Equals(default))
            {
                _dependencies.Add(shared);
            }

            return _dependencies.Length;
        }

        public void BeginOwnDependencies(int sharedCount) => _dependencies.Length = sharedCount;

        public readonly unsafe JobHandle CombineDependencies()
        {
            int count = _dependencies.Length;
            return count switch
            {
                0 => default,
                1 => _dependencies[0],
                _ => JobHandleUnsafeUtility.CombineDependencies(_dependencies.Ptr, count),
            };
        }

        public void TrackRead(in PendingJob job, int slot)
        {
            CheckCanTrack();
            ref var pending = ref Touch(slot);
            _readers.Add(new PendingReader { Job = job, Next = pending.FirstReader });
            pending.FirstReader = _readers.Length - 1;
            OutstandingCount++;
        }

        public void TrackWrite(in PendingJob job, int slot)
        {
            CheckCanTrack();
            ref var pending = ref Touch(slot);
            ClearReaders(ref pending);
            if (!pending.HasWriter)
            {
                OutstandingCount++;
            }

            pending.Writer = job;
            pending.HasWriter = true;
        }

        public void Track(in PendingJob job)
        {
            CheckCanTrack();
            Untracked.Add(job);
            OutstandingCount++;
        }

        /// <summary>So that this thread can read the resource and group of the slot.</summary>
        /// <returns>Something had to complete.</returns>
        public bool CompleteForRead(int slot)
        {
            ref var pending = ref GetPending(slot);
            if (!pending.HasWriter)
            {
                return false;
            }

            Complete(pending.Writer);
            pending.HasWriter = false;
            OutstandingCount--;
            return true;
        }

        /// <inheritdoc cref="CompleteForRead"/>
        public bool CompleteForWrite(int slot)
        {
            ref var pending = ref GetPending(slot);
            bool completed =
                HasGlobalReader
                && !pending.IsExemptFromGlobalPresentationRead
                && CompleteGlobalReader();

            completed |= CompleteForRead(slot);

            if (pending.FirstReader >= 0)
            {
                for (int i = pending.FirstReader; i >= 0; i = GetReader(i).Next)
                {
                    Complete(GetReader(i).Job);
                }

                ClearReaders(ref pending);
                completed = true;
            }

            return completed;
        }

        public bool CompleteGlobalReader()
        {
            if (!HasGlobalReader)
            {
                return false;
            }

            Complete(GlobalReader);
            HasGlobalReader = false;
            OutstandingCount--;
            return true;
        }

        public readonly void Complete(in PendingJob job)
        {
#if ENABLE_PROFILER
            if (job.NameId != 0)
            {
                // Below 0: of a plan, the job type negated.
                var marker =
                    job.NameId < 0
                        ? NativeJobTypes.Shared.Get(-job.NameId).WaitMarker
                        : WaitMarkers[job.NameId];
                using (marker.Auto())
                {
                    job.Handle.Complete();
                }
                return;
            }
#endif
            job.Handle.Complete();
        }

        public void ClearReaders(ref PendingJobs pending)
        {
            for (int i = pending.FirstReader; i >= 0; i = GetReader(i).Next)
            {
                OutstandingCount--;
            }

            pending.FirstReader = -1;
        }

        /// <summary>At a phase boundary, with every job complete and no pending one left.</summary>
        public void Reset()
        {
            _readers.Clear();
            Touched.Clear();
            Untracked.Clear();
            OutstandingCount = 0;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            _usedLookupSafetyCount = 0;
#endif
        }

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        /// <summary>
        /// One per lookup per scheduled job, not one per lookup: the group jobs of one schedule
        /// write through the same lookup at the same time. Valid until the next phase boundary.
        /// </summary>
        public AtomicSafetyHandle AcquireLookupSafety()
        {
            if (_usedLookupSafetyCount == _lookupSafeties.Length)
            {
                var safety = AtomicSafetyHandle.Create();
                AtomicSafetyHandle.SetBumpSecondaryVersionOnScheduleWrite(safety, true);
                _lookupSafeties.Add(safety);
            }

            return _lookupSafeties[_usedLookupSafetyCount++];
        }
#endif

        void Include(JobHandle handle)
        {
            if (!handle.Equals(default) && !_dependencies.Contains(handle))
            {
                _dependencies.Add(handle);
            }
        }

        ref PendingJobs Touch(int slot)
        {
            ref var pending = ref GetPending(slot);
            if (!pending.IsTouched)
            {
                pending.IsTouched = true;
                Touched.Add(slot);
            }

            return ref pending;
        }

        int GetOtherSlot(int resource, GroupIndex group)
        {
            long key = ((long)resource << 32) | (uint)group.GetHashCode();
            if (!_otherSlots.TryGetValue(key, out int slot))
            {
                slot = _pending.Length;
                _pending.Add(PendingJobs.None);
                _otherSlots.Add(key, slot);
            }

            return slot;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        readonly void CheckCanTrack()
        {
            if (JobsUtility.IsExecutingJob)
                throw new InvalidOperationException("Jobs are scheduled on the main thread only");
            if (IsSubmitting)
                throw new InvalidOperationException(
                    "Jobs cannot be scheduled during entity submission, such as from an OnAdded, OnRemoved or OnMoved callback: they would race against its changes. Schedule them in a system's Execute."
                );
        }
    }
}
