/// <summary>
/// Authoritative lifecycle state of a breakable floor site (Doc 24 §3.1, TASK-355).
/// Once Broken, the floor never restores during the expedition.
/// </summary>
public enum BreakableFloorState : byte
{
    /// <summary>Potential site not selected as active for this expedition (behaves as solid floor).</summary>
    Inactive = 0,

    /// <summary>Active breakable floor with positive integrity (may show wear cracks).</summary>
    Intact = 1,

    /// <summary>Integrity reached zero; 0.5s warning window before irreversible rupture.</summary>
    Warning = 2,

    /// <summary>Irreversibly broken; open pit connecting upper cota to lower receptor.</summary>
    Broken = 3
}

/// <summary>
/// Gameplay events evaluated against a breakable floor's integrity (Doc 24 §3.1).
/// </summary>
public enum BreakableFloorWearSource : byte
{
    StepEquivalent = 0,
    HeavyAttack = 1,
    GroundImpactAbility = 2,
    OtherAttackOrProjectile = 3
}
