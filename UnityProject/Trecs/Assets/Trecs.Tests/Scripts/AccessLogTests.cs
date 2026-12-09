using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Trecs.Tests
{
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
    }
}
