using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

/// <summary>Writes the comparison block of a tooltip from two stat sheets. Presentation only.</summary>
public static class EquipmentComparisonText
{
    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>
    /// Compares <paramref name="candidate"/> with the piece equipped in its slot of <paramref name="set"/> (Set A when no set is
    /// active). Null when the candidate is not equipment. <paramref name="equipped"/> returns null for an empty slot.
    /// </summary>
    public static EquipmentTooltipComparison Build(EquipmentStatSheet candidate, Func<EquipmentSlot, EquipmentStatSheet> equipped,
        WeaponSetSlot set)
    {
        if (candidate == null || equipped == null) return null;
        if (set == WeaponSetSlot.None) set = WeaponSetSlot.SetA;
        EquipmentStatSheet main = equipped(EquipmentSlotRules.GetMainHandSlot(set));
        EquipmentStatSheet off = equipped(EquipmentSlotRules.GetOffHandSlot(set));
        EquipmentComparisonTarget target = EquipmentComparison.ResolveTarget(
            candidate.Category, candidate.IsTwoHanded, set, main != null && main.IsTwoHanded, off != null);
        if (target.Slot == EquipmentSlot.None) return null;

        EquipmentStatSheet current = equipped(target.Slot);
        string slotLabel = EquipmentSlotLabels.For(target.Slot);
        string heading = current != null
            ? $"Comparado con {current.Name} ({slotLabel})"
            : $"Comparado con slot vacío ({slotLabel})";
        var lines = new List<EquipmentTooltipComparisonLine>();
        foreach (EquipmentStatDelta delta in EquipmentComparison.Compare(candidate, current))
        {
            if (delta.Trend == EquipmentStatTrend.NotComparable || delta.Trend == EquipmentStatTrend.Equal) continue;
            lines.Add(new EquipmentTooltipComparisonLine(Label(delta.Id), FormatDelta(delta), delta.Trend));
        }

        if (lines.Count == 0 && current != null)
            lines.Add(new EquipmentTooltipComparisonLine(string.Empty, "Sin diferencias", EquipmentStatTrend.Equal));
        if (target.AlsoDisplaced != EquipmentSlot.None)
            lines.Add(new EquipmentTooltipComparisonLine(string.Empty,
                $"Ocupa dos manos: también quita {equipped(target.AlsoDisplaced).Name}", EquipmentStatTrend.Different));
        if (target.BlockedBy != EquipmentSlot.None)
            lines.Add(new EquipmentTooltipComparisonLine(string.Empty,
                $"Mano ocupada por {equipped(target.BlockedBy).Name} (dos manos)", EquipmentStatTrend.Different));
        return new EquipmentTooltipComparison(heading, lines);
    }

    // The word repeats what the colour says, and a lower interval or cost is better, so the sign alone would mislead.
    private static string FormatDelta(in EquipmentStatDelta delta)
    {
        bool percent = delta.Id == EquipmentStatId.DamageReduction;
        var text = new StringBuilder(24);
        text.Append((percent ? delta.Delta * 100f : delta.Delta).ToString("+0.##;-0.##;0", SpanishCulture)).Append(Unit(delta.Id));
        return text.Append(delta.Trend switch
        {
            EquipmentStatTrend.Better => " (mejor)",
            EquipmentStatTrend.Worse => " (peor)",
            _ => " (otro tipo de daño)"
        }).ToString();
    }

    private static string Unit(EquipmentStatId id) => id switch
    {
        EquipmentStatId.AttackInterval => " s",
        EquipmentStatId.DamageReduction => "%",
        EquipmentStatId.DefensiveCone => "°",
        _ => string.Empty
    };

    private static string Label(EquipmentStatId id) => id switch
    {
        EquipmentStatId.EffectiveDamage => "Daño efectivo",
        EquipmentStatId.BaseDamage => "Daño base",
        EquipmentStatId.AttackInterval => "Intervalo",
        EquipmentStatId.Range => "Alcance",
        EquipmentStatId.StaminaCost => "Costo de Stamina",
        EquipmentStatId.DamageReduction => "Reducción al defender",
        EquipmentStatId.DefensiveCone => "Cono frontal",
        EquipmentStatId.PhysicalDefense => "Defensa Física",
        EquipmentStatId.MagicalDefense => "Defensa Mágica",
        EquipmentStatId.MaximumHealth => "Vida máxima",
        EquipmentStatId.MaximumStamina => "Stamina máxima",
        EquipmentStatId.MaximumMana => "Mana máximo",
        _ => "Ranuras"
    };
}
