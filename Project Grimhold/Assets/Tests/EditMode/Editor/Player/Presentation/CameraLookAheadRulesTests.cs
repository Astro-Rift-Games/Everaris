using NUnit.Framework;
using UnityEngine;

public sealed class CameraLookAheadRulesTests
{
    private const float Tolerance = 0.0001f;

    [Test]
    public void ResolveTarget_NotSprinting_IsZero()
    {
        Vector2 target = CameraLookAheadRules.ResolveTarget(false, Vector2.right, 1f);

        Assert.That(target, Is.EqualTo(Vector2.zero));
    }

    [Test]
    public void ResolveTarget_SprintingWithDirection_IsNormalizedDirectionTimesDistance()
    {
        Vector2 target = CameraLookAheadRules.ResolveTarget(true, new Vector2(3f, 4f), 2.5f);

        Assert.That(target.x, Is.EqualTo(1.5f).Within(Tolerance));
        Assert.That(target.y, Is.EqualTo(2f).Within(Tolerance));
    }

    [Test]
    public void ResolveTarget_DistanceZeroOrNegative_IsDisabled()
    {
        Assert.That(CameraLookAheadRules.ResolveTarget(true, Vector2.right, 0f), Is.EqualTo(Vector2.zero));
        Assert.That(CameraLookAheadRules.ResolveTarget(true, Vector2.right, -1f), Is.EqualTo(Vector2.zero));
    }

    [Test]
    public void ResolveTarget_SprintingWithoutDirection_IsZero()
    {
        Vector2 target = CameraLookAheadRules.ResolveTarget(true, Vector2.zero, 1f);

        Assert.That(target, Is.EqualTo(Vector2.zero));
    }

    private static readonly Vector2 HalfExtents = new(16f, 9f);
    private const float SafeMargin = 0.2f;

    [Test]
    public void Combine_SumExceedingMax_IsClampedToMaxDistanceKeepingDirection()
    {
        Vector2 combined = CameraLookAheadRules.Combine(new Vector2(3.5f, 0f), new Vector2(2f, 0f), 4f, HalfExtents, SafeMargin);

        Assert.That(combined.x, Is.EqualTo(4f).Within(Tolerance));
        Assert.That(combined.y, Is.EqualTo(0f).Within(Tolerance));
    }

    [Test]
    public void Combine_SumWithinMaxAndSafeArea_IsTheSum()
    {
        Vector2 combined = CameraLookAheadRules.Combine(new Vector2(1f, 0f), new Vector2(0f, 1f), 4f, HalfExtents, SafeMargin);

        Assert.That(combined.x, Is.EqualTo(1f).Within(Tolerance));
        Assert.That(combined.y, Is.EqualTo(1f).Within(Tolerance));
    }

    [Test]
    public void Combine_MaxDistanceZero_IsZero()
    {
        Vector2 combined = CameraLookAheadRules.Combine(Vector2.zero, new Vector2(1f, 0f), 0f, HalfExtents, SafeMargin);

        Assert.That(combined, Is.EqualTo(Vector2.zero));
    }

    [Test]
    public void Combine_SumBeyondTheSafeAreaOnOneAxis_IsClampedOnThatAxisOnly()
    {
        // Safe limits: 16 x 0.8 = 12.8 horizontally, 9 x 0.8 = 7.2 vertically; the sum (3, 8.2) is well inside the 20 unit maximum.
        Vector2 combined = CameraLookAheadRules.Combine(new Vector2(3f, 7.2f), new Vector2(0f, 1f), 20f, HalfExtents, SafeMargin);

        Assert.That(combined.x, Is.EqualTo(3f).Within(Tolerance));
        Assert.That(combined.y, Is.EqualTo(7.2f).Within(Tolerance));
    }

    [Test]
    public void Combine_NegativeSideBeyondTheSafeArea_IsClampedSymmetrically()
    {
        Vector2 combined = CameraLookAheadRules.Combine(new Vector2(-12.8f, 0f), new Vector2(-1f, 0f), 20f, HalfExtents, SafeMargin);

        Assert.That(combined.x, Is.EqualTo(-12.8f).Within(Tolerance));
    }

    [Test]
    public void Combine_SafeMarginOutsideZeroToOne_IsClampedLikeTheCursorOffset()
    {
        Vector2 noMargin = CameraLookAheadRules.Combine(new Vector2(20f, 0f), Vector2.zero, 30f, HalfExtents, -1f);
        Vector2 fullMargin = CameraLookAheadRules.Combine(new Vector2(5f, 5f), Vector2.zero, 30f, HalfExtents, 2f);

        Assert.That(noMargin.x, Is.EqualTo(16f).Within(Tolerance), "a negative margin means the whole half extent");
        Assert.That(fullMargin, Is.EqualTo(Vector2.zero), "a margin above one leaves no safe area");
    }

    [Test]
    public void Smooth_TowardTarget_ConvergesWithoutOvershoot()
    {
        Vector2 current = Vector2.zero;
        Vector2 velocity = Vector2.zero;
        Vector2 target = new(1f, 0f);

        for (int frame = 0; frame < 120; frame++)
        {
            current = CameraLookAheadRules.Smooth(current, target, ref velocity, 0.25f, 1f / 60f);
            Assert.That(current.x, Is.LessThanOrEqualTo(1f + Tolerance), $"overshoot at frame {frame}");
        }

        Assert.That(current.x, Is.EqualTo(1f).Within(0.01f));
    }

    [Test]
    public void Smooth_FirstFrame_EasesInInsteadOfSnapping()
    {
        Vector2 velocity = Vector2.zero;

        Vector2 next = CameraLookAheadRules.Smooth(Vector2.zero, new Vector2(1f, 0f), ref velocity, 0.25f, 1f / 60f);

        Assert.That(next.x, Is.GreaterThan(0f));
        Assert.That(next.x, Is.LessThan(0.5f));
    }

    [Test]
    public void Smooth_TargetBackToZero_ReturnsToZero()
    {
        Vector2 current = new(1f, 0f);
        Vector2 velocity = Vector2.zero;

        for (int frame = 0; frame < 120; frame++)
        {
            current = CameraLookAheadRules.Smooth(current, Vector2.zero, ref velocity, 0.25f, 1f / 60f);
        }

        Assert.That(current.magnitude, Is.LessThan(0.01f));
    }

    [Test]
    public void Smooth_SmoothTimeZero_SnapsToTargetAndClearsVelocity()
    {
        Vector2 velocity = new(5f, 5f);

        Vector2 next = CameraLookAheadRules.Smooth(Vector2.zero, new Vector2(1f, 0f), ref velocity, 0f, 1f / 60f);

        Assert.That(next, Is.EqualTo(new Vector2(1f, 0f)));
        Assert.That(velocity, Is.EqualTo(Vector2.zero));
    }
}
