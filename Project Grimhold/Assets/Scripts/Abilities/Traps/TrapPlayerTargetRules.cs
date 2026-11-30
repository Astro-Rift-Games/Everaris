/// <summary>Trap-only rival targeting; ordinary ability enemy areas remain creature-only.</summary>
public static class TrapPlayerTargetRules
{
    public static bool IsEligible(bool isSelf, bool canReceiveStatusEffects, bool affiliationKnown,
        bool isInitialTeammate, bool isProtected) =>
        !isSelf && canReceiveStatusEffects &&
        AbilityTargetPredicate.IsRivalPlayerEligible(affiliationKnown, isInitialTeammate) && !isProtected;

    /// <summary>
    /// True when <paramref name="candidate"/> is a confirmed, living, unprotected rival of the trap's committed
    /// caster. The caster is known only by the Raid participant committed at placement, so the rule holds after the
    /// caster's avatar is gone (extraction, Definitive Defeat, disconnect). An unresolved affiliation fails closed.
    /// </summary>
    internal static bool IsValidTarget(RaidParticipantId casterParticipant, PlayerCharacter candidate,
        NetworkSpawnManager spawnManager)
    {
        if (!casterParticipant.IsValid || candidate == null) return false;
        if (!candidate.TryGetComponent(out PlayerImmobilizationNetworkEffect effect) ||
            !effect.IsReadyToApply) return false;
        if (!AbilityAllyAffiliation.TryGetParticipantId(candidate, out RaidParticipantId candidateParticipant)) return false;

        bool known = AbilityAllyAffiliation.TryAreInitialTeammates(spawnManager, casterParticipant,
            candidateParticipant, out bool teammates);
        return IsEligible(casterParticipant == candidateParticipant, candidate.CanReceiveStatusEffects, known,
            teammates, effect.IsProtectedFromApplication);
    }
}
