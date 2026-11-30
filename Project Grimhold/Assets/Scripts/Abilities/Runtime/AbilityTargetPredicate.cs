using System;

/// <summary>
/// The single valid-enemy rule and the single valid-ally rule shared by ability start validation and ability
/// resolution. It owns no state and caches nothing.
/// </summary>
public static class AbilityTargetPredicate
{
    private static readonly Func<PlayerCharacter, PlayerCharacter, bool> InitialTeammates =
        AbilityAllyAffiliation.AreInitialTeammates;

    /// <summary>Resolves whether two players are initial teammates; false when the affiliation is unknown.</summary>
    internal delegate bool TeammateResolver(PlayerCharacter left, PlayerCharacter right, out bool areTeammates);

    private static readonly TeammateResolver ResolveInitialTeammates = AbilityAllyAffiliation.TryAreInitialTeammates;

    /// <summary>
    /// True when <paramref name="candidate"/> is a valid enemy of <paramref name="caster"/>: a creature target or a
    /// confirmed rival player (Downed included). Teammates and the caster never are, whatever the Friendly Fire
    /// setting: an ability's target restrictions take priority over it (Doc 15 section 6.2 and Doc 19 section 7.4).
    /// </summary>
    public static bool IsValidEnemy(PlayerCharacter caster, IDamageable candidate) =>
        IsValidEnemy(caster, candidate, ResolveInitialTeammates);

    /// <summary>
    /// Same rule for per-tick loops: <paramref name="spawnManager"/> is the caster runner's manager, resolved once
    /// by the caller, so no component is searched per candidate. A null manager means the affiliation is unknown
    /// (fails closed for players; creatures are unaffected).
    /// </summary>
    public static bool IsValidEnemy(PlayerCharacter caster, IDamageable candidate, NetworkSpawnManager spawnManager)
    {
        switch (ClassifyEnemy(caster, candidate, out PlayerCharacter player))
        {
            case EnemyKind.Creature: return true;
            case EnemyKind.Player:
                bool known = AbilityAllyAffiliation.TryAreInitialTeammates(spawnManager, caster, player,
                    out bool areTeammates);
                return IsRivalPlayerEligible(known, areTeammates);
            default: return false;
        }
    }

    /// <summary>Same rule with the teammate decision injected, so tests do not need Fusion.</summary>
    internal static bool IsValidEnemy(PlayerCharacter caster, IDamageable candidate, TeammateResolver resolveTeammates)
    {
        if (resolveTeammates == null) return false;
        switch (ClassifyEnemy(caster, candidate, out PlayerCharacter player))
        {
            case EnemyKind.Creature: return true;
            case EnemyKind.Player:
                bool known = resolveTeammates(caster, player, out bool areTeammates);
                return IsRivalPlayerEligible(known, areTeammates);
            default: return false;
        }
    }

    private enum EnemyKind { None, Creature, Player }

    /// <summary>
    /// The part of the enemy rule that needs no affiliation: a combatant that is not the caster, and either a
    /// creature target or another player whose rivalry the caller still has to confirm.
    /// </summary>
    private static EnemyKind ClassifyEnemy(PlayerCharacter caster, IDamageable candidate, out PlayerCharacter player)
    {
        player = null;
        if (caster == null || !IsValidCombatant(caster.Id, candidate)) return EnemyKind.None;
        if (candidate is IAbilityEnemyTarget) return EnemyKind.Creature;
        if (!(candidate is PlayerCharacter other) || ReferenceEquals(other, caster)) return EnemyKind.None;
        player = other;
        return EnemyKind.Player;
    }

    /// <summary>
    /// Creature-only variant for callers that only know the caster's <see cref="EntityId"/>; it never accepts a
    /// player because rivalry cannot be confirmed without the caster's affiliation.
    /// </summary>
    public static bool IsValidEnemy(EntityId casterId, IDamageable candidate) =>
        IsValidCombatant(casterId, candidate) && candidate is IAbilityEnemyTarget;

