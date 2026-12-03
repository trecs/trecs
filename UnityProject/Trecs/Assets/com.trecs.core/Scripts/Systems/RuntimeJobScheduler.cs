using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Trecs.Collections;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Scripting.LifecycleManagement;
#if TRECS_IS_PROFILING
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Profiling.LowLevel.Unsafe;
#endif

namespace Trecs.Internal
{
    /// <summary>
    /// Tracks outstanding jobs and their resource access patterns at runtime.
    /// Computes job input dependencies and syncs main-thread access automatically.
    ///
    /// Tracks per (resource, group) pair for precise dependency resolution.
    /// Resources can be component types or sets.
    /// A job writing CPosition for Fish entities does not block reading CPosition for Meal entities.
    ///
    /// <b>Thread safety:</b> this type is main-thread only. Its state
    /// is unsynchronized; concurrent access from a job thread or worker will corrupt state.
    /// Every mutating method asserts it's running on the main thread in debug builds.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [NoAutoStaticsCleanup]
    public sealed class RuntimeJobScheduler : IDisposable
    {
        readonly AllocatorHelper<LabelledAllocator> _allocator;
        JobSchedulerData _data;

        // By ComponentTypeIndex: a lookup for each group list; most types have one or two.
        List<CachedLookup>[] _lookupsByType = new List<CachedLookup>[64];

        // Job names by id. 0: no name.
        readonly List<string> _names = new() { null };
        readonly Dictionary<string, int> _nameIds = new();
        string _lastName;
        int _lastNameId;

        public RuntimeJobScheduler()
            : this(null) { }

        /// <param name="worldInfo">Null: no component belongs to a column.</param>
        internal RuntimeJobScheduler(WorldInfo worldInfo)
        {
            TrecsDebugAssert.That(
                UnsafeUtility.IsBlittable<JobSchedulerData>(),
                "Each schedule would copy the scheduler data from C# to Burst and back"
            );
            _allocator = new AllocatorHelper<LabelledAllocator>(Allocator.Persistent);
            _allocator.Allocator.Initialize(TrecsMemory.Scheduling);
            _data = new JobSchedulerData(worldInfo, _allocator.Allocator.Handle);
        }

        public void Dispose()
        {
            _data.Dispose();
            _allocator.Allocator.Dispose();
            _allocator.Dispose();
        }

        internal void SetHandles(in EntityHandleMap handles)
        {
            _data.HandleMap = handles._entityHandleMap;
            _data.HandleIdsByGroup = handles._entityIndexToReferenceMap;
        }

        internal ref JobSchedulerData Data => ref _data;

        internal ref JobTracker Tracker => ref _data.Tracker;

        /// <summary>The lookup over these groups, shared by all who ask for it.</summary>
        internal int GetLookup<T>(ReadOnlyList<GroupIndex> groups)
            where T : unmanaged, IEntityComponent
        {
            int typeIndex = ComponentTypeIndex<T>.Value;
            if (typeIndex >= _lookupsByType.Length)
            {
                Array.Resize(
                    ref _lookupsByType,
                    Math.Max(typeIndex + 1, _lookupsByType.Length * 2)
                );
            }

            var lookups = _lookupsByType[typeIndex] ??= new List<CachedLookup>(1);
            foreach (var cached in lookups)
            {
                if (cached.GroupsIdentity == groups.Identity)
                {
                    TrecsDebugAssert.That(
                        cached.GroupCount == groups.Count,
                        "A group list changed after a lookup first used it: the lookup keeps the groups it first saw"
                    );
                    return cached.Lookup;
                }
            }

            int lookup = _data.AddLookup(typeIndex, groups);
            lookups.Add(new CachedLookup(groups.Identity, groups.Count, lookup));
            return lookup;
        }

