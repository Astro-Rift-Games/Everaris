/// <summary>Kind of the latest effective contribution; None is the uninitialized sentinel.</summary>
/// <remarks>Packed three bits per participant slot: at most eight values, None included.</remarks>
public enum CombatContributionKind : byte
{
    None,
    Damage,
    Healing,
    Empower,
    /// <summary>An accepted crowd-control application on the target (Stun, Immobilization).</summary>
    CrowdControl,
    /// <summary>An effective debuff on the target. No MVP player debuff emits it yet.</summary>
    Debuff,
    /// <summary>Support: a Purification that removed at least one purifiable state from an ally.</summary>
    Purification
}
