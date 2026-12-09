using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Trecs.Collections;
using Trecs.Internal;
using UnityEngine;

namespace Trecs
{
    /// <summary>
    /// Main entry point for the Trecs ECS world. Manages the simulation lifecycle
    /// (Tick/LateTick), entity submission, system execution, and accessor creation.
    /// <para>
    /// Note for maintainers: to avoid circular deps, this class should not be
    /// used by other classes within the library. Should only be used on application side.
    /// </para>
    /// <para>
    /// <b>Thread Safety:</b> World is <b>main-thread-only</b>. All methods including
    /// <c>Tick()</c>, <c>LateTick()</c>, <c>Submit()</c>, <c>Initialize()</c>,
    /// and <c>Dispose()</c> must be called from the main thread. Job parallelism is
    /// achieved through <see cref="WorldAccessor"/> job scheduling APIs, not by calling
    /// World methods from multiple threads.
    /// </para>
    /// </summary>
    public sealed class World : IDisposable
    {
        readonly TrecsLog _log;

        readonly EntityQuerier _querier;
        readonly SystemRunner _systemRunner;
        readonly EntitySubmitter _entitySubmitter;
        readonly WorldAccessorRegistry _accessorRegistry;
        readonly SerializerRegistry _serializerRegistry;
        readonly ComponentArraySerializerRegistry _componentArraySerializerRegistry;
        IAccessRecorder _accessRecorder;

        // Into the scheduler's access log: what the recorder has.
        int _accessLogDrained;
        readonly WorldSettings _settings;
        readonly WorldInfo _worldInfo;
        readonly EntityInputQueue _entityInputQueue;
        readonly EventsManager _eventsManager;
        readonly EcsHeapAllocator _heapAllocator;
        readonly EcsStructuralOps _structuralOps;
        readonly BlobCache _blobCache;
        readonly NativeBlobBoxPool _nativeBlobBoxPool;
        readonly InterpolatedPreviousSaverManager _interpolatedPreviousSaverManager;
        readonly ComponentStore _componentStore;
        readonly ComponentSlots _componentSlots;
        readonly SystemLoader _systemLoader;
        readonly SystemEnableState _systemEnableState = new();
        readonly List<ISystem> _systems;
        readonly List<IWorldStateSection> _stateSections = new();
        readonly List<ulong> _stateSectionIds = new();

        bool _hasRemovedAllEntities;
        bool _initializeCompleted;
        bool _systemAddLocked;
        int _accessorIdCounter = 1; // Start at 1 because zero can be like null
        EntityHandle? _globalEntityHandle;
        bool _isDisposed;
        bool _hasInitialized;
        readonly SetStore _setStore;

        internal World(
            TrecsLog log,
            SetStore setStore,
            EntityInputQueue entityInputQueue,
            SystemRunner systemRunner,
            UniqueHeap uniqueHeap,
            NativeHeap nativeUniqueChunkStore,
            InputNativeUniqueHeap inputNativeUniqueHeap,
            InputNativeSharedHeap inputNativeSharedHeap,
            InputSharedHeap inputSharedHeap,
            InputUniqueHeap inputUniqueHeap,
            WorldAccessorRegistry accessorRegistry,
            SystemLoader systemLoader,
            EntitySubmitter entitySubmitter,
            EntityQuerier entitiesDb,
            WorldInfo worldInfo,
            EventsManager eventsManager,
            NativeSharedHeap nativeSharedHeap,
            SharedHeap sharedHeap,
            WorldSettings settings,
            BlobCache blobCache,
            NativeBlobBoxPool nativeBlobBoxPool,
            InterpolatedPreviousSaverManager interpolatedPreviousSaverManager,
            ComponentStore componentStore,
            List<ISystem> systems,
            SerializerRegistry serializerRegistry,
            ComponentArraySerializerRegistry componentArraySerializerRegistry
        )
        {
            _log = log;
            _setStore = setStore;
            _entityInputQueue = entityInputQueue;
            _systemLoader = systemLoader;
            _systemRunner = systemRunner;
            _systems = systems;
            _accessorRegistry = accessorRegistry;
            _entitySubmitter = entitySubmitter;
            _querier = entitiesDb;
            _componentStore = componentStore;
            _componentSlots = new ComponentSlots(
                componentStore,
                worldInfo,
                componentArraySerializerRegistry,
                systemRunner.SafetyManager
            );
            _eventsManager = eventsManager;
            TrecsAssert.IsNotNull(nativeBlobBoxPool);
            _settings = settings ?? new WorldSettings();
            _blobCache = blobCache;
            _nativeBlobBoxPool = nativeBlobBoxPool;
            _interpolatedPreviousSaverManager = interpolatedPreviousSaverManager;

            ref var schedulerData = ref systemRunner.JobScheduler.Data;
            schedulerData.FixedRng = new Rng(
                _settings.RandomSeed ?? (ulong)System.Environment.TickCount
            );
            // Not important that we use a deterministic seed for variable rng
            // but also no harm in doing so
            schedulerData.VariableRng = schedulerData.FixedRng.Fork();
            _worldInfo = worldInfo;

            _heapAllocator = new EcsHeapAllocator(
                uniqueHeap,
                sharedHeap,
                nativeSharedHeap,
                nativeUniqueChunkStore,
                inputNativeUniqueHeap,
                inputNativeSharedHeap,
                inputSharedHeap,
                inputUniqueHeap
            );
            nativeUniqueChunkStore.NameAccessor = id =>
                _accessorRegistry.AccessorsById.TryGetValue(id, out var accessor)
                    ? accessor.DebugName
                    : null;

            _structuralOps = new EcsStructuralOps(
                log,
                entitySubmitter,
                worldInfo,
                entitiesDb.GetSets(),
                setStore
            );

            TrecsAssert.IsNotNull(serializerRegistry);
            _serializerRegistry = serializerRegistry;

            TrecsAssert.IsNotNull(componentArraySerializerRegistry);
            _componentArraySerializerRegistry = componentArraySerializerRegistry;
        }