        internal int GetNameId(string name)
        {
            if (name == null)
            {
                return 0;
            }

            if (ReferenceEquals(name, _lastName))
            {
                return _lastNameId;
            }

            if (!_nameIds.TryGetValue(name, out int id))
            {
                id = _names.Count;
                _names.Add(name);
                _nameIds.Add(name, id);
            }

            _lastName = name;
            _lastNameId = id;
            return id;
        }

#if TRECS_IS_PROFILING
        // Per-job worker-execution timing buffer attached to a handle by
        // source-generated auto-job code via RegisterJobTimings. Separate from the
        // writer/reader/untracked buckets so that auto-jobs registering the same
        // handle under multiple (resource, group) keys still get a single
        // unambiguous timing entry.
        //
        // Buffer layout (per thread, 3 longs each), values written from inside the
        // Burst-compiled Execute shim using ProfilerUnsafeUtility.Timestamp ticks:
        //     [thread*3 + 0] = first timestamp seen by that worker, 0 if untouched
        //     [thread*3 + 1] = last  timestamp seen by that worker
        //     [thread*3 + 2] = sum of (end-start) deltas across that worker's batches
        // Sized to JobsUtility.MaxJobThreadCount * 3 longs.
        readonly struct JobTimingEntry
        {
            public readonly string Name;
            public readonly NativeArray<long> Timings;

            public JobTimingEntry(string name, NativeArray<long> timings)
            {
                Name = name;
                Timings = timings;
            }
        }

        readonly IterableDictionary<JobHandle, JobTimingEntry> _jobTimingsByHandle = new();
#endif

#if TRECS_IS_PROFILING
        // Pool of per-job timing buffers. Each buffer is a NativeArray<long> sized
        // JobsUtility.MaxJobThreadCount * 3 (see JobTimingEntry doc for layout).
        // Rent zero-fills before returning to the caller; Return parks the array
        // for reuse. Buffers are Persistent-allocated so they survive across
        // schedule/complete cycles.
        readonly Stack<NativeArray<long>> _timingBufferPool = new();
#endif

        // Reused across CompleteAllOutstanding calls to dedupe the same JobHandle
        // appearing under multiple (resource, group) keys, so each unique job's wait
        // is profiled and Complete()-d exactly once. A single scheduled job is
        // tracked once per (resource, group) pair its aspect touches — e.g. a job
        // that reads CPosition and writes CVelocity is a reader of one pair and the
        // writer of another; one writing CPosition across Fish and Meal groups is the
        // writer of two pairs — so the same handle naturally shows up in multiple
        // buckets here.
        readonly HashSet<JobHandle> _completedThisCall = new();

        // The last handle CompleteOnceWithSpan completed: one job is tracked under many pairs in
        // a row, so this skips most lookups in _completedThisCall.
        JobHandle _lastCompleted;

        public bool HasOutstandingJobs
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Tracker.OutstandingCount > 0;
        }

        public bool HasGlobalReader => Tracker.HasGlobalReader;

