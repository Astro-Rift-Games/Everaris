/// <summary>
/// One socket Altar unlock intention (TASK-349): the target piece, either an equipped piece the caller reads from the equipment
/// (its catalog index and unit record) or a backpack slot, and the payment. The sacrifice is always a backpack slot.
/// </summary>
public readonly struct SocketAltarRequest
{
    public readonly bool TargetIsEquipped;
    /// <summary>Backpack slot of the target; meaningful only when <see cref="TargetIsEquipped"/> is false.</summary>
    public readonly int TargetSlot;
    /// <summary>Catalog index of the equipped target; meaningful only when <see cref="TargetIsEquipped"/> is true.</summary>
    public readonly int EquippedCatalogIndex;
    /// <summary>Unit record of the equipped target; meaningful only when <see cref="TargetIsEquipped"/> is true.</summary>
    public readonly EquipmentUnitNetworkData EquippedRecord;
    public readonly SocketAltarPaymentKind Payment;
    /// <summary>Backpack slot of the sacrificed piece; read only when <see cref="Payment"/> is <see cref="SocketAltarPaymentKind.Sacrifice"/>.</summary>
    public readonly int SacrificeSlot;

    private SocketAltarRequest(bool targetIsEquipped, int targetSlot, int equippedCatalogIndex, in EquipmentUnitNetworkData equippedRecord,
        SocketAltarPaymentKind payment, int sacrificeSlot)
    {
        TargetIsEquipped = targetIsEquipped;
        TargetSlot = targetSlot;
        EquippedCatalogIndex = equippedCatalogIndex;
        EquippedRecord = equippedRecord;
        Payment = payment;
        SacrificeSlot = sacrificeSlot;
    }

    /// <summary>The target is the piece held by a backpack slot; its record is the one the backpack stores for that slot.</summary>
    public static SocketAltarRequest ForBackpackTarget(int targetSlot, SocketAltarPaymentKind payment, int sacrificeSlot = -1) =>
        new(false, targetSlot, -1, default, payment, sacrificeSlot);

    /// <summary>The target is an equipped piece, supplied by the caller as its catalog index and unit record.</summary>
    public static SocketAltarRequest ForEquippedTarget(int catalogIndex, in EquipmentUnitNetworkData record,
        SocketAltarPaymentKind payment, int sacrificeSlot = -1) =>
        new(true, -1, catalogIndex, record, payment, sacrificeSlot);
}
