using NUnit.Framework;
using UnityEngine;

public sealed class SprintFeedbackRulesTests
{
    private const float Tolerance = 0.0001f;

    [Test]
    public void PulseWeight_AtStart_IsFullAndAtOrAfterDuration_IsZero()
    {
        Assert.That(SprintFeedbackRules.PulseWeight(0f, 0.12f), Is.EqualTo(1f).Within(Tolerance));
        Assert.That(SprintFeedbackRules.PulseWeight(0.12f, 0.12f), Is.EqualTo(0f).Within(Tolerance));
        Assert.That(SprintFeedbackRules.PulseWeight(5f, 0.12f), Is.EqualTo(0f).Within(Tolerance));
    }

    [Test]
    public void PulseWeight_DecaysMonotonicallyInsideTheDuration()
    {
        float previous = SprintFeedbackRules.PulseWeight(0f, 0.12f);
        for (float elapsed = 0.01f; elapsed < 0.12f; elapsed += 0.01f)
        {
            float weight = SprintFeedbackRules.PulseWeight(elapsed, 0.12f);
            Assert.That(weight, Is.LessThan(previous), $"weight must keep decaying at {elapsed}");
            Assert.That(weight, Is.GreaterThan(0f));
            previous = weight;
        }
    }

    [Test]
    public void PulseWeight_NonPositiveDuration_IsDisabled()
    {
        Assert.That(SprintFeedbackRules.PulseWeight(0f, 0f), Is.EqualTo(0f));
        Assert.That(SprintFeedbackRules.PulseWeight(0f, -1f), Is.EqualTo(0f));
    }

    [Test]
    public void PulseWeight_NegativeElapsed_IsClampedToFull()
    {
        Assert.That(SprintFeedbackRules.PulseWeight(-1f, 0.12f), Is.EqualTo(1f).Within(Tolerance));
    }

    [Test]
    public void SquashScale_FullWeight_CompressesVerticallyAndWidensHorizontally()
    {
        Vector2 scale = SprintFeedbackRules.SquashScale(0.08f, 1f);

        Assert.That(scale.y, Is.EqualTo(0.92f).Within(Tolerance));
        Assert.That(scale.x, Is.EqualTo(1.06f).Within(Tolerance));
    }

    [Test]
    public void SquashScale_ZeroWeightOrNonPositiveAmount_IsRest()
    {
        Assert.That(SprintFeedbackRules.SquashScale(0.08f, 0f), Is.EqualTo(Vector2.one));
        Assert.That(SprintFeedbackRules.SquashScale(0f, 1f), Is.EqualTo(Vector2.one));
        Assert.That(SprintFeedbackRules.SquashScale(-0.5f, 1f), Is.EqualTo(Vector2.one));
    }

    [Test]
    public void SquashScale_HalfWeight_IsHalfWayToTheFullSquash()
    {
        Vector2 scale = SprintFeedbackRules.SquashScale(0.08f, 0.5f);

        Assert.That(scale.y, Is.EqualTo(0.96f).Within(Tolerance));
        Assert.That(scale.x, Is.EqualTo(1.03f).Within(Tolerance));
    }

    [Test]
    public void LeanTarget_SprintingRight_LeansClockwiseTowardTheMovement()
    {
        Assert.That(SprintFeedbackRules.LeanTarget(true, 1f, 3f), Is.EqualTo(-3f).Within(Tolerance));
    }

    [Test]
    public void LeanTarget_SprintingLeft_LeansCounterClockwise()
    {
        Assert.That(SprintFeedbackRules.LeanTarget(true, -1f, 3f), Is.EqualTo(3f).Within(Tolerance));
    }

    [Test]
    public void LeanTarget_ScalesWithTheHorizontalComponentAndIgnoresVerticalMovement()
    {
        Assert.That(SprintFeedbackRules.LeanTarget(true, 0.5f, 3f), Is.EqualTo(-1.5f).Within(Tolerance));
        Assert.That(SprintFeedbackRules.LeanTarget(true, 0f, 3f), Is.EqualTo(0f).Within(Tolerance));
        Assert.That(SprintFeedbackRules.LeanTarget(true, 7f, 3f), Is.EqualTo(-3f).Within(Tolerance),
            "an out-of-range horizontal component never exceeds the configured maximum");
    }

    [Test]
    public void LeanTarget_NotActiveOrZeroDegrees_IsUpright()
    {
        Assert.That(SprintFeedbackRules.LeanTarget(false, 1f, 3f), Is.EqualTo(0f));
        Assert.That(SprintFeedbackRules.LeanTarget(true, 1f, 0f), Is.EqualTo(0f));
        Assert.That(SprintFeedbackRules.LeanTarget(true, 1f, -2f), Is.EqualTo(0f));
    }

    [Test]
    public void SmoothLean_ConvergesToTheTargetWithoutOvershootAndReturnsToRest()
    {
        float angle = 0f;
        float velocity = 0f;
        for (int frame = 0; frame < 120; frame++)
        {
            angle = SprintFeedbackRules.SmoothLean(angle, -3f, ref velocity, 0.08f, 1f / 60f);
            Assert.That(angle, Is.GreaterThanOrEqualTo(-3f - Tolerance), "no overshoot past the target");
        }
        Assert.That(angle, Is.EqualTo(-3f).Within(0.01f));

        for (int frame = 0; frame < 120; frame++)
        {
            angle = SprintFeedbackRules.SmoothLean(angle, 0f, ref velocity, 0.08f, 1f / 60f);
        }
        Assert.That(angle, Is.EqualTo(0f).Within(0.01f), "the lean returns to upright once sprinting stops");
    }

    [Test]
    public void SmoothLean_ZeroSmoothTime_SnapsToTheTargetAndClearsVelocity()
    {
        float velocity = 5f;

        float angle = SprintFeedbackRules.SmoothLean(0f, 2f, ref velocity, 0f, 1f / 60f);

        Assert.That(angle, Is.EqualTo(2f));
        Assert.That(velocity, Is.EqualTo(0f));
    }

    [Test]
    public void CanEmitDust_NeverEmitted_IsAllowed()
    {
        Assert.That(SprintFeedbackRules.CanEmitDust(0f, float.NegativeInfinity, 0.35f), Is.True);
    }

    [Test]
    public void CanEmitDust_InsideTheMinimumInterval_IsSuppressedAndAfterIt_IsAllowed()
    {
        Assert.That(SprintFeedbackRules.CanEmitDust(10.2f, 10f, 0.35f), Is.False);
        Assert.That(SprintFeedbackRules.CanEmitDust(10.35f, 10f, 0.35f), Is.True);
    }

    [Test]
    public void CanEmitDust_NonPositiveInterval_NeverSuppresses()
    {
        Assert.That(SprintFeedbackRules.CanEmitDust(10f, 10f, 0f), Is.True);
    }
}
