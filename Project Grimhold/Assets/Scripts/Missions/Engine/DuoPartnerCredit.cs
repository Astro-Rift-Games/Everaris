/// <summary>
/// Eligibility and recording of PvP mission credit for the killer's initial-team partner
/// (Doc 12 §8.2: PvP is shared; §8.3: same Duo and same relevant zone). Presence is approximated by the
/// shared, non-empty <c>RaidGenerationId</c> (MissionSystemArchitecture §5); no distance is used.
/// </summary>
public static class DuoPartnerCredit
{
    public static bool IsEligible(
        bool sameInitialTeam,
        RaidParticipantId killer,
        RaidParticipantId partner,
        RaidParticipantId victim,
        string killerRaidGenerationId,
        string partnerRaidGenerationId,
        bool partnerRaiding)
    {
        return sameInitialTeam &&
               partnerRaiding &&
               partner.IsValid &&
               partner != killer &&
               partner != victim &&
               !string.IsNullOrEmpty(killerRaidGenerationId) &&
               string.Equals(killerRaidGenerationId, partnerRaidGenerationId, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// State Authority only. Records one companion <see cref="ObjectiveFamily.PvP"/> contribution for every
    /// eligible initial teammate of <paramref name="killer"/>. Call exactly once per valid kill.
    /// </summary>
    public static void RecordPvpPartnerCredit(
        NetworkSpawnManager spawnManager,
        NetworkRaidParticipant killer,
        RaidParticipantId victim,
        string uniqueKey = null)
    {
        if (spawnManager == null || killer == null ||
            !spawnManager.TryGetRaidInitialAffiliations(out RaidInitialAffiliationSnapshot affiliations))
        {
            return;
        }

        string killerGeneration = killer.RaidGenerationId.ToString();
        string effectiveKey = !string.IsNullOrEmpty(uniqueKey)
            ? uniqueKey
            : $"pvp:{killerGeneration}:{victim.Value}";

        for (int i = 0; i < RaidSessionRules.MaxParticipants; i++)
        {
            if (!RaidParticipantId.TryCreate(i + 1, out RaidParticipantId partnerId) ||
                !affiliations.TryAreInitialTeammates(killer.RaidParticipantId, partnerId, out bool sameTeam) ||
                !spawnManager.TryGetRaidParticipant(partnerId, out NetworkRaidParticipant partner) ||
                !IsEligible(
                    sameTeam,
                    killer.RaidParticipantId,
                    partnerId,
                    victim,
                    killerGeneration,
                    partner.RaidGenerationId.ToString(),
                    partner.State == RaidParticipantState.Raiding))
            {
                continue;
            }

            partner.GetComponent<PlayerMissionContributionLedger>()?.RecordContribution(
                ObjectiveFamily.PvP, 1, null, null, isCompanionContribution: true, uniqueKey: effectiveKey);
        }
    }
}
