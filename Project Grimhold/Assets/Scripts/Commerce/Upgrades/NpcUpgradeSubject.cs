/// <summary>Read-only view of the item to preview. Previewing never mutates or reserves the instance.</summary>
public readonly struct NpcUpgradeSubject
{
    public LootDefinition Definition { get; }
    public WeaponInstanceModifiers? Weapon { get; }
    public int ArmorLevel { get; }

    /// <summary>Gem sockets the piece already has, whichever way it stores them (<see cref="EquipmentInstance.GemSocketCount"/>).</summary>
    public int GemSocketCount { get; }

    /// <summary>Inventory schema of the local profile; socket unlocks on non-weapon pieces need <see cref="ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion"/>.</summary>
    public int InventorySchemaVersion { get; }

    /// <summary>
    /// Elemental imbuing of the piece (TASK-348), wherever it is stored: a weapon's own modifiers, or the shield or armor piece
    /// (<see cref="EquipmentInstance.Imbue"/>). NPC upgrades keep it, so it is part of the previewed ObjectValue.
    /// </summary>
    public EquipmentImbue Imbue { get; }

    /// <param name="gemSocketCount">Sockets of the piece; negative means the weapon's own count (0 without a weapon).</param>
    /// <param name="inventorySchemaVersion">Schema of the local inventory; defaults to the newest one.</param>
    /// <param name="imbue">Imbuing of a shield or armor piece; a weapon's imbuing is read from <paramref name="weapon"/>.</param>
    public NpcUpgradeSubject(LootDefinition definition, WeaponInstanceModifiers? weapon, int armorLevel,
        int gemSocketCount = -1, int inventorySchemaVersion = ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion,
        EquipmentImbue imbue = default)
    {
        Definition = definition;
        Weapon = weapon;
        ArmorLevel = armorLevel;
        GemSocketCount = gemSocketCount >= 0 ? gemSocketCount : weapon?.GemSocketCount ?? 0;
        InventorySchemaVersion = inventorySchemaVersion;
        Imbue = weapon.HasValue ? weapon.Value.Imbue : imbue;
    }
}
