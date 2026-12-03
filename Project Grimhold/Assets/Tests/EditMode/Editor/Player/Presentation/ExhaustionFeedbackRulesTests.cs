using NUnit.Framework;
using Tests.EditMode.Player.Presentation;

public sealed class ExhaustionFeedbackRulesTests
{
    private const float Frame = 1f / 60f;
    private const float FadeOut = 0.3f;

    private static FakePlayerPresentationState State(
        bool readable = true, bool exhausted = true, bool alive = true, bool downed = false) =>
        new FakePlayerPresentationState
        {
            IsAimReadable = readable, IsExhausted = exhausted, IsAlive = alive, IsDowned = downed,
        };

    [Test]
    public void Resolve_ReadableAliveUpExhausted_IsBreathing()
    {
        Assert.That(ExhaustionFeedbackRules.Resolve(State()), Is.EqualTo(ExhaustionFeedbackTarget.Breathing));
    }

    [Test]
    public void Resolve_ReadableAndNotExhausted_IsRecovered()
    {
        Assert.That(ExhaustionFeedbackRules.Resolve(State(exhausted: false)), Is.EqualTo(ExhaustionFeedbackTarget.Recovered));
    }

    [Test]
    public void Resolve_UnreadableObject_IsHiddenEvenWhenTheStateClaimsExhaustion()
    {
        Assert.That(ExhaustionFeedbackRules.Resolve(State(readable: false)), Is.EqualTo(ExhaustionFeedbackTarget.Hidden));
    }

    [Test]
    public void Resolve_Downed_IsHiddenNotFadedWhileExhausted()
    {
        Assert.That(ExhaustionFeedbackRules.Resolve(State(downed: true)), Is.EqualTo(ExhaustionFeedbackTarget.Hidden));
        Assert.That(ExhaustionFeedbackRules.Resolve(State(downed: true, exhausted: false)), Is.EqualTo(ExhaustionFeedbackTarget.Hidden));
    }

    [Test]
    public void Resolve_Dead_IsHidden()
    {
        Assert.That(ExhaustionFeedbackRules.Resolve(State(alive: false)), Is.EqualTo(ExhaustionFeedbackTarget.Hidden));
        Assert.That(ExhaustionFeedbackRules.Resolve(State(alive: false, exhausted: false)), Is.EqualTo(ExhaustionFeedbackTarget.Hidden));
    }

    [Test]
    public void Resolve_NoState_IsHidden()
    {
        Assert.That(ExhaustionFeedbackRules.Resolve(null), Is.EqualTo(ExhaustionFeedbackTarget.Hidden));
    }

    [Test]
    public void Fade_StartsHidden()
    {
        var fade = new ExhaustionFeedbackFade();

        Assert.That(fade.Phase, Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
    }

    [Test]
    public void Fade_FirstObservationAlreadyBreathing_ShowsTheSteadyState()
    {
        var fade = new ExhaustionFeedbackFade();

        Assert.That(fade.Step(ExhaustionFeedbackTarget.Breathing, Frame, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.Breathing));
    }

    [Test]
    public void Fade_FirstObservationRecovered_StaysHidden()
    {
        var fade = new ExhaustionFeedbackFade();

        Assert.That(fade.Step(ExhaustionFeedbackTarget.Recovered, Frame, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
    }

    [Test]
    public void Fade_Recovery_FadesOutForTheConfiguredTimeThenHides()
    {
        var fade = new ExhaustionFeedbackFade();
        fade.Step(ExhaustionFeedbackTarget.Breathing, Frame, FadeOut);

        Assert.That(fade.Step(ExhaustionFeedbackTarget.Recovered, Frame, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.FadingOut));
        float elapsed = 0f;
        while (elapsed + Frame < FadeOut - 0.001f)
        {
            elapsed += Frame;
            Assert.That(fade.Step(ExhaustionFeedbackTarget.Recovered, Frame, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.FadingOut),
                $"still fading at {elapsed:F3}s");
        }

        Assert.That(fade.Step(ExhaustionFeedbackTarget.Recovered, 0.05f, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
        Assert.That(fade.Step(ExhaustionFeedbackTarget.Recovered, Frame, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
    }

    [Test]
    public void Fade_ExhaustedAgainWhileFading_ResumesBreathing()
    {
        var fade = new ExhaustionFeedbackFade();
        fade.Step(ExhaustionFeedbackTarget.Breathing, Frame, FadeOut);
        fade.Step(ExhaustionFeedbackTarget.Recovered, Frame, FadeOut);

        Assert.That(fade.Step(ExhaustionFeedbackTarget.Breathing, Frame, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.Breathing));
    }

    [Test]
    public void Fade_HiddenTargetCutsImmediatelyFromBreathingAndFromFading()
    {
        var fade = new ExhaustionFeedbackFade();
        fade.Step(ExhaustionFeedbackTarget.Breathing, Frame, FadeOut);
        Assert.That(fade.Step(ExhaustionFeedbackTarget.Hidden, Frame, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.Hidden));

        fade.Step(ExhaustionFeedbackTarget.Breathing, Frame, FadeOut);
        fade.Step(ExhaustionFeedbackTarget.Recovered, Frame, FadeOut);
        Assert.That(fade.Step(ExhaustionFeedbackTarget.Hidden, Frame, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
    }

    [Test]
    public void Fade_ZeroFadeOut_HidesOnRecovery()
    {
        var fade = new ExhaustionFeedbackFade();
        fade.Step(ExhaustionFeedbackTarget.Breathing, Frame, 0f);

        Assert.That(fade.Step(ExhaustionFeedbackTarget.Recovered, Frame, 0f), Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
    }

    [Test]
    public void Fade_Reset_ForgetsBreathingSoARestoredPlayerStartsClean()
    {
        var fade = new ExhaustionFeedbackFade();
        fade.Step(ExhaustionFeedbackTarget.Breathing, Frame, FadeOut);

        fade.Reset();

        Assert.That(fade.Phase, Is.EqualTo(ExhaustionFeedbackPhase.Hidden));
        Assert.That(fade.Step(ExhaustionFeedbackTarget.Recovered, Frame, FadeOut), Is.EqualTo(ExhaustionFeedbackPhase.Hidden),
            "recovery after a reset has nothing to fade out");
    }
}
