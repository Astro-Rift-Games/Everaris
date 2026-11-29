using Fusion;

/// <summary>
/// Answers whether two players are initial teammates through the runner's <see cref="NetworkSpawnManager"/>.
/// Same contract the Downed revive uses (<see cref="RaidInitialAffiliationSnapshot.TryAreInitialTeammates"/>);
/// fails closed: any unresolved piece means "not teammates".
/// </summary>
internal static class AbilityAllyAffiliation
{
    public static bool AreInitialTeammates(PlayerCharacter left, PlayerCharacter right) =>
        TryAreInitialTeammates(left, right, out bool areTeammates) && areTeammates;

    public static bool TryAreInitialTeammates(PlayerCharacter left, PlayerCharacter right, out bool areTeammates)
    {
        areTeammates = false;
        if (left == null || right == null) return false;
        NetworkRunner runner = left.Runner;
        if (runner == null || runner != right.Runner) return false;
        return TryAreInitialTeammates(runner.GetComponent<NetworkSpawnManager>(), left, right, out areTeammates);
    }

    /// <summary>
    /// Same answer with the runner's <see cref="NetworkSpawnManager"/> already resolved by the caller, for per-tick
    /// loops that must not search components per candidate. <paramref name="spawnManager"/> must belong to the
    /// players' runner; a null manager (not resolved yet) is "unknown", never "teammates".
    /// </summary>
    public static bool TryAreInitialTeammates(NetworkSpawnManager spawnManager, PlayerCharacter left,
        PlayerCharacter right, out bool areTeammates)
    {
        areTeammates = false;
        if (spawnManager == null || left == null || right == null) return false;
        NetworkRunner runner = left.Runner;
        if (runner == null || runner != right.Runner) return false;
        return TryGetParticipantId(left, out RaidParticipantId leftId) &&
               TryGetParticipantId(right, out RaidParticipantId rightId) &&
               TryAreInitialTeammates(spawnManager, leftId, rightId, out areTeammates);
    }

    /// <summary>
    /// Same answer on committed participant identities, for sources whose avatar may no longer exist (a projectile
    /// in flight). Participant ids are stable for the whole Raid, including across Host Migration.
    /// </summary>
    public static bool TryAreInitialTeammates(NetworkRunner runner, RaidParticipantId left, RaidParticipantId right,
        out bool areTeammates)
    {
        areTeammates = false;
        return runner != null &&
               TryAreInitialTeammates(runner.GetComponent<NetworkSpawnManager>(), left, right, out areTeammates);
    }

    /// <summary>Participant-id variant of the resolved-manager overload; see its remarks.</summary>
    public static bool TryAreInitialTeammates(NetworkSpawnManager spawnManager, RaidParticipantId left,
        RaidParticipantId right, out bool areTeammates)
    {
        areTeammates = false;
        return spawnManager != null &&
               spawnManager.TryGetRaidInitialAffiliations(out RaidInitialAffiliationSnapshot affiliations) &&
               affiliations.TryAreInitialTeammates(left, right, out areTeammates);
    }

    public static bool TryGetParticipantId(PlayerCharacter character, out RaidParticipantId participantId)
    {
        participantId = default;
        return character != null && character.TryGetRaidParticipantId(out participantId);
    }
}