        internal bool IsSubmitting
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Tracker.IsSubmitting;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => Tracker.IsSubmitting = value;
        }

        [Conditional("DEBUG")]
        static void AssertMainThread()
        {
            TrecsDebugAssert.That(
                UnityThreadHelper.IsMainThread,
                "RuntimeJobScheduler is main-thread only"
            );
        }

        /// <summary>
        /// Include the dependency for reading a (resource, group) pair in a job.
        /// A job that reads resource R in group G must wait for the outstanding writer of (R, G).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public JobHandle IncludeReadDep(
            JobHandle baseDeps,
            ResourceId resourceType,
            GroupIndex group
        )
        {
            int slot = Tracker.GetSlot(resourceType.Value, group);
            Tracker.BeginDependencies(baseDeps);
            Tracker.IncludeRead(slot);
            return Tracker.CombineDependencies();
        }

        /// <summary>
        /// Include the dependency for writing a (resource, group) pair in a job.
        /// A job that writes resource R in group G must wait for the outstanding writer AND all readers of (R, G).
        /// </summary>
        public JobHandle IncludeWriteDep(
            JobHandle baseDeps,
            ResourceId resourceType,
            GroupIndex group
        )
        {
            int slot = Tracker.GetSlot(resourceType.Value, group);
            Tracker.BeginDependencies(baseDeps);
            Tracker.IncludeWrite(slot);
            return Tracker.CombineDependencies();
        }

        /// <param name="lookup">As of GetLookupForJob.</param>
        public JobHandle IncludeLookupDeps(JobHandle baseDeps, int lookup, bool isRead)
        {
            Tracker.BeginDependencies(baseDeps);
            _data.IncludeLookup(lookup, isRead);
            return Tracker.CombineDependencies();
        }

        /// <summary>
        /// Register a scheduled job as a reader of a (resource, group) pair. Main thread only.
        /// <paramref name="name"/> is a short identifier (e.g. <c>"IdleBobSystem.BobAspectJob"</c>)
        /// used as the per-job profiling span label inside <see cref="CompleteAllOutstanding"/>.
        /// May be null; null names skip the per-job span.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void TrackJobRead(
            JobHandle handle,
            ResourceId resourceType,
            GroupIndex group,
            string name = null
        )
        {
            AssertMainThread();
            Tracker.TrackRead(MakeJob(handle, name), Tracker.GetSlot(resourceType.Value, group));
        }

        /// <summary>
        /// Register a scheduled job as a writer of a (resource, group) pair.
        /// Replaces any previous writer and clears readers for this pair. Main thread only.
        /// See <see cref="TrackJobRead"/> for the <paramref name="name"/> contract.
        /// </summary>
        public void TrackJobWrite(
            JobHandle handle,
            ResourceId resourceType,
            GroupIndex group,
            string name = null
        )
        {
            AssertMainThread();
            Tracker.TrackWrite(MakeJob(handle, name), Tracker.GetSlot(resourceType.Value, group));
        }

        /// <param name="lookup">As of GetLookupForJob.</param>
        public void TrackLookup(JobHandle handle, int lookup, bool isRead, string name = null)
        {
            AssertMainThread();
            _data.TrackLookup(lookup, isRead, MakeJob(handle, name));
        }

        /// <summary>
        /// Ensure it is safe to READ a (resource, group) pair on the main thread.
        /// Only completes outstanding writers for this pair — concurrent readers are safe.
        /// Returns true if any jobs were actually completed (a sync point occurred). Main thread only.
        /// </summary>
        public bool SyncMainThreadForRead(ResourceId resourceType, GroupIndex group)
        {
            AssertMainThread();
            return CompleteWriter(ref GetPending(resourceType, group));
        }

        /// <summary>
        /// Ensure it is safe to WRITE a (resource, group) pair on the main thread.
        /// Completes outstanding writer and all readers for this pair.
        /// Returns true if any jobs were actually completed (a sync point occurred). Main thread only.
        /// </summary>
        public bool SyncMainThread(ResourceId resourceType, GroupIndex group)
        {
            AssertMainThread();
            ref var pending = ref GetPending(resourceType, group);
            bool synced =
                Tracker.HasGlobalReader
                && !pending.IsExemptFromGlobalPresentationRead
                && CompleteGlobalReader();

            synced |= CompleteWriter(ref pending);

            if (pending.FirstReader >= 0)
            {
                for (int i = pending.FirstReader; i >= 0; i = Tracker.GetReader(i).Next)
                {
                    CompleteWithSpan(Tracker.GetReader(i).Job);
                }

                Tracker.ClearReaders(ref pending);
                synced = true;
            }

            return synced;
        }

        ref PendingJobs GetPending(ResourceId resource, GroupIndex group)
        {
            ref var tracker = ref Tracker;
            return ref tracker.GetPending(tracker.GetSlot(resource.Value, group));
        }

        bool CompleteWriter(ref PendingJobs pending)
        {
            if (!pending.HasWriter)
            {
                return false;
            }

            CompleteWithSpan(pending.Writer);
            pending.HasWriter = false;
            Tracker.OutstandingCount--;
            return true;
        }

        /// <summary>
        /// Track a job handle that doesn't have specific component access patterns.
        /// Used for jobs that perform structural operations (e.g. NativeWorldAccessor)
        /// or other work that just needs to complete at the next phase boundary. Main thread only.
        /// See <see cref="TrackJobRead"/> for the <paramref name="name"/> contract.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void TrackJob(JobHandle handle, string name = null)
        {
            AssertMainThread();
            Tracker.Track(MakeJob(handle, name));
        }

        /// <summary>
        /// Track a job that reads any component of any group, such as a copy of the whole
        /// world: every later writer depends on it, and every main-thread write completes it,
        /// except for the pairs named to <see cref="ExemptFromGlobalPresentationRead"/>.
        /// One registration, where per-pair tracking would cost one per component array.
        /// Main thread only. A second one completes the first.
        /// </summary>
        public void TrackGlobalRead(JobHandle handle, string name = null)
        {
            AssertMainThread();
            CompleteGlobalReader();
            Tracker.GlobalReader = MakeJob(handle, name);
            Tracker.HasGlobalReader = true;
            Tracker.OutstandingCount++;
        }

        /// <summary>
        /// A (resource, group) pair that the job of a global reader does not read, such as a
        /// variable-update-only array for a snapshot copy. Its writers, all of Presentation, do
        /// not wait for that job, and a main-thread write does not complete it. The main-thread
        /// code that schedules the job may still read the pair. For the lifetime of the
        /// scheduler. Main thread only.
        /// </summary>
        public void ExemptFromGlobalPresentationRead(ResourceId resourceType, GroupIndex group)
        {
            AssertMainThread();
            GetPending(resourceType, group).IsExemptFromGlobalPresentationRead = true;
        }

        bool CompleteGlobalReader()
        {
            if (!Tracker.HasGlobalReader)
            {
                return false;
            }

            CompleteWithSpan(Tracker.GlobalReader);
            Tracker.HasGlobalReader = false;
            Tracker.OutstandingCount--;
            return true;
        }

