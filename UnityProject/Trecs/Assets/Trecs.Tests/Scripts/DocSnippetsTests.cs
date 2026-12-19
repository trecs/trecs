using System;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using NAssert = NUnit.Framework.Assert;

namespace Trecs.Tests
{
    namespace DocSnippets
    {
        public static class DocTags
        {
            public struct Unit : ITag { }

            public struct Target : ITag { }
        }

        [Unwrap]
        public partial struct DocPos : IEntityComponent
        {
            public float3 Value;
        }

        [Unwrap]
        public partial struct DocVel : IEntityComponent
        {
            public float3 Value;
        }

        public partial struct DocTarget : IEntityComponent
        {
            public EntityIndex Value;
        }

        public partial struct DocInventory : IEntityComponent
        {
            public TrecsDictionary<int, int> Counts;
        }

        public partial class DocUnitTemplate : ITemplate, ITagged<DocTags.Unit>
        {
            DocPos Position;
            DocVel Velocity;
            DocTarget Target = default;
        }

        public partial class DocTargetTemplate : ITemplate, ITagged<DocTags.Target>
        {
            DocPos Position;
            DocVel Velocity;
        }

        public struct DocLevelBlob
        {
            public int Seed;
            public BlobPtr<float3> SpawnPoint;
            public BlobArray<float> Heights;
        }

        [BurstCompile]
        public partial struct DocBufferWriteJob
        {
            [FromWorld(typeof(DocTags.Unit))]
            public ComponentBufferRead<DocPos> Positions;

            [FromWorld(typeof(DocTags.Unit))]
            [NativeDisableParallelForRestriction]
            public ComponentBufferWrite<DocVel> Velocities;

            public void Execute(int index)
            {
                Velocities[index] = new DocVel(Positions[index].Value);
            }
        }

        [BurstCompile]
        public partial struct DocFlexibleTagJob
        {
            [FromWorld]
            [NativeDisableParallelForRestriction]
            public ComponentBufferWrite<DocPos> Positions;

            public void Execute(int index)
            {
                Positions[index].Value.y += 1f;
            }
        }

        [BurstCompile]
        public partial struct DocComponentScopedLookupJob
        {
            [FromWorld(MatchByComponents = true)]
            public ComponentLookupRead<DocPos> Positions;

            [FromWorld(MatchByComponents = true)]
            [NativeDisableParallelForRestriction]
            public ComponentLookupWrite<DocVel> Velocities;

            [ForEachEntity(typeof(DocTags.Unit))]
            public void Execute(in DocTarget target)
            {
                if (!target.Value.IsNull && Positions.Exists(target.Value))
                {
                    ref readonly var targetPos = ref Positions[target.Value];
                    Velocities[target.Value] = new DocVel(targetPos.Value);
                }
            }
        }

        [RunInBurst]
        public partial struct DocGlobalIndexSystem : ISystem
        {
            [ForEachEntity(typeof(DocTags.Unit))]
            [WrapAsJob]
            static void StampGlobalIndex(ref DocPos pos, [GlobalIndex] int globalIndex)
            {
                pos.Value.x = globalIndex;
            }

            public void Execute() => StampGlobalIndex();
        }

        public struct DocExternalJob : IJob
        {
            public void Execute() { }
        }
    }

    [TestFixture]
    public class DocSnippetsTests
    {
        [Test]
        public void AdvancedJobs_BufferWrite_FlexibleTag_Lookup_Run_And_ExternalTracking()
        {
            var world = new WorldBuilder()
                .AddTemplate(DocSnippets.DocUnitTemplate.Template)
                .AddTemplate(DocSnippets.DocTargetTemplate.Template)
                .BuildAndInitialize();

            try
            {
                world.SetJobKickInterval(0.001f);
                var accessor = world.CreateAccessor(AccessorRole.Fixed);

                var targetHandle = accessor
                    .AddEntity<DocSnippets.DocTags.Target>()
                    .Set(new DocSnippets.DocPos(new float3(10, 0, 0)))
                    .Set(new DocSnippets.DocVel(new float3(1, 0, 0)))
                    .Handle;

                accessor.Submit();
                var targetIndex = targetHandle.ToIndex(accessor);

                accessor
                    .AddEntity<DocSnippets.DocTags.Unit>()
                    .Set(new DocSnippets.DocPos(float3.zero))
                    .Set(new DocSnippets.DocVel(float3.zero))
                    .Set(new DocSnippets.DocTarget { Value = targetIndex });

                accessor.Submit();

                new DocSnippets.DocBufferWriteJob().ScheduleParallel(accessor, 1);
                new DocSnippets.DocFlexibleTagJob().ScheduleParallel(
                    accessor,
                    1,
                    TagSet<DocSnippets.DocTags.Unit>.Value
                );
                new DocSnippets.DocComponentScopedLookupJob().Run(accessor);
                accessor.KickJobs();

                var extHandle = new DocSnippets.DocExternalJob().Schedule();
                accessor
                    .TrackExternalJob(extHandle)
                    .Reads<DocSnippets.DocPos>(TagSet<DocSnippets.DocTags.Unit>.Value);
                extHandle.Complete();
            }
            finally
            {
                world.Dispose();
            }
        }

        [Test]
        public void BlobBuilder_WithBlobPtrAndBlobArray_BuildsAndReads()
        {
            var world = new WorldBuilder().BuildAndInitialize();
            try
            {
                var accessor = world.CreateAccessor(AccessorRole.Fixed);
                var blobId = BlobIdGenerator.FromKey(42);

                using var builder = new BlobBuilder(Allocator.Temp);
                ref var root = ref builder.ConstructRoot<DocSnippets.DocLevelBlob>();
                root.Seed = 42;
                ref var spawn = ref builder.Allocate(in root.SpawnPoint);
                spawn = new float3(1, 2, 3);
                var heights = builder.Allocate(in root.Heights, 3);
                heights[0] = 0.5f;
                heights[1] = 1.5f;
                heights[2] = 2.5f;

                var blobRef = builder.Build<DocSnippets.DocLevelBlob>(accessor, blobId);
                ref readonly var data = ref blobRef.Read(accessor).Value;

                NAssert.AreEqual(42, data.Seed);
                NAssert.AreEqual(new float3(1, 2, 3), data.SpawnPoint.Value);
                NAssert.AreEqual(1.5f, data.Heights[1]);

                blobRef.Dispose(accessor);
            }
            finally
            {
                world.Dispose();
            }
        }

        [Test]
        public void TrecsDictionary_And_GlobalIndexWrapAsJob_Work()
        {
            using var env = EcsTestHelper.CreateEnvironment(
                settings: null,
                configure: builder => builder.AddSystem(new DocSnippets.DocGlobalIndexSystem()),
                globalsTemplate: null,
                DocSnippets.DocUnitTemplate.Template
            );

            var accessor = env.Accessor;
            var dict = TrecsDictionary.Alloc<int, int>(accessor);
            var write = dict.Write(accessor);
            write.Add(42, 100);
            write.Set(42, 300);
            NAssert.AreEqual(300, dict.Read(accessor)[42]);
            dict.Dispose(accessor);

            var handle = accessor
                .AddEntity<DocSnippets.DocTags.Unit>()
                .Set(new DocSnippets.DocPos(new float3(99, 4, 5)))
                .Set(new DocSnippets.DocVel(float3.zero))
                .Handle;
            accessor.Submit();
            env.StepFixedFrames(1);

            NAssert.AreEqual(0f, handle.Component<DocSnippets.DocPos>(accessor).Read.Value.x);
        }
    }
}
