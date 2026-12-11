using System;

/// <summary>
/// Pure rules of the gem effects (Doc 25 sections 8 and 9) that the runtime units share: which equipment slots are active, the
/// Rapidez attack interval, a composed reduction applied to a cost, the Guardián block Stamina cost and the multipliers of the
/// three special gems (knockback displacement, received healing and consumable Stamina).
/// </summary>
public static class GemEffectRules
{
    /// <summary>Doc 18 section 4.4 global block cost coefficient (parametrizable by the caller).</summary>
    public const float DefaultBlockCostCoefficient = 0.5f;

    // The inputs are floats (0.2f is 0.2000000029...), so a value that is mathematically an integer can land a hair above it
    // and a plain ceil would charge one extra point. Gem and stability values never have a fractional part this small.
    private const double CeilTolerance = 1e-3;

    /// <summary>
    /// Whether the gems of an equipment slot apply (Doc 25 section 8, Doc 09 section 11): armor pieces and the necklace always
    /// count while equipped; weapon and shield sockets only for the active Weapon Set, and not at all without one.
    /// </summary>
    public static bool IsSlotActive(EquipmentSlot slot, WeaponSetSlot activeSet)
    {
        if (EquipmentSlotRules.IsArmorSlot(slot) || EquipmentSlotRules.IsNecklaceSlot(slot)) return true;
        return EquipmentSlotRules.IsHandSlot(slot) && activeSet != WeaponSetSlot.None && EquipmentSlotRules.GetWeaponSet(slot) == activeSet;
    }

    /// <summary>
    /// <c>T_final = T_base / (1 + Rapidez total)</c>. A negative or non-numeric bonus counts as no bonus. Applies to the
    /// normal attack only; skill cooldowns are never scaled by Rapidez.
    /// </summary>
    public static float AttackInterval(float baseInterval, float swiftnessTotal) =>
        baseInterval / (1f + NonNegative(swiftnessTotal));

    /// <summary>
    /// Applies a reduction to a cost: <c>cost x (1 - reduction)</c>, with the reduction held between 0 and 1.
    /// </summary>
    public static float ApplyReduction(float cost, float reduction) => cost * (1f - Fraction(reduction));

    /// <summary>
    /// Stamina cost of blocking a hit (Doc 18 section 4.4) with Guardián (Doc 25 section 8):
    /// <c>ceil(incoming x coefficient x (1 - guardStability) x (1 - Guardián))</c>. Guardián is applied before the single
    /// ceil, so the cost is an integer and never above the cost without Guardián; ceiling first and then reducing would
    /// leave a fractional cost. Guard stability and Guardián are held between 0 and 1 (non-numeric counts as 0), the
    /// coefficient is held at 0 or more, and no incoming damage costs nothing. Combat does not charge this yet (TASK-345 L2).
    /// </summary>
    public static int GuardianBlockCost(int incomingDamage, float guardStability, float guardianReduction,
        float coefficient = DefaultBlockCostCoefficient)
    {
        if (incomingDamage <= 0) return 0;
        double cost = (double)incomingDamage * NonNegative(coefficient) * (1.0 - Fraction(guardStability)) * (1.0 - Fraction(guardianReduction));
        return Math.Max(0, (int)Math.Ceiling(cost - CeilTolerance));
    }

    /// <summary>
    /// Estabilidad (Doc 25 section 9): the fraction of the resolved knockback displacement that remains,
    /// <c>1 - reduction</c>, with the reduction (<see cref="GemEffectTotals.StabilityReduction"/>, already capped) held between 0
    /// and 1. Multiply the displacement that results after the effective PE (<c>max(0, PE - RE)</c>, Doc 18 section 6) is resolved;
    /// it never changes PE or RE. Without the gem it is exactly 1, so the displacement is untouched.
    /// </summary>
    public static float KnockbackDisplacementFactor(float stabilityReduction) => 1f - Fraction(stabilityReduction);

    /// <summary>
    /// Sanación (Doc 25 section 9): multiplier of the healing received, <c>1 + bonus</c> with the bonus
    /// (<see cref="GemEffectTotals.HealingBonus"/>, already capped) held at 0 or more. Without the gem it is exactly 1.
    /// </summary>
    public static float ReceivedHealingMultiplier(float healingBonus) => 1f + NonNegative(healingBonus);

    /// <summary>
    /// Recuperación (Doc 25 section 9): multiplier of the Stamina restored by a consumable, <c>1 + bonus</c> with the bonus
    /// (<see cref="GemEffectTotals.RecoveryBonus"/>, already capped) held at 0 or more. Passive regeneration is never scaled by it.
    /// Without the gem it is exactly 1.
    /// </summary>
    public static float ConsumableStaminaMultiplier(float recoveryBonus) => 1f + NonNegative(recoveryBonus);

    private static float NonNegative(float value) => float.IsNaN(value) || value < 0f ? 0f : value;

    private static float Fraction(float value) => float.IsNaN(value) ? 0f : Math.Min(1f, Math.Max(0f, value));
}
