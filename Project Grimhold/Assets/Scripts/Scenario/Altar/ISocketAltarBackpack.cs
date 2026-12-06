/// <summary>
/// What the Altar panel reads of the local player's backpack (TASK-349 T4): the catalog, a revision that changes whenever any slot or
/// record may have changed, and one slot with the unit record of its piece. Read-only: the panel never writes the backpack, State
/// Authority does when the ritual completes. The port keeps the presentation session free of Fusion so it is testable in EditMode.
/// </summary>
public interface ISocketAltarBackpack
{
    LootDefinitionCatalog Catalog { get; }

    /// <summary>Changes when the backpack changes; the session rebuilds its lists only when it moves, never every frame.</summary>
    int Revision { get; }

    /// <summary>
    /// Reads one physical address, including an empty one. False when the slot is outside the backpack or holds a corrupt value.
    /// <paramref name="record"/> is the unit record of the piece (zero for holes and non-equipment).
    /// </summary>
    bool TryGetSlot(int slot, out LootInventorySlot inventory, out EquipmentUnitNetworkData record);
}