        /// <summary>
        /// The <see cref="SerializerRegistry"/> backing all save / load,
        /// snapshot, and recording workflows on this world. Pre-populated
        /// with the built-in primitive, math, ECS, and recording-metadata
        /// serializers. Register additional <c>ISerializer&lt;T&gt;</c>
        /// implementations for any managed type stored on the heap
        /// (<c>SharedPtr&lt;T&gt;</c>, <c>UniquePtr&lt;T&gt;</c>, etc.);
        /// blittable types can wrap a <see cref="Trecs.Serialization.BlitSerializer{T}"/>.
        /// Registrations made before <see cref="Initialize"/> are picked up
        /// by all editor tooling; registering later is still fine for
        /// runtime save / load.
        /// </summary>
        public SerializerRegistry SerializerRegistry => _serializerRegistry;

        /// <summary>
        /// The <see cref="ComponentArraySerializerRegistry"/> for this world.
        /// Register <see cref="IComponentArraySerializer{T}"/> implementations
        /// here to override how the component array of a given component type
        /// is serialized during snapshots, recordings, and checksums — for
        /// example to skip transient single-frame state, to reset a runtime
        /// handle on load, or to walk a native container that can't be
        /// byte-blitted. Empty by default.
        /// </summary>
        public ComponentArraySerializerRegistry ComponentArraySerializerRegistry =>
            _componentArraySerializerRegistry;

        /// <summary>
        /// Sections added with <see cref="AddStateSection"/>, in registration order.
        /// </summary>
        internal IReadOnlyList<IWorldStateSection> StateSections => _stateSections;

        /// <summary>
        /// Each section's id, the hash of its name, parallel to <see cref="StateSections"/>.
        /// </summary>
        internal IReadOnlyList<ulong> StateSectionIds => _stateSectionIds;

        public bool IsDisposed
        {
            get { return _isDisposed; }
        }

        /// <summary>
        /// Optional human-readable name for this world. Surfaced by editor tooling
        /// (e.g. the World dropdown in <c>TrecsPlayerWindow</c>) when present.
        /// Null by default.
        /// </summary>
        public string DebugName { get; set; }

        /// <summary>
        /// The single <see cref="TrecsLog"/> instance shared by this world and every
        /// framework class it owns. User systems should obtain it via
        /// <see cref="WorldAccessor.Log"/> rather than this property.
        /// </summary>
        public TrecsLog Log => _log;

        public BlobCache BlobCache
        {
            get { return _blobCache; }
        }

        internal EntityInputQueue EntityInputQueue
        {
            get { return _entityInputQueue; }
        }

        internal ComponentStore ComponentStore
        {
            get { return _componentStore; }
        }

        internal ComponentSlots ComponentSlots => _componentSlots;

        internal SetStore SetStore
        {
            get { return _setStore; }
        }

        internal WorldAccessor GetAccessorById(int id) => _accessorRegistry.GetAccessorById(id);

        internal Dictionary<ISystem, WorldAccessor> ExecuteAccessors =>
            _accessorRegistry.ExecuteAccessors;

