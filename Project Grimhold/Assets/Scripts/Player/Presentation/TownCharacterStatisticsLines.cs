using System.Collections.Generic;
using System.Globalization;

/// <summary>
/// Turns a <see cref="TownCharacterStatisticsPresentation"/> into the ordered rows of the Town
/// statistics column. Pure and culture-independent so the view only has to lay the rows out.
/// </summary>
public static class TownCharacterStatisticsLines
{
    public static IReadOnlyList<TownStatLine> Build(in TownCharacterStatisticsPresentation statistics)
    {
        var lines = new List<TownStatLine>(16)
        {
            new(TownStatLineKind.Header, "Recursos"),
            Resource("Vida máxima", statistics.MaximumHealth),
            Resource("Stamina máxima", statistics.MaximumStamina),
            Resource("Mana máximo", statistics.MaximumMana),
            new(TownStatLineKind.Header, "Defensa"),
            Defense("Defensa física", statistics.PhysicalDefense, statistics.PhysicalMitigationPercent),
            Defense("Defensa mágica", statistics.MagicalDefense, statistics.MagicalMitigationPercent)
        };

        GemEffectTotals gems = statistics.GemEffects;
        AddGemPercent(lines, "Protección física", gems.PhysicalProtection, signed: false);
        AddGemPercent(lines, "Protección mágica", gems.MagicProtection, signed: false);
        AddGemPercent(lines, "Reducción de costo de bloqueo", gems.GuardianReduction, signed: false);
        lines.Add(new TownStatLine(TownStatLineKind.Header, "Armas"));

        IReadOnlyList<TownWeaponStatistics> weapons = statistics.Weapons;
        if (weapons.Count == 0)
        {
            lines.Add(new TownStatLine(TownStatLineKind.Note, "Sin armas equipadas"));
        }

        for (int index = 0; index < weapons.Count; index++)
        {
            lines.Add(Weapon(weapons[index]));
        }

        AddGemPercent(lines, "Velocidad de ataque", gems.AttackSpeedBonus, signed: true);

        lines.Add(new TownStatLine(TownStatLineKind.Header, "Utilidad"));
        AddGemPercent(lines, "Velocidad de sprint", gems.SprintSpeedBonus, signed: true);
        AddGemPercent(lines, "Reducción de costo de Mana", gems.FocusReduction, signed: false);
        lines.Add(new TownStatLine(
            TownStatLineKind.Stat,
            "Bonus de Loot",
            Number(statistics.LootBonusPercent) + "%"));
        return lines;
    }

    /// <summary>A conventional gem effect as a percentage row; an effect of zero changes nothing and is not listed.</summary>
    private static void AddGemPercent(List<TownStatLine> lines, string label, float fraction, bool signed)
    {
        if (!(fraction > 0f)) return;
        lines.Add(new TownStatLine(
            TownStatLineKind.Stat,
            label,
            (signed ? "+" : string.Empty) + Number(fraction * 100f) + "%",
            "por gemas"));
    }

    private static TownStatLine Resource(string label, TownStatBreakdown breakdown) => new(
        TownStatLineKind.Stat,
        label,
        breakdown.Total.ToString(CultureInfo.InvariantCulture),
        breakdown.FromEquipment == 0
            ? string.Empty
            : (breakdown.FromEquipment > 0 ? "+" : string.Empty) +
              breakdown.FromEquipment.ToString(CultureInfo.InvariantCulture) + " por equipamiento");

    private static TownStatLine Defense(string label, int defense, float mitigationPercent) => new(
        TownStatLineKind.Stat,
        label,
        defense.ToString(CultureInfo.InvariantCulture),
        Number(mitigationPercent) + "% de reducción");

    private static TownStatLine Weapon(TownWeaponStatistics weapon)
    {
        string detail = $"{SlotLabel(weapon.Slot)} · {DamageLabel(weapon.DamageType)}";
        if (!weapon.EffectiveDamage.Equals(weapon.BaseDamage))
        {
            detail += $" · base {Number(weapon.BaseDamage)}";
        }

        return new TownStatLine(
            TownStatLineKind.Stat,
            weapon.DisplayName,
            Number(weapon.EffectiveDamage),
            detail);
    }

    private static string SlotLabel(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.WeaponSetAMainHand => "Set A / Mano principal",
        EquipmentSlot.WeaponSetAOffHand => "Set A / Mano secundaria",
        EquipmentSlot.WeaponSetBMainHand => "Set B / Mano principal",
        EquipmentSlot.WeaponSetBOffHand => "Set B / Mano secundaria",
        _ => slot.ToString()
    };

    private static string DamageLabel(DamageType type) => type switch
    {
        DamageType.Physical => "Físico",
        DamageType.Magical => "Mágico",
        DamageType.TrueDamage => "Verdadero",
        _ => type.ToString()
    };

    private static string Number(float value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}
