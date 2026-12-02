using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Trecs.Collections;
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
    public sealed class RuntimeJobScheduler
    {
        // Bundle of (handle, name) stored everywhere we used to store just JobHandle.
        // Name is the logical job identifier used for the per-job "Wait:" profiling
        // span inside CompleteAllOutstanding. May be null; null names skip the span.
        readonly struct JobEntry
        {
            public readonly JobHandle Handle;
            public readonly string Name;

            public JobEntry(JobHandle handle, string name)
            {
                Handle = handle;
                Name = name;
            }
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

        // The scheduling state of one (resource, group) pair. Created on first use and kept:
        // a phase boundary resets the touched ones.
        sealed class Pair
        {
            // The last outstanding job that writes the pair.
            public JobEntry Writer;
            public bool HasWriter;

            // Outstanding jobs that read the pair and do not write it. Null until the first.
            public List<JobEntry> Readers;

            public bool IsExemptFromGlobalPresentationRead;
            public bool IsTouched;
        }

        // Component pairs by ResourceId value, which is dense, then by raw group index.
        Pair[][] _componentPairs = new Pair[64][];
        int _groupRowLength = 16;

        // Key: (ResourceId, GroupIndex) packed into a long.
        readonly Dictionary<long, Pair> _setPairs = new();

        // The pairs that got a writer or a reader since the last phase boundary.
        readonly List<Pair> _touched = new();

        // Jobs without specific component access (e.g. NativeWorldAccessor spawn jobs).
        // Just need to complete at phase boundary.
        readonly List<JobEntry> _untrackedJobs = new();

        // Disposables (typically TempJob-allocated lookups created by source-generated
        // job scheduling code) that must be disposed once their owning jobs have
        // finished. Flushed synchronously at the end of CompleteAllOutstanding.
        // Synchronous disposal sidesteps Unity's "nested native containers are illegal
        // in jobs" restriction that NativeList.Dispose(JobHandle) hits when the list's
        // element type itself contains a native container (e.g. NativeComponentLookupEntry
        // wraps a NativeBuffer).
        readonly List<IDisposable> _pendingDisposes = new();

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        // Handles of the lookups on world-owned entries: all a Dispose would do for them.
        readonly List<AtomicSafetyHandle> _pendingSafetyReleases = new();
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

        // Handles already inside _combinedResult. See CombineOnce.
        readonly List<JobHandle> _combinedHandles = new();
        JobHandle _combinedResult;

        // A job that reads every (resource, group) pair but the exempt ones, so every other
        // writer waits for it. See TrackGlobalRead.
        JobEntry _globalReader;
        bool _hasGlobalReader;

        // The last handle CompleteOnceWithSpan completed: one job is tracked under many pairs in
        // a row, so this skips most lookups in _completedThisCall.
        JobHandle _lastCompleted;

        int _outstandingJobCount;
        bool _isSubmitting;

        public bool HasOutstandingJobs
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _outstandingJobCount > 0;
        }

        public bool HasGlobalReader => _hasGlobalReader;

        internal bool IsSubmitting
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _isSubmitting;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => _isSubmitting = value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        Pair GetPair(ResourceId resource, GroupIndex group)
        {
            int value = resource.Value;
            if (value >= 0 && value < _componentPairs.Length)
            {
                var row = _componentPairs[value];

                // GetHashCode: the raw index, 0 for the null group.
                int rawGroup = group.GetHashCode();
                if (row != null && rawGroup < row.Length)
                {
                    var pair = row[rawGroup];
                    if (pair != null)
                    {
                        return pair;
                    }
                }
            }

            return GetOrCreatePair(resource, group);
        }

        Pair GetOrCreatePair(ResourceId resource, GroupIndex group)
        {
            int value = resource.Value;
            int rawGroup = group.GetHashCode();

            // A set: its id is a hash.
            if (value < 0)
            {
                long key = ((long)value << 32) | (uint)rawGroup;
                if (!_setPairs.TryGetValue(key, out var setPair))
                {
                    setPair = new Pair();
                    _setPairs.Add(key, setPair);
                }

                return setPair;
            }

            if (value >= _componentPairs.Length)
            {
                Array.Resize(ref _componentPairs, Math.Max(value + 1, _componentPairs.Length * 2));
            }

            if (rawGroup >= _groupRowLength)
            {
                _groupRowLength = Math.Max(rawGroup + 1, _groupRowLength * 2);
            }

            ref var row = ref _componentPairs[value];
            if (row == null || rawGroup >= row.Length)
            {
                Array.Resize(ref row, _groupRowLength);
            }

            return row[rawGroup] ??= new Pair();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void Touch(Pair pair)
        {
            if (!pair.IsTouched)
            {
                pair.IsTouched = true;
                _touched.Add(pair);
            }
        }

        [Conditional("DEBUG")]
        static void AssertMainThread()
        {
            TrecsDebugAssert.That(
                UnityThreadHelper.IsMainThread,
                "RuntimeJobScheduler is main-thread only"
            );
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void AssertNotSubmitting()
        {
            TrecsAssert.That(
                !_isSubmitting,
                "Jobs cannot be scheduled during entity submission (e.g. from "
                    + "an OnAdded/OnRemoved/OnMoved observer callback). Observer "
                    + "callbacks run while the submission pipeline is actively "
                    + "modifying component buffers, so a concurrent job would race "
                    + "against those structural changes. Move the job scheduling "
                    + "into a system's Execute() method instead."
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
            var pair = GetPair(resourceType, group);
            return pair.HasWriter ? CombineOnce(baseDeps, pair.Writer.Handle) : baseDeps;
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
            var pair = GetPair(resourceType, group);

            if (_hasGlobalReader && !pair.IsExemptFromGlobalPresentationRead)
            {
                baseDeps = CombineOnce(baseDeps, _globalReader.Handle);
            }

            if (pair.HasWriter)
            {
                baseDeps = CombineOnce(baseDeps, pair.Writer.Handle);
            }

            var readers = pair.Readers;
            if (readers != null)
            {
                for (int i = 0; i < readers.Count; i++)
                {
                    baseDeps = CombineOnce(baseDeps, readers[i].Handle);
                }
            }

            return baseDeps;
        }

        // A job is tracked once per (resource, group), so one schedule's includes name the
        // same handle many times, and each native combine allocates a job.
        JobHandle CombineOnce(JobHandle baseDeps, JobHandle handle)
        {
            if (baseDeps.Equals(default(JobHandle)))
            {
                _combinedHandles.Clear();
                _combinedHandles.Add(handle);
                _combinedResult = handle;
                return handle;
            }

            if (!baseDeps.Equals(_combinedResult))
            {
                _combinedHandles.Clear();
                _combinedHandles.Add(baseDeps);
            }

            for (int i = 0; i < _combinedHandles.Count; i++)
            {
                if (_combinedHandles[i].Equals(handle))
                {
                    _combinedResult = baseDeps;
                    return baseDeps;
                }
            }

            _combinedHandles.Add(handle);
            _combinedResult = JobHandle.CombineDependencies(baseDeps, handle);
            return _combinedResult;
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
            AssertNotSubmitting();
            var pair = GetPair(resourceType, group);
            Touch(pair);
            (pair.Readers ??= new List<JobEntry>(4)).Add(new JobEntry(handle, name));
            _outstandingJobCount++;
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
            AssertNotSubmitting();
            var pair = GetPair(resourceType, group);
            Touch(pair);

            var readers = pair.Readers;
            if (readers != null)
            {
                _outstandingJobCount -= readers.Count;
                readers.Clear();
            }

            if (!pair.HasWriter)
            {
                _outstandingJobCount++;
            }

            pair.Writer = new JobEntry(handle, name);
            pair.HasWriter = true;
        }

        /// <summary>
        /// Ensure it is safe to READ a (resource, group) pair on the main thread.
        /// Only completes outstanding writers for this pair — concurrent readers are safe.
        /// Returns true if any jobs were actually completed (a sync point occurred). Main thread only.
        /// </summary>
        public bool SyncMainThreadForRead(ResourceId resourceType, GroupIndex group)
        {
            AssertMainThread();
            return CompleteWriter(GetPair(resourceType, group));
        }

        /// <summary>
        /// Ensure it is safe to WRITE a (resource, group) pair on the main thread.
        /// Completes outstanding writer and all readers for this pair.
        /// Returns true if any jobs were actually completed (a sync point occurred). Main thread only.
        /// </summary>
        public bool SyncMainThread(ResourceId resourceType, GroupIndex group)
        {
            AssertMainThread();
            var pair = GetPair(resourceType, group);
            bool synced =
                _hasGlobalReader
                && !pair.IsExemptFromGlobalPresentationRead
                && CompleteGlobalReader();

            synced |= CompleteWriter(pair);

            var readers = pair.Readers;
            if (readers != null && readers.Count > 0)
            {
                for (int i = 0; i < readers.Count; i++)
                {
                    CompleteWithSpan(readers[i]);
                }

                _outstandingJobCount -= readers.Count;
                readers.Clear();
                synced = true;
            }

            return synced;
        }

        bool CompleteWriter(Pair pair)
        {
            if (!pair.HasWriter)
            {
                return false;
            }

            CompleteWithSpan(pair.Writer);
            pair.HasWriter = false;
            _outstandingJobCount--;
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
            AssertNotSubmitting();
            _untrackedJobs.Add(new JobEntry(handle, name));
            _outstandingJobCount++;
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
            AssertNotSubmitting();
            CompleteGlobalReader();
            _globalReader = new JobEntry(handle, name);
            _hasGlobalReader = true;
            _outstandingJobCount++;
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
            GetPair(resourceType, group).IsExemptFromGlobalPresentationRead = true;
        }

        bool CompleteGlobalReader()
        {
            if (!_hasGlobalReader)
            {
                return false;
            }

            CompleteWithSpan(_globalReader);
            _hasGlobalReader = false;
            _outstandingJobCount--;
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
        /// Register a disposable (typically a TempJob-allocated NativeComponentLookup
        /// produced by source-generated job code) for synchronous disposal at the next
        /// <see cref="CompleteAllOutstanding"/> phase boundary, AFTER all outstanding
        /// jobs have completed. Use this for native containers whose layout makes
        /// <c>NativeList.Dispose(JobHandle)</c> illegal due to nested-container rules.
        /// Main thread only.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RegisterPendingDispose(IDisposable disposable)
        {
            AssertMainThread();
            _pendingDisposes.Add(disposable);
        }

        // Overloads so a lookup per schedule does not box into the IDisposable list.
        public void RegisterPendingDispose<T>(NativeComponentLookupRead<T> lookup)
            where T : unmanaged, IEntityComponent
        {
            AssertMainThread();
            if (lookup.OwnsEntries)
            {
                _pendingDisposes.Add(lookup);
                return;
            }
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            _pendingSafetyReleases.Add(lookup.SafetyHandle);
#endif
        }

        public void RegisterPendingDispose<T>(NativeComponentLookupWrite<T> lookup)
            where T : unmanaged, IEntityComponent
        {
            AssertMainThread();
            if (lookup.OwnsEntries)
            {
                _pendingDisposes.Add(lookup);
                return;
            }
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            _pendingSafetyReleases.Add(lookup.SafetyHandle);
#endif
        }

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
                for (int p = 0; p < _touched.Count; p++)
                {
                    var pair = _touched[p];
                    if (pair.HasWriter)
                    {
                        CompleteOnceWithSpan(pair.Writer);
                        pair.HasWriter = false;
                    }
                }
            }

            using (TrecsProfiling.Start("Complete Readers"))
            {
                for (int p = 0; p < _touched.Count; p++)
                {
                    var pair = _touched[p];
                    pair.IsTouched = false;

                    var readers = pair.Readers;
                    if (readers == null)
                    {
                        continue;
                    }

                    for (int i = 0; i < readers.Count; i++)
                    {
                        CompleteOnceWithSpan(readers[i]);
                    }

                    readers.Clear();
                }

                _touched.Clear();
            }

            using (TrecsProfiling.Start("Complete Untracked"))
            {
                for (int i = 0; i < _untrackedJobs.Count; i++)
                {
                    CompleteOnceWithSpan(_untrackedJobs[i]);
                }

                _untrackedJobs.Clear();

                if (_hasGlobalReader)
                {
                    CompleteOnceWithSpan(_globalReader);
                    _hasGlobalReader = false;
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

            // Synchronous dispose runs AFTER all jobs have completed above so that
            // disposing the underlying native containers is safe (no in-flight readers
            // or writers).
            using (TrecsProfiling.Start("Pending Disposes"))
            {
                for (int i = 0; i < _pendingDisposes.Count; i++)
                {
                    _pendingDisposes[i].Dispose();
                }

                _pendingDisposes.Clear();

#if ENABLE_UNITY_COLLECTIONS_CHECKS
                for (int i = 0; i < _pendingSafetyReleases.Count; i++)
                {
                    AtomicSafetyHandle.CheckDeallocateAndThrow(_pendingSafetyReleases[i]);
                    AtomicSafetyHandle.Release(_pendingSafetyReleases[i]);
                }

                _pendingSafetyReleases.Clear();
#endif
            }

            _outstandingJobCount = 0;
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

        // Complete a single entry on a non-CompleteAllOutstanding sync path (no
        // cross-bucket dedup needed). Adds the per-job span if name is non-null.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void CompleteWithSpan(JobEntry entry)
        {
#if ENABLE_PROFILER
            if (entry.Name != null)
            {
                if (!_waitMarkers.TryGetValue(entry.Name, out var marker))
                {
                    marker = new TrecsProfilerMarker("Wait: " + entry.Name);
                    _waitMarkers.Add(entry.Name, marker);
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
        void CompleteOnceWithSpan(JobEntry entry)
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
    }
}