        internal ReadOnlyIterableDictionary<int, WorldAccessor> AccessorsById =>
            _accessorRegistry.AccessorsById;

        public WorldInfo WorldInfo
        {
            get { return _worldInfo; }
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        internal SystemRunner SystemRunner
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _systemRunner;
            }
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        internal SystemEnableState SystemEnableState
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _systemEnableState;
            }
        }

        /// <summary>
        /// Returns the registry entry for every system in this world, in registration
        /// order. The returned list is stable for the lifetime of the world; indices
        /// match <see cref="SystemEntry.DeclarationIndex"/> and can be used with
        /// <see cref="WorldAccessor.SetSystemEnabled"/> /
        /// <see cref="WorldAccessor.SetSystemPaused"/>. Use this to build custom
        /// groupings (e.g. "all systems matching some game tag") that drive enable /
        /// pause calls.
        /// </summary>
        public IReadOnlyList<SystemEntry> GetSystems()
        {
            TrecsAssert.That(!_isDisposed);
            return _systemRunner.Systems;
        }

        /// <summary>
        /// Returns true iff the system would run on the next tick — i.e. no
        /// <see cref="EnableChannel"/> has it disabled and it is not paused via
        /// <see cref="WorldAccessor.SetSystemPaused"/>. Convenience for debug UIs and
        /// tests that want a single "is this system actually live" query.
        /// </summary>
        public bool IsSystemEffectivelyEnabled(int systemIndex)
        {
            TrecsAssert.That(!_isDisposed);
            return _systemEnableState.IsSystemEffectivelyEnabled(systemIndex);
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        internal EntitySubmitter EntitySubmitter
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _entitySubmitter;
            }
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        internal EntityQuerier EntityQuerier
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _querier;
            }
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        internal EventsManager EventsManager
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _eventsManager;
            }
        }

        /// <summary>
        /// Do not use this inside systems!  Use the Rng from Accessor instead
        /// This is important so that variable systems use a different rng compared to fixed
        /// </summary>
        internal ref Rng FixedRng
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return ref _systemRunner.JobScheduler.Data.FixedRng;
            }
        }

        /// <summary>
        /// Do not use this inside systems!  Use the Rng from Accessor instead
        /// This is important so that variable systems use a different rng compared to fixed
        /// </summary>
        internal ref Rng VariableRng
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return ref _systemRunner.JobScheduler.Data.VariableRng;
            }
        }

        internal EntityHandle GlobalEntityHandle
        {
            get
            {
                TrecsAssert.That(!_isDisposed);

                if (!_globalEntityHandle.HasValue)
                {
                    _globalEntityHandle = _worldInfo.GlobalEntityIndex.ToHandle(_querier);
                }

                return _globalEntityHandle.Value;
            }
        }

        // Keep these for external callers (WorldStateSerializer, SceneInitializer, etc.)
        internal UniqueHeap UniqueHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _heapAllocator.UniqueHeap;
            }
        }

        internal NativeSharedHeap NativeSharedHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _heapAllocator.NativeSharedHeap;
            }
        }

        internal SharedHeap SharedHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _heapAllocator.SharedHeap;
            }
        }

        internal InputNativeUniqueHeap InputNativeUniqueHeap
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _heapAllocator.InputNativeUniqueHeap;
            }
        }

        internal NativeHeap NativeUniqueChunkStore
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _heapAllocator.NativeUniqueChunkStore;
            }
        }

        internal int FixedFrame
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _systemRunner.FixedFrame;
            }
        }

        internal bool SuppressDisposeWarnings
        {
            set
            {
                _heapAllocator.NativeUniqueChunkStore.SuppressDisposeWarnings = value;
                _heapAllocator.NativeSharedHeap.SuppressDisposeWarnings = value;
            }
        }

        internal EcsHeapAllocator HeapAllocator
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _heapAllocator;
            }
        }

        internal EcsStructuralOps StructuralOps
        {
            get
            {
                TrecsAssert.That(!_isDisposed);
                return _structuralOps;
            }
        }

        ~World()
        {
            // Warning only — do NOT call Dispose from the finalizer thread:
            // Dispose touches managed event subscriptions and frees native heaps,
            // both of which are unsafe from the GC thread (allocator state can be
            // mid-mutation on the main thread, AtomicSafetyHandles can fire on the
            // wrong thread, and event subscriptions can race). Native memory leaks
            // if the user forgets Dispose() — this warning surfaces the bug; clean
            // shutdown is the user's responsibility.
            Debug.LogWarning(
                "World class has been garbage collected, don't forget to call Dispose()!"
            );
        }

        /// <summary>
        /// Fires reactive <c>OnRemoved</c> observers for every non-global entity and zeros
        /// out the per-group entity counts so subsequent queries see an empty world.
        /// The backing component storage is not freed — the heap allocator tears it down
        /// during <see cref="Dispose"/>; this method only flips the logical view.
        /// <para>
        /// The global singleton entity is intentionally untouched: its lifecycle is
        /// co-terminus with the <see cref="World"/>, not with normal entity removal, so
        /// firing <c>OnRemoved</c> for it would lie to subscribers, and zeroing its
        /// count would break the user contract that the global entity remains queryable
        /// and mutable from <c>OnShutdown</c>.
        /// </para>
        /// <para>
        /// Called automatically from <see cref="Dispose"/> before system
        /// <c>OnShutdown</c> hooks run. Can also be called manually earlier if you
        /// need cleanup callbacks to fire at a specific point while accessors are
        /// still valid — calling it twice is guarded by an assertion.
        /// </para>
        /// </summary>
        public void RemoveAllEntities()
        {
            if (_hasRemovedAllEntities)
            {
                return;
            }
            _hasRemovedAllEntities = true;

            TrecsAssert.That(
                !_worldInfo.GlobalGroup.IsNull
                    && _worldInfo.GlobalGroup.Index < _componentStore.GroupEntityComponentsDB.Length
            );

            var globalGroup = _worldInfo.GlobalGroup;

            // Pass 1: fire OnRemoved for every observed non-global group.
            for (int g = 0; g < _eventsManager.CallbackGroupCount; g++)
            {
                var group = GroupIndex.FromIndex(g);
                if (g == globalGroup.Index || !_eventsManager.HasRemovedCallbacks(group))
                {
                    continue;
                }

                var count = _querier.CountEntitiesInGroup(group);

                if (count > 0)
                {
                    _eventsManager.InvokeRemoved(group, new EntityRange(0, count));
                }
            }

            // Pass 2: zero out per-component-array counts on every non-global group, so any
            // Query() / Count() / [ForEachEntity] call from a later OnShutdown hook sees an
            // empty world. Component storage is left allocated; the heap allocator frees it
            // during the rest of Dispose. We must iterate ALL groups here (not just observed
            // ones) — a group with zero OnRemoved observers still needs its count zeroed so
            // non-reactive queries return empty too.
            var groupComponentsDB = _componentStore.GroupEntityComponentsDB;
            var globalGroupIndex = globalGroup.Index;
            for (int g = 0; g < groupComponentsDB.Length; g++)
            {
                if (g == globalGroupIndex)
                {
                    continue;
                }

                foreach (var (_, componentArray) in groupComponentsDB[g])
                {
                    componentArray.SetCount(0);
                }
            }

            _log.Debug(
                "Removed all non-global entities for all {0} groups",
                _worldInfo.AllGroups.Count
            );
        }

        public void Dispose()
        {
            TrecsAssert.That(!_isDisposed, "Attempted to dispose World multiple times");

            DrainAccessLog();
            WorldRegistry.Unregister(this);

#if (ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG) && !TRECS_IS_PROFILING
            if (_settings.WarnOnUnusedTemplates)
            {
                WarnOnUnusedTemplates();
            }
#endif

            if (_initializeCompleted)
            {
                RemoveAllEntities();
            }

            if (_initializeCompleted)
            {
                CallSystemShutdownHooks();
            }

            _eventsManager.InvokeWorld(WorldEvent.Shutdown);

            // The input queue is a peer of the heaps and component store, not
            // a leaf that should die first. Keep it alive across SystemRunner
            // teardown so any code path reachable from OnShutdown or from the
            // job drain in SystemRunner.Dispose() can still touch it without
            // hitting "already disposed". Tearing it down before SystemRunner
            // works today only because no in-tree code path needs the queue
            // after OnShutdown has run — that's a contract every future hook
            // author would otherwise have to remember.
            _systemRunner.Dispose();
            _entityInputQueue.Dispose();
            _systemEnableState.Dispose();
            _heapAllocator.Dispose();

            _entitySubmitter.Dispose();
            _systemRunner.JobScheduler.Dispose();

            _structuralOps.MarkDisposed();

            _blobCache.Dispose();

            // Pool is disposed last — heaps and blob stores both return boxes to it
            // during their own Dispose, so it must outlive everything that holds boxes.
            _nativeBlobBoxPool.Dispose();

            _worldInfo.Dispose();

            _isDisposed = true;
            GC.SuppressFinalize(this);
        }

