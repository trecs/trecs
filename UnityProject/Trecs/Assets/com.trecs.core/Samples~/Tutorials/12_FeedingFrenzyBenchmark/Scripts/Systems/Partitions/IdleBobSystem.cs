using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;

namespace Trecs.Samples.FeedingFrenzyBenchmark.Partitions
{
    [ExecuteAfter(typeof(IConsumingMeal))]
    [RunInBurst]
    public partial class IdleBobSystem : IIdleBob, ISystem
    {
        const float GoldenRatio = 1.61803f;

        readonly IdleBobSystemSettings _settings;

        public IdleBobSystem(IdleBobSystemSettings settings)
        {
            _settings = settings;
        }

        public void Execute()
        {
            ref readonly var config = ref World.GlobalComponent<FrenzyConfig>().Read;

            switch (config.IterationStyle)
            {
                case IterationStyle.ForEachMethodAspect:
                    RunForEachMethodAspect();
                    break;
                case IterationStyle.ForEachMethodComponents:
                    RunForEachMethodComponents();
                    break;
                case IterationStyle.AspectQuery:
                    RunAspectQuery();
                    break;
                case IterationStyle.QueryGroupSlices:
                    RunQueryGroupSlices();
                    break;
                case IterationStyle.RawComponentBuffersJob:
                    RunRawComponentBuffersJob();
                    break;
                case IterationStyle.ForEachMethodAspectJob:
                    RunForEachMethodAspectJob();
                    break;
                case IterationStyle.ForEachMethodComponentsJob:
                    RunForEachMethodComponentsJob();
                    break;
                case IterationStyle.WrapAsJobAspect:
                    RunWrapAsJobAspect(_settings);
                    break;
                case IterationStyle.WrapAsJobComponents:
                    RunWrapAsJobComponents(_settings);
                    break;
                default:
                    throw new NotImplementedException();
            }
        }

        [ForEachEntity(typeof(FrenzyTags.Fish), typeof(FrenzyTags.NotEating))]
        void RunForEachMethodAspect(in Fish fish)
        {
            float baseY = _settings.BobBaseY * fish.UniformScale;
            float phaseOffset = fish.EntityIndex.Index * GoldenRatio;
            fish.Position.y =
                baseY
                + _settings.BobAmplitude
                    * fish.UniformScale
                    * math.sin(_settings.BobFrequency * World.ElapsedTime + phaseOffset);
        }

        [ForEachEntity(typeof(FrenzyTags.Fish), typeof(FrenzyTags.NotEating))]
        void RunForEachMethodComponents(
            in UniformScale uniformScale,
            ref Position position,
            EntityHandle entityHandle
        )
        {
            float baseY = _settings.BobBaseY * uniformScale.Value;
            float phaseOffset = entityHandle.Id * GoldenRatio;
            position.Value.y =
                baseY
                + _settings.BobAmplitude
                    * uniformScale.Value
                    * math.sin(_settings.BobFrequency * World.ElapsedTime + phaseOffset);
        }

        [ForEachEntity(typeof(FrenzyTags.Fish), typeof(FrenzyTags.NotEating))]
        [WrapAsJob]
        static void RunWrapAsJobAspect(
            in Fish fish,
            in NativeWorldAccessor world,
            [PassThroughArgument] IdleBobSystemSettings settings
        )
        {
            float baseY = settings.BobBaseY * fish.UniformScale;
            float phaseOffset = fish.EntityIndex.Index * GoldenRatio;
            fish.Position.y =
                baseY
                + settings.BobAmplitude
                    * fish.UniformScale
                    * math.sin(settings.BobFrequency * world.ElapsedTime + phaseOffset);
        }

        [ForEachEntity(typeof(FrenzyTags.Fish), typeof(FrenzyTags.NotEating))]
        [WrapAsJob]
        static void RunWrapAsJobComponents(
            in UniformScale uniformScale,
            ref Position position,
            EntityHandle entityHandle,
            in NativeWorldAccessor world,
            [PassThroughArgument] IdleBobSystemSettings settings
        )
        {
            float baseY = settings.BobBaseY * uniformScale.Value;
            float phaseOffset = entityHandle.Id * GoldenRatio;
            position.Value.y =
                baseY
                + settings.BobAmplitude
                    * uniformScale.Value
                    * math.sin(settings.BobFrequency * world.ElapsedTime + phaseOffset);
        }

        void RunAspectQuery()
        {
            foreach (
                var fish in Fish.Query(World).WithTags<FrenzyTags.Fish, FrenzyTags.NotEating>()
            )
            {
                float baseY = _settings.BobBaseY * fish.UniformScale;
                float phaseOffset = fish.EntityIndex.Index * GoldenRatio;
                fish.Position.y =
                    baseY
                    + _settings.BobAmplitude
                        * fish.UniformScale
                        * math.sin(_settings.BobFrequency * World.ElapsedTime + phaseOffset);
            }
        }

