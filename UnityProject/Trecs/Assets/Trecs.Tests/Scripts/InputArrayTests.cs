using System.Collections.Generic;
using NUnit.Framework;
using Trecs.Internal;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    partial struct TestInputArray : IEntityComponent
    {
        public TrecsArray<int> Items;
    }

    public partial class InputArrayGlobals : ITemplate, IExtends<TrecsTemplates.Globals>
    {
        [Input(MissingInputBehavior.Reset)]
        TestInputArray Input = default;

        TestGlobalInt Sum = default;
    }

    // Sends 1, 2, 3 for the first step only.
    [ExecuteIn(SystemPhase.Input)]
    partial class InputArrayPushSystem : ISystem
    {
        bool _isSent;

        public void Execute()
        {
            if (_isSent)
                return;

            _isSent = true;
            World.AddInput(
                World.GlobalEntityHandle,
                new TestInputArray
                {
                    Items = TrecsArray.AllocInput<int>(World, new List<int> { 1, 2, 3 }),
                }
            );
        }
    }

    // Each step adds 100 × length + the sum of the items.
    [RunInBurst]
    partial struct InputArrayReadSystem : ISystem
    {
        public void Execute()
        {
            var items = World.GlobalComponent<TestInputArray>().Read.Items.Read(World);
            int sum = 0;
            foreach (var item in items)
                sum += item;
            World.GlobalComponent<TestGlobalInt>().Write.Value += 100 * items.Length + sum;
        }
    }

    [TestFixture]
    public class InputArrayTests
    {
        [Test]
        public void InputArray_ReadInBurst_ResetsToEmpty_AndIsTrimmed()
        {
            using var env = EcsTestHelper.CreateEnvironment(
                new WorldSettings(),
                builder =>
                    builder
                        .AddSystem(new InputArrayPushSystem())
                        .AddSystem(new InputArrayReadSystem()),
                globalsTemplate: InputArrayGlobals.Template
            );

            env.StepFixedFrames(3);

            NAssert.AreEqual(306, env.Accessor.GlobalComponent<TestGlobalInt>().Read.Value);
            NAssert.AreEqual(0, env.World.GetInputNativeUniqueHeap().NumLiveAllocations);
        }

        [Test]
        public void AddInput_PersistentHandleFromUnrestricted_Throws()
        {
            using var env = EcsTestHelper.CreateEnvironment(
                new WorldSettings(),
                builder => { },
                globalsTemplate: InputArrayGlobals.Template
            );

            var persistent = TrecsArray.Alloc<int>(env.Accessor, 2);
            try
            {
                NAssert.Throws<System.InvalidOperationException>(() =>
                    env.Accessor.AddInput(
                        env.Accessor.GlobalEntityHandle,
                        new TestInputArray { Items = persistent }
                    )
                );
            }
            finally
            {
                persistent.Dispose(env.Accessor);
            }
        }

        [Test]
        public void InputArray_ReadViaNativeHeapResolver_Throws()
        {
            using var env = EcsTestHelper.CreateEnvironment(
                new WorldSettings(),
                builder => { },
                globalsTemplate: InputArrayGlobals.Template
            );

            var input = TrecsArray.AllocInput<int>(env.Accessor, new List<int> { 1, 2 });
            NAssert.Throws<System.InvalidOperationException>(() =>
                input.Read(env.Accessor.NativeHeapResolver)
            );
        }
    }
}