#if TRECS_IS_PROFILING
        /// <summary>
        /// Attach a per-worker timing buffer to a scheduled job handle. The buffer
        /// is decoded by <see cref="CompleteAllOutstanding"/> after the handle
        /// completes; the resulting wall-clock and total-CPU worker-execution
        /// timings are forwarded to the profiler via
        /// <see cref="TrecsProfiling.RecordWorkerJob"/>. The buffer is returned
        /// to the internal pool by the same call.
        /// <para>
        /// Source-generated auto-job scheduling code calls this exactly once per
        /// scheduled handle, in addition to its <c>TrackJobRead/Write/Job</c>
        /// dependency registrations. Calling more than once for the same handle
        /// overwrites the prior entry (and leaks the prior buffer). Main thread only.
        /// </para>
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RegisterJobTimings(JobHandle handle, string name, NativeArray<long> timings)
        {
            AssertMainThread();
            // Collision = caller is reusing the same handle for two timing buffers
            // in one phase; the prior buffer would be silently overwritten and leak.
            // Source-gen emits exactly one call per scheduled handle, so any
            // collision is a bug.
            TrecsDebugAssert.That(
                !_jobTimingsByHandle.ContainsKey(handle),
                "RegisterJobTimings called twice for the same JobHandle; the prior "
                    + "timing buffer would leak"
            );
            _jobTimingsByHandle[handle] = new JobTimingEntry(name, timings);
        }
