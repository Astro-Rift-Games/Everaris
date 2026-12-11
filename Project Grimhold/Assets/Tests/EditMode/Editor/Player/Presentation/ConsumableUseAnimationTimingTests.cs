using NUnit.Framework;

public sealed class ConsumableUseAnimationTimingTests
{
    private const float Duration = 2.5f;
    private const float Raise = ConsumableUseAnimationTiming.RaiseEndSeconds;
    private const float Lower = ConsumableUseAnimationTiming.LowerStartSeconds;
    private const float Length = ConsumableUseAnimationTiming.ClipLengthSeconds;

    [Test]
    public void AuthoredSegments_RaiseThenSipThenLowerWithinTheClip()
    {
        Assert.That(Raise, Is.GreaterThan(0f));
        Assert.That(Lower, Is.GreaterThan(Raise));
        Assert.That(Length, Is.GreaterThan(Lower));
    }

    [TestCase(0f, 0f)]
    [TestCase(0.1f, 0.1f)]
    public void Raise_PlaysAtAuthoredSpeedFromTheStart(float elapsed, float expected)
    {
        Assert.That(ConsumableUseAnimationTiming.TryGetClipSeconds(Duration - elapsed, Duration, out float seconds), Is.True);
        Assert.That(seconds, Is.EqualTo(expected).Within(1e-5f));
    }

    [TestCase(0f)]
    [TestCase(0.1f)]
    public void Lower_EndsExactlyWhenTheReplicatedTimerEnds(float remaining)
    {
        Assert.That(ConsumableUseAnimationTiming.TryGetClipSeconds(remaining, Duration, out float seconds), Is.True);
        Assert.That(seconds, Is.EqualTo(Length - remaining).Within(1e-5f));
    }

    [Test]
    public void Sip_LoopsBetweenTheRaiseAndLowerSegments()
    {
        float sip = Lower - Raise;
        float elapsed = Raise + sip + 0.1f;

        Assert.That(ConsumableUseAnimationTiming.TryGetClipSeconds(Duration - elapsed, Duration, out float seconds), Is.True);
        Assert.That(seconds, Is.EqualTo(Raise + 0.1f).Within(1e-5f));
    }

    [Test]
    public void ShortDuration_CompressesTheWholeClipSoItStillEndsLowered()
    {
        float shortDuration = (Raise + (Length - Lower)) * 0.5f;

        Assert.That(ConsumableUseAnimationTiming.TryGetClipSeconds(shortDuration * 0.5f, shortDuration, out float half), Is.True);
        Assert.That(ConsumableUseAnimationTiming.TryGetClipSeconds(0f, shortDuration, out float end), Is.True);
        Assert.That(half, Is.EqualTo(Length * 0.5f).Within(1e-5f));
        Assert.That(end, Is.EqualTo(Length).Within(1e-5f));
    }

    [Test]
    public void RemainingOutsideTheDuration_IsClampedToTheClip()
    {
        Assert.That(ConsumableUseAnimationTiming.TryGetClipSeconds(Duration + 1f, Duration, out float before), Is.True);
        Assert.That(ConsumableUseAnimationTiming.TryGetClipSeconds(-1f, Duration, out float after), Is.True);
        Assert.That(before, Is.Zero);
        Assert.That(after, Is.EqualTo(Length).Within(1e-5f));
    }

    [TestCase(1f, 0f)]
    [TestCase(1f, -1f)]
    [TestCase(float.NaN, Duration)]
    [TestCase(1f, float.PositiveInfinity)]
    public void InvalidInput_IsRejected(float remaining, float duration)
    {
        Assert.That(ConsumableUseAnimationTiming.TryGetClipSeconds(remaining, duration, out float seconds), Is.False);
        Assert.That(seconds, Is.Zero);
    }
}
