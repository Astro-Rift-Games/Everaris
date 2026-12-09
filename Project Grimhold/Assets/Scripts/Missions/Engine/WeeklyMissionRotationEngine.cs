using System;
using System.Collections.Generic;

/// <summary>
/// Pure C# domain engine for global weekly mission window calculation and deterministic selection
/// matching backend WeeklyMissionRotationService.js (US-99 / TASK-378).
/// </summary>
public static class WeeklyMissionRotationEngine
{
    public static WeeklyRotationWindow ComputeWindow(
        DateTimeOffset utcNow,
        WeeklyMissionRotationConfig config = null)
    {
        var effective = config ?? WeeklyMissionRotationConfig.Default;
        DateTimeOffset normalizedNow = utcNow.ToUniversalTime();
        DateTime utc = normalizedNow.UtcDateTime;

        var candidateDayAnchor = new DateTimeOffset(
            utc.Year,
            utc.Month,
            utc.Day,
            effective.ResetHourUtc,
            effective.ResetMinuteUtc,
            0,
            TimeSpan.Zero);

        int daysSinceResetDay = ((int)utc.DayOfWeek - (int)effective.ResetDayOfWeekUtc + 7) % 7;
        DateTimeOffset cycleStartUtc = candidateDayAnchor.AddDays(-daysSinceResetDay);
        if (cycleStartUtc > normalizedNow)
        {
            cycleStartUtc = cycleStartUtc.AddDays(-effective.CycleDurationDays);
        }

        DateTimeOffset nextResetUtc = cycleStartUtc.AddDays(effective.CycleDurationDays);
        return new WeeklyRotationWindow(cycleStartUtc, nextResetUtc);
    }

    public static List<MissionDefinition> SelectWeeklyMissions(
        IReadOnlyList<MissionDefinition> catalogDefinitions,
        WeeklyRotationWindow window,
        WeeklyMissionRotationConfig config = null)
    {
        var result = new List<MissionDefinition>();
        if (catalogDefinitions == null || string.IsNullOrEmpty(window.WindowId))
        {
            return result;
        }

        var effective = config ?? WeeklyMissionRotationConfig.Default;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pool = new List<(MissionDefinition def, uint hash)>();

        for (int i = 0; i < catalogDefinitions.Count; i++)
        {
            MissionDefinition def = catalogDefinitions[i];
            if (def == null || def.Type != MissionType.Semanal || !def.MissionId.IsValid)
            {
                continue;
            }
            if (!seen.Add(def.Id))
            {
                continue;
            }

            uint hash = ComputeStableHash($"weekly:{window.WindowId}:{def.Id}");
            pool.Add((def, hash));
        }

        pool.Sort((a, b) =>
        {
            int hashCmp = a.hash.CompareTo(b.hash);
            if (hashCmp != 0) return hashCmp;
            return string.CompareOrdinal(a.def.Id, b.def.Id);
        });

        int takeCount = Math.Min(effective.ActiveMissionCount, pool.Count);
        for (int i = 0; i < takeCount; i++)
        {
            result.Add(pool[i].def);
        }

        return result;
    }

    public static List<MissionDefinition> SelectWeeklyMissions(
        MissionDefinitionCatalog catalog,
        WeeklyRotationWindow window,
        WeeklyMissionRotationConfig config = null)
    {
        return catalog == null
            ? new List<MissionDefinition>()
            : SelectWeeklyMissions(catalog.Definitions, window, config);
    }

    /// <summary>
    /// Unsigned 32-bit FNV-1a identical to backend WeeklyMissionRotationService.fnv1a32.
    /// </summary>
    public static uint ComputeStableHash(string value)
    {
        unchecked
        {
            uint hash = 2166136261u;
            if (value == null) return hash;
            for (int i = 0; i < value.Length; i++)
            {
                hash ^= value[i];
                hash *= 16777619u;
            }
            return hash;
        }
    }
}
