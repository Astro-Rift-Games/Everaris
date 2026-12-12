/// <summary>
/// What a player asks the Altar for (TASK-349 S4): the piece that gains a socket, either equipped (identified by its Equipment slot,
/// never by a record the client sends) or a backpack slot, and how it is paid. It is plain data; State Authority reads the real
/// slots, records and quantities itself and runs <see cref="SocketAltarRules"/> on them.
/// </summary>
public readonly struct SocketAltarRitualRequest
{
    public readonly bool TargetIsEquipped;
    /// <summary>Equipment slot of the target; meaningful only when <see cref="TargetIsEquipped"/> is true.</summary>
    public readonly EquipmentSlot EquippedSlot;
    /// <summary>Backpack slot of the target; meaningful only when <see cref="TargetIsEquipped"/> is false.</summary>
    public readonly int TargetSlot;
    public readonly SocketAltarPaymentKind Payment;
    /// <summary>Backpack slot of the sacrificed piece; -1 unless <see cref="Payment"/> is <see cref="SocketAltarPaymentKind.Sacrifice"/>.</summary>
    public readonly int SacrificeSlot;
    public readonly int ExpectedInventoryRevision;

    private SocketAltarRitualRequest(bool targetIsEquipped, EquipmentSlot equippedSlot, int targetSlot, SocketAltarPaymentKind payment,
        int sacrificeSlot, int expectedInventoryRevision)
    {
        TargetIsEquipped = targetIsEquipped;
        EquippedSlot = equippedSlot;
        TargetSlot = targetSlot;
        Payment = payment;
        SacrificeSlot = sacrificeSlot;
        ExpectedInventoryRevision = expectedInventoryRevision;
    }

    /// <summary>
    /// Builds the request from untrusted wire values. False when the slot is outside the backpack or is not an Equipment slot, the
    /// payment is unknown, or a sacrifice names no backpack slot. A materials payment drops any sacrifice slot it carried.
    /// </summary>
    public static bool TryCreate(bool targetIsEquipped, int targetSlot, int payment, int sacrificeSlot, out SocketAltarRitualRequest request,
        int expectedInventoryRevision = -1)
    {
        request = default;
        if (payment != (int)SocketAltarPaymentKind.Materials && payment != (int)SocketAltarPaymentKind.Sacrifice) return false;
        bool sacrifice = payment == (int)SocketAltarPaymentKind.Sacrifice;
        if (sacrifice && !IsBackpackSlot(sacrificeSlot)) return false;
        int normalizedSacrifice = sacrifice ? sacrificeSlot : -1;
        if (targetIsEquipped)
        {
            if (!EquipmentSlotRules.IsValidSlotValue(targetSlot) || !EquipmentSlotRules.IsEquipmentSlot((EquipmentSlot)targetSlot)) return false;
            request = new SocketAltarRitualRequest(true, (EquipmentSlot)targetSlot, -1, (SocketAltarPaymentKind)payment, normalizedSacrifice,
                expectedInventoryRevision);
            return true;
        }

        if (!IsBackpackSlot(targetSlot)) return false;
        request = new SocketAltarRitualRequest(false, EquipmentSlot.None, targetSlot, (SocketAltarPaymentKind)payment, normalizedSacrifice,
            expectedInventoryRevision);
        return true;
    }

    private static bool IsBackpackSlot(int slot) => slot >= 0 && slot < LootInventoryRules.PhysicalSlotCount;
}
