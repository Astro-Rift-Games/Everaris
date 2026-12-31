/// <summary>Decides which authoritative ability outcomes are worth a one-shot owner notification.</summary>
public static class AbilityFeedbackPolicy
{
    public static bool ShouldNotifyRejection(AbilityActivationFailure failure) =>
        failure != AbilityActivationFailure.None;

    /// <summary>
    /// Completion, voluntary deactivation and participation teardown are visible from confirmed state, and a
    /// disconnected owner cannot receive a cue; only unexpected stops need one.
    /// </summary>
    public static bool ShouldNotifyInterruption(AbilityExecutionStopReason reason) =>
        reason != AbilityExecutionStopReason.Completed && reason != AbilityExecutionStopReason.ParticipationEnded &&
        reason != AbilityExecutionStopReason.Deactivated && reason != AbilityExecutionStopReason.Disconnected;
}
