using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Trecs.Internal
{
    /// <summary>A type of job or entity callback, as its plans need it.</summary>
    internal struct JobTypeInfo
    {
        // Zero: an entity callback, which the world runs instead of scheduling.
        public IntPtr ReflectionData;

        // Into NativeJobTypes.Fields.
        public RangeInt Fields;

        // Of the job's own attributes. Empty: it iterates what the schedule call passes, or nothing.
        public QueryTerms OwnQuery;

        public FixedString128Bytes Name;
        public TrecsProfilerMarker WaitMarker;

        // BurstRuntime.GetHashCode64 of the type.
        public long TypeHash;
    }

    /// <summary>One field that a plan fills, as source-generated code names it.</summary>
    internal struct JobFieldSpec
    {
        public JobFieldKind Kind;
        public int Offset;
        public int StaticSafetyId;

        // Of a field with a column or a lookup.
        public TypeId Component;

        // Of the field itself.
        public TagSet Tags;

        // Among the tag parameters of the schedule call. -1: none.
        public int TagParameter;
    }

    /// <summary>
    /// The registered job types, by index, for Burst code to plan one by. C# fills it at load.
    /// Outlives a domain reload: <see cref="JobType"/> clears it.
    /// </summary>
    internal struct NativeJobTypes
    {
        // [0]: not registered.
        public UnsafeList<JobTypeInfo> Types;
        public UnsafeList<JobFieldSpec> Fields;

        static readonly SharedStatic<NativeJobTypes> _shared =
            SharedStatic<NativeJobTypes>.GetOrCreate<NativeJobTypes, Key>();

        public static ref NativeJobTypes Shared => ref _shared.Data;

        public readonly ref JobTypeInfo Get(int index)
        {
            CheckRegistered(index);
            return ref Types.ElementAt(index);
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckRegistered(int index)
        {
            if (index <= 0)
                throw new InvalidOperationException(
                    "Burst code schedules a job of a generic type that Unity does not know at load. Add [assembly: RegisterGenericJobType(typeof(TheJob<TheArgument>))]."
                );
        }

        struct Key { }
    }

    internal static class JobType
    {
        // By index: the run of an entity callback, null for a job.
        [NoAutoStaticsCleanup]
        static readonly List<EntityCallbackRun> _runs = new() { null };

        static JobType()
        {
            ref var types = ref NativeJobTypes.Shared;
            if (!types.Types.IsCreated)
            {
                types.Types = new(256, Allocator.Persistent);
                types.Fields = new(2048, Allocator.Persistent);
            }

            types.Types.Clear();
            types.Fields.Clear();
            types.Types.Add(default);
        }

        public static EntityCallbackRun GetRun(int index) => _runs[index];

        /// <param name="reflectionData">Zero: an entity callback, which <paramref name="run"/> runs.</param>
        public static int Add(
            Type type,
            Action<JobPlanBuilder> addFields,
            IntPtr reflectionData,
            EntityCallbackRun run
        )
        {
            ref var types = ref NativeJobTypes.Shared;
            var plan = new JobPlanBuilder();
            addFields(plan);
            var info = new JobTypeInfo
            {
                ReflectionData = reflectionData,
                Fields = new RangeInt(types.Fields.Length, plan.Fields.Count),
                OwnQuery = plan.OwnQuery,
                WaitMarker = new TrecsProfilerMarker("Wait: " + type.Name),
                TypeHash = BurstRuntime.GetHashCode64(type),
            };
            info.Name.CopyFromTruncated(type.Name);
            foreach (var field in plan.Fields)
            {
                types.Fields.Add(field);
            }

            types.Types.Add(info);
            _runs.Add(run);
            return types.Types.Length - 1;
        }
    }

    internal static class JobType<TJob>
        where TJob : struct, IPlannedFields
    {
        // Outlives a domain reload, and then names no type until the next registration.
        static readonly SharedStatic<int> _index = SharedStatic<int>.GetOrCreate<Key>();

        public static int Index
        {
            get
            {
                int index = _index.Data;
                CheckIndex(index);
                return index;
            }
        }

        public static bool IsRegistered => Registration.IsDone;

        public static void Register(IntPtr reflectionData) => Add(reflectionData, null);

        public static void RegisterCallback(EntityCallbackRun run) => Add(IntPtr.Zero, run);

        static void Add(IntPtr reflectionData, EntityCallbackRun run)
        {
            TrecsAssert.That(
                !Registration.IsDone,
                "Job type {0} is registered already",
                typeof(TJob)
            );
            Registration.IsDone = true;
            _index.Data = JobType.Add(typeof(TJob), AddFields, reflectionData, run);
        }

        // An index from before a domain reload names another type, or none, until this one
        // registers again.
        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        [System.Diagnostics.Conditional("UNITY_DOTS_DEBUG")]
        static void CheckIndex(int index)
        {
            ref var types = ref NativeJobTypes.Shared;
            if (
                !(
                    index == 0
                    || (
                        index < types.Types.Length
                        && types.Types[index].TypeHash == BurstRuntime.GetHashCode64<TJob>()
                    )
                )
            )
                throw new InvalidOperationException(
                    "Burst code schedules a job of a generic type that Unity does not know at load. Add [assembly: RegisterGenericJobType(typeof(TheJob<TheArgument>))]."
                );
        }

        static void AddFields(JobPlanBuilder plan)
        {
            TJob job = default;
            job.AddFields(plan);
        }

        struct Key { }

        // Apart from the index: Burst reads every static field of a class it reads one of.
        static class Registration
        {
            [NoAutoStaticsCleanup]
            public static bool IsDone;
        }
    }
}
