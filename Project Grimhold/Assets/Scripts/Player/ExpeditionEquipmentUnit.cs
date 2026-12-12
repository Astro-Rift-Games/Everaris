using System;
using System.Collections.Generic;

/// <summary>
/// One equipment unit of an expedition snapshot with its two-word record (ItemInstanceArchitecture section 6.4). Every
/// equipment piece, plain ones included, is its own unit, so the snapshot never implies a unit from an aggregate amount.
/// </summary>
public readonly struct ExpeditionEquipmentUnit : IEquatable<ExpeditionEquipmentUnit>
{
    public ExpeditionEquipmentUnit(
        LootId lootId,
        RaidLootOrigin origin,
        EquipmentUnitNetworkData record,
        EquipmentSlot equippedSlot = EquipmentSlot.None)
    {
        LootId = lootId;
        Origin = origin;
        Record = record;
        EquippedSlot = equippedSlot;
    }

    public LootId LootId { get; }
    public RaidLootOrigin Origin { get; }
    public EquipmentUnitNetworkData Record { get; }
    public EquipmentSlot EquippedSlot { get; }

    public bool Equals(ExpeditionEquipmentUnit other) =>
        LootId == other.LootId && Origin == other.Origin && Record.Equals(other.Record) && EquippedSlot == other.EquippedSlot;

    public override bool Equals(object obj) => obj is ExpeditionEquipmentUnit other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(LootId, Origin, Record, EquippedSlot);

    /// <summary>Order-insensitive multiset comparison; snapshots hold at most 39 units (30 backpack plus 9 slots).</summary>
    public static bool SequenceEquivalent(
        IReadOnlyList<ExpeditionEquipmentUnit> left,
        IReadOnlyList<ExpeditionEquipmentUnit> right)
    {
        int leftCount = left?.Count ?? 0;
        if (leftCount != (right?.Count ?? 0)) return false;
        if (leftCount == 0) return true;
        var remaining = new List<ExpeditionEquipmentUnit>(right);
        for (int index = 0; index < leftCount; index++)
        {
            int match = remaining.IndexOf(left[index]);
            if (match < 0) return false;
            remaining.RemoveAt(match);
        }
        return true;
    }
}
