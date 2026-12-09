using System;
using System.Threading.Tasks;
using Grimhold.Backend;
using UnityEngine;

/// <summary>
/// Records Town activities (trade, equipment upgrade, gem operations/fusion) onto active missions locally
/// and synchronizes Dungeon/Town weekly progress to the authoritative backend when authenticated (US-99 / TASK-379).
/// </summary>
public static class TownMissionProgressReporter
{
    public static void TryReportTownActivity(
        LocalProfileStore store,
        string targetId,
        string eventId,
        int amount = 1)
    {
        if (store == null || !store.IsAvailable || string.IsNullOrEmpty(targetId) || amount <= 0)
        {
            return;
        }

        string effectiveEventId = string.IsNullOrEmpty(eventId) ? Guid.NewGuid().ToString("N") : eventId;
        var contribution = new MissionContributionEvent(
            ObjectiveFamily.ActividadPueblo,
            amount,
            store.ProfileId,
            targetId,
            "Town",
            isCompanionContribution: false,
            eventId: effectiveEventId);

        store.TryApplyMissionProgress(contribution);
        TrySyncContributionRemote(contribution, store);
    }

    public static void TrySyncContributionRemote(in MissionContributionEvent contribution, LocalProfileStore store = null)
    {
        if (!Application.isPlaying ||
            ApplicationAuthContext.Instance == null ||
            string.IsNullOrEmpty(ApplicationAuthContext.Instance.Token))
        {
            return;
        }

        BackendConfiguration config = BackendConfigurationProvider.Resolve();
        if (config == null)
        {
            return;
        }

        string token = ApplicationAuthContext.Instance.Token;
        string eventId = string.IsNullOrEmpty(contribution.EventId) ? Guid.NewGuid().ToString("N") : contribution.EventId;
        string family = contribution.Family.ToString();
        string targetId = contribution.TargetId ?? string.Empty;
        int amount = Math.Max(1, contribution.Amount);
        string occurredAtUtc = DateTimeOffset.UtcNow.ToString("O");

        _ = SyncAndApplyAsync(config, token, store, eventId, family, targetId, amount, occurredAtUtc);
    }

    private static async Task SyncAndApplyAsync(
        BackendConfiguration config,
        string token,
        LocalProfileStore store,
        string eventId,
        string family,
        string targetId,
        int amount,
        string occurredAtUtc)
    {
        try
        {
            var (success, data, _) = await MissionClient.RecordWeeklyProgressAsync(
                config, token, eventId, family, targetId, amount, occurredAtUtc);
            if (success && data != null && store != null && store.IsAvailable)
            {
                store.ApplyRemoteWeeklyMissions(data);
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[TownMissionProgressReporter] Remote weekly progress sync skipped: {ex.Message}");
        }
    }
}
