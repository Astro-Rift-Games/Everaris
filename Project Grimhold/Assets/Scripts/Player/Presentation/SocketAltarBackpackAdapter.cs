using System;

/// <summary>
/// Reads the local player's backpack for the Altar panel (TASK-349 T4) from <see cref="PlayerLootReceiver"/>. The slots, their unit
/// records and the change sequence are replicated state readable on the peer that has Input Authority over the avatar, so the panel
/// previews on the same data State Authority validates later. It writes nothing.
/// </summary>
public sealed class SocketAltarBackpackAdapter : ISocketAltarBackpack
{
    private readonly PlayerLootReceiver _receiver;

    public SocketAltarBackpackAdapter(PlayerLootReceiver receiver) =>
        _receiver = receiver != null ? receiver : throw new ArgumentNullException(nameof(receiver));

    public LootDefinitionCatalog Catalog => _receiver.LootCatalog;

    public int Revision => _receiver.Revision;

    public bool TryGetSlot(int slot, out LootInventorySlot inventory, out EquipmentUnitNetworkData record)
    {
        record = default;
        return _receiver.TryGetInventorySlot(slot, out inventory) && _receiver.TryGetInventorySlotRecord(slot, out record);
    }
}
