using System;
using Spawning;
using UnityEngine;

/// <summary>
/// Pure rules governing Kill/Assist XP and loot drop probability scaling by
/// <see cref="EnemyPopulationOrigin"/> (Doc 10 §9.2, Doc 20 §9, US-105).
/// Reinforcements across E1-E3 grant 25% of base XP (rounded on grant while
/// preserving decimals during calculation) and scale per-stack drop probability
/// by 0.25 without reducing stack quantities.
/// </summary>
public static class EnemyReinforcementRewardRules
{
    public const float ReinforcementRewardMultiplier = 0.25f;

    public static float GetRewardMultiplier(EnemyPopulationOrigin origin) =>
        origin == EnemyPopulationOrigin.Reinforcement ? ReinforcementRewardMultiplier : 1f;

    public static double ResolveExactKillExperience(float baseKillExperience, EnemyPopulationOrigin origin)
    {
        if (!float.IsFinite(baseKillExperience) || baseKillExperience <= 0f)
        {
            return 0d;
        }

        return (double)baseKillExperience * GetRewardMultiplier(origin);
    }

    public static double ResolveExactAssistExperience(float baseKillExperience, EnemyPopulationOrigin origin)
    {
        if (!float.IsFinite(baseKillExperience) || baseKillExperience <= 0f)
        {
            return 0d;
        }

        return (double)baseKillExperience * 0.5d * GetRewardMultiplier(origin);
    }

    public static long ResolveKillExperience(float baseKillExperience, EnemyPopulationOrigin origin)
    {
        double scaled = ResolveExactKillExperience(baseKillExperience, origin);
        return scaled > 0d ? (long)Math.Round(scaled, MidpointRounding.AwayFromZero) : 0L;
    }

    public static long ResolveAssistExperience(float baseKillExperience, EnemyPopulationOrigin origin)
    {
        double scaled = ResolveExactAssistExperience(baseKillExperience, origin);
        return scaled > 0d ? (long)Math.Round(scaled, MidpointRounding.AwayFromZero) : 0L;
    }

    public static float ResolveLootDropProbabilityMultiplier(EnemyPopulationOrigin origin) =>
        GetRewardMultiplier(origin);
}
