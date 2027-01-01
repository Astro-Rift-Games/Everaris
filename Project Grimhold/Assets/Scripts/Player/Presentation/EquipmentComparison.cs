using System.Collections.Generic;
using UnityEngine;

/// <summary>Compares a candidate piece with the one equipped in its slot. Presentation only: it never decides if a piece can be equipped.</summary>
public static class EquipmentComparison
{
    /// <summary>
    /// One entry per statistic of the candidate, plus the additive ones that would be lost. <paramref name="equipped"/> is null
    /// for an empty slot.
    /// </summary>
    public static IReadOnlyList<EquipmentStatDelta> Compare(EquipmentStatSheet candidate, EquipmentStatSheet equipped)
    {
        var deltas = new List<EquipmentStatDelta>();
        if (candidate == null) return deltas;
        bool sameDamageType = equipped == null || candidate.DamageType == equipped.DamageType;
        for (EquipmentStatId id = 0; id <= EquipmentStatId.Sockets; id++)
        {
            float? next = candidate.Get(id);
            float? current = equipped?.Get(id);
            if (IsAdditive(id) && (next.HasValue || current.HasValue))
            {
                next ??= 0f;
                current ??= 0f;
            }

            if (!next.HasValue) continue;
            if (!current.HasValue)
            {
                deltas.Add(new EquipmentStatDelta(id, EquipmentStatTrend.NotComparable, 0f));
                continue;
            }

            float delta = next.Value - current.Value;
            deltas.Add(new EquipmentStatDelta(id, ResolveTrend(id, delta, sameDamageType), delta));
        }

        return deltas;
    }

    /// <summary>
    /// Weapons compare with the main hand and shields with the off hand of <paramref name="set"/>; every other piece has one
    /// fixed slot. The result has no slot for an item that is not equipment.
    /// </summary>
    public static EquipmentComparisonTarget ResolveTarget(LootCategory category, bool isTwoHanded, WeaponSetSlot set,
        bool mainHandIsTwoHanded, bool offHandOccupied)
    {
        EquipmentSlot main = EquipmentSlotRules.GetMainHandSlot(set);
        EquipmentSlot off = EquipmentSlotRules.GetOffHandSlot(set);
        return category switch
        {
            LootCategory.Weapon => new EquipmentComparisonTarget(main,
                alsoDisplaced: isTwoHanded && offHandOccupied ? off : EquipmentSlot.None),
            LootCategory.Shield => new EquipmentComparisonTarget(off,
                blockedBy: mainHandIsTwoHanded ? main : EquipmentSlot.None),
            _ => new EquipmentComparisonTarget(EquipmentSlotRules.ResolveFixedSlot(category))
        };
    }

    private static EquipmentStatTrend ResolveTrend(EquipmentStatId id, float delta, bool sameDamageType)
    {
        if (Mathf.Abs(delta) < 0.0001f) return EquipmentStatTrend.Equal;
        if (!sameDamageType && id is EquipmentStatId.BaseDamage or EquipmentStatId.EffectiveDamage) return EquipmentStatTrend.Different;
        bool lowerIsBetter = id is EquipmentStatId.AttackInterval or EquipmentStatId.StaminaCost;
        return delta < 0f == lowerIsBetter ? EquipmentStatTrend.Better : EquipmentStatTrend.Worse;
    }

    // A piece without one of these contributes zero; a missing interval or range is not a zero.
    private static bool IsAdditive(EquipmentStatId id) => id >= EquipmentStatId.PhysicalDefense;
}
