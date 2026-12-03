/// <summary>
/// Pure rules for the exhaustion tell, shared by the visual overlay and the breathing audio loop so the two can never
/// disagree about when a player is "breathing heavily".
/// </summary>
/// <remarks>
/// The tell is a level, not an event: a player who is already exhausted the first time they are observed (late join,
/// Host Migration restore, respawn of the proxy) shows the steady state, and nothing is ever emitted as a one-shot
/// burst. That is why <c>SprintFeedbackEdgeDetector</c> is not reused here: its baseline rule swallows the first
/// observation, which would hide the tell exactly on those frames.
/// </remarks>
public static class ExhaustionFeedbackRules
{
    /// <summary>
    /// <see cref="ExhaustionFeedbackTarget.Hidden"/> when the object is unreadable, the player is dead or downed;
    /// otherwise breathing while exhausted and recovered once it is not.
    /// </summary>
    public static ExhaustionFeedbackTarget Resolve(IPlayerPresentationState state)
    {
        // IsAlive is not guarded against an invalid object (CharacterBase.IsAlive is true then), so readability first.
        if (state == null || !state.IsAimReadable || !state.IsAlive || state.IsDowned)
        {
            return ExhaustionFeedbackTarget.Hidden;
        }

        return state.IsExhausted ? ExhaustionFeedbackTarget.Breathing : ExhaustionFeedbackTarget.Recovered;
    }
}
