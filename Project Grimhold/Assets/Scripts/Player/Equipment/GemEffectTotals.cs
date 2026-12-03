using System;

/// <summary>
/// The combined effect of the installed conventional and special gems of the active equipment pieces (Doc 25 sections 8 and
/// 9), as produced by <see cref="GemEffectAggregator"/>. Flat bonuses are absolute amounts; every other member is a fraction
/// (0.10 is 10%) and already respects its cap. Elemental gems and empty sockets contribute nothing.
/// </summary>
public readonly struct GemEffectTotals : IEquatable<GemEffectTotals>
{
    /// <summary>Fortaleza: summed flat bonus to the maximum health.</summary>
    public float MaxHealthBonus { get; }

    /// <summary>Energía: summed flat bonus to the maximum Stamina.</summary>
    public float MaxStaminaBonus { get; }

    /// <summary>Maná: summed flat bonus to the maximum Mana.</summary>
    public float MaxManaBonus { get; }

    /// <summary>Rapidez: summed normal attack speed bonus, capped. Use <see cref="GemEffectRules.AttackInterval"/>.</summary>
    public float AttackSpeedBonus { get; }

    /// <summary>Agilidad: summed sprint speed bonus, capped.</summary>
    public float SprintSpeedBonus { get; }

    /// <summary>Protección Física: multiplicative composition of the gems, uncapped.</summary>
    public float PhysicalProtection { get; }

    /// <summary>Protección Mágica: multiplicative composition of the gems, uncapped and independent of the physical one.</summary>
    public float MagicProtection { get; }

    /// <summary>Guardián: multiplicative composition of the gems, capped. Reduces the block Stamina cost.</summary>
    public float GuardianReduction { get; }

    /// <summary>Concentración: multiplicative composition of the gems, capped. Reduces the ability Mana cost.</summary>
    public float FocusReduction { get; }

    /// <summary>
    /// Estabilidad: multiplicative composition of the gems, capped. Reduces the knockback displacement; use
    /// <see cref="GemEffectRules.KnockbackDisplacementFactor"/>. Never touches PE or RE.
    /// </summary>
    public float StabilityReduction { get; }

    /// <summary>Sanación: summed received healing bonus, capped. Use <see cref="GemEffectRules.ReceivedHealingMultiplier"/>.</summary>
    public float HealingBonus { get; }

    /// <summary>
    /// Recuperación: summed bonus to the Stamina restored by consumables, capped. Use
    /// <see cref="GemEffectRules.ConsumableStaminaMultiplier"/>. Never touches passive regeneration.
    /// </summary>
    public float RecoveryBonus { get; }

    /// <summary>Totals of the conventional gems only; every special total is zero.</summary>
    public GemEffectTotals(float maxHealthBonus, float maxStaminaBonus, float maxManaBonus, float attackSpeedBonus,
        float sprintSpeedBonus, float physicalProtection, float magicProtection, float guardianReduction, float focusReduction)
        : this(maxHealthBonus, maxStaminaBonus, maxManaBonus, attackSpeedBonus, sprintSpeedBonus, physicalProtection, magicProtection,
            guardianReduction, focusReduction, 0f, 0f, 0f)
    {
    }

    public GemEffectTotals(float maxHealthBonus, float maxStaminaBonus, float maxManaBonus, float attackSpeedBonus,
        float sprintSpeedBonus, float physicalProtection, float magicProtection, float guardianReduction, float focusReduction,
        float stabilityReduction, float healingBonus, float recoveryBonus)
    {
        MaxHealthBonus = maxHealthBonus;
        MaxStaminaBonus = maxStaminaBonus;
        MaxManaBonus = maxManaBonus;
        AttackSpeedBonus = attackSpeedBonus;
        SprintSpeedBonus = sprintSpeedBonus;
        PhysicalProtection = physicalProtection;
        MagicProtection = magicProtection;
        GuardianReduction = guardianReduction;
        FocusReduction = focusReduction;
        StabilityReduction = stabilityReduction;
        HealingBonus = healingBonus;
        RecoveryBonus = recoveryBonus;
    }

    /// <summary>No gem effect: every bonus is zero.</summary>
    public static GemEffectTotals None => default;

    public bool Equals(GemEffectTotals other) =>
        MaxHealthBonus == other.MaxHealthBonus && MaxStaminaBonus == other.MaxStaminaBonus && MaxManaBonus == other.MaxManaBonus &&
        AttackSpeedBonus == other.AttackSpeedBonus && SprintSpeedBonus == other.SprintSpeedBonus &&
        PhysicalProtection == other.PhysicalProtection && MagicProtection == other.MagicProtection &&
        GuardianReduction == other.GuardianReduction && FocusReduction == other.FocusReduction &&
        StabilityReduction == other.StabilityReduction && HealingBonus == other.HealingBonus && RecoveryBonus == other.RecoveryBonus;

    public override bool Equals(object obj) => obj is GemEffectTotals other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(MaxHealthBonus);
        hash.Add(MaxStaminaBonus);
        hash.Add(MaxManaBonus);
        hash.Add(AttackSpeedBonus);
        hash.Add(SprintSpeedBonus);
        hash.Add(PhysicalProtection);
        hash.Add(MagicProtection);
        hash.Add(GuardianReduction);
        hash.Add(FocusReduction);
        hash.Add(StabilityReduction);
        hash.Add(HealingBonus);
        hash.Add(RecoveryBonus);
        return hash.ToHashCode();
    }
}
