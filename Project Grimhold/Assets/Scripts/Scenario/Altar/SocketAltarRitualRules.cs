using Fusion;

/// <summary>
/// Pure decisions of the Dungeon socket Altar ritual (Doc 25 section 7, TASK-349 S2 and S3). <see cref="NetworkSocketAltar"/>
/// gathers a snapshot of the Altar and of the occupant on State Authority and applies the verdict; nothing here reads Fusion state,
/// a clock or a component, so every rule is covered by EditMode tests. The unlock cost and the socket maximum are not decided here:
/// <see cref="SocketAltarRules"/> owns them.
/// </summary>
public static class SocketAltarRitualRules
{
    /// <summary>
    /// Verdict on a new request. A spent Altar rejects everybody (S2: "Uso global único por instancia"); a reserved one rejects the
    /// second player (S3: "Un segundo jugador no puede usar un Altar reservado"). Otherwise the requester must be able to act: in
    /// the session, alive, not Downed and within reach. <see cref="SocketAltarOutcomeReason.None"/> accepts.
    /// </summary>
    public static SocketAltarOutcomeReason EvaluateRequest(bool isSpent, bool isReserved, in SocketAltarActorSnapshot actor)
    {
        if (isSpent) return SocketAltarOutcomeReason.Spent;
        if (isReserved) return SocketAltarOutcomeReason.Reserved;
        return ActorProblem(actor, false);
    }

    /// <summary>
    /// Verdict on one tick of a reserved ritual: interrupted by a disconnect, death, Downed, damage since the start or leaving the
    /// range (in that order), completed when the timer expired and nothing interrupted, otherwise keep waiting. An interruption
    /// always wins over a deadline reached on the same tick.
    /// </summary>
    public static SocketAltarTickVerdict EvaluateTick(bool timerExpired, in SocketAltarActorSnapshot actor)
    {
        SocketAltarOutcomeReason problem = ActorProblem(actor, true);
        if (problem != SocketAltarOutcomeReason.None) return SocketAltarTickVerdict.Interrupt(problem);
        return timerExpired ? SocketAltarTickVerdict.Complete : SocketAltarTickVerdict.Continue;
    }

    /// <summary>
    /// A cancel is accepted only from the occupant: the avatar that holds the reservation. The ids are the raw values of the avatar
    /// <see cref="NetworkId"/>s; zero means no avatar, so an Altar nobody holds ignores every cancel.
    /// </summary>
    public static bool AcceptsCancel(bool isReserved, uint occupantAvatarId, uint requesterAvatarId) =>
        isReserved && occupantAvatarId != 0u && occupantAvatarId == requesterAvatarId;

    /// <summary>
    /// A request names the avatar it acts for. It is honored only when that avatar belongs to the RPC sender: the avatar's Input
    /// Authority is the sender's player. Nobody can act for an avatar that has no player, and a missing sender never matches.
    /// </summary>
    public static bool IsAvatarOfSender(PlayerRef avatarInputAuthority, PlayerRef rpcSource) =>
        !rpcSource.IsNone && !avatarInputAuthority.IsNone && avatarInputAuthority == rpcSource;

    /// <summary>
    /// True when the avatar received damage after the ritual started. The replicated value is the tick of the last damage plus one
    /// (zero: never damaged), so any change from the value read at the start is a new hit.
    /// </summary>
    public static bool WasDamagedSince(int lastDamageTickPlusOneAtStart, int lastDamageTickPlusOneNow) =>
        lastDamageTickPlusOneNow != lastDamageTickPlusOneAtStart;

    /// <summary>
    /// A reserved ritual this instance never started was copied from a previous Host (Host Migration). It is cancelled without
    /// cost on the first forward tick, exactly as a restored lockpick channel is: the occupant ids of the previous Host mean
    /// nothing here (S6, assumption A4).
    /// </summary>
    public static bool ShouldDiscardInheritedRitual(bool ritualIsActive, bool thisInstanceStartedIt) =>
        ritualIsActive && !thisInstanceStartedIt;

    /// <summary>
    /// Whether the interaction pipeline lets this interactor through (the panel opens). Spent: nobody. Reserved: only the occupant.
    /// </summary>
    public static bool IsUsable(bool isSpent, bool isReserved, bool interactorIsOccupant) =>
        !isSpent && (!isReserved || interactorIsOccupant);

    /// <summary>
    /// A rejection reaches only the requesting player: through the local queue when that player is the one running this peer (or
    /// the server itself asked), through a targeted RPC otherwise. It mirrors how interaction results reach their owner.
    /// </summary>
    public static bool DeliversRejectionLocally(PlayerRef requester, PlayerRef localPlayer) =>
        requester.IsNone || requester == localPlayer;

    private static SocketAltarOutcomeReason ActorProblem(in SocketAltarActorSnapshot actor, bool ritualRunning)
    {
        if (!actor.IsConnected) return SocketAltarOutcomeReason.Disconnected;
        if (!actor.IsAlive) return SocketAltarOutcomeReason.Dead;
        if (actor.IsDowned) return SocketAltarOutcomeReason.Downed;
        if (ritualRunning && actor.WasDamagedSinceStart) return SocketAltarOutcomeReason.Damage;
        return actor.IsInRange ? SocketAltarOutcomeReason.None : SocketAltarOutcomeReason.OutOfRange;
    }
}
