using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Scripting.LifecycleManagement;

namespace Trecs.Internal
{
    /// <summary>The types of job that have plans, by index, for Burst code to name one by.</summary>
    [NoAutoStaticsCleanup]
    internal sealed class JobType
    {
        // 0: not registered.
        static readonly List<JobType> _all = new() { null };

        public readonly string Name;

        // Null: a job.
        public readonly EntityCallbackRun Run;

        readonly Action<JobPlanBuilder> _addFields;
        readonly Func<IntPtr> _getReflectionData;

        JobType(
            string name,
            Action<JobPlanBuilder> addFields,
            Func<IntPtr> getReflectionData,
            EntityCallbackRun run
        )
        {
            Name = name;
            _addFields = addFields;
            _getReflectionData = getReflectionData;
            Run = run;
        }

        public bool IsCallback => Run != null;

        public IntPtr ReflectionData => _getReflectionData();

        public static JobType Get(int index)
        {
            TrecsAssert.That(
                index > 0,
                "Burst code schedules a job of a generic type that Unity does not know at load. Add [assembly: RegisterGenericJobType(typeof(TheJob<TheArgument>))]."
            );
            return _all[index];
        }

        /// <param name="run">Null: a job, which <paramref name="getReflectionData"/> schedules.</param>
        public static int Add(
            string name,
            Action<JobPlanBuilder> addFields,
            Func<IntPtr> getReflectionData,
            EntityCallbackRun run = null
        )
        {
            _all.Add(new JobType(name, addFields, getReflectionData, run));
            return _all.Count - 1;
        }

        public void AddFields(JobPlanBuilder plan) => _addFields(plan);
    }

    internal static class JobType<TJob>
        where TJob : struct, IPlannedFields
    {
        // Outlives a domain reload, and then names no type until the next registration.
        static readonly SharedStatic<int> _index = SharedStatic<int>.GetOrCreate<Key>();

        public static int Index => _index.Data;

        public static bool IsRegistered => Registration.IsDone;

        public static void Register(Func<IntPtr> getReflectionData)
        {
            TrecsAssert.That(
                !Registration.IsDone,
                "Job type {0} is registered already",
                typeof(TJob)
            );
            Registration.IsDone = true;
            _index.Data = JobType.Add(typeof(TJob).Name, AddFields, getReflectionData);
        }

        public static void RegisterCallback(EntityCallbackRun run)
        {
            TrecsAssert.That(
                !Registration.IsDone,
                "Entity callback type {0} is registered already",
                typeof(TJob)
            );
            Registration.IsDone = true;
            _index.Data = JobType.Add(typeof(TJob).Name, AddFields, null, run);
        }

        public static void AddFields(JobPlanBuilder plan)
        {
            TJob job = default;
            job.AddFields(plan);
        }

        struct Key { }

        // Apart from the index: Burst reads every static field of a class it reads one of.
        static class Registration
        {
            public static bool IsDone;
        }
    }
}
