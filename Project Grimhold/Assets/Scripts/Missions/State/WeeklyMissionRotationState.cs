using System;
using System.Collections.Generic;

[Serializable]
public readonly struct ExpiredWeeklyMissionRecord
{
    public string WeekId { get; }
    public MissionId MissionId { get; }
    public MissionState PreviousState { get; }
    public int CurrentAmount { get; }
    public int RequiredAmount { get; }

    public ExpiredWeeklyMissionRecord(
        string weekId,
        MissionId missionId,
        MissionState previousState,
        int currentAmount,
        int requiredAmount)
    {
        WeekId = weekId ?? string.Empty;
        MissionId = missionId;
        PreviousState = previousState;
        CurrentAmount = currentAmount;
        RequiredAmount = requiredAmount;
    }
}

/// <summary>
/// Persisted per-profile snapshot of the active global weekly mission cycle and recent expired records.
/// </summary>
public sealed class WeeklyMissionRotationState
{
    public const int MaxExpiredHistory = 21;

    public string RotationWindowId { get; set; } = string.Empty;
    public string CycleStartUtcIso { get; set; } = string.Empty;
    public string ExpiresAtUtcIso { get; set; } = string.Empty;
    public List<MissionId> ActiveWeeklyMissionIds { get; } = new();
    public List<ExpiredWeeklyMissionRecord> ExpiredHistory { get; } = new();

    public bool HasActiveRotation => !string.IsNullOrEmpty(RotationWindowId) && ActiveWeeklyMissionIds.Count > 0;

    public bool ContainsWeeklyMission(MissionId id)
    {
        for (int i = 0; i < ActiveWeeklyMissionIds.Count; i++)
        {
            if (ActiveWeeklyMissionIds[i] == id) return true;
        }
        return false;
    }

    public WeeklyMissionRotationState Clone()
    {
        var copy = new WeeklyMissionRotationState
        {
            RotationWindowId = RotationWindowId ?? string.Empty,
            CycleStartUtcIso = CycleStartUtcIso ?? string.Empty,
            ExpiresAtUtcIso = ExpiresAtUtcIso ?? string.Empty
        };
        copy.ActiveWeeklyMissionIds.AddRange(ActiveWeeklyMissionIds);
        copy.ExpiredHistory.AddRange(ExpiredHistory);
        return copy;
    }
}