    /// <summary>
    /// Same rule for a caster known only by its committed Raid participant, such as a projectile whose shooter may
    /// already be gone. A player is an enemy only as a confirmed rival of <paramref name="casterParticipant"/>.
    /// </summary>
    public static bool IsValidEnemy(EntityId casterId, RaidParticipantId casterParticipant, IDamageable candidate)
    {
        if (!IsValidCombatant(casterId, candidate)) return false;
        return candidate is IAbilityEnemyTarget ||
               (candidate is PlayerCharacter player && IsConfirmedRival(casterParticipant, player));
    }

    /// <summary>
    /// Same rule for per-tick loops: the committed shooter's participant against a resolved
    /// <see cref="NetworkSpawnManager"/> (see <see cref="IsValidEnemy(PlayerCharacter, IDamageable, NetworkSpawnManager)"/>).
    /// </summary>
    public static bool IsValidEnemy(EntityId casterId, RaidParticipantId casterParticipant, IDamageable candidate,
        NetworkSpawnManager spawnManager)
    {
        if (!IsValidCombatant(casterId, candidate)) return false;
        return candidate is IAbilityEnemyTarget ||
               (candidate is PlayerCharacter player && IsConfirmedRival(casterParticipant, player, spawnManager));
    }

    /// <summary>True when <paramref name="player"/>'s initial affiliation is known and is not that of <paramref name="participant"/>.</summary>
    internal static bool IsConfirmedRival(RaidParticipantId participant, PlayerCharacter player) =>
        player != null && participant.IsValid && player.Runner != null &&
        IsConfirmedRival(participant, player, player.Runner.GetComponent<NetworkSpawnManager>());

    /// <summary>Same rule with the runner's <see cref="NetworkSpawnManager"/> resolved by the caller.</summary>
    internal static bool IsConfirmedRival(RaidParticipantId participant, PlayerCharacter player,
        NetworkSpawnManager spawnManager)
    {
        if (!participant.IsValid || player == null ||
            !AbilityAllyAffiliation.TryGetParticipantId(player, out RaidParticipantId playerParticipant)) return false;
        bool known = AbilityAllyAffiliation.TryAreInitialTeammates(spawnManager, participant, playerParticipant,
            out bool areTeammates);
        return IsRivalPlayerEligible(known, areTeammates);
    }

    /// <summary>Common state conditions: not the caster, can receive damage and, for characters, alive.</summary>
    internal static bool IsValidCombatant(EntityId casterId, IDamageable candidate)
    {
        if (candidate == null || candidate.Id == casterId) return false;
        if (!candidate.CanReceiveDamage) return false;
        return !(candidate is ICharacter character) || character.IsAlive;
    }

    /// <summary>
    /// True when <paramref name="candidate"/> is a valid ally of <paramref name="caster"/>: the caster itself or an
    /// initial teammate, and alive. Downed allies stay valid here; particular conditions (for example "not Downed")
    /// belong to the concrete ability.
    /// </summary>
    public static bool IsValidAlly(PlayerCharacter caster, PlayerCharacter candidate) =>
        IsValidAlly(caster, candidate, InitialTeammates);

    /// <summary>Same rule with the teammate decision injected, so tests do not need Fusion.</summary>
    internal static bool IsValidAlly(PlayerCharacter caster, PlayerCharacter candidate,
        Func<PlayerCharacter, PlayerCharacter, bool> areInitialTeammates)
    {
        if (caster == null || candidate == null) return false;
        bool isCaster = ReferenceEquals(caster, candidate);
        bool isAlive = candidate.IsAlive;
        return IsAllyEligible(isCaster, isAlive, isAlive && !isCaster && areInitialTeammates(caster, candidate));
    }

    /// <summary>The ally rule on already-resolved facts: alive, and either the caster or an initial teammate.</summary>
    internal static bool IsAllyEligible(bool isCaster, bool isAlive, bool isInitialTeammate) =>
        isAlive && (isCaster || isInitialTeammate);

    /// <summary>
    /// The rival rule on already-resolved facts: the initial affiliation is known and is not a teammate. An
    /// unresolved affiliation is never evidence of hostility (fails closed).
    /// </summary>
    internal static bool IsRivalPlayerEligible(bool affiliationKnown, bool isInitialTeammate) =>
        affiliationKnown && !isInitialTeammate;
}