#endif

        /// <summary>
        /// Complete all outstanding jobs and clear tracking state.
        /// Called at phase boundaries. Main thread only.
        /// <para>
        /// Per-job profiling: each unique JobHandle is timed via a <c>"Wait: {name}"</c>
        /// child span. The same handle can be tracked under multiple (resource, group)
        /// keys for one Schedule call, so we dedupe via <see cref="_completedThisCall"/>;
        /// only the first completion in this call gets the wait span (the rest are no-op
        /// completes on already-completed handles).
        /// </para>
        /// <para>
        /// <b>Attribution caveat:</b> <c>JobHandle.Complete()</c> waits for the handle's
        /// transitive dependencies too. Whichever handle in a dependency chain we
        /// complete first absorbs the upstream wait — its <c>Wait:</c> span will look
        /// inflated relative to its own on-thread work. Spans on later-completed
        /// handles in the same chain show clean wait times.
        /// </para>
        /// </summary>
        public void CompleteAllOutstanding()
        {
            AssertMainThread();
            _completedThisCall.Clear();
            _lastCompleted = default;

            using (TrecsProfiling.Start("Complete Writers"))
            {
                for (int p = 0; p < Tracker.Touched.Length; p++)
                {
                    ref var pending = ref Tracker.GetPending(Tracker.Touched[p]);
                    if (pending.HasWriter)
                    {
                        CompleteOnceWithSpan(pending.Writer);
                        pending.HasWriter = false;
                    }
                }
            }

            using (TrecsProfiling.Start("Complete Readers"))
            {
                for (int p = 0; p < Tracker.Touched.Length; p++)
                {
                    ref var pending = ref Tracker.GetPending(Tracker.Touched[p]);
                    pending.IsTouched = false;
                    for (int i = pending.FirstReader; i >= 0; i = Tracker.GetReader(i).Next)
                    {
                        CompleteOnceWithSpan(Tracker.GetReader(i).Job);
                    }

                    pending.FirstReader = -1;
                }
            }

            using (TrecsProfiling.Start("Complete Untracked"))
            {
                for (int i = 0; i < Tracker.Untracked.Length; i++)
                {
                    CompleteOnceWithSpan(Tracker.Untracked[i]);
                }

                if (Tracker.HasGlobalReader)
                {
                    CompleteOnceWithSpan(Tracker.GlobalReader);
                    Tracker.HasGlobalReader = false;
                }
            }

#if TRECS_IS_PROFILING
            // Per-job worker-execution timings: decode each timing buffer, publish
            // wall-clock + total-CPU ms to the profiler, return buffer to the pool.
            if (_jobTimingsByHandle.Count > 0)
            {
                PublishWorkerTimings();
            }
#endif

            Tracker.Reset();
        }

#if TRECS_IS_PROFILING
        // Drain _jobTimingsByHandle, decoding each per-worker timing buffer into
        // (wallClockMs, totalCpuMs) and forwarding to the profiler. Returns each
        // buffer to the pool. Called once near the end of CompleteAllOutstanding,
        // after all handles have been Complete()-d (so worker writes are visible).
        void PublishWorkerTimings()
        {
            var ratio = ProfilerUnsafeUtility.TimestampToNanosecondsConversionRatio;
            int threadCount = JobsUtility.MaxJobThreadCount;

            foreach (var kvp in _jobTimingsByHandle)
            {
                var entry = kvp.Value;
                var timings = entry.Timings;
                if (!timings.IsCreated)
                {
                    continue;
                }

                long minStart = long.MaxValue;
                long maxEnd = long.MinValue;
                long totalCpuTicks = 0;
                bool anyTouched = false;
                for (int t = 0; t < threadCount; t++)
                {
                    long first = timings[t * 3];
                    if (first == 0)
                    {
                        continue;
                    }
                    long last = timings[t * 3 + 1];
                    long cpu = timings[t * 3 + 2];
                    if (first < minStart)
                        minStart = first;
                    if (last > maxEnd)
                        maxEnd = last;
                    totalCpuTicks += cpu;
                    anyTouched = true;
                }

                if (anyTouched)
                {
                    // ticks → nanoseconds → milliseconds. Matches Unity DOTS's own
                    // StructuralChangesProfiler.GetElapsedNanoseconds: multiply by
                    // Numerator then divide by Denominator. The 64-bit headroom is
                    // ample for Trecs job durations — at typical timestamp rates an
                    // overflow would require a single job to occupy workers for
                    // many seconds, which a per-fixed-tick job will never do.
                    long wallNs = (maxEnd - minStart) * ratio.Numerator / ratio.Denominator;
                    long cpuNs = totalCpuTicks * ratio.Numerator / ratio.Denominator;
                    float wallMs = wallNs / 1_000_000f;
                    float cpuMs = cpuNs / 1_000_000f;
                    TrecsProfiling.RecordWorkerJob(entry.Name, wallMs, cpuMs);
                }

                ReturnTimingBuffer(timings);
            }

            _jobTimingsByHandle.Clear();
        }
