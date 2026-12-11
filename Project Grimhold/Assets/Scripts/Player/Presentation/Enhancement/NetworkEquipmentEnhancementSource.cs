using System;

/// <summary>
/// Adapter over the Raid equipment controller, which already guards every replicated read behind its own spawned check.
/// Owns nothing: it only forwards.
/// </summary>
public sealed class NetworkEquipmentEnhancementSource : IEquipmentEnhancementSource
{
    private readonly PlayerWeaponEquipmentNetworkController _equipment;

    public NetworkEquipmentEnhancementSource(PlayerWeaponEquipmentNetworkController equipment) =>
        _equipment = equipment != null ? equipment : throw new ArgumentNullException(nameof(equipment));

    public bool IsReadable => _equipment != null && _equipment.Object != null && _equipment.Object.IsValid;
    public int ObservedEquipmentRevision => _equipment.ObservedEquipmentRevision;
    public WeaponSetSlot ActiveWeaponSetSlot => _equipment.ActiveWeaponSetSlot;
    public LootDefinitionCatalog LootCatalog => _equipment.LootCatalog;

    public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition) =>
        _equipment.TryGetSlotDefinition(slot, out definition);

    public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record) =>
        _equipment.TryGetSlotRecord(slot, out record);
}
