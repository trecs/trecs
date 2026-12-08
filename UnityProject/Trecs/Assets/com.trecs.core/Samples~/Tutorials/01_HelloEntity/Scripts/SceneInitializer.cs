namespace Trecs.Samples.HelloEntity
{
    public class SceneInitializer
    {
        readonly SystemWorld _world;

        public SceneInitializer(World world)
        {
            _world = world.CreateAccessor(AccessorRole.Unrestricted);
        }

        public void Initialize()
        {
            _world.AddEntity<SampleTags.Spinner>();
        }
    }
}