#endif

        PendingJob MakeJob(JobHandle handle, string name) =>
            new() { Handle = handle, NameId = GetNameId(name) };

        // Complete a single entry on a non-CompleteAllOutstanding sync path (no
        // cross-bucket dedup needed). Adds the per-job span if name is non-null.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void CompleteWithSpan(PendingJob entry)
        {
#if ENABLE_PROFILER
            if (entry.NameId != 0)
            {
                string name = _names[entry.NameId];
                if (!_waitMarkers.TryGetValue(name, out var marker))
                {
                    marker = new TrecsProfilerMarker("Wait: " + name);
                    _waitMarkers.Add(name, marker);
                }

                using (marker.Auto())
                {
                    entry.Handle.Complete();
                }
                return;
            }
#endif
            entry.Handle.Complete();
        }

#if ENABLE_PROFILER
        static readonly Dictionary<string, TrecsProfilerMarker> _waitMarkers = new();
#endif

        // Complete an entry during CompleteAllOutstanding, deduping across the
        // writer/reader/untracked buckets via _completedThisCall. Already-completed
        // handles skip both the span and the (no-op) Complete() call.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void CompleteOnceWithSpan(PendingJob entry)
        {
            if (entry.Handle.Equals(_lastCompleted) || !_completedThisCall.Add(entry.Handle))
            {
                return;
            }

            _lastCompleted = entry.Handle;
            CompleteWithSpan(entry);
        }

#if TRECS_IS_PROFILING
        /// <summary>
        /// Rent a zero-filled per-job timing buffer. Source-generated auto-job
        /// scheduling code assigns this to the job struct's timing field before
        /// scheduling, then passes the same array to the matching
        /// <c>TrackJob*</c> overload. Returned to the pool by
        /// <c>CompleteAllOutstanding</c> after the job's worker timings have been
        /// published. Main thread only.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public NativeArray<long> RentTimingBuffer()
        {
            AssertMainThread();

            if (_timingBufferPool.Count > 0)
            {
                var buf = _timingBufferPool.Pop();
                // Zero so the per-worker "first start, 0 if untouched" sentinel is honest.
                for (int i = 0; i < buf.Length; i++)
                {
                    buf[i] = 0;
                }
                return buf;
            }

            return new NativeArray<long>(
                JobsUtility.MaxJobThreadCount * 3,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory
            );
        }

        void ReturnTimingBuffer(NativeArray<long> buffer)
        {
            if (!buffer.IsCreated)
            {
                return;
            }
            _timingBufferPool.Push(buffer);
        }

        /// <summary>
        /// Dispose all pooled native timing buffers. Called when the world is torn
        /// down. Main thread only.
        /// </summary>
        public void DisposeTimingBuffers()
        {
            AssertMainThread();
            while (_timingBufferPool.Count > 0)
            {
                var buf = _timingBufferPool.Pop();
                if (buf.IsCreated)
                {
                    buf.Dispose();
                }
            }
        }
#endif

        readonly struct CachedLookup
        {
            public readonly object GroupsIdentity;
            public readonly int GroupCount;
            public readonly int Lookup;

            public CachedLookup(object groupsIdentity, int groupCount, int lookup)
            {
                GroupsIdentity = groupsIdentity;
                GroupCount = groupCount;
                Lookup = lookup;
            }
        }
    }
}
