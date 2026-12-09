using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Unity.Jobs;
using UnityEngine;

namespace Trecs.Internal
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed partial class SystemRunner
    {
        readonly TrecsLog _log;

        readonly InterpolatedPreviousSaverManager _interpolatedPreviousSaverManager;
        readonly Stopwatch _fixedUpdateStopwatch = new();
        readonly WorldSettings _settings;
        readonly float? _maxSecondsPerFixedUpdate;

        readonly SimpleSubject<float> _variableDeltaTimeChangeEvent = new();
        readonly SimpleSubject<int> _fixedCurrentFrameChangeEvent = new();
        readonly SimpleSubject<float> _elapsedVariableTimeChangeEvent = new();
        readonly SimpleSubject<int> _variableFrameCountChangeEvent = new();
        readonly SimpleSubject<float> _fixedElapsedTimeChangeEvent = new();
        readonly SimpleSubject<bool> _fixedIsPausedChangedEvent = new();
        readonly RuntimeJobScheduler _jobScheduler;
        readonly WorldSafetyManager _safetyManager = new();
        readonly EntityInputQueue _entityInputQueue;
        readonly EntitySubmitter _entitySubmitter;

        EventsManager _events;

        SystemEnableState _enableState;
        List<SystemEntry> _systems;
        List<int> _sortedInputSystems;
        List<int> _sortedFixedSystems;
        List<int> _sortedEarlyPresentationSystems;
        List<int> _sortedPresentationSystems;
        List<int> _sortedLatePresentationSystems;
        int[] _systemSortIndex;

        // The sorted systems that have an Execute.
        List<int> _inputRun;
        List<int> _fixedRun;
        List<int> _earlyPresentationRun;
        List<int> _presentationRun;
        List<int> _latePresentationRun;
        int _lastTickFrame;

        // Batched jobs start only on a kick or a Complete. A kick that wakes idle workers costs
        // microseconds of main thread, and most systems schedule one short job, so systems kick
        // once per this much main-thread time instead of after each. Workers wait at most this
        // long for scheduled work. Measured in the 1,200-unit benchmark, Debug editor: 0.5 ms
        // took the fixed step about 8% below a kick per system; 2 ms starved the workers.
        long _kickIntervalTicks = SecondsToKickIntervalTicks(WorldSettings.DefaultJobKickInterval);
        long _lastKickTimestamp;

        // The clocks live with the scheduler's data, so that Burst code reads the same values.
        internal ref WorldTime Clock => ref _jobScheduler.Data.Time;

        bool IsExecutingSystemsFlag
        {
            get => Clock.IsExecutingSystems != 0;
            set => Clock.IsExecutingSystems = (byte)(value ? 1 : 0);
        }

        // InterpolatedFixedElapsedTime minus FixedElapsedTime. In
        // [-FixedTimeStep, 0) after a catch-up; 0 shows the newest fixed
        // state. Presentation state: not serialized.

        bool _isPaused = false;
        bool _fixedIsPaused = false;
        bool _stepFixedFrame = false;
        bool _desiredFixedIsPaused = false;
        int? _lastSpiralOfDeathWarningVariableFrame;

        // External fast-forward request: set by callers via the public
        // FastForwardTargetFrame property, consumed at the start of the next
        // variable tick when the catch-up loop kicks off (see Tick()).
        int? _pendingFastForwardRequest;

        // Frame a fast-forward in progress runs to, past MaxSecondsPerFixedUpdate.
        // Stops exactly there: FixedFrameChangeEvent listeners (debug recorder)
        // would read one frame more as user-driven progress.
        int? _fastForwardCatchupTargetFrame;
        float _timeScale = 1f;

        bool _hasDisposed;
        bool _hasRunFirstTick;

        readonly NativeHeap _nativeHeap;

        internal SystemRunner(
            TrecsLog log,
            EntitySubmitter entitySubmitter,
            WorldSettings settings,
            InterpolatedPreviousSaverManager interpolatedPreviousSaverManager,
            RuntimeJobScheduler jobScheduler,
            EntityInputQueue entityInputQueue,
            NativeHeap nativeHeap
        )
        {
            settings ??= new WorldSettings();
            _nativeHeap = nativeHeap;

            _log = log;
            _maxSecondsPerFixedUpdate = settings.MaxSecondsForFixedUpdatePerFrame;
            _interpolatedPreviousSaverManager = interpolatedPreviousSaverManager;

            _isPaused = settings.StartPaused;
            _settings = settings;
            _jobScheduler = jobScheduler;
            Clock.FixedDeltaTime = settings.FixedTimeStep;
            Clock.PoisonFixedTime = (byte)(settings.AssertNoTimeInFixedPhase ? 1 : 0);
            _jobScheduler.Data.WarnOnJobSyncPoints = (byte)(settings.WarnOnJobSyncPoints ? 1 : 0);
            _entityInputQueue = entityInputQueue;
            _entitySubmitter = entitySubmitter;

            _log.Trace("Using Trecs Settings: {0}", settings);
        }

        public bool IsPaused
        {
            get { return _isPaused; }
            set { _isPaused = value; }
        }

        public bool FixedIsPaused
        {
            get { return _desiredFixedIsPaused; }
            set
            {
                if (_desiredFixedIsPaused != value)
                {
                    _desiredFixedIsPaused = value;
                    if (!value)
                    {
                        // Drop any pending step request when leaving the paused
                        // state — otherwise the flag would survive into a normal
                        // unpaused tick and narrow its end-of-frame bound to a
                        // single fixed step.
                        _stepFixedFrame = false;
                    }
                    _fixedIsPausedChangedEvent.Invoke(_desiredFixedIsPaused);
                }
            }
        }

        public SimpleSubject<bool> FixedIsPausedChangedEvent => _fixedIsPausedChangedEvent;

        /// <summary>
        /// Note that this is different from unity's Time.timeScale
        /// Changing either one will affect the variable delta time, and thus
        /// how fast VariableElapsedTime and InterpolatedFixedElapsedTime advance.
        /// A negative scale runs VariableElapsedTime backwards; fixed update
        /// never runs backwards, it holds at the previous fixed state.
        /// </summary>
        public float TimeScale
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _timeScale;
            }
            set
            {
                TrecsAssert.That(!_hasDisposed);
                _timeScale = value;
            }
        }

        /// <summary>
        /// The next variable tick will fast-forward fixed updates until
        /// <see cref="FixedFrame"/> reaches this value, then auto-pause.
        /// Requires <see cref="FixedIsPaused"/> to be false at the start of
        /// that tick. No-op if the target is at or below the current frame.
        /// </summary>
        public int? FastForwardTargetFrame
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _pendingFastForwardRequest;
            }
            set
            {
                TrecsAssert.That(!_hasDisposed);
                _pendingFastForwardRequest = value;
            }
        }

        public RuntimeJobScheduler JobScheduler => _jobScheduler;
        public WorldSafetyManager SafetyManager => _safetyManager;
        internal int CurrentlyExecutingAccessorId => _jobScheduler.Data.ExecutingAccessorId;
        internal bool WarnOnJobSyncPoints => _settings.WarnOnJobSyncPoints;
        internal bool AssertNoTimeInFixedPhase => _settings.AssertNoTimeInFixedPhase;

        public bool IsExecutingSystems
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return IsExecutingSystemsFlag;
            }
        }

        public float VariableDeltaTime
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return Clock.VariableDeltaTime;
            }
            set
            {
                TrecsAssert.That(!_hasDisposed);
                Clock.VariableDeltaTime = value;
                _variableDeltaTimeChangeEvent.Invoke(value);
            }
        }

        public ISimpleObservable<float> VariableDeltaTimeChangeEvent
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _variableDeltaTimeChangeEvent;
            }
        }

        public float VariableElapsedTime
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return Clock.VariableElapsedTime;
            }
            set
            {
                TrecsAssert.That(!_hasDisposed);

                if (Clock.VariableElapsedTime != value)
                {
                    Clock.VariableElapsedTime = value;
                    _elapsedVariableTimeChangeEvent.Invoke(value);
                }
            }
        }

        public ISimpleObservable<float> VariableElapsedTimeChangeEvent
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _elapsedVariableTimeChangeEvent;
            }
        }

        public int VariableFrame
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return Clock.VariableFrame;
            }
            set
            {
                TrecsAssert.That(!_hasDisposed);

                if (Clock.VariableFrame != value)
                {
                    Clock.VariableFrame = value;
                    _variableFrameCountChangeEvent.Invoke(value);
                }
            }
        }

        public ISimpleObservable<int> VariableFrameChangeEvent
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _variableFrameCountChangeEvent;
            }
        }

        public float FixedDeltaTime
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _settings.FixedTimeStep;
            }
        }

        public float FixedElapsedTime
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return Clock.FixedElapsedTime;
            }
            set
            {
                TrecsAssert.That(!_hasDisposed);
                if (Clock.FixedElapsedTime != value)
                {
                    Clock.FixedElapsedTime = value;
                    _fixedElapsedTimeChangeEvent.Invoke(value);
                }
            }
        }

        public ISimpleObservable<float> FixedElapsedTimeChangeEvent
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _fixedElapsedTimeChangeEvent;
            }
        }

        public float InterpolatedFixedElapsedTime
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return Clock.FixedElapsedTime + Clock.InterpolationOffset;
            }
        }

        internal float InterpolationOffset
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return Clock.InterpolationOffset;
            }
            set
            {
                TrecsAssert.That(!_hasDisposed);
                Clock.InterpolationOffset = value;
            }
        }

        public int FixedFrame
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return Clock.FixedFrame;
            }
            set
            {
                TrecsAssert.That(!_hasDisposed);
                if (Clock.FixedFrame != value)
                {
                    Clock.FixedFrame = value;
                    _fixedCurrentFrameChangeEvent.Invoke(value);
                }
            }
        }

        public ISimpleObservable<int> FixedFrameChangeEvent
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _fixedCurrentFrameChangeEvent;
            }
        }

        public IReadOnlyList<SystemEntry> Systems
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _systems;
            }
        }

        public IReadOnlyList<int> SortedFixedSystems
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _sortedFixedSystems;
            }
        }

        public IReadOnlyList<int> SortedInputSystems
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _sortedInputSystems;
            }
        }

        public IReadOnlyList<int> SortedEarlyPresentationSystems
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _sortedEarlyPresentationSystems;
            }
        }

        public IReadOnlyList<int> SortedPresentationSystems
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _sortedPresentationSystems;
            }
        }

        public IReadOnlyList<int> SortedLatePresentationSystems
        {
            get
            {
                TrecsAssert.That(!_hasDisposed);
                return _sortedLatePresentationSystems;
            }
        }

        internal void SetEventsManager(EventsManager eventsManager)
        {
            TrecsAssert.IsNull(_events);
            _events = eventsManager;
        }

        public void Dispose()
        {
            TrecsAssert.That(!_hasDisposed);
            _hasDisposed = true;

            // Drain any remaining tracked jobs before releasing the safety pool.
            _jobScheduler.CompleteAllOutstanding();
#if TRECS_IS_PROFILING
            _jobScheduler.DisposeTimingBuffers();
#endif
            _safetyManager.Dispose();

            TrecsAssert.That(_variableDeltaTimeChangeEvent.NumObservers == 0);
            TrecsAssert.That(_fixedCurrentFrameChangeEvent.NumObservers == 0);
            TrecsAssert.That(_elapsedVariableTimeChangeEvent.NumObservers == 0);
            TrecsAssert.That(_variableFrameCountChangeEvent.NumObservers == 0);
            TrecsAssert.That(_fixedElapsedTimeChangeEvent.NumObservers == 0);
            TrecsAssert.That(_fixedIsPausedChangedEvent.NumObservers == 0);
        }

        // Note that there are two categories of systems - fixed and variable
        // And they each have their own separate sort indices
        // So it only makes sense to compare sort indices within each group
        public int GetSystemSortIndex(int i)
        {
            TrecsAssert.That(!_hasDisposed);
            TrecsAssert.That(i >= 0 && i < _systemSortIndex.Length);
            return _systemSortIndex[i];
        }

        public void Initialize(
            World world,
            SystemLoader.LoadInfo loadInfo,
            SystemEnableState enableState
        )
        {
            TrecsAssert.That(!_hasDisposed);
            TrecsAssert.IsNotNull(_events, "SetEventsManager must be called before Initialize");
            TrecsAssert.IsNotNull(enableState);

            _enableState = enableState;
            TrecsAssert.IsNull(_systems);
            _systems = new List<SystemEntry>(loadInfo.Systems.Count);
            TrecsAssert.IsNull(_sortedInputSystems);
            _sortedInputSystems = loadInfo.SortedInputSystems;
            TrecsAssert.IsNull(_sortedFixedSystems);
            _sortedFixedSystems = loadInfo.SortedFixedSystems;
            TrecsAssert.IsNull(_sortedEarlyPresentationSystems);
            _sortedEarlyPresentationSystems = loadInfo.SortedEarlyPresentationSystems;
            TrecsAssert.IsNull(_sortedPresentationSystems);
            _sortedPresentationSystems = loadInfo.SortedPresentationSystems;
            TrecsAssert.IsNull(_sortedLatePresentationSystems);
            _sortedLatePresentationSystems = loadInfo.SortedLatePresentationSystems;
            _systemSortIndex = new int[loadInfo.Systems.Count];

            void IndexPhase(List<int> sorted)
            {
                for (int i = 0; i < sorted.Count; i++)
                {
                    var globalIndex = sorted[i];
                    TrecsAssert.That(_systemSortIndex[globalIndex] == 0);
                    _systemSortIndex[globalIndex] = i;
                }
            }

            IndexPhase(_sortedInputSystems);
            IndexPhase(_sortedFixedSystems);
            IndexPhase(_sortedEarlyPresentationSystems);
            IndexPhase(_sortedPresentationSystems);
            IndexPhase(_sortedLatePresentationSystems);

            _systems.AddRange(loadInfo.Systems);

            List<int> GetRun(List<int> sorted) =>
                sorted.FindAll(i => _systems[i].System is IExecuteInBurst or IExecuteInCSharp);

            _inputRun = GetRun(_sortedInputSystems);
            _fixedRun = GetRun(_sortedFixedSystems);
            _earlyPresentationRun = GetRun(_sortedEarlyPresentationSystems);
            _presentationRun = GetRun(_sortedPresentationSystems);
            _latePresentationRun = GetRun(_sortedLatePresentationSystems);

            _log.Debug(
                "SystemRunner initialization complete. Loaded {0} trecs systems in total",
                _systems.Count
            );
        }

        public void Submit()
        {
            TrecsAssert.That(!_hasDisposed);
            TrecsAssert.That(!IsExecutingSystemsFlag);

            using (TrecsProfiling.Start("Submit"))
            {
                _entitySubmitter.Submit();
            }
        }

        void FixedUpdateSystemExecute()
        {
            TrecsAssert.That(!_hasDisposed);

            if (_fixedIsPaused && !_stepFixedFrame)
            {
                return;
            }

            // Single step and fast-forward run to a frame. Otherwise the loop
            // runs until the newest fixed state is past the frame's
            // InterpolatedFixedElapsedTime, so interpolation has both ends.
            int? targetFrame = _fastForwardCatchupTargetFrame;

            if (_stepFixedFrame)
            {
                _stepFixedFrame = false;
                targetFrame = Clock.FixedFrame + 1;
            }

            var numUpdates = 0;

            _fixedUpdateStopwatch.Restart();

            var skipForward = false;

            var fixedTimeStep = _settings.FixedTimeStep;
            TrecsAssert.That(fixedTimeStep > 0);

            // Fast-forward and single-step run with the pause already
            // requested; only a request made by a step of this loop stops it.
            var wasPauseRequested = _desiredFixedIsPaused;

            while (
                targetFrame.HasValue
                    ? Clock.FixedFrame < targetFrame.Value
                    : Clock.InterpolationOffset >= 0
            )
            {
                // A pause requested mid-loop (a recording's tail, a desync)
                // stops at the step that asked, not at the end of the frame.
                if (!wasPauseRequested && _desiredFixedIsPaused)
                {
                    break;
                }
                if (
                    !targetFrame.HasValue
                    && _maxSecondsPerFixedUpdate.HasValue
                    && _fixedUpdateStopwatch.Elapsed.TotalSeconds >= _maxSecondsPerFixedUpdate
                )
                {
                    skipForward = true;
                    break;
                }

                SyncJobsAndFlushWrites();

                using (TrecsProfiling.Start("Input Tick"))
                {
                    ExecuteSystemGroup(_inputRun);

                    SyncJobsAndFlushWrites();
                }

                TrecsAssert.That(IsExecutingSystemsFlag);
                IsExecutingSystemsFlag = false;

                // Save interpolated values asap so that we interpolate changes
                // made in inputs or the fixedUpdateStarted event, since inputs
                // can be interpolated also
                using (TrecsProfiling.Start("InterpolatePreviousValues"))
                {
                    _interpolatedPreviousSaverManager?.SaveAll();
                }

                using (TrecsProfiling.Start("FixedUpdateStartedEvent"))
                {
                    _events.InvokeWorld(WorldEvent.FixedUpdateStarted);
                }

                using (TrecsProfiling.Start("ApplyInputs"))
                {
                    _entityInputQueue.ApplyInputs(Clock.FixedFrame);
                }

                // We can't add "TrecsAssert.That(allFixedJobs.IsCompleted)" because it seems that
                // IsCompleted doesn't return the most up-to-date information

                using (TrecsProfiling.Start("FixedTick"))
                {
                    TrecsAssert.That(!IsExecutingSystemsFlag);
                    IsExecutingSystemsFlag = true;

                    ExecuteSystemGroup(_fixedRun);

                    Clock.FixedFrame += 1;
                    _fixedCurrentFrameChangeEvent.Invoke(Clock.FixedFrame);

                    // It's tempting to let jobs keep running here, and then
                    // rely on the jobs dependencies to ensure that required
                    // state is completed before each subsequence system,
                    // however, it's better to do it every
                    // time, since some code will assume that the adds/removes/moves
                    // are completed in subsequent fixed updates (when executing
                    // multiple fixed updates per frame) and also in variable update

                    // For example, we might have a group that processes all Foos and then moves
                    // them into another group
                    // Without this Submit call, if we run fixed update again, they would
                    // be processed multiple times resulting in bugs

                    // Another example is a case where we remove an entity then immediately
                    // substitute it for an identical entity at the same position/rotation
                    // If we didn't submit entities here, then these removes wouldn't be
                    // processed until the end of the frame, resulting in the game objects
                    // being removed, however the new game object would not be rendered,
                    // resulting in one frame where the object appears to have disappeared
                    // This is because it's often required that variable update runs in
                    // order to actually enable the linked game objects
                    SyncJobsAndFlushWrites();

                    TrecsAssert.That(IsExecutingSystemsFlag);
                    IsExecutingSystemsFlag = false;
                    Submit();
                }

                Clock.FixedElapsedTime += fixedTimeStep;
                _fixedElapsedTimeChangeEvent.Invoke(Clock.FixedElapsedTime);
                if (!targetFrame.HasValue)
                {
                    Clock.InterpolationOffset -= fixedTimeStep;
                }
                numUpdates += 1;

                // This event is used to serialize/deserialize entire state
                // and also do things like generate checksums to detect desyncs
                using (TrecsProfiling.Start("FixedUpdateCompleted Handlers"))
                {
                    _events.InvokeWorld(WorldEvent.FixedUpdateCompleted);
                }

                TrecsAssert.That(!IsExecutingSystemsFlag);
                IsExecutingSystemsFlag = true;
            }

            if (skipForward && _settings.WarnOnFixedUpdateFallingBehind)
            {
                _log.Warning(
                    "Fixed update is falling behind variable update!  Dropping {0} seconds to catch up",
                    Clock.InterpolationOffset
                );
            }

            // Time the loop did not run is dropped, never added to fixed time:
            // fixed time is sim state. The frame shows the newest fixed state.
            if (targetFrame.HasValue || Clock.InterpolationOffset > 0)
            {
                Clock.InterpolationOffset = 0;
            }

            // The target covers exactly one catch-up: clear whether the loop
            // ran to completion or hit some other early-exit path.
            _fastForwardCatchupTargetFrame = null;

            if (
                !_maxSecondsPerFixedUpdate.HasValue
                && numUpdates > 5
                && (
                    !_lastSpiralOfDeathWarningVariableFrame.HasValue
                    || Clock.VariableFrame - _lastSpiralOfDeathWarningVariableFrame.Value
                        > MinVariableFramesBetweenSpiralOfDeathWarnings
                )
            )
            {
                _lastSpiralOfDeathWarningVariableFrame = Clock.VariableFrame;

                if (_settings.WarnOnFixedUpdateFallingBehind)
                {
                    _log.Warning(
                        "Fixed update has started falling behind render update! ({0} frames behind) This could enter the dreaded physics timestep spiral of death.  To fix this - provide a value for MaxSecondsPerFixedUpdate in trecs setting.  Note that the simulation then runs slower than real time while it falls behind",
                        numUpdates
                    );
                }
            }
        }

        void ExecuteSystem(int globalIndex)
        {
            TrecsAssert.That(!_hasDisposed);

            var systemInfo = _systems[globalIndex];

            if (_enableState.ShouldSkipSystem(globalIndex))
            {
                return;
            }

            // Track the executing system's accessor for Fixed phase only — see
            // JobSchedulerData.ExecutingAccessorId comment. Variable-cadence
            // phases don't have determinism guarantees that service-class
            // accessors could break, so we leave the tracker at 0 for them.
            // A system that is a struct has its accessor behind a GC handle.
            var accessor = systemInfo.Accessor ?? ((ISystemInternal)systemInfo.System).World;
            bool trackAccessor = systemInfo.Phase == SystemPhase.Fixed;
            if (trackAccessor)
            {
                _jobScheduler.Data.ExecutingAccessorId = accessor.Id;
            }

            try
            {
                using (systemInfo.ExecuteMarker.Auto())
                {
                    if (systemInfo.System is IExecuteInBurst burstSystem)
                    {
                        burstSystem.ExecuteInBurst();
                    }
                    else
                    {
                        ((IExecuteInCSharp)systemInfo.System).ExecuteInCSharp();
                    }
                }

                long now = Stopwatch.GetTimestamp();
                if (now - _lastKickTimestamp >= _kickIntervalTicks)
                {
                    KickJobs(now);
                }
            }
            finally
            {
                if (trackAccessor)
                {
                    _jobScheduler.Data.ExecutingAccessorId = 0;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void ExecuteSystemGroup(List<int> sortedSystems)
        {
            for (int localIndex = 0; localIndex < sortedSystems.Count; localIndex++)
            {
                ExecuteSystem(sortedSystems[localIndex]);
            }

            KickJobs(Stopwatch.GetTimestamp());
        }

        static long SecondsToKickIntervalTicks(float seconds)
        {
            return seconds < 0 ? long.MaxValue : (long)((double)seconds * Stopwatch.Frequency);
        }

        internal void SetJobKickInterval(float seconds)
        {
            _kickIntervalTicks = SecondsToKickIntervalTicks(seconds);
        }

        internal void KickJobs()
        {
            KickJobs(Stopwatch.GetTimestamp());
        }

        void KickJobs(long now)
        {
            JobHandle.ScheduleBatchedJobs();
            _lastKickTimestamp = now;
        }

        // Phase boundary: drain all in-flight jobs and flush any pending writes
        // they made into set membership. Both calls together form the canonical
        // "I am about to make structural changes" sync point. Always paired.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void SyncJobsAndFlushWrites()
        {
            using (TrecsProfiling.Start("CompleteAllJobs"))
            {
                _jobScheduler.CompleteAllOutstanding();
            }

            using (TrecsProfiling.Start("FlushSetJobWrites"))
            {
                _entitySubmitter.FlushAllSetJobWrites();
            }

            _nativeHeap.AdoptDetached();
        }

        /// <summary>
        /// Schedule one fixed-update frame to run on the next <see cref="Tick"/>,
        /// then resume the paused state. Requires <see cref="FixedIsPaused"/> to
        /// be true. Only fixed frames are steppable — variable frames are driven
        /// by the Unity update loop.
        /// </summary>
        public void StepFixedFrame()
        {
            TrecsAssert.That(
                _desiredFixedIsPaused,
                "StepFixedFrame requires FixedIsPaused to be true"
            );

            _stepFixedFrame = true;
        }

        public void Tick()
        {
            TrecsAssert.That(!_hasDisposed);

            if (_isPaused)
            {
                return;
            }

            _lastTickFrame = Time.frameCount;
            Clock.VariableFrame += 1;
            Clock.VariableDeltaTime = Time.deltaTime * _timeScale;
            using (TrecsProfiling.Start("VariableFrameCountChange Handlers"))
            {
                _variableFrameCountChangeEvent.Invoke(Clock.VariableFrame);
            }
            using (TrecsProfiling.Start("VariableDeltaTimeChange Handlers"))
            {
                _variableDeltaTimeChangeEvent.Invoke(Clock.VariableDeltaTime);
            }

            _fixedIsPaused = _desiredFixedIsPaused;

            // Paused, the frame shows the newest fixed state. A negative time
            // scale holds at the previous state: nothing runs backwards.
            Clock.InterpolationOffset = _fixedIsPaused
                ? 0
                : Mathf.Max(
                    Clock.InterpolationOffset + Clock.VariableDeltaTime,
                    -_settings.FixedTimeStep
                );

            // Do this after updating Clock.VariableFrame and Clock.VariableDeltaTime
            // since they are accessed sometimes in these handlers
            using (TrecsProfiling.Start("VariableUpdateStarted Handlers"))
            {
                _events.InvokeWorld(WorldEvent.VariableUpdateStarted);
            }

            if (_pendingFastForwardRequest.HasValue && !_fixedIsPaused)
            {
                var targetFrame = _pendingFastForwardRequest.Value;
                _pendingFastForwardRequest = null;
                _desiredFixedIsPaused = true;

                if (targetFrame <= Clock.FixedFrame)
                {
                    _log.Trace(
                        "Ignored fast forward to frame {0} since current frame is already {1}",
                        targetFrame,
                        Clock.FixedFrame
                    );
                }
                else
                {
                    _fastForwardCatchupTargetFrame = targetFrame;
                }
            }

            if (!_hasRunFirstTick)
            {
                // Always run a submit just before first frame
                // This way, initialization code can schedule add long lived entities
                // and thereafter assume they exist in every execute
                _hasRunFirstTick = true;
                Submit();
            }

            TrecsAssert.That(!IsExecutingSystemsFlag);
            IsExecutingSystemsFlag = true;

            try
            {
                using (TrecsProfiling.Start("Early Presentation"))
                {
                    ExecuteSystemGroup(_earlyPresentationRun);
                }

                // Drives the Input + Fixed loop, running 0..N times based on
                // accumulated variable time and the fixed time step. Manages
                // IsExecutingSystemsFlag internally around its inner phases and
                // restores it to true on exit.
                using (TrecsProfiling.Start("Fixed Update"))
                {
                    FixedUpdateSystemExecute();
                }

                using (TrecsProfiling.Start("Presentation"))
                {
                    ExecuteSystemGroup(_presentationRun);
                }
            }
            finally
            {
                SyncJobsAndFlushWrites();

                // Don't shadow other exceptions here
                // TrecsAssert.That(IsExecutingSystemsFlag);

                IsExecutingSystemsFlag = false;
            }
        }

        public void LateTick()
        {
            TrecsAssert.That(!_hasDisposed);

            if (_lastTickFrame != Time.frameCount)
            {
                // only do late tick if we already did tick
                return;
            }

            TrecsAssert.That(!IsExecutingSystemsFlag);
            IsExecutingSystemsFlag = true;

            try
            {
                ExecuteSystemGroup(_latePresentationRun);
            }
            finally
            {
                SyncJobsAndFlushWrites();

                // Don't shadow other exceptions here
                // TrecsAssert.That(IsExecutingSystemsFlag);

                IsExecutingSystemsFlag = false;
            }

            Submit();

            Clock.VariableElapsedTime += Clock.VariableDeltaTime;
            _elapsedVariableTimeChangeEvent.Invoke(Clock.VariableElapsedTime);

            using (TrecsProfiling.Start("VariableUpdateCompleted Handlers"))
            {
                _events.InvokeWorld(WorldEvent.VariableUpdateCompleted);
            }
        }

        internal void OnEcsDeserializeCompleted()
        {
            TrecsAssert.That(!_hasDisposed);

            // The frame shows the restored state. Variable time and frame run on.
            Clock.InterpolationOffset = 0;

            // Note that deserialization updates the State so need to trigger those callbacks too
            _fixedCurrentFrameChangeEvent.Invoke(Clock.FixedFrame);
            _fixedElapsedTimeChangeEvent.Invoke(Clock.FixedElapsedTime);
        }

        const int MinVariableFramesBetweenSpiralOfDeathWarnings = 300;
    }
}
