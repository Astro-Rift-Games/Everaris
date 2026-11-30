using UnityEngine;

/// <summary>
/// Pure fall damage calculation rules (Doc 24 §8, §13, CA-07, TASK-354).
/// Formula: Damage = MaxHealth * p(d), where:
///   p(0) = 0, p(1) = 0.08, p(2) = 0.30, piecewise linear on [0, 1] and (1, 2].
/// Examples: d=0.5 -> 4%, d=1.0 -> 8%, d=1.5 -> 19%, d=2.0 -> 30%.
/// Applied as DamageType.TrueDamage so defense, armor, shields and attributes never reduce it.
/// </summary>
public static class FallDamageRules
{
    public const float DefaultPercentOneCota = 0.08f;
    public const float DefaultPercentTwoCotas = 0.30f;

    /// <summary>
    /// Computes the raw fraction of Max Health dealt for a fall of <paramref name="verticalDistanceCotas"/>.
    /// </summary>
    public static float EvaluateMaxHealthFraction(float verticalDistanceCotas, ElevationConfig config = null)
    {
        if (float.IsNaN(verticalDistanceCotas) || float.IsInfinity(verticalDistanceCotas) || verticalDistanceCotas <= 0f)
        {
            return 0f;
        }

        float d = Mathf.Clamp(verticalDistanceCotas, 0f, ElevationMath.MaxBandSpan);
        float p1 = config != null ? config.FallDamagePercentOneCota : DefaultPercentOneCota;
        float p2 = config != null ? config.FallDamagePercentTwoCotas : DefaultPercentTwoCotas;

        if (d <= 1f)
        {
            return p1 * d;
        }

        return p1 + (p2 - p1) * (d - 1f);
    }

    /// <summary>
    /// Computes final unmitigated fall damage in HP before applying via <see cref="DamageType.TrueDamage"/>.
    /// Rounding defaults to <see cref="FallDamageRoundingMode.Ceiling"/> (Doc 24 §8 v0.1 reference),
    /// yielding exact 8/12/20 (1 cota) and 30/45/75 (2 cotas) for 100/150/250 Max HP.
    /// </summary>
    public static float ComputeFallDamage(
        float maxHealth,
        float verticalDistanceCotas,
        ElevationConfig config = null,
        float passiveReductionFraction = 0f)
    {
        if (float.IsNaN(maxHealth) || float.IsInfinity(maxHealth) || maxHealth <= 0f)
        {
            return 0f;
        }

        float fraction = EvaluateMaxHealthFraction(verticalDistanceCotas, config);
        if (fraction <= 0f)
        {
            return 0f;
        }

        float clampedReduction = Mathf.Clamp01(passiveReductionFraction);
        float raw = maxHealth * fraction * (1f - clampedReduction);
        if (raw <= 0f)
        {
            return 0f;
        }

        FallDamageRoundingMode rounding = config != null
            ? config.FallDamageRounding
            : FallDamageRoundingMode.Ceiling;

        return ApplyRounding(raw, rounding);
    }

    public static float ApplyRounding(float rawDamage, FallDamageRoundingMode mode)
    {
        if (rawDamage <= 0f)
        {
            return 0f;
        }

        // Guard tiny IEEE-754 representation epsilon (e.g. 150f * 0.08f = 12.00000095f) so exact
        // decimal products do not round up by 1 HP under Ceiling.
        const float FloatExactnessEpsilon = 0.0001f;
        switch (mode)
        {
            case FallDamageRoundingMode.Ceiling:
                float nearest = Mathf.Round(rawDamage);
                if (Mathf.Abs(rawDamage - nearest) <= FloatExactnessEpsilon)
                {
                    return nearest;
                }
                return Mathf.Ceil(rawDamage);

            case FallDamageRoundingMode.RoundNearest:
                return Mathf.Round(rawDamage);

            case FallDamageRoundingMode.ExactFloat:
            default:
                return rawDamage;
        }
    }
}
