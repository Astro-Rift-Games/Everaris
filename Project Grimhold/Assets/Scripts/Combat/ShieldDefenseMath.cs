using System;
using UnityEngine;

public enum ShieldBlockOutcome
{
    NotBlocked = 0,
    Blocked = 1,
    GuardBroken = 2
}

public readonly struct ShieldBlockResolution
{
    public ShieldBlockOutcome Outcome { get; }
    public float RemainingDamage { get; }
    public int StaminaCost { get; }
    public float ResultingStamina { get; }
    public bool TriggeredGuardBreak { get; }

    public bool WasBlocked => Outcome == ShieldBlockOutcome.Blocked;

    public ShieldBlockResolution(
        ShieldBlockOutcome outcome,
        float remainingDamage,
        int staminaCost,
        float resultingStamina)
    {
        Outcome = outcome;
        RemainingDamage = remainingDamage;
        StaminaCost = staminaCost;
        ResultingStamina = resultingStamina;
        TriggeredGuardBreak = outcome == ShieldBlockOutcome.GuardBroken;
    }

    public static ShieldBlockResolution NotBlocked(float incomingDamage, float currentStamina) =>
        new ShieldBlockResolution(ShieldBlockOutcome.NotBlocked, incomingDamage, 0, Mathf.Max(0f, currentStamina));
}

/// <summary>Pure directional, absorption, Stamina cost, and Guard Break rules for raised shields (Doc 18 §4.4).</summary>
public static class ShieldDefenseMath
{
    private const float MinimumDirectionSqrMagnitude = 0.000001f;
    private const float BoundaryTolerance = 0.000001f;
    private const float StaminaComparisonTolerance = 0.0001f;
    private const double CeilTolerance = 1e-3;

    public static bool IsWithinDefensiveArc(
        float defensiveConeDegrees,
        Vector2 facingDirection,
        Vector2 attackDirection)
    {
        if (!IsFinite(defensiveConeDegrees) || defensiveConeDegrees <= 0f || defensiveConeDegrees > 360f ||
            !TryNormalize(facingDirection, out Vector2 facing) ||
            !TryNormalize(-attackDirection, out Vector2 directionToImpactOrigin))
        {
            return false;
        }

        float minimumDot = Mathf.Cos(defensiveConeDegrees * 0.5f * Mathf.Deg2Rad);
        return Vector2.Dot(facing, directionToImpactOrigin) + BoundaryTolerance >= minimumDot;
    }

    public static int CalculateBlockStaminaCost(
        float incomingDamage,
        float guardStability,
        float guardianReduction,
        float costCoefficient = GemEffectRules.DefaultBlockCostCoefficient)
    {
        if (!IsFinite(incomingDamage) || incomingDamage <= 0f ||
            !IsFinite(costCoefficient) || costCoefficient <= 0f)
        {
            return 0;
        }

        float clampedStability = IsFinite(guardStability) ? Mathf.Clamp01(guardStability) : 0f;
        float clampedGuardian = IsFinite(guardianReduction) ? Mathf.Clamp01(guardianReduction) : 0f;
        double cost = (double)incomingDamage * costCoefficient * (1.0 - clampedStability) * (1.0 - clampedGuardian);
        return Math.Max(0, (int)Math.Ceiling(cost - CeilTolerance));
    }

    public static ShieldBlockResolution ResolveHit(
        float incomingDamage,
        DamageType damageType,
        ShieldDefinition shield,
        Vector2 facingDirection,
        Vector2 attackDirection,
        float availableStamina,
        float guardianReduction,
        float costCoefficient = GemEffectRules.DefaultBlockCostCoefficient)
    {
        float safeStamina = IsFinite(availableStamina) ? Mathf.Max(0f, availableStamina) : 0f;
        if (shield == null ||
            !IsFinite(incomingDamage) || incomingDamage <= 0f ||
            (damageType != DamageType.Physical && damageType != DamageType.Magical) ||
            !IsWithinDefensiveArc(shield.DefensiveConeDegrees, facingDirection, attackDirection))
        {
            return ShieldBlockResolution.NotBlocked(incomingDamage, safeStamina);
        }

        int staminaCost = CalculateBlockStaminaCost(incomingDamage, shield.GuardStability, guardianReduction, costCoefficient);
        if (safeStamina + StaminaComparisonTolerance < staminaCost)
        {
            return new ShieldBlockResolution(
                ShieldBlockOutcome.GuardBroken,
                incomingDamage,
                staminaCost,
                0f);
        }

        float absorption = Mathf.Clamp(shield.GetAbsorption(damageType), 0f, 1f);
        float remainingDamage = incomingDamage * (1f - absorption);
        float resultingStamina = Mathf.Max(0f, safeStamina - staminaCost);
        return new ShieldBlockResolution(
            ShieldBlockOutcome.Blocked,
            remainingDamage,
            staminaCost,
            resultingStamina);
    }

    public static bool TryMitigate(
        float incomingDamage,
        float damageReduction,
        float defensiveConeDegrees,
        Vector2 facingDirection,
        Vector2 attackDirection,
        out float mitigatedDamage)
    {
        mitigatedDamage = incomingDamage;
        if (!IsFinite(incomingDamage) || incomingDamage < 0f ||
            !IsFinite(damageReduction) || damageReduction <= 0f || damageReduction >= 1f ||
            !IsWithinDefensiveArc(defensiveConeDegrees, facingDirection, attackDirection))
        {
            return false;
        }

        mitigatedDamage = incomingDamage * (1f - damageReduction);
        return true;
    }

    private static bool TryNormalize(Vector2 value, out Vector2 normalized)
    {
        normalized = default;
        if (!IsFinite(value.x) || !IsFinite(value.y) ||
            value.sqrMagnitude < MinimumDirectionSqrMagnitude)
        {
            return false;
        }

        normalized = value.normalized;
        return IsFinite(normalized.x) && IsFinite(normalized.y);
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
