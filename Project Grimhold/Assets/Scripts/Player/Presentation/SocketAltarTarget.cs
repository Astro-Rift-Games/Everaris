/// <summary>
/// One piece the Altar panel offers as the target of the unlock (TASK-349 S7): an equipped piece or a backpack piece that has a gem
/// socket kind, with its current and maximum sockets and the cost of its next socket read from <see cref="SocketAltarRules"/>.
/// A piece at its maximum is listed but not selectable, with the reason shown to the player.
/// </summary>
public readonly struct SocketAltarTarget
{
    public readonly bool IsEquipped;
    /// <summary>Equipment slot of an equipped target; <see cref="EquipmentSlot.None"/> for a backpack target.</summary>
    public readonly EquipmentSlot EquippedSlot;
    /// <summary>Backpack slot of a backpack target; -1 for an equipped target.</summary>
    public readonly int BackpackSlot;
    public readonly int CatalogIndex;
    public readonly EquipmentUnitNetworkData Record;
    public readonly string Name;
    public readonly int SocketCount;
    public readonly int MaximumSockets;
    /// <summary>The cost row of the next socket; unresolved (<see cref="SocketAltarCost.IsResolved"/> false) at the maximum.</summary>
    public readonly SocketAltarCost NextCost;
    public readonly bool IsSelectable;
    /// <summary>Why the piece cannot be selected; null while it can.</summary>
    public readonly string UnavailableReason;

    public SocketAltarTarget(bool isEquipped, EquipmentSlot equippedSlot, int backpackSlot, int catalogIndex,
        in EquipmentUnitNetworkData record, string name, int socketCount, int maximumSockets, in SocketAltarCost nextCost,
        bool isSelectable, string unavailableReason)
    {
        IsEquipped = isEquipped;
        EquippedSlot = equippedSlot;
        BackpackSlot = backpackSlot;
        CatalogIndex = catalogIndex;
        Record = record;
        Name = name;
        SocketCount = socketCount;
        MaximumSockets = maximumSockets;
        NextCost = nextCost;
        IsSelectable = isSelectable;
        UnavailableReason = unavailableReason;
    }

    /// <summary>True when <paramref name="other"/> is the same physical piece place (same slot and same item).</summary>
    public bool IsSamePlace(in SocketAltarTarget other) =>
        IsEquipped == other.IsEquipped && EquippedSlot == other.EquippedSlot && BackpackSlot == other.BackpackSlot &&
        CatalogIndex == other.CatalogIndex;
}
