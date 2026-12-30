using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pure integrity, rupture and active-site selection rules for breakable floors
/// (Doc 24 §3.1, §10, §13, CA-05, TASK-355).
/// </summary>
public static class BreakableFloorRules
{
    public const int DefaultInitialIntegrity = 6;
    public const float DefaultWarningSeconds = 0.5f;

    public static int ResolveWearCost(BreakableFloorWearSource source, ElevationConfig config = null)
    {
        return source switch
        {
            BreakableFloorWearSource.StepEquivalent => config != null ? config.StepWearCost : 1,
            BreakableFloorWearSource.HeavyAttack => config != null ? config.HeavyAttackWearCost : 3,
            BreakableFloorWearSource.GroundImpactAbility => config != null ? config.GroundImpactAbilityWearCost : 6,
            BreakableFloorWearSource.OtherAttackOrProjectile => 0,
            _ => 0
        };
    }

    /// <summary>
    /// Applies shared integrity wear to an Intact breakable floor.
    /// Returns true if the floor transitioned from Intact into Warning (integrity reached 0).
    /// Broken and Inactive floors are never mutated (rupture is irreversible).
    /// </summary>
    public static bool TryApplyWear(
        ref BreakableFloorState state,
        ref int currentIntegrity,
        BreakableFloorWearSource source,
        ElevationConfig config = null)
    {
        return TryApplyIntegrityDamage(ref state, ref currentIntegrity, ResolveWearCost(source, config));
    }

    /// <summary>
    /// Applies an explicit integer integrity reduction to an Intact breakable floor (GD-28 §§4, 7).
    /// Returns true when the floor transitions from Intact into Warning (integrity reached 0).
    /// Broken and Inactive floors are never mutated.
    /// </summary>
    public static bool TryApplyIntegrityDamage(
        ref BreakableFloorState state,
        ref int currentIntegrity,
        int damage)
    {
        if (state != BreakableFloorState.Intact || damage <= 0)
        {
            return false;
        }

        currentIntegrity = Mathf.Max(0, currentIntegrity - damage);
        if (currentIntegrity == 0)
        {
            state = BreakableFloorState.Warning;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Advances the 0.5s warning window and transitions irreversibly to Broken when expired.
    /// </summary>
    public static bool TryCompleteWarning(
        ref BreakableFloorState state,
        int currentTick,
        int warningEndTick)
    {
        if (state != BreakableFloorState.Warning)
        {
            return false;
        }

        if (currentTick < warningEndTick)
        {
            return false;
        }

        state = BreakableFloorState.Broken;
        return true;
    }

    public static int ComputeWarningDurationTicks(float deltaTime, ElevationConfig config = null)
    {
        float seconds = config != null ? config.RuptureWarningDurationSeconds : DefaultWarningSeconds;
        float dt = deltaTime > 0f ? deltaTime : (1f / 60f);
        return Mathf.Max(1, Mathf.CeilToInt(seconds / dt));
    }

    /// <summary>
    /// Deterministically selects <paramref name="activeCount"/> breakable floor indices out of
    /// <paramref name="potentialCount"/> candidates using the raid seed (Doc 24 §3.1: reference 6 of 12).
    /// </summary>
    public static int SelectActiveSiteIndices(
        int potentialCount,
        int activeCount,
        int raidSeed,
        List<int> destination)
    {
        destination.Clear();
        if (potentialCount <= 0 || activeCount <= 0)
        {
            return 0;
        }

        int targetCount = Mathf.Min(potentialCount, activeCount);
        int[] pool = new int[potentialCount];
        for (int i = 0; i < potentialCount; i++)
        {
            pool[i] = i;
        }

        // Deterministic Fisher-Yates shuffle driven solely by raidSeed.
        uint rng = (uint)(raidSeed == 0 ? 0x51A7BEEF : raidSeed);
        for (int i = 0; i < targetCount; i++)
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            int swapIndex = i + (int)(rng % (uint)(potentialCount - i));
            (pool[i], pool[swapIndex]) = (pool[swapIndex], pool[i]);
            destination.Add(pool[i]);
        }

        destination.Sort();
        return destination.Count;
    }

    /// <summary>
    /// Validates a Level Design breakable-floor/receptor pair against Doc 24 §10 rules:
    /// valid drop span [1..2], walkable receptor, never landing inside an extraction area,
    /// never placed on a player spawn.
    /// </summary>
    public static bool ValidateSitePlacement(
        ElevationBand upperBand,
        ElevationBand lowerBand,
        bool receptorWalkable,
        bool receptorInExtractionZone,
        bool overlapsPlayerSpawn,
        bool hasSafeExitFromReceptor,
        out string error)
    {
        if (!ElevationMath.IsValidDropSpan(upperBand, lowerBand))
        {
            error = $"Invalid drop span from {upperBand} to {lowerBand}. Must be 1 or 2 cotas downward.";
            return false;
        }

        if (!receptorWalkable)
        {
            error = "Receptor position is not walkable.";
            return false;
        }

        if (receptorInExtractionZone)
        {
            error = "Breakable floor receptor must never land inside an extraction sanctuary or access zone (Doc 24 §10, CA-10).";
            return false;
        }

        if (overlapsPlayerSpawn)
        {
            error = "Breakable floor must not be placed on a player spawn point (Doc 24 §10).";
            return false;
        }

        if (!hasSafeExitFromReceptor)
        {
            error = "Receptor surface must have a safe structural exit (Doc 24 §10, CA-10).";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
