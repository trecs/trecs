using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using AOT;
using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Scripting.LifecycleManagement;

namespace Trecs.Internal
{
    internal enum SchedulerCallKind
    {
        MakePlan,
        MakeQuery,
        FindGlobalColumn,
        Fail,
    }

    internal struct SchedulerCall
    {
        public SchedulerCallKind Kind;
        public JobPlanKey Plan;
        public QueryKey Query;
        public GlobalColumnKey GlobalColumn;
        public JobPlanError Error;
        public int NameId;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int SchedulerCallback(IntPtr calls, IntPtr call);

    /// <summary>
    /// What Burst code of the scheduler asks of C#: to make what it meets for the first time, and
    /// to keep what failed. An answer below 0 says that the call failed.
    /// </summary>
    internal readonly unsafe struct NativeSchedulerCalls
    {
        readonly IntPtr _calls;
        readonly FunctionPointer<SchedulerCallback> _callback;

        public NativeSchedulerCalls(IntPtr calls, FunctionPointer<SchedulerCallback> callback)
        {
            _calls = calls;
            _callback = callback;
        }

        public int MakePlan(in JobPlanKey key) =>
            Call(new SchedulerCall { Kind = SchedulerCallKind.MakePlan, Plan = key });

        public int MakeQuery(in QueryKey key) =>
            Call(new SchedulerCall { Kind = SchedulerCallKind.MakeQuery, Query = key });

        public int FindGlobalColumn(in GlobalColumnKey key) =>
            Call(
                new SchedulerCall { Kind = SchedulerCallKind.FindGlobalColumn, GlobalColumn = key }
            );

        public void Fail(JobPlanError error, in JobPlan plan) =>
            Call(
                new SchedulerCall
                {
                    Kind = SchedulerCallKind.Fail,
                    Error = error,
                    NameId = plan.NameId,
                }
            );

        public WorldAccessor GetWorld(int index) => Get(_calls).GetWorld(index);

        public void ThrowFailure() => Get(_calls).ThrowFailure();

        public static SchedulerCalls Get(IntPtr calls) =>
            (SchedulerCalls)GCHandle.FromIntPtr(calls).Target;

        int Call(SchedulerCall call) => _callback.Invoke(_calls, (IntPtr)(&call));
    }

    /// <summary>The C# side of <see cref="NativeSchedulerCalls"/>.</summary>
    [NoAutoStaticsCleanup]
    internal sealed class SchedulerCalls : IDisposable
    {
        // Kept, since native code calls it.
        static readonly SchedulerCallback _callback = OnCall;

        readonly RuntimeJobScheduler _scheduler;
        readonly List<WorldAccessor> _worlds = new();
        GCHandle _handle;
        ExceptionDispatchInfo _failure;

        public SchedulerCalls(RuntimeJobScheduler scheduler)
        {
            _scheduler = scheduler;
            _handle = GCHandle.Alloc(this);
        }

        public void Dispose() => _handle.Free();

        public NativeSchedulerCalls ToNative() =>
            new(
                GCHandle.ToIntPtr(_handle),
                new FunctionPointer<SchedulerCallback>(
                    Marshal.GetFunctionPointerForDelegate(_callback)
                )
            );

        /// <returns>Its index among the worlds of the scheduler.</returns>
        public int AddWorld(WorldAccessor world)
        {
            _worlds.Add(world);
            _scheduler.Data.Worlds.Add(world.ToNative());
            return _worlds.Count - 1;
        }

        public WorldAccessor GetWorld(int index) => _worlds[index];

        public void ThrowFailure()
        {
            var failure = _failure;
            _failure = null;
            _scheduler.Data.HasFailed = false;
            failure.Throw();
        }

        [MonoPInvokeCallback(typeof(SchedulerCallback))]
        static unsafe int OnCall(IntPtr calls, IntPtr call)
        {
            var target = NativeSchedulerCalls.Get(calls);
            try
            {
                return target.Answer(UnsafeUtility.AsRef<SchedulerCall>((void*)call));
            }
            catch (Exception e)
            {
                // The first one: later ones can be consequences.
                target._failure ??= ExceptionDispatchInfo.Capture(e);
                target._scheduler.Data.HasFailed = true;
                return -1;
            }
        }

        int Answer(in SchedulerCall call)
        {
            switch (call.Kind)
            {
                case SchedulerCallKind.MakePlan:
                    return MakePlan(call.Plan);
                case SchedulerCallKind.MakeQuery:
                    return _scheduler.Data.AddQuery(
                        call.Query.Terms.ToBuilder(_worlds[call.Query.World]).Groups()
                    );
                case SchedulerCallKind.FindGlobalColumn:
                    return _worlds[call.GlobalColumn.World]
                        .GetGlobalColumn(
                            call.GlobalColumn.Component,
                            call.GlobalColumn.IsWrite != 0
                        );
                default:
                    Throw(call.Error, _scheduler.GetName(call.NameId));
                    return 0;
            }
        }

        int MakePlan(in JobPlanKey key)
        {
            var type = JobType.Get(key.JobType);
            var builder = new JobPlanBuilder(_worlds[key.World], type.Name, key.Query, key.Tags);
            type.AddFields(builder);
            return builder.Build(type.ReflectionData);
        }

        static void Throw(JobPlanError error, string name)
        {
            TrecsAssert.That(
                error != JobPlanError.MissingComponent,
                "Job {0}: a group that its query matches lacks a component that it iterates. Add .WithComponents<T>() to the query, narrow it via tags, or set MatchByComponents = true on the iteration attribute.",
                name
            );
            TrecsAssert.That(
                error != JobPlanError.NotSingle,
                "Job {0}: a [FromSingleEntity] or [FromGlobalEntity] field matches no entity, or more than one",
                name
            );
        }
    }
}
