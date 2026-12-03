/// <summary>
/// Read access to the equipped units of one player by slot: the loot template and the two-word unit record. Implemented by
/// the Raid Equipment controller; tests supply their own so the projections built on it run without a Fusion object.
/// </summary>
public interface IEquippedUnitSource
{
    /// <summary>The template of the unit in <paramref name="slot"/>; false when the slot is empty or the template is unknown.</summary>
    bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition);

    /// <summary>The unit record of <paramref name="slot"/> (zero when empty or plain); false when it is not an equipment slot.</summary>
    bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record);
}