        void RunQueryGroupSlices()
        {
            foreach (
                var slice in World
                    .Query()
                    .WithTags<FrenzyTags.Fish, FrenzyTags.NotEating>()
                    .GroupSlices()
            )
            {
                var positions = World.ComponentBuffer<Position>(slice.GroupIndex).Write;
                var scales = World.ComponentBuffer<UniformScale>(slice.GroupIndex).Read;
                for (int i = 0; i < slice.Count; i++)
                {
                    float baseY = _settings.BobBaseY * scales[i].Value;
                    float phaseOffset = i * GoldenRatio;
                    positions[i].Value.y =
                        baseY
                        + _settings.BobAmplitude
                            * scales[i].Value
                            * math.sin(_settings.BobFrequency * World.ElapsedTime + phaseOffset);
                }
            }
        }

        void RunForEachMethodAspectJob()
        {
            new BobAspectJob
            {
                ElapsedTime = World.ElapsedTime,
                BobAmplitude = _settings.BobAmplitude,
                BobFrequency = _settings.BobFrequency,
                BobBaseY = _settings.BobBaseY,
            }.ScheduleParallel(World);
        }

        void RunForEachMethodComponentsJob()
        {
            new BobComponentsJob
            {
                ElapsedTime = World.ElapsedTime,
                BobAmplitude = _settings.BobAmplitude,
                BobFrequency = _settings.BobFrequency,
                BobBaseY = _settings.BobBaseY,
            }.ScheduleParallel(World);
        }

        void RunRawComponentBuffersJob()
        {
            var idleGroup = World.WorldInfo.GetSingleGroupWithTags<
                FrenzyTags.Fish,
                FrenzyTags.NotEating
            >();
            var idleCount = World.CountEntitiesInGroup(idleGroup);

            if (idleCount == 0)
            {
                return;
            }

            new BobRawBuffersJob
            {
                ElapsedTime = World.ElapsedTime,
                BobAmplitude = _settings.BobAmplitude,
                BobFrequency = _settings.BobFrequency,
                BobBaseY = _settings.BobBaseY,
            }.ScheduleParallel(World, count: idleCount);
        }

        [BurstCompile]
        partial struct BobAspectJob
        {
            public float ElapsedTime;
            public float BobAmplitude;
            public float BobFrequency;
            public float BobBaseY;

            [ForEachEntity(typeof(FrenzyTags.Fish), typeof(FrenzyTags.NotEating))]
            public readonly void Execute(in Fish fish, EntityHandle entityHandle)
            {
                float baseY = BobBaseY * fish.UniformScale;
                float phaseOffset = entityHandle.Id * GoldenRatio;
                fish.Position.y =
                    baseY
                    + BobAmplitude
                        * fish.UniformScale
                        * math.sin(BobFrequency * ElapsedTime + phaseOffset);
            }
        }

        [BurstCompile]
        partial struct BobComponentsJob
        {
            public float ElapsedTime;
            public float BobAmplitude;
            public float BobFrequency;
            public float BobBaseY;

            [ForEachEntity(typeof(FrenzyTags.Fish), typeof(FrenzyTags.NotEating))]
            public readonly void Execute(
                in UniformScale uniformScale,
                ref Position position,
                EntityHandle entityHandle
            )
            {
                float baseY = BobBaseY * uniformScale.Value;
                float phaseOffset = entityHandle.Id * GoldenRatio;
                position.Value.y =
                    baseY
                    + BobAmplitude
                        * uniformScale.Value
                        * math.sin(BobFrequency * ElapsedTime + phaseOffset);
            }
        }

        [BurstCompile]
        partial struct BobRawBuffersJob
        {
            public float ElapsedTime;
            public float BobAmplitude;
            public float BobFrequency;
            public float BobBaseY;

            [FromWorld(typeof(FrenzyTags.Fish), typeof(FrenzyTags.NotEating))]
            public NativeComponentBufferRead<UniformScale> Scales;

            [NativeDisableParallelForRestriction]
            [FromWorld(typeof(FrenzyTags.Fish), typeof(FrenzyTags.NotEating))]
            public NativeComponentBufferWrite<Position> Positions;

            public void Execute(int i)
            {
                var pos = Positions[i].Value;
                float baseY = BobBaseY * Scales[i].Value;
                float phaseOffset = i * GoldenRatio;
                pos.y =
                    baseY
                    + BobAmplitude
                        * Scales[i].Value
                        * math.sin(BobFrequency * ElapsedTime + phaseOffset);
                Positions[i] = new Position { Value = pos };
            }
        }

        partial struct Fish : IAspect, IRead<UniformScale>, IWrite<Position> { }
    }
}
