using Unity.Mathematics;

namespace Trecs.Samples.ReactiveEvents
{
    /// <summary>
    /// Demonstrates 0.4.0 declarative callbacks and frame event hooks on a
    /// Burst-compiled <c>partial struct</c> system without an <c>Execute()</c>
    /// method:
    /// <list type="bullet">
    /// <item><c>[OnRemoved]</c> on a static <c>[ForEachEntity]</c> method runs
    ///   in Burst whenever matching bubbles are removed, reading their final
    ///   <see cref="Position"/> before submission clears the rows.</item>
    /// <item><c>[OnSubmissionCompleted]</c> runs in Burst after each submission
    ///   pass to track the peak live bubble count.</item>
    /// </list>
    /// </summary>
    [RunInBurst]
    public partial struct BubblePeakTrackerSystem : ISystem
    {
        [OnRemoved]
        [ForEachEntity(typeof(SampleTags.Bubble))]
        static void OnBubbleRemoved(in Position position, [FromGlobalEntity] ref GameStats stats)
        {
            stats.HighestPopY = math.max(stats.HighestPopY, position.Value.y);
        }

        [OnSubmissionCompleted]
        void OnSubmitted()
        {
            ref var stats = ref World.GlobalComponent<GameStats>().Write;
            if (stats.AliveCount > stats.PeakAliveCount)
            {
                stats.PeakAliveCount = stats.AliveCount;
            }
        }
    }
}
