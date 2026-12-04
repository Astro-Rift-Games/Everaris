#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

[Category("CatacombsGameFeel")]
public sealed class InteractableGlowRulesTests
{
    private const float LitRadius = 6f;
    private const float DarkRadius = 2.5f;

    private static bool Visible(
        bool glowEnabled = true,
        bool available = true,
        bool lit = true,
        float distance = 1f)
    {
        return InteractableGlowRules.IsGlowVisible(glowEnabled, available, lit, distance, LitRadius, DarkRadius);
    }

    [Test]
    public void IsGlowVisible_InteractionNotAvailable_NeverGlows()
    {
        Assert.That(Visible(available: false, lit: true, distance: 0f), Is.False);
        Assert.That(Visible(available: false, lit: false, distance: 0f), Is.False);
    }

    [Test]
    public void IsGlowVisible_GlowDisabledInConfig_NeverGlows()
    {
        // Vases and barrels keep the component disabled in config: no glow whatever the context.
        Assert.That(Visible(glowEnabled: false, available: true, lit: true, distance: 0f), Is.False);
        Assert.That(Visible(glowEnabled: false, available: true, lit: false, distance: 0f), Is.False);
    }

    [Test]
    public void IsGlowVisible_AvailableAndLit_GlowsWithinLitRadius()
    {
        Assert.That(Visible(lit: true, distance: 0f), Is.True);
        Assert.That(Visible(lit: true, distance: LitRadius), Is.True);
    }

    [Test]
    public void IsGlowVisible_AvailableAndLit_DoesNotGlowBeyondLitRadius()
    {
        Assert.That(Visible(lit: true, distance: LitRadius + 0.01f), Is.False);
    }

    [Test]
    public void IsGlowVisible_AvailableDarkAndFar_DoesNotGlow()
    {
        Assert.That(Visible(lit: false, distance: DarkRadius + 0.01f), Is.False);
        Assert.That(Visible(lit: false, distance: LitRadius), Is.False);
    }

    [Test]
    public void IsGlowVisible_AvailableDarkAndWithinProximityRadius_Glows()
    {
        Assert.That(Visible(lit: false, distance: 0f), Is.True);
        Assert.That(Visible(lit: false, distance: DarkRadius), Is.True);
    }

    [Test]
    public void IsGlowVisible_UnknownLocalPlayerDistance_DoesNotGlow()
    {
        Assert.That(Visible(distance: float.NaN), Is.False);
        Assert.That(Visible(distance: -1f), Is.False);
    }

    [Test]
    public void EvaluatePulse_StaysWithinConfiguredBoundsAndAboveZero()
    {
        const float min = 0.4f;
        const float max = 1.2f;
        const float period = 1.5f;

        for (float time = 0f; time < 6f; time += 0.05f)
        {
            float value = InteractableGlowRules.EvaluatePulse(time, min, max, period);
            Assert.That(value, Is.GreaterThanOrEqualTo(min - 0.0001f), $"t={time}");
            Assert.That(value, Is.LessThanOrEqualTo(max + 0.0001f), $"t={time}");
            Assert.That(value, Is.GreaterThan(0f), $"t={time}");
        }
    }

    [Test]
    public void EvaluatePulse_ActuallyPulses_ReachesBothExtremes()
    {
        const float min = 0.4f;
        const float max = 1.2f;
        const float period = 2f;

        Assert.That(InteractableGlowRules.EvaluatePulse(0f, min, max, period), Is.EqualTo(min).Within(0.0001f));
        Assert.That(InteractableGlowRules.EvaluatePulse(period * 0.5f, min, max, period), Is.EqualTo(max).Within(0.0001f));
        Assert.That(InteractableGlowRules.EvaluatePulse(period, min, max, period), Is.EqualTo(min).Within(0.0001f));
    }

    [Test]
    public void EvaluatePulse_InvalidConfig_StaysPositiveAndOrdered()
    {
        // min = 0 would blank the glow; inverted bounds and a zero period must not produce NaN or zero.
        float zeroMin = InteractableGlowRules.EvaluatePulse(0f, 0f, 1f, 1f);
        Assert.That(zeroMin, Is.GreaterThan(0f));

        float inverted = InteractableGlowRules.EvaluatePulse(0.3f, 2f, 1f, 1f);
        Assert.That(float.IsNaN(inverted), Is.False);
        Assert.That(inverted, Is.GreaterThan(0f));

        float zeroPeriod = InteractableGlowRules.EvaluatePulse(0.3f, 0.5f, 1f, 0f);
        Assert.That(float.IsNaN(zeroPeriod), Is.False);
        Assert.That(zeroPeriod, Is.GreaterThan(0f));
    }
}
#endif