#if (ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG) && !TRECS_IS_PROFILING
        void WarnOnUnusedTemplates()
        {
            var usedGroups = _entitySubmitter._groupsWithEntitiesEverAdded;

            foreach (var resolvedTemplate in _worldInfo.ResolvedTemplates)
            {
                if (
                    resolvedTemplate.Template == TrecsTemplates.Globals.Template
                    || resolvedTemplate.AllBaseTemplates.Contains(TrecsTemplates.Globals.Template)
                )
                {
                    continue;
                }

                bool anyGroupUsed = false;
                foreach (var group in resolvedTemplate.Groups)
                {
                    if (usedGroups.Contains(group))
                    {
                        anyGroupUsed = true;
                        break;
                    }
                }

                if (!anyGroupUsed)
                {
                    _log.Warning(
                        "Template '{0}' was registered but no entities were ever created in any of its groups",
                        resolvedTemplate.DebugName
                    );
                }
            }
        }
#endif

        void WarmupGroups()
        {
            // Per-group component-array slots are now materialized lazily —
            // the first entity into a group triggers the IComponentArray
            // creation via ComponentStore.GetOrAddTypeSafeDictionary, the
            // staging buffer slots via EntityFactory.AddEntity, and the
            // reference list growth via the locator. Skipping the eager
            // warmup avoids O(groups × components) startup allocations
            // for templates with many partitions; the per-group startup
            // cost is paid only for groups that actually get populated.

            _log.Debug("Registered {0} groups (lazy buffer init)", _worldInfo.AllGroups.Count);

            using (TrecsProfiling.Start("EntitySubmitter.FreezeConfiguration"))
            {
                _entitySubmitter.FreezeConfiguration();
            }
        }

        // Prefer letting SystemRunner call Submit() automatically between system phases.
        // Manual calls are only needed for pre-Initialize entity setup or test harnesses.
        public void Submit()
        {
            TrecsAssert.That(!_isDisposed);
            TrecsAssert.That(!_systemRunner.IsExecutingSystems);
            _entitySubmitter.Submit();
        }

        void ScheduleBuildGlobalEntity()
        {
            var globalTemplate = _worldInfo.GlobalTemplate;

            if (_log.IsTraceEnabled())
            {
                _log.Trace(
                    "Constructing global entity with components {0}",
                    globalTemplate
                        .ComponentDeclarations.Select(c => c.ComponentType.ToString())
                        .Join(", ")
                );
            }

            EntityInitializer initializer;

            using (TrecsProfiling.Start("AddEntity"))
            {
                initializer = _entitySubmitter.AddEntity(
                    _worldInfo.GlobalEntityIndex.GroupIndex,
                    globalTemplate.ComponentBuilders,
                    globalTemplate.DebugName
                );
            }

            initializer.AssertComplete();
        }

        void InitializeSystemAccessors()
        {
            for (int i = 0; i < _systems.Count; i++)
            {
                var system = _systems[i];
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
                // By reference: two systems that are structs can be equal.
                for (int j = 0; j < i; j++)
                {
                    TrecsAssert.That(
                        !ReferenceEquals(_systems[j], system),
                        "System {0} was added multiple times to the world",
                        system.GetType()
                    );
                }
#endif

                var systemInternal = (ISystemInternal)system;
                if (systemInternal.World == null)
                {
                    systemInternal.World = CreateAccessorForSystem(system.GetType());
                }

                TrecsAssert.That(
                    systemInternal.World.System == null,
                    "System {0} shares its accessor with another system",
                    system.GetType()
                );
                systemInternal.World.System = systemInternal;
            }
        }

        // OnReady runs in runtime execute order: EarlyPresentation → Input → Fixed → Presentation → LatePresentation,
        // with [ExecuteAfter]/[ExecuteBefore]/[ExecutePriority] applied within each phase.
        void CallSystemReadyHooks(SystemLoader.LoadInfo loadInfo)
        {
            void CallReady(int globalIndex)
            {
                var systemInternal = (ISystemInternal)loadInfo.Systems[globalIndex].System;
                systemInternal.Ready();
            }

            foreach (var globalIndex in loadInfo.SortedEarlyPresentationSystems)
            {
                CallReady(globalIndex);
            }
            foreach (var globalIndex in loadInfo.SortedInputSystems)
            {
                CallReady(globalIndex);
            }
            foreach (var globalIndex in loadInfo.SortedFixedSystems)
            {
                CallReady(globalIndex);
            }
            foreach (var globalIndex in loadInfo.SortedPresentationSystems)
            {
                CallReady(globalIndex);
            }
            foreach (var globalIndex in loadInfo.SortedLatePresentationSystems)
            {
                CallReady(globalIndex);
            }
        }

        // Strict reverse of CallSystemReadyHooks: phases in reverse, and within each
        // phase, sorted systems in reverse. Driven from _systemRunner because loadInfo
        // is not retained past Initialize.
        void CallSystemShutdownHooks()
        {
            void CallShutdown(int globalIndex)
            {
                var systemInternal = (ISystemInternal)_systemRunner.Systems[globalIndex].System;
                systemInternal.Shutdown();
            }

            void IterateReverse(IReadOnlyList<int> sorted)
            {
                for (int i = sorted.Count - 1; i >= 0; i--)
                {
                    CallShutdown(sorted[i]);
                }
            }

            IterateReverse(_systemRunner.SortedLatePresentationSystems);
            IterateReverse(_systemRunner.SortedPresentationSystems);
            IterateReverse(_systemRunner.SortedFixedSystems);
            IterateReverse(_systemRunner.SortedInputSystems);
            IterateReverse(_systemRunner.SortedEarlyPresentationSystems);
        }

        /// <summary>
        /// Registers a system after world construction but before <see cref="Initialize"/>.
        /// Throws if called after initialization.
        /// </summary>
        public void AddSystem(ISystem system)
        {
            TrecsAssert.That(!_systemAddLocked);
            _systems.Add(system);
        }

        public void AddSystems(IEnumerable<ISystem> systems)
        {
            TrecsAssert.That(!_systemAddLocked);
            _systems.AddRange(systems);
        }

        /// <summary>
        /// Adds simulation state held outside components to every snapshot,
        /// recording and checksum of this world. Register after
        /// <see cref="WorldBuilder.Build"/> and before <see cref="Initialize"/>,
        /// in the same order on every world that loads the same snapshots.
        /// Throws if called after initialization or for a name already added.
        /// </summary>
        public void AddStateSection(IWorldStateSection section)
        {
            TrecsAssert.That(section != null, "AddStateSection: section is null");
            TrecsAssert.That(!_hasInitialized, "AddStateSection: add sections before Initialize");
            TrecsAssert.That(
                !string.IsNullOrEmpty(section.Name),
                "AddStateSection: the section has no name"
            );

            // Stable across processes and builds, unlike string.GetHashCode.
            var id = CollisionResistantHashCalculator.ComputeXxHash64(
                new ReadOnlySpan<byte>(Encoding.UTF8.GetBytes(section.Name))
            );
            TrecsAssert.That(
                !_stateSectionIds.Contains(id),
                $"AddStateSection: a section named '{section.Name}' is already added"
            );
            _stateSections.Add(section);
            _stateSectionIds.Add(id);
        }

        /// <summary>
        /// Initializes all registered systems, creates the global entity, and performs the first
        /// entity submission. Must be called exactly once after construction and before <see cref="Tick"/>.
        /// </summary>
        public void Initialize()
        {
            TrecsAssert.That(!_isDisposed);
            TrecsAssert.That(!_hasInitialized);
            _hasInitialized = true;

            _entityInputQueue.Accessor = CreateAccessor(
                AccessorRole.Unrestricted,
                "EntityInputQueue"
            );

            _systemRunner.SetEventsManager(_eventsManager);

            _entityInputQueue.SetEventsManager(_eventsManager);

            _systemAddLocked = true;
            InitializeSystemAccessors(); // This has to happen before LoadSystems
            _accessorRegistry.Close();

            var loadInfo = _systemLoader.LoadSystems(this, _systems);

            _systemEnableState.Initialize(loadInfo.Systems.Count);
            _systemRunner.JobScheduler.Data.EnableBits = _systemEnableState.Bits;

            using (TrecsProfiling.Start("SystemRunner.Initialize"))
            {
                _systemRunner.Initialize(this, loadInfo, _systemEnableState);
            }

            _interpolatedPreviousSaverManager.Initialize(this);

            using (TrecsProfiling.Start("WarmupGroups"))
            {
                WarmupGroups();
            }

            using (TrecsProfiling.Start("ScheduleBuildGlobalEntity"))
            {
                ScheduleBuildGlobalEntity();
            }

            using (TrecsProfiling.Start("SubmitGlobalEntity"))
            {
                _entitySubmitter.Submit();
            }

            CallSystemReadyHooks(loadInfo);

            _initializeCompleted = true;

            // Register only after Initialize completes so editor-tool listeners
            // (TrecsEntitiesWindow et al.) never see a partially-built world.
            // Per-group component dictionaries are materialized lazily on
            // first entity creation, but CountEntitiesInGroup and similar
            // queries already handle the empty-group case.
            WorldRegistry.Register(this);
        }

        /// <summary>
        /// Advances the simulation by one frame. Runs input systems, fixed-update systems
        /// (potentially multiple times to catch up), and variable-update systems. Blob-cache
        /// eviction is driven inline on the alloc / handle-dispose hot path
        /// (see <see cref="BlobCache"/>) and does not require a per-frame tick.
        /// </summary>
        public void Tick()
        {
            TrecsAssert.That(!_isDisposed);
            using (TrecsProfiling.Start("SystemRunner.Tick"))
            {
                _systemRunner.Tick();
            }

            DrainAccessLog();
        }

        /// <summary>
        /// Sets how much main-thread time systems may take before the runner starts the jobs
        /// they scheduled, in seconds. Scheduled jobs wait for a kick, for a main-thread wait
        /// on a job, or for the end of the system group. The runner kicks after the first
        /// system that ends this long after the last kick. Zero kicks after every system. A
        /// negative value turns the interval off: jobs then start at
        /// <see cref="WorldAccessor.KickJobs"/> calls only, besides the waits and the group
        /// ends. Defaults to <see cref="WorldSettings.DefaultJobKickInterval"/>.
        /// </summary>
        public void SetJobKickInterval(float seconds)
        {
            TrecsAssert.That(!_isDisposed);
            _systemRunner.SetJobKickInterval(seconds);
        }

        /// <summary>
        /// Runs late-variable-update systems. Call after <see cref="Tick"/> each rendered frame.
        /// </summary>
        public void LateTick()
        {
            TrecsAssert.That(!_isDisposed);
            using (TrecsProfiling.Start("SystemRunner.LateTick"))
            {
                _systemRunner.LateTick();
            }

            DrainAccessLog();
        }

        internal int ClaimAccessorIdInternal()
        {
            var id = _accessorIdCounter;
            _accessorIdCounter += 1;
            return id;
        }

        /// <summary>
        /// Creates a standalone <see cref="SystemWorld"/> with the given <see cref="AccessorRole"/>.
        /// The role controls component read/write rules, structural-change rules, and heap-allocation
        /// rules — see <see cref="AccessorRole"/> for the full matrix. Pick <see cref="AccessorRole.Unrestricted"/>
        /// only for non-system code (lifecycle hooks, debug tooling, event callbacks, networking,
        /// scripting bridges); runtime gameplay code that runs as part of system execution should
        /// declare a real role so rule violations surface loudly. Manually-created accessors never
        /// gain input-system permissions — input-queue access is only granted to system-owned
        /// accessors created from a system declared with <c>[ExecuteIn(SystemPhase.Input)]</c>.
        /// </summary>
        public SystemWorld CreateAccessor(
            AccessorRole role,
            string debugName = null,
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0,
#endif
            [CallerMemberName] string callerMember = ""
        )
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS || UNITY_DOTS_DEBUG
            debugName ??= Path.GetFileNameWithoutExtension(callerFile) + "." + callerMember;
