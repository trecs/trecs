using NUnit.Framework;
using Trecs.Internal;
using Unity.Burst;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests.PlayMode
{
    public struct StructSystemMarker : ITag { }

    public partial struct StructSystemValue : IEntityComponent
    {
        public int Value;
    }

    public partial class StructSystemEntity : ITemplate, ITagged<StructSystemMarker>
    {
        StructSystemValue StructSystemValue;
    }

    [RunInBurst]
    partial struct AddingStructSystem : ISystem
    {
        partial struct AddJob
        {
            public int Amount;

            [ForEachEntity(typeof(StructSystemMarker))]
            readonly void Execute(ref StructSystemValue value) => value.Value += Amount;
        }

        public void Execute()
        {
            new AddJob { Amount = World.Query().WithTags<StructSystemMarker>().Count() }.Run(World);
            new AddJob { Amount = 10 }.ScheduleParallel(World);
        }
    }

    // In the editor Burst compiles on demand, and C# runs where it fails. A build fails instead.
    [TestFixture]
    public class StructSystemPlayModeTests
    {
        [Test]
        public void Execute_InBurst_CountsRunsAndSchedules()
        {
            var world = new WorldBuilder().AddTemplate(StructSystemEntity.Template).Build();
            world.AddSystems(new ISystem[] { new AddingStructSystem() });
            world.Initialize();

            try
            {
                var accessor = world.CreateAccessor(AccessorRole.Unrestricted);
                accessor
                    .AddEntity<StructSystemMarker>()
                    .Set(new StructSystemValue { Value = 100 })
                    .AssertComplete();
                accessor.Submit();

                var runner = world.GetSystemRunner();
                runner.FixedIsPaused = true;
                runner.StepFixedFrame();
                world.Tick();
                world.LateTick();

                var group = accessor.WorldInfo.GetSingleGroupWithTags(
                    Tag<StructSystemMarker>.Value
                );
                NAssert.AreEqual(
                    111,
                    accessor.ComponentBuffer<StructSystemValue>(group).Read[0].Value
                );
            }
            finally
            {
                world.Dispose();
            }
        }
    }
}
