/// <summary>
/// Read-only Equipment view the enhancement overlay needs: the replicated unit records and templates of the eight slots, the
/// equipment revision and the active Weapon Set. Implementations guard replicated state, so every member is safe to read
/// before the owning object is spawned.
/// </summary>
public interface IEquipmentEnhancementSource : IEquippedUnitSource
{
    /// <summary>False while the replicated equipment cannot be read yet (not spawned): every slot then reads as empty.</summary>
    bool IsReadable { get; }

    /// <summary>Advances whenever any slot changes; the overlay rebuilds its looks only when this value or the active set changes.</summary>
    int ObservedEquipmentRevision { get; }

    WeaponSetSlot ActiveWeaponSetSlot { get; }

    /// <summary>
    /// The catalog the unit records were encoded with: the single source of truth for decoding them. Read at every rebuild, never
    /// cached, because the owner may replace its catalog.
    /// </summary>
    LootDefinitionCatalog LootCatalog { get; }
}
