using NUnit.Framework;
using UnityEngine;

public sealed class SprintFeedbackEdgeDetectorTests
{
    [Test]
    public void Observe_FirstObservation_NeverFiresEvenWhileSprinting()
    {
        var detector = new SprintFeedbackEdgeDetector();

        Assert.That(detector.Observe(true), Is.EqualTo(SprintFeedbackEdge.None));
    }

    [Test]
    public void Observe_FalseThenTrue_FiresStartedOnce_AndHoldingDoesNotRefire()
    {
        var detector = new SprintFeedbackEdgeDetector();
        detector.Observe(false);

        Assert.That(detector.Observe(true), Is.EqualTo(SprintFeedbackEdge.Started));
        for (int frame = 0; frame < 30; frame++)
        {
            Assert.That(detector.Observe(true), Is.EqualTo(SprintFeedbackEdge.None), $"holding sprint, frame {frame}");
        }
    }

    [Test]
    public void Observe_TrueThenFalse_FiresStoppedOnce()
    {
        var detector = new SprintFeedbackEdgeDetector();
        detector.Observe(false);
        detector.Observe(true);

        Assert.That(detector.Observe(false), Is.EqualTo(SprintFeedbackEdge.Stopped));
        Assert.That(detector.Observe(false), Is.EqualTo(SprintFeedbackEdge.None));
    }

    [Test]
    public void Observe_FirstObservationSprintingThenStop_FiresStopped()
    {
        var detector = new SprintFeedbackEdgeDetector();
        detector.Observe(true);

        Assert.That(detector.Observe(false), Is.EqualTo(SprintFeedbackEdge.Stopped));
    }

    [Test]
    public void Reset_TakesANewBaselineWithoutFiring()
    {
        var detector = new SprintFeedbackEdgeDetector();
        detector.Observe(false);
        detector.Reset();

        Assert.That(detector.Observe(true), Is.EqualTo(SprintFeedbackEdge.None),
            "the first observation after a reset (respawn, restore, late join) is only a baseline");
        Assert.That(detector.Observe(false), Is.EqualTo(SprintFeedbackEdge.Stopped));
    }
}
