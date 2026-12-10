using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Trecs.Internal;
using Unity.Burst;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.TestTools;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    public struct AccessLogSharedTag : ITag { }

    public struct AccessLogNormalTag : ITag { }

    public struct AccessLogVuoTag : ITag { }

    [BurstCompile]
    partial struct AccessLogSingleReadJob : IJob
    {
        [FromSingleEntity(Tag = typeof(AccessLogSharedTag))]
        ComponentRead<TestInt> _single;

        public void Execute()
        {
            _ = _single.Value.Value;
        }
    }

    [BurstCompile]
    partial struct AccessLogWriteJob
    {
        [ForEachEntity(typeof(TestAlpha))]
        public void Execute(ref TestInt value)
        {
            value.Value += 1;
        }
    }

    [BurstCompile]
    partial struct AccessLogReadJob
    {
        [ForEachEntity(typeof(TestAlpha))]
        public void Execute(in TestInt value)
        {
            _ = value.Value;
        }
    }

    [TestFixture]
    public class AccessLogTests
    {
        sealed class Recorder : IAccessRecorder
        {
            public readonly List<(string, GroupIndex, TypeId, bool)> Accesses = new();

            public void OnComponentAccess(
                string systemName,
                GroupIndex group,
                TypeId componentType,
                bool isReadOnly
            ) => Accesses.Add((systemName, group, componentType, isReadOnly));

            public void OnEntityAdded(string systemName, GroupIndex group) { }

            public void OnEntityRemoved(string systemName, GroupIndex group) { }

            public void OnEntityMoved(
                string systemName,
                GroupIndex fromGroup,
                GroupIndex toGroup
            ) { }
        }

        [Test]
        public void ComponentAccess_BeforeTheRecorderIsSet_ReachesIt()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;
            a.AddEntity(TestTags.Alpha).Set(new TestInt { Value = 1 }).AssertComplete();
            a.Submit();
            var group = a.WorldInfo.GetSingleGroupWithTags(TestTags.Alpha);
            a.Component<TestInt>(new EntityIndex(0, group)).Write.Value = 2;

            var recorder = new Recorder();
            env.World.SetAccessRecorder(recorder);

            CollectionAssert.Contains(
                recorder.Accesses,
                (a.DebugName, group, TypeId<TestInt>.Value, false)
            );
        }

        [Test]
        public void LeakedList_ReportsAccessorAndFile()
        {
            var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;
            TrecsList.Alloc<int>(a);

            LogAssert.Expect(LogType.Warning, new Regex("undisposed allocation"));
            LogAssert.Expect(
                LogType.Warning,
                new Regex(
                    $@"TrecsList<.*> by {Regex.Escape(a.DebugName)} at .*AccessLogTests\.cs:\d+"
                )
            );
            env.Dispose();
        }

        [Test]
        public void SingleRead_ChecksAndLogsOnlyResolvedGroup()
        {
            var normalTemplate = new Template(
                debugName: "AccessLogNormalTemplate",
                localBaseTemplates: Array.Empty<Template>(),
                partitions: Array.Empty<TagSet>(),
                localComponentDeclarations: new IComponentDeclaration[]
                {
                    new ComponentDeclaration<TestInt>(
                        null,
                        null,
                        null,
                        null,
                        null,
                        default(TestInt)
                    ),
                },
                localTags: new Tag[]
                {
                    Tag<AccessLogSharedTag>.Value,
                    Tag<AccessLogNormalTag>.Value,
                }
            );
            var vuoTemplate = new Template(
                debugName: "AccessLogVuoTemplate",
                localBaseTemplates: Array.Empty<Template>(),
                partitions: Array.Empty<TagSet>(),
                localComponentDeclarations: new IComponentDeclaration[]
                {
                    new ComponentDeclaration<TestInt>(
                        null,
                        null,
                        null,
                        null,
                        null,
                        default(TestInt)
                    ),
                },
                localTags: new Tag[] { Tag<AccessLogSharedTag>.Value, Tag<AccessLogVuoTag>.Value },
                localVariableUpdateOnly: true
            );
            using var env = EcsTestHelper.CreateEnvironment(normalTemplate, vuoTemplate);
            var a = env.Accessor;
            var fixedAccessor = env.World.CreateAccessor(AccessorRole.Fixed, "FixedSingle");
            var normalGroup = a.WorldInfo.GetSingleGroupWithTags(TagSet<AccessLogNormalTag>.Value);
            var vuoGroup = a.WorldInfo.GetSingleGroupWithTags(TagSet<AccessLogVuoTag>.Value);

            a.AddEntity<AccessLogNormalTag>().Set(new TestInt { Value = 5 }).AssertComplete();
            a.Submit();

            var recorder = new Recorder();
            env.World.SetAccessRecorder(recorder);

            new AccessLogSingleReadJob().Schedule(fixedAccessor).Complete();
            env.World.GetSystemRunner().JobScheduler.CompleteAllOutstanding();
            env.World.SetAccessRecorder(recorder);

            CollectionAssert.Contains(
                recorder.Accesses,
                (fixedAccessor.DebugName, normalGroup, TypeId<TestInt>.Value, true)
            );
            CollectionAssert.DoesNotContain(
                recorder.Accesses,
                (fixedAccessor.DebugName, vuoGroup, TypeId<TestInt>.Value, true)
            );

            // Moving the sole entity to the VUO template must now reject Fixed-role access.
            a.RemoveEntitiesWithTags<AccessLogNormalTag>();
            a.AddEntity<AccessLogVuoTag>().Set(new TestInt { Value = 9 }).AssertComplete();
            a.Submit();

            NAssert.Throws<InvalidOperationException>(() =>
                new AccessLogSingleReadJob().Schedule(fixedAccessor).Complete()
            );
        }

        [Test]
        public void NonPlannedJobAccess_ReachesAccessRecorder()
        {
            using var env = EcsTestHelper.CreateEnvironment(TestTemplates.SimpleAlpha);
            var a = env.Accessor;
            a.AddEntity(TestTags.Alpha).Set(new TestInt { Value = 1 }).AssertComplete();
            a.Submit();
            var group = a.WorldInfo.GetSingleGroupWithTags(TestTags.Alpha);

            a.GetBufferReadForJob<TestInt>(group);
            a.GetNativeComponentWriteForJob<TestInt>(new EntityIndex(0, group));

            var recorder = new Recorder();
            env.World.SetAccessRecorder(recorder);

            CollectionAssert.Contains(
                recorder.Accesses,
                (a.DebugName, group, TypeId<TestInt>.Value, true)
            );
            CollectionAssert.Contains(
                recorder.Accesses,
                (a.DebugName, group, TypeId<TestInt>.Value, false)
            );
        }

        [Test]
        public void RunJob_ClearsTracker_NoSpuriousSyncPointWarning()
        {
            var settings = new WorldSettings { WarnOnJobSyncPoints = true };
            var builder = new WorldBuilder()
                .SetSettings(settings)
                .AddTemplate(TrecsTemplates.Globals.Template)
                .AddTemplate(TestTemplates.SimpleAlpha)
                .AddBlobStore(EcsTestHelper.CreateBlobStore());
            using var env = new TestEnvironment(builder.BuildAndInitialize());
            var a = env.Accessor;

            a.AddEntity(TestTags.Alpha).Set(new TestInt { Value = 1 }).AssertComplete();
            a.Submit();
            var entity = a.Query().WithTags(TestTags.Alpha).SingleIndex();

            new AccessLogWriteJob().ScheduleParallel(a);
            new AccessLogReadJob().Run(a);

            // Writer was already completed by Run(); main-thread read must not warn.
            NAssert.AreEqual(2, a.Component<TestInt>(entity).Read.Value);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void NullEntityIndex_DoesNotReadGlobalComponent()
        {
            using var env = EcsTestHelper.CreateEnvironment(
                new WorldSettings(),
                null,
                globalsTemplate: TestGlobalsTemplate.Template,
                TestTemplates.SimpleAlpha
            );
            var a = env.Accessor;
            a.GlobalComponent<TestGlobalInt>().Write.Value = 42;

            NAssert.AreEqual(42, a.GlobalComponent<TestGlobalInt>().Read.Value);
            NAssert.IsFalse(a.TryComponent<TestGlobalInt>(EntityIndex.Null, out _));
            NAssert.Throws<InvalidOperationException>(() =>
                _ = a.Component<TestGlobalInt>(EntityIndex.Null).Read
            );
        }
    }
}
