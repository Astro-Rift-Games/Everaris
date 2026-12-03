/// <summary>What the observed state asks of the exhaustion overlay on one rendered frame.</summary>
public enum ExhaustionFeedbackTarget
{
    /// <summary>Show nothing at once: unreadable object, downed or dead.</summary>
    Hidden,
    /// <summary>The player is exhausted: show the heavy breathing.</summary>
    Breathing,
    /// <summary>A live, readable player who is not exhausted: fade out what is showing.</summary>
    Recovered,
}
