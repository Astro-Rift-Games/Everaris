/// <summary>
/// Combat contribution of a damage source whose avatar is gone. The damage pipeline credits only a source that is
/// still registered as a player, so an effect that outlives its owner (an ability projectile, trap damage) credits
/// the participant it committed.
/// </summary>
internal static class GoneSourceContribution
{
    /// <summary>
    /// Records damage by <paramref name="participant"/> on <paramref name="target"/> when the avatar behind
    /// <paramref name="sourceId"/> is no longer registered. The participant must be a confirmed rival, and the hit
    /// that puts the target into Downed contributes to nothing, as for any other damage.
    /// </summary>
    public static bool TryRecord(EntityRegistry registry, EntityId sourceId, RaidParticipantId participant,
        PlayerCharacter target, int simulationTick)
    {
        if (registry == null || target == null || !participant.IsValid || target.IsDowned) return false;
        if (registry.TryGetDamageable(sourceId, out IDamageable source) && source is PlayerCharacter) return false;
        if (!registry.TryGetCombatContributionTracker(target.Id, out ICombatContributionTracker tracker) ||
            !AbilityTargetPredicate.IsConfirmedRival(participant, target)) return false;

        tracker.TryRecordContribution(participant, simulationTick);
        return true;
    }
}
