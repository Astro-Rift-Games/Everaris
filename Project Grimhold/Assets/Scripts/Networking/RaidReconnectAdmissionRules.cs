/// <summary>
/// Outcome of the Host reconnect admission rule.
/// </summary>
public enum RaidReconnectAdmissionDecision
{
    /// <summary>The reconnect is refused.</summary>
    Reject,

    /// <summary>The retained participant is still Raiding and is rebound with its avatar.</summary>
    AdmitRaiding,

    /// <summary>
    /// The retained participant was defeated while disconnected. It is rebound without an avatar so the
    /// client reaches the defeated flow with its already resolved result (TASK-327).
    /// </summary>
    AdmitDefeated
}

/// <summary>
/// Pure Host rule that decides whether a reconnecting profile is readmitted. It is shared by the
/// connection-request gate and the arrival gate; only the arrival gate carries the SEC-59.4 reservation
/// proof, because the connection request cannot prove it yet.
/// </summary>
public static class RaidReconnectAdmissionRules
{
    /// <summary>Decision at the connection-request gate, which has no reservation proof.</summary>
    /// <param name="isTerminal">The profile's departure for this generation is marked terminal.</param>
    /// <param name="retainedState">State of the participant retained for the profile, or null when none is retained.</param>
    /// <param name="generationMatches">The reconnect payload names the participant's Raid generation.</param>
    public static RaidReconnectAdmissionDecision EvaluateConnectionRequest(
        bool isTerminal,
        RaidParticipantState? retainedState,
        bool generationMatches)
    {
        if (isTerminal || !generationMatches || !retainedState.HasValue)
        {
            return RaidReconnectAdmissionDecision.Reject;
        }

        return retainedState.Value switch
        {
            RaidParticipantState.Raiding => RaidReconnectAdmissionDecision.AdmitRaiding,
            RaidParticipantState.Defeated => RaidReconnectAdmissionDecision.AdmitDefeated,
            _ => RaidReconnectAdmissionDecision.Reject
        };
    }

    /// <summary>Decision at the arrival gate, which also requires the SEC-59.4 reservation proof.</summary>
    /// <param name="isReservationProofValid">The payload proves the participant's loadout reservation.</param>
    public static RaidReconnectAdmissionDecision EvaluateArrival(
        bool isTerminal,
        RaidParticipantState? retainedState,
        bool generationMatches,
        bool isReservationProofValid)
    {
        return isReservationProofValid
            ? EvaluateConnectionRequest(isTerminal, retainedState, generationMatches)
            : RaidReconnectAdmissionDecision.Reject;
    }
}
