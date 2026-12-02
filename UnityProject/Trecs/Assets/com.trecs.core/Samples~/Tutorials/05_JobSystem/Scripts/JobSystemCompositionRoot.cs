// Companion docs: https://trecs.github.io/trecs/samples/05-job-system/

using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Trecs.Samples.JobSystem
{
    public class JobSystemCompositionRoot : CompositionRootBase
    {
        public int MinParticleCount = 100;
        public int MaxParticleCount = 100_000;
        public int MaxParticleChangePerFrame = 200;
        public float AreaSize = 20f;
        public float MaxSpeed = 5f;
        public float ParticleSize = 0.15f;
        public Color ParticleColor = new(0.2f, 0.8f, 1f);
        public TMP_Text StatusText;

        // All we do here is call constructors and set up dependencies
        // between classes.  No initialization logic otherwise
        public override void Construct(
            out List<Action> initializables,
            out List<Action> tickables,
            out List<Action> lateTickables,
            out List<Action> disposables
        )
        {
            // Benchmark sample: uncap frame rate so the overhead of our systems,
            // not vsync, determines throughput.
            Application.targetFrameRate = 2000;

            var renderer = new IndirectRenderer();

            renderer.RegisterRenderable(
                TagSet<SampleTags.Particle>.Value,
                SampleUtil.CreateScaledCubeMesh(1f, 1f, 1f),
                SampleUtil.CreateUnlitInstancedMaterial(ParticleColor),
                MaxParticleCount
            );

            var world = new WorldBuilder()
                .AddTemplates(
                    new[]
                    {
                        SampleTemplates.Globals.Template,
                        SampleTemplates.ParticleEntity.Template,
                    }
                )
                .Build();

            var inputSystem = new InputSystem();

            world.AddSystems(
                new ISystem[]
                {
                    inputSystem,
                    new ApplyControlInputSystem(MinParticleCount, MaxParticleCount),
                    new ParticleSpawnerSystem(
                        AreaSize,
                        MaxSpeed,
                        ParticleSize,
                        ParticleColor,
                        MaxParticleChangePerFrame
                    ),
                    new ParticleMoveSystem(),
                    new ParticleBoundSystem(AreaSize),
                    new TextDisplaySystem(StatusText),
                    renderer,
                }
            );

            initializables = new() { world.Initialize };
            tickables = new() { inputSystem.Tick, world.Tick };
            lateTickables = new() { world.LateTick };
            disposables = new() { world.Dispose };
        }
    }
}
