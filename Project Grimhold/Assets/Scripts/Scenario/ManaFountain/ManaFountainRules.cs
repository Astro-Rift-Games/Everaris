/// <summary>
/// Outcome of attempting to begin a Mana Fountain channel.
/// </summary>
public enum ManaFountainStartVerdict : byte
{
    Accepted = 0,
    InvalidConfiguration = 1,
    Recharging = 2,
    InUse = 3,
    ManaAlreadyFull = 4,
    InteractorUnavailable = 5
}

/// <summary>
/// Tick-level evaluation action for an active Mana Fountain channel.
/// </summary>
public enum ManaFountainTickAction : byte
{
    Continue = 0,
    Interrupt = 1,
    Complete = 2
}

/// <summary>
/// Authoritative reason why an active Mana Fountain channel was interrupted without restoring Mana or starting recharge.
/// </summary>
public enum ManaFountainInterruptReason : byte
{
    None = 0,
    Disconnected = 1,
    Dead = 2,
    Downed = 3,
    Stunned = 4,
    Defending = 5,
    Extracted = 6,
    IncompatibleAction = 7,
    Damage = 8,
    Moved = 9,
    OutOfRange = 10,
    ManaAlreadyFull = 11,
    MatchEnded = 12
}

/// <summary>
/// Authoritative per-tick snapshot of the actor channeling a Mana Fountain.
/// </summary>
public readonly struct ManaFountainActorSnapshot
{
    public bool IsPresent { get; }
    public bool IsAlive { get; }
    public bool IsDowned { get; }
    public bool IsStunned { get; }
    public bool IsDefending { get; }
    public bool IsExtracted { get; }
    public bool HasIncompatibleAction { get; }
    public bool TookDamage { get; }
    public bool HasMoved { get; }
    public bool IsInRange { get; }
    public bool HasManaRoom { get; }

    public ManaFountainActorSnapshot(
        bool isPresent,
        bool isAlive,
        bool isDowned,
        bool isStunned,
        bool isDefending,
        bool isExtracted,
        bool hasIncompatibleAction,
        bool tookDamage,
        bool hasMoved,
        bool isInRange,
        bool hasManaRoom)
    {
        IsPresent = isPresent;
        IsAlive = isAlive;
        IsDowned = isDowned;
        IsStunned = isStunned;
        IsDefending = isDefending;
        IsExtracted = isExtracted;
        HasIncompatibleAction = hasIncompatibleAction;
        TookDamage = tookDamage;
        HasMoved = hasMoved;
        IsInRange = isInRange;
        HasManaRoom = hasManaRoom;
    }
}

/// <summary>
/// Result of <see cref="ManaFountainRules.EvaluateTick"/>.
/// </summary>
public readonly struct ManaFountainTickVerdict
{
    public ManaFountainTickAction Action { get; }
    public ManaFountainInterruptReason Reason { get; }

    public ManaFountainTickVerdict(ManaFountainTickAction action, ManaFountainInterruptReason reason)
    {
        Action = action;
        Reason = reason;
    }
}

/// <summary>
/// Pure, deterministic rules for the Dungeon Mana Fountain (Doc 21 §5.3-5.6 &amp; §12, Doc 17 §7.3, US-97).
/// </summary>
public static class ManaFountainRules
{
    /// <summary>Provisional Inspector default matching the Doc 21 §10 reference example (+40 Mana).</summary>
    public const float DefaultRestoreAmount = 40f;

    /// <summary>Provisional Inspector default channel duration before instant Mana restoration.</summary>
    public const float DefaultInteractionDurationSeconds = 2.5f;

    /// <summary>Provisional Inspector default shared recharge duration between uses.</summary>
    public const float DefaultRechargeDurationSeconds = 60f;

    public static bool IsValidConfiguration(
        float restoreAmount,
        float interactionDurationSeconds,
        float rechargeDurationSeconds)
    {
        return float.IsFinite(restoreAmount) && restoreAmount > 0f &&
               float.IsFinite(interactionDurationSeconds) && interactionDurationSeconds > 0f &&
               float.IsFinite(rechargeDurationSeconds) && rechargeDurationSeconds > 0f;
    }

    public static bool HasManaRoom(float currentMana, float maximumMana)
    {
        return float.IsFinite(currentMana) && float.IsFinite(maximumMana) &&
               maximumMana > 0f && currentMana < maximumMana;
    }

    public static ManaFountainStartVerdict EvaluateStart(
        bool isConfigurationValid,
        bool isRecharging,
        bool isInUse,
        bool isActorEligible,
        float currentMana,
        float maximumMana)
    {
        if (!isConfigurationValid)
        {
            return ManaFountainStartVerdict.InvalidConfiguration;
        }

        if (isRecharging)
        {
            return ManaFountainStartVerdict.Recharging;
        }

        if (isInUse)
        {
            return ManaFountainStartVerdict.InUse;
        }

        if (!isActorEligible)
        {
            return ManaFountainStartVerdict.InteractorUnavailable;
        }

        if (!HasManaRoom(currentMana, maximumMana))
        {
            return ManaFountainStartVerdict.ManaAlreadyFull;
        }

        return ManaFountainStartVerdict.Accepted;
    }

    /// <summary>
    /// Evaluates one post-simulation tick of an active Mana Fountain channel.
    /// Any interruption beats a deadline reached on the same tick.
    /// </summary>
    public static ManaFountainTickVerdict EvaluateTick(bool timerExpired, in ManaFountainActorSnapshot actor)
    {
        if (!actor.IsPresent)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.Disconnected);
        }

        if (!actor.IsAlive)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.Dead);
        }

        if (actor.IsDowned)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.Downed);
        }

        if (actor.IsStunned)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.Stunned);
        }

        if (actor.IsDefending)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.Defending);
        }

        if (actor.IsExtracted)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.Extracted);
        }

        if (actor.HasIncompatibleAction)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.IncompatibleAction);
        }

        if (actor.TookDamage)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.Damage);
        }

        if (actor.HasMoved)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.Moved);
        }

        if (!actor.IsInRange)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.OutOfRange);
        }

        if (!actor.HasManaRoom)
        {
            return new ManaFountainTickVerdict(ManaFountainTickAction.Interrupt, ManaFountainInterruptReason.ManaAlreadyFull);
        }

        return timerExpired
            ? new ManaFountainTickVerdict(ManaFountainTickAction.Complete, ManaFountainInterruptReason.None)
            : new ManaFountainTickVerdict(ManaFountainTickAction.Continue, ManaFountainInterruptReason.None);
    }

    /// <summary>
    /// Host Migration snapshot copy transfers in-flight channel timers whose occupant EntityId belongs
    /// to the lost runner. The new Host cancels inherited channels without restoring Mana or triggering recharge.
    /// </summary>
    public static bool ShouldDiscardInheritedChannel(bool isInUse, bool channelStartedHere) =>
        isInUse && !channelStartedHere;
}