#else
            debugName ??= callerMember;
            string callerFile = string.Empty;
            int callerLine = 0;
#endif
            return CreateAccessorImpl(
                    role: role,
                    isInput: false,
                    debugName: debugName,
                    createdAtFile: callerFile,
                    createdAtLine: callerLine
                )
                .AsSystemWorld();
        }

        /// <summary>
        /// Framework-internal: creates a <see cref="WorldAccessor"/> for an
        /// <see cref="ISystem"/> by reflecting on the system type's
        /// <see cref="ExecuteInAttribute"/>. End-user code should not call this —
        /// systems get their accessor automatically from
        /// <see cref="Initialize"/>; non-system code should use
        /// <see cref="CreateAccessor(AccessorRole, string, string, int, string)"/>
        /// with an explicit role.
        /// </summary>
        internal WorldAccessor CreateAccessorForSystem(Type systemType)
        {
            var debugName = systemType.GetPrettyName();

            var executeInAttribute = (ExecuteInAttribute)
                systemType.GetCustomAttributes(typeof(ExecuteInAttribute), true).SingleOrDefault();

            var phase = executeInAttribute?.Phase ?? SystemPhase.Fixed;

            // System-owned accessors take their identity from the system
            // type — no source-line origin to capture.
            return CreateAccessorImpl(
                role: phase.ToAccessorRole(),
                isInput: phase == SystemPhase.Input,
                debugName: debugName,
                createdAtFile: string.Empty,
                createdAtLine: 0
            );
        }

        internal WorldAccessor CreateAccessorImpl(
            AccessorRole role,
            bool isInput,
            string debugName,
            string createdAtFile,
            int createdAtLine
        )
        {
            TrecsAssert.IsNotNull(debugName);

            var accessor = new WorldAccessor(
                ClaimAccessorIdInternal(),
                this,
                systemRunnerInfo: _systemRunner,
                systemEnableState: _systemEnableState,
                heapAllocator: _heapAllocator,
                structuralOps: _structuralOps,
                entitiesDb: _querier,
                worldInfo: _worldInfo,
                eventsManager: _eventsManager,
                entityInputQueue: _entityInputQueue,
                role: role,
                isInput: isInput,
                debugName: debugName,
                createdAtFile: createdAtFile,
                createdAtLine: createdAtLine
            );

            _accessorRegistry.RegisterById(accessor);

            if (_accessRecorder != null)
            {
                accessor.AccessRecorder = _accessRecorder;
            }

            return accessor;
        }

        /// <summary>
        /// Installs (or removes, if <c>null</c>) an
        /// <see cref="IAccessRecorder"/> that the world hands to every
        /// accessor — current and future. Intended for editor / debug tooling
        /// that wants per-system read/write and add/remove/move maps. Pass
        /// <c>null</c> to detach.
        /// </summary>
        public void SetAccessRecorder(IAccessRecorder recorder)
        {
            _accessRecorder = recorder;
            _accessLogDrained = 0;
            DrainAccessLog();
            foreach (var kvp in _accessorRegistry.AccessorsById)
            {
                kvp.Value.AccessRecorder = recorder;
            }
            _entitySubmitter.SetAccessRecorder(recorder);
        }

        // Component access by main-thread code and jobs, in C# and Burst, from the scheduler's
        // log. Structural changes reach the recorder directly.
        void DrainAccessLog()
        {
            if (_accessRecorder == null)
            {
                return;
            }

            var scheduler = _systemRunner.JobScheduler;
            ref var log = ref scheduler.Data.AccessLog;
            for (; _accessLogDrained < log.Length; _accessLogDrained++)
            {
                var access = log[_accessLogDrained];
                _accessRecorder.OnComponentAccess(
                    scheduler.GetWorld(access.World).DebugName,
                    access.Group,
                    access.Component,
                    isReadOnly: access.IsWrite == 0
                );
            }
        }
    }
}

