using System;
using System.Collections.Generic;

/// <summary>
/// Immutable content of the Town "Attributes" tab. Created only by
/// <see cref="TownCharacterStatisticsBuilder"/>.
/// </summary>
public readonly struct TownCharacterStatisticsPresentation
{
    private static readonly TownWeaponStatistics[] NoWeapons = Array.Empty<TownWeaponStatistics>();
    private static readonly TownEquipmentSlotEntry[] NoSlots = Array.Empty<TownEquipmentSlotEntry>();

    private readonly TownWeaponStatistics[] _weapons;
    private readonly TownEquipmentSlotEntry[] _slots;

    public TownStatBreakdown MaximumHealth { get; }
    public TownStatBreakdown MaximumStamina { get; }
    public TownStatBreakdown MaximumMana { get; }
    public int PhysicalDefense { get; }
    public int MagicalDefense { get; }
    public float PhysicalMitigationPercent { get; }
    public float MagicalMitigationPercent { get; }
    public float LootBonusPercent { get; }

    /// <summary>
    /// The combined effect of the conventional gems of the active Weapon Set and the armor, caps applied. The flat maxima
    /// bonuses are already inside <see cref="MaximumHealth"/>, <see cref="MaximumStamina"/> and <see cref="MaximumMana"/>.
    /// </summary>
    public GemEffectTotals GemEffects { get; }

    /// <summary>Equipped weapons only: shields are excluded and a two-handed weapon appears once.</summary>
    public IReadOnlyList<TownWeaponStatistics> Weapons => _weapons ?? NoWeapons;

    /// <summary>All nine slots: Helmet, Armor, Gloves, Boots, both Weapon Sets, and Necklace.</summary>
    public IReadOnlyList<TownEquipmentSlotEntry> Slots => _slots ?? NoSlots;

    internal TownCharacterStatisticsPresentation(
        TownStatBreakdown maximumHealth,
        TownStatBreakdown maximumStamina,
        TownStatBreakdown maximumMana,
        int physicalDefense,
        int magicalDefense,
        float physicalMitigationPercent,
        float magicalMitigationPercent,
        float lootBonusPercent,
        TownWeaponStatistics[] weapons,
        TownEquipmentSlotEntry[] slots,
        GemEffectTotals gemEffects = default)
    {
        GemEffects = gemEffects;
        MaximumHealth = maximumHealth;
        MaximumStamina = maximumStamina;
        MaximumMana = maximumMana;
        PhysicalDefense = physicalDefense;
        MagicalDefense = magicalDefense;
        PhysicalMitigationPercent = physicalMitigationPercent;
        MagicalMitigationPercent = magicalMitigationPercent;
        LootBonusPercent = lootBonusPercent;
        _weapons = weapons;
        _slots = slots;
    }
}
