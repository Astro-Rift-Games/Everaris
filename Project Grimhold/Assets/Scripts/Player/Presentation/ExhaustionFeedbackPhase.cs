/// <summary>Visual phase of the exhaustion overlay.</summary>
public enum ExhaustionFeedbackPhase
{
    Hidden,
    Breathing,
    /// <summary>Emission stopped after recovery; the overlay stays active while the last puffs fade.</summary>
    FadingOut,
}
