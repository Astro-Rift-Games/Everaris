public enum AbilityExecutionStopReason : byte
{
    Completed,
    Downed,
    Stun,
    Knockback,
    ParticipationEnded,
    ConfigurationUnavailable,
    Fall,

    /// <summary>The player ended an active continuous ability with its own slot.</summary>
    Deactivated,

    /// <summary>A continuous ability could not pay its next periodic cost.</summary>
    ResourceDepleted,

    /// <summary>The player of a periodic Mana ability disconnected (Doc 21 §8.2).</summary>
    Disconnected
}
