using System;
using Trecs.Internal;

namespace Trecs.Tests
{
    public class TestEnvironment : IDisposable
    {
        public World World;

        SystemWorld _accessor;
        public SystemWorld Accessor =>
            _accessor.IsCreated
                ? _accessor
                : (_accessor = World.CreateAccessor(AccessorRole.Unrestricted));

        public TestEnvironment(World world)
        {
            World = world;
        }

        public void Dispose()
        {
            if (!World.IsDisposed)
            {
                World.Dispose();
            }
        }

        /// <summary>
        /// Advances <paramref name="frames"/> fixed-update frames in lockstep.
        /// Decouples from Unity's non-deterministic <c>Time.deltaTime</c> in EditMode
        /// by pausing fixed update and explicitly stepping one frame per iteration.
        /// The leading Tick+LateTick gives variable-update systems one cycle to
        /// settle before the first stepped fixed frame.
        /// </summary>
        public void StepFixedFrames(int frames)
        {
            var runner = World.GetSystemRunner();
            runner.FixedIsPaused = true;

            World.Tick();
            World.LateTick();

            for (int i = 0; i < frames; i++)
            {
                runner.StepFixedFrame();
                World.Tick();
                World.LateTick();
            }
        }
    }

    public static class EcsTestHelper
    {
        /// <summary>
        /// A failure that the scheduler finds. In Burst it logs the details, then throws with a fixed
        /// message. In C# it throws a TrecsException with the details.
        /// </summary>
        public static void AssertSchedulerFails(NUnit.Framework.TestDelegate code, string detail)
        {
            if (Unity.Burst.BurstCompiler.IsEnabled)
            {
                UnityEngine.TestTools.LogAssert.Expect(
                    UnityEngine.LogType.Error,
                    new System.Text.RegularExpressions.Regex(
                        System.Text.RegularExpressions.Regex.Escape(detail)
                    )
                );
                NUnit.Framework.Assert.Throws<InvalidOperationException>(code);
            }
            else
            {
                var e = NUnit.Framework.Assert.Throws<TrecsException>(code);
                NUnit.Framework.StringAssert.Contains(detail, e.Message);
            }
        }

        public static BlobStoreInMemory CreateBlobStore()
        {
            return new BlobStoreInMemory(BlobStoreInMemorySettings.Default, null);
        }

        public static TestEnvironment CreateEnvironment(params Template[] templates)
        {
            return CreateEnvironment(new WorldSettings(), null, templates);
        }

        public static TestEnvironment CreateEnvironment(
            WorldSettings settings,
            params Template[] templates
        )
        {
            return CreateEnvironment(settings, null, templates);
        }

        public static TestEnvironment CreateEnvironment(
            Action<WorldBuilder> configure,
            params Template[] templates
        )
        {
            return CreateEnvironment(new WorldSettings(), configure, templates);
        }

        public static TestEnvironment CreateEnvironment(
            WorldSettings settings,
            Action<WorldBuilder> configure,
            params Template[] templates
        )
        {
            return CreateEnvironment(settings, configure, globalsTemplate: null, templates);
        }

        public static TestEnvironment CreateEnvironment(
            WorldSettings settings,
            Action<WorldBuilder> configure,
            Template globalsTemplate,
            params Template[] templates
        )
        {
            if (globalsTemplate == null)
            {
                globalsTemplate = new Template(
                    debugName: "TestGlobals",
                    localBaseTemplates: new Template[] { TrecsTemplates.Globals.Template },
                    partitions: Array.Empty<TagSet>(),
                    localComponentDeclarations: Array.Empty<IComponentDeclaration>(),
                    localTags: Array.Empty<Tag>()
                );
            }

            var builder = new WorldBuilder()
                .SetSettings(settings)
                .AddTemplate(globalsTemplate)
                .AddBlobStore(CreateBlobStore());

            foreach (var template in templates)
            {
                builder.AddTemplate(template);
            }

            configure?.Invoke(builder);

            return new TestEnvironment(builder.BuildAndInitialize());
        }
    }
}
