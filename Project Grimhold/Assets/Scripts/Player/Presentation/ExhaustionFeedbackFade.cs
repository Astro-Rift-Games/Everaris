/// <summary>
/// Phase machine of the exhaustion overlay: hidden, breathing, or fading out after recovery. Pure and frame based, so
/// resimulation (which is never rendered) cannot advance or restart it. The first observation is not special: a
/// <see cref="ExhaustionFeedbackTarget.Breathing"/> target shows the steady state at once and
/// <see cref="ExhaustionFeedbackTarget.Recovered"/> with nothing showing stays hidden.
/// </summary>
public struct ExhaustionFeedbackFade
{
    private float _remaining;

    public ExhaustionFeedbackPhase Phase { get; private set; }

    /// <summary>Advances one rendered frame and returns the resulting phase.</summary>
    public ExhaustionFeedbackPhase Step(ExhaustionFeedbackTarget target, float deltaTime, float fadeOutSeconds)
    {
        switch (target)
        {
            case ExhaustionFeedbackTarget.Breathing:
                Phase = ExhaustionFeedbackPhase.Breathing;
                break;
            case ExhaustionFeedbackTarget.Hidden:
                Phase = ExhaustionFeedbackPhase.Hidden;
                break;
            default:
                AdvanceRecovery(deltaTime, fadeOutSeconds);
                break;
        }

        return Phase;
    }

    public void Reset()
    {
        Phase = ExhaustionFeedbackPhase.Hidden;
        _remaining = 0f;
    }

    private void AdvanceRecovery(float deltaTime, float fadeOutSeconds)
    {
        if (Phase == ExhaustionFeedbackPhase.Breathing)
        {
            if (fadeOutSeconds > 0f)
            {
                Phase = ExhaustionFeedbackPhase.FadingOut;
                _remaining = fadeOutSeconds;
            }
            else
            {
                Phase = ExhaustionFeedbackPhase.Hidden;
            }

            return;
        }

        if (Phase != ExhaustionFeedbackPhase.FadingOut)
        {
            return;
        }

        _remaining -= deltaTime;
        if (_remaining <= 0f)
        {
            Phase = ExhaustionFeedbackPhase.Hidden;
            _remaining = 0f;
        }
    }
}
