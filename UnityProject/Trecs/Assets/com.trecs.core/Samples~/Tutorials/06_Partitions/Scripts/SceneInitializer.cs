using Unity.Mathematics;
using UnityEngine;

namespace Trecs.Samples.Partitions
{
    public class SceneInitializer
    {
        readonly WorldAccessor _world;
        readonly int _ballCount;
        readonly float _spawnRadius;
        readonly RenderableGameObjectManager _goManager;

        public SceneInitializer(
            World world,
            int ballCount,
            float spawnRadius,
            RenderableGameObjectManager goManager
        )
        {
            _world = world.CreateAccessor(AccessorRole.Fixed);
            _ballCount = ballCount;
            _spawnRadius = spawnRadius;
            _goManager = goManager;
        }

        public void Initialize()
        {
            _goManager.RegisterFactory(PartitionsPrefabs.Ball, CreateBall);

            ref var rng = ref _world.FixedRng;

            for (int i = 0; i < _ballCount; i++)
            {
                var position = new float3(
                    rng.NextFloat(-_spawnRadius, _spawnRadius),
                    rng.NextFloat(3f, 15f),
                    rng.NextFloat(-_spawnRadius, _spawnRadius)
                );

                // Balls start in Active partition — they'll fall under gravity
                _world
                    .AddEntity<BallTags.Ball, BallTags.Active>()
                    .Set(new Position(position))
                    .Set(new Velocity(float3.zero))
                    .Set(new RestTimer(0f));
            }
        }

        static GameObject CreateBall()
        {
            var go = SampleUtil.CreatePrimitive(PrimitiveType.Sphere);
            go.transform.localScale = Vector3.one * 0.6f;
            return go;
        }
    }
}
