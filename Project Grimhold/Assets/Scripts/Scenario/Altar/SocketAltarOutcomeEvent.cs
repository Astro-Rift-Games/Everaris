using Fusion;

/// <summary>
/// One observable result of the socket Altar, raised on every peer from <c>NetworkSocketAltar.OutcomeObserved</c> during Render
/// (TASK-349 T2). It is presentation only: it never advances the simulation. <see cref="Player"/> is the player the outcome concerns
/// (the occupant of a completed or interrupted ritual, the requester of a rejection), so a peer shows a rejection only when
/// <see cref="Player"/> is its own local player.
/// </summary>
public readonly struct SocketAltarOutcomeEvent
{
    /// <summary>The replicated sequence of a completed or interrupted ritual; zero for a rejection, which is not replicated.</summary>
    public readonly int Sequence;
    public readonly SocketAltarOutcomeKind Kind;
    public readonly SocketAltarOutcomeReason Reason;
    /// <summary>The unlock rule that refused the request when <see cref="Reason"/> is <see cref="SocketAltarOutcomeReason.RuleRejected"/>.</summary>
    public readonly SocketAltarFailure RuleFailure;
    public readonly PlayerRef Player;
    public readonly int Tick;

    public SocketAltarOutcomeEvent(int sequence, SocketAltarOutcomeKind kind, SocketAltarOutcomeReason reason, SocketAltarFailure ruleFailure,
        PlayerRef player, int tick)
    {
        Sequence = sequence;
        Kind = kind;
        Reason = reason;
        RuleFailure = ruleFailure;
        Player = player;
        Tick = tick;
    }
}