namespace Trecs.Internal
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class WorldExtensions
    {
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static SystemRunner GetSystemRunner(this World world)
        {
            return world.SystemRunner;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntitySubmitter GetEntitySubmitter(this World world)
        {
            return world.EntitySubmitter;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityQuerier GetEntityQuerier(this World world)
        {
            return world.EntityQuerier;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EventsManager GetEventsManager(this World world)
        {
            return world.EventsManager;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static EntityInputQueue GetEntityInputQueue(this World world)
        {
            return world.EntityInputQueue;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static UniqueHeap GetUniqueHeap(this World world)
        {
            return world.UniqueHeap;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static SharedHeap GetSharedHeap(this World world)
        {
            return world.SharedHeap;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static NativeSharedHeap GetNativeSharedHeap(this World world)
        {
            return world.NativeSharedHeap;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static InputNativeUniqueHeap GetInputNativeUniqueHeap(this World world)
        {
            return world.InputNativeUniqueHeap;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        internal static NativeHeap GetNativeUniqueChunkStore(this World world)
        {
            return world.NativeUniqueChunkStore;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static WorldAccessor GetAccessorById(this World world, int id)
        {
            return world.GetAccessorById(id);
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Dictionary<ISystem, WorldAccessor> GetExecuteAccessors(this World world)
        {
            return world.ExecuteAccessors;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ReadOnlyIterableDictionary<int, WorldAccessor> GetAccessorsById(
            this World world
        )
        {
            return world.AccessorsById;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static ComponentStore GetComponentStore(this World world)
        {
            return world.ComponentStore;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static SetStore GetSetStore(this World world)
        {
            return world.SetStore;
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static WorldAccessor CreateAccessorExplicit(
            this World world,
            AccessorRole role,
            bool isInput,
            string debugName,
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0
        )
        {
            // Required role + isInput arguments (no defaults) so framework-internal
            // callers — Lua system bridges, custom system loaders — have to declare
            // exactly what they're constructing. isInput should be true iff the
            // owning system is in SystemPhase.Input.
            return world.CreateAccessorImpl(
                role: role,
                isInput: isInput,
                debugName: debugName,
                createdAtFile: callerFile,
                createdAtLine: callerLine
            );
        }
    }
}
