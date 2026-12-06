using System;

/// <summary>
/// Reads the local player's equipped pieces for the Altar panel (TASK-349 T4) from the equipment controller. The eight records and
/// <c>EquipmentRevision</c> are replicated, so they are readable on the peer with Input Authority. It writes nothing; State Authority
/// rewrites an equipped record through the Altar and bumps the revision, which makes the panel rebuild.
/// </summary>
public sealed class SocketAltarEquipmentAdapter : ISocketAltarEquipment
{
    private readonly PlayerWeaponEquipmentNetworkController _equipment;

    public SocketAltarEquipmentAdapter(PlayerWeaponEquipmentNetworkController equipment) =>
        _equipment = equipment != null ? equipment : throw new ArgumentNullException(nameof(equipment));

    public int Revision => _equipment.ObservedEquipmentRevision;

    public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition) =>
        _equipment.TryGetSlotDefinition(slot, out definition);

    public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record) =>
        _equipment.TryGetSlotRecord(slot, out record);
}
