using System;
using System.Collections.Generic;

/// <summary>
/// Pure domain engine that evaluates mission events against an active mission state.
/// </summary>
public static class MissionProgressEngine
{
    public const string DungeonOriginToken = ItemProvenance.DungeonToken;

    /// <summary>Exact comparison through the one shared helper: Town, empty and unknown origins are never eligible.</summary>
    public static bool IsDungeonOrigin(string origin) => ItemProvenance.IsDungeon(origin);

    /// <summary>
    /// Updates dynamic possession progress for active resource objectives during a Raid
    /// without advancing the mission to PendienteDeReclamar (extraction is still required).
    /// <paramref name="currentDungeonAmount"/> feeds the Obtencion objective (Dungeon units of any expedition, CON_E_005);
    /// <paramref name="sameExpeditionAmount"/> feeds the ExtraccionDeObjetos objective (the most units of one expedition, CON_E_006)
    /// and defaults to the former when negative.
    /// </summary>
    public static bool EvaluateRaidDynamicPossession(
        MissionInstanceState state,
        MissionDefinition definition,
        string targetLootId,
        int currentDungeonAmount,
        int sameExpeditionAmount = -1)
    {
        if (state == null || definition == null || string.IsNullOrEmpty(targetLootId)) return false;
        if (state.State != MissionState.Activa) return false;
        if (state.CurrentPhaseIndex < 0 || state.CurrentPhaseIndex >= definition.Phases.Count) return false;

        PhaseDefinition phase = definition.Phases[state.CurrentPhaseIndex];
        bool changed = false;

        for (int i = 0; i < phase.Objectives.Count; i++)
        {
            var objective = phase.Objectives[i];
            if (!IsDynamicResourceObjective(objective)) continue;
            if (!string.Equals(objective.Condition.TargetId, targetLootId, StringComparison.OrdinalIgnoreCase)) continue;

            int possessed = objective.Family == ObjectiveFamily.ExtraccionDeObjetos && sameExpeditionAmount >= 0
                ? sameExpeditionAmount : currentDungeonAmount;
            int clamped = Math.Clamp(possessed, 0, objective.Condition.RequiredAmount);
            if (!state.ObjectiveProgress.TryGetValue(i, out var progress) || progress.CurrentAmount != clamped)
            {
                string existingExpedition = progress.ExpeditionId ?? string.Empty;
                state.ObjectiveProgress[i] = new ObjectiveProgressState(clamped, existingExpedition);
                changed = true;
            }
        }

        return changed;
    }
    /// <summary>
    /// Attempts to apply a contribution event to an active mission.
    /// Mutates the state if progress is made, and handles phase/mission completion.
    /// </summary>
    public static bool TryApplyProgress(
        MissionInstanceState state,
        MissionDefinition definition,
        in MissionContributionEvent contribution)
    {
        if (state.State != MissionState.Activa)
        {
            return false;
        }

        if (state.CurrentPhaseIndex < 0 || state.CurrentPhaseIndex >= definition.Phases.Count)
        {
            return false;
        }

        PhaseDefinition phase = definition.Phases[state.CurrentPhaseIndex];
        bool anyProgressMade = false;

        for (int i = 0; i < phase.Objectives.Count; i++)
        {
            var objective = phase.Objectives[i];

            if (objective.Family != contribution.Family)
            {
                continue;
            }

            // Duo Coop Rules (Doc 12 §8.2): individual progress strictly enforced for Obtencion, ExtraccionDeObjetos, Exploracion.
            // PvP is shared with the partner.
            if (contribution.IsCompanionContribution)
            {
                if (objective.Family == ObjectiveFamily.Obtencion ||
                    objective.Family == ObjectiveFamily.ExtraccionDeObjetos ||
                    objective.Family == ObjectiveFamily.Exploracion)
                {
                    continue;
                }
            }

            // Target Filter
            if (!string.IsNullOrEmpty(objective.Condition.TargetId) &&
                !string.Equals(objective.Condition.TargetId, contribution.TargetId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Zone Filter
            if (!string.IsNullOrEmpty(objective.Condition.ZoneId) &&
                !string.Equals(objective.Condition.ZoneId, contribution.ZoneId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!state.ObjectiveProgress.TryGetValue(i, out var progress))
            {
                progress = new ObjectiveProgressState(0, contribution.ZoneId);
            }

            // Single-expedition extraction validation:
            // ExtraccionDeObjetos requires all items to be extracted in the same expedition.
            // If the incoming event is from a different expedition, reset counter for the new expedition.
            if (objective.Family == ObjectiveFamily.ExtraccionDeObjetos)
            {
                if (!string.IsNullOrEmpty(contribution.ZoneId) &&
                    !string.IsNullOrEmpty(progress.ExpeditionId) &&
                    !string.Equals(progress.ExpeditionId, contribution.ZoneId, StringComparison.OrdinalIgnoreCase))
                {
                    progress = new ObjectiveProgressState(0, contribution.ZoneId);
                }
                else if (string.IsNullOrEmpty(progress.ExpeditionId) && !string.IsNullOrEmpty(contribution.ZoneId))
                {
                    progress.ExpeditionId = contribution.ZoneId;
                }
            }

            if (progress.CurrentAmount >= objective.Condition.RequiredAmount)
            {
                continue; // Objective already complete
            }

            int newAmount = Math.Min(progress.CurrentAmount + contribution.Amount, objective.Condition.RequiredAmount);
            if (newAmount > progress.CurrentAmount)
            {
                progress.CurrentAmount = newAmount;
                state.ObjectiveProgress[i] = progress;
                anyProgressMade = true;
            }
        }

        if (anyProgressMade)
        {
            TryAdvancePhaseOrComplete(state, definition);
        }

        return anyProgressMade;
    }

    /// <summary>
    /// Synchronizes dynamic inventory possession objectives (Obtencion and ExtraccionDeObjetos)
    /// against the player's personal inventory (Loadout) using Dungeon provenance.
    /// Updates objective progress up or down, and transitions between Activa and
    /// PendienteDeReclamar accordingly.
    /// </summary>
    public static bool EvaluateDynamicPossession(
        MissionInstanceState state,
        MissionDefinition definition,
        IReadOnlyList<StashItem> personalInventory)
    {
        if (state == null || definition == null) return false;
        if (state.State != MissionState.Activa &&
            state.State != MissionState.PendienteDeReclamar &&
            state.State != MissionState.Completada)
        {
            return false;
        }

        if (state.CurrentPhaseIndex < 0 || state.CurrentPhaseIndex >= definition.Phases.Count)
        {
            return false;
        }

        PhaseDefinition phase = definition.Phases[state.CurrentPhaseIndex];
        bool hasDynamicObjectives = false;
        for (int i = 0; i < phase.Objectives.Count; i++)
        {
            if (IsDynamicResourceObjective(phase.Objectives[i]))
            {
                hasDynamicObjectives = true;
                break;
            }
        }

        if (!hasDynamicObjectives) return false;

        bool changed = false;

        for (int i = 0; i < phase.Objectives.Count; i++)
        {
            var objective = phase.Objectives[i];
            if (!IsDynamicResourceObjective(objective)) continue;

            if (objective.Family == ObjectiveFamily.Obtencion)
            {
                int count = CountDungeonItems(personalInventory, objective.Condition.TargetId);
                int targetAmount = Math.Min(count, objective.Condition.RequiredAmount);
                if (!state.ObjectiveProgress.TryGetValue(i, out var progress) || progress.CurrentAmount != targetAmount)
                {
                    state.ObjectiveProgress[i] = new ObjectiveProgressState(targetAmount);
                    changed = true;
                }
            }
            else if (objective.Family == ObjectiveFamily.ExtraccionDeObjetos)
            {
                state.ObjectiveProgress.TryGetValue(i, out var existing);
                ResolveBestSameExpeditionCount(
                    personalInventory,
                    objective.Condition.TargetId,
                    existing.ExpeditionId,
                    objective.Condition.RequiredAmount,
                    out int bestCount,
                    out string bestExpeditionId);

                int targetAmount = Math.Min(bestCount, objective.Condition.RequiredAmount);
                string resolvedExpeditionId = bestCount > 0 ? bestExpeditionId : (existing.ExpeditionId ?? string.Empty);
                if (!state.ObjectiveProgress.TryGetValue(i, out var progress) ||
                    progress.CurrentAmount != targetAmount ||
                    !string.Equals(progress.ExpeditionId ?? string.Empty, resolvedExpeditionId, StringComparison.Ordinal))
                {
                    state.ObjectiveProgress[i] = new ObjectiveProgressState(targetAmount, resolvedExpeditionId);
                    changed = true;
                }
            }
        }

        bool allCompleted = true;
        for (int i = 0; i < phase.Objectives.Count; i++)
        {
            var obj = phase.Objectives[i];
            if (!state.ObjectiveProgress.TryGetValue(i, out var p) || p.CurrentAmount < obj.Condition.RequiredAmount)
            {
                allCompleted = false;
                break;
            }
        }

        if (allCompleted)
        {
            if (state.State == MissionState.Activa)
            {
                if (state.CurrentPhaseIndex + 1 < definition.Phases.Count)
                {
                    state.CurrentPhaseIndex++;
                    state.ObjectiveProgress.Clear();
                }
                else
                {
                    if (state.TryTransitionTo(MissionState.Completada))
                    {
                        state.TryTransitionTo(MissionState.PendienteDeReclamar);
                    }
                }
                changed = true;
            }
        }
        else
        {
            if (state.State == MissionState.PendienteDeReclamar || state.State == MissionState.Completada)
            {
                state.State = MissionState.Activa;
                changed = true;
            }
        }

        return changed;
    }

    private static bool IsDynamicResourceObjective(ObjectiveDefinition objective) =>
        objective.Family == ObjectiveFamily.Obtencion ||
        objective.Family == ObjectiveFamily.ExtraccionDeObjetos;

    private static int CountDungeonItems(IReadOnlyList<StashItem> personalInventory, string targetId)
    {
        if (personalInventory == null || string.IsNullOrEmpty(targetId)) return 0;

        int count = 0;
        for (int j = 0; j < personalInventory.Count; j++)
        {
            var item = personalInventory[j];
            if (!string.Equals(item.LootId.Value, targetId, StringComparison.OrdinalIgnoreCase)) continue;
            if (item.HasTraceabilityLots)
            {
                var lots = item.TraceabilityLots;
                for (int k = 0; k < lots.Count; k++)
                {
                    if (IsDungeonOrigin(lots[k].Traceability.ToCompatOrigin()))
                    {
                        count += lots[k].Amount;
                    }
                }
            }
            else if (IsDungeonOrigin(item.Origin))
            {
                count += item.Amount;
            }
        }
        return count;
    }

    private static void ResolveBestSameExpeditionCount(
        IReadOnlyList<StashItem> personalInventory,
        string targetId,
        string preferredExpeditionId,
        int requiredAmount,
        out int bestCount,
        out string bestExpeditionId)
    {
        bestCount = 0;
        bestExpeditionId = string.Empty;
        if (personalInventory == null || string.IsNullOrEmpty(targetId)) return;

        var countsByExpedition = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int j = 0; j < personalInventory.Count; j++)
        {
            var item = personalInventory[j];
            if (!string.Equals(item.LootId.Value, targetId, StringComparison.OrdinalIgnoreCase)) continue;
            if (item.HasTraceabilityLots)
            {
                var lots = item.TraceabilityLots;
                for (int k = 0; k < lots.Count; k++)
                {
                    LootTraceability trace = lots[k].Traceability;
                    if (!IsDungeonOrigin(trace.ToCompatOrigin())) continue;
                    string exp = trace.ToCompatExpeditionId();
                    if (string.IsNullOrEmpty(exp)) continue;
                    countsByExpedition.TryGetValue(exp, out int cur);
                    countsByExpedition[exp] = cur + lots[k].Amount;
                }
                continue;
            }

            if (!IsDungeonOrigin(item.Origin) || string.IsNullOrEmpty(item.ExpeditionId))
            {
                continue;
            }

            countsByExpedition.TryGetValue(item.ExpeditionId, out int legacyCur);
            countsByExpedition[item.ExpeditionId] = legacyCur + item.Amount;
        }

        if (!string.IsNullOrEmpty(preferredExpeditionId) &&
            countsByExpedition.TryGetValue(preferredExpeditionId, out int preferredCount) &&
            preferredCount >= requiredAmount)
        {
            bestCount = preferredCount;
            bestExpeditionId = preferredExpeditionId;
            return;
        }

        foreach (var kvp in countsByExpedition)
        {
            if (kvp.Value > bestCount ||
                (kvp.Value == bestCount && string.Equals(kvp.Key, preferredExpeditionId, StringComparison.Ordinal)))
            {
                bestCount = kvp.Value;
                bestExpeditionId = kvp.Key;
            }
        }
    }

    private static void TryAdvancePhaseOrComplete(MissionInstanceState state, MissionDefinition definition)
    {
        while (state.State == MissionState.Activa && state.CurrentPhaseIndex < definition.Phases.Count)
        {
            var phase = definition.Phases[state.CurrentPhaseIndex];
            bool phaseCompleted = true;

            for (int i = 0; i < phase.Objectives.Count; i++)
            {
                if (!state.ObjectiveProgress.TryGetValue(i, out var progress) ||
                    progress.CurrentAmount < phase.Objectives[i].Condition.RequiredAmount)
                {
                    phaseCompleted = false;
                    break;
                }
            }

            if (!phaseCompleted)
            {
                break; // Still working on this phase
            }

            // Phase completed!
            if (state.CurrentPhaseIndex + 1 < definition.Phases.Count)
            {
                state.CurrentPhaseIndex++;
                state.ObjectiveProgress.Clear(); // Progress is tracked per-phase
            }
            else
            {
                // All phases completed
                if (state.TryTransitionTo(MissionState.Completada))
                {
                    // Automatically transition to PendingClaim to allow the player to claim it
                    state.TryTransitionTo(MissionState.PendienteDeReclamar);
                }
                break;
            }
        }
    }
}
