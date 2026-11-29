/// <summary>
/// Facts about who fired a projectile, committed when it spawned. Interceptors and impact rules read these
/// instead of the shooter, so a flight keeps its affiliation after the shooter dies, extracts or despawns.
/// </summary>
public readonly struct ProjectileContactShooter
{
    /// <summary>The shooter was a creature (PvE enemy).</summary>
    public bool IsPveEnemy { get; }

    /// <summary>The shooter was a player avatar, whether or not its Raid participant could be resolved.</summary>
    public bool IsPlayer { get; }

    /// <summary>The shooter's Raid participant; invalid when the shooter was not a resolvable player.</summary>
    public RaidParticipantId Participant { get; }

    public ProjectileContactShooter(bool isPveEnemy, bool isPlayer, RaidParticipantId participant)
    {
        IsPveEnemy = isPveEnemy;
        IsPlayer = isPlayer;
        Participant = participant;
    }
}
