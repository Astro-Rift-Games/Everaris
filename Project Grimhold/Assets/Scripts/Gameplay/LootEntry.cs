using System;
using System.Collections.Generic;

/// <summary>
/// Detached loot snapshot: an aggregate stack or one ID-free equipment unit. An equipment unit carries its weapon
/// modifiers (scaling and up to four sockets), or, for a shield or armor piece, its gem sockets and armor upgrade level
/// (TASK-344 T6a-4). A shield parsed without a catalog may still hold its sockets as weapon-shaped <see cref="Modifiers"/>
/// and an armor piece holds a provisional Chest-shaped set: the kind and maximum are bound by
/// <see cref="TryToUnitRecord"/>, the first step that holds the catalog.
/// </summary>
public readonly struct LootEntry : IEquatable<LootEntry>
{
    public LootId LootId { get; }
    public int Amount { get; }
    public WeaponInstanceModifiers? Modifiers { get; }
    public bool IsEquipmentUnit { get; }

    /// <summary>Gem sockets of a shield or armor piece (never set together with <see cref="Modifiers"/>).</summary>
    public GemSocketSet GemSockets { get; }

    /// <summary>Armor upgrade level 0..3 of a Helmet, Armor, Gloves or Boots piece.</summary>
    public int ArmorUpgradeLevel { get; }

    public bool IsValid => LootId.IsValid && Amount > 0 && (!IsEquipmentUnit || Amount == 1) &&
        ArmorUpgradeLevel >= 0 && ArmorUpgradeLevel <= EquipmentInstance.MaxArmorUpgradeLevel &&
        (!Modifiers.HasValue || GemSockets.Count == 0 && ArmorUpgradeLevel == 0) && GemSockets.TryValidate(out _);

    public LootEntry(LootId lootId, int amount, WeaponInstanceModifiers? modifiers = null, bool isEquipmentUnit = false,
        GemSocketSet gemSockets = default, int armorUpgradeLevel = 0)
    {
        LootId = lootId;
        Amount = amount;
        Modifiers = modifiers?.Normalize();
        GemSockets = gemSockets.Count > 0 ? gemSockets : default;
        ArmorUpgradeLevel = armorUpgradeLevel;
        IsEquipmentUnit = isEquipmentUnit || modifiers.HasValue || GemSockets.Count > 0 || armorUpgradeLevel != 0;
    }

    /// <summary>
    /// Binds this unit to its template: the first catalog-aware step of admission (TASK-344 T6a-4). Weapon modifiers go through
    /// the weapon encoder, a shield or armor piece through its kind (so the socket maximum of Doc 25 section 6 applies) and the
    /// armor level; a plain unit is the zero record. Everything the record cannot hold (a count above the kind maximum, a level on
    /// a weapon or shield, scaling on a shield, a non-socketable gem) is rejected, never truncated.
    /// </summary>
    public bool TryToUnitRecord(LootDefinition definition, LootDefinitionCatalog catalog, out EquipmentUnitNetworkData record,
        out string error)
    {
        record = default;
        error = null;
        if (definition == null || !EquipmentInstance.IsEquipment(definition))
        {
            if (!IsEquipmentUnit) return true;
            error = "Loadout equipment unit references non-equipment loot.";
            return false;
        }

        if (definition.Category == LootCategory.Weapon)
        {
            if (GemSockets.Count > 0 || ArmorUpgradeLevel != 0)
            {
                error = "Loadout modifiers require a piece that is not a weapon.";
                return false;
            }

            if (!Modifiers.HasValue) return true;
            if (definition.WeaponDefinition == null)
            {
                error = "Loadout modifiers require a weapon.";
                return false;
            }

            return EquipmentUnitNetworkData.TryCreateWeapon(Modifiers.Value, definition.WeaponDefinition.NaturalScalingAttribute,
                catalog, out record, out error);
        }

        if (!GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind))
        {
            error = $"Category '{definition.Category}' has no gem socket piece kind.";
            return false;
        }

        // The sockets of a shield or armor piece parsed without a catalog arrive weapon-shaped or Chest-shaped: re-bind them.
        GemSocketSet source = GemSockets;
        if (Modifiers.HasValue)
        {
            WeaponInstanceModifiers modifiers = Modifiers.Value;
            if (kind != GemSocketPieceKind.Shield || modifiers.HasPrimary || modifiers.HasSecondary)
            {
                error = "Loadout modifiers require a weapon.";
                return false;
            }

            if (modifiers.GemSocketCount == 0)
            {
                error = "A shield with no gem sockets carries no socket block.";
                return false;
            }

            source = modifiers.GemSockets;
        }

        // A socket set without a catalog is Chest-sized when it came from the armor shape and Shield-sized when it came from the
        // shield shape (a weapon-shaped block is handled above): the shape must be the one of the template.
        if (!Modifiers.HasValue && GemSockets.Count > 0 && GemSockets.Kind != kind &&
            !(GemSockets.Kind == GemSocketPieceKind.Chest && kind != GemSocketPieceKind.Shield))
        {
            error = $"A {kind} cannot carry the {GemSockets.Kind} socket shape.";
            return false;
        }

        if (!TryRebind(source, kind, out GemSocketSet bound, out error)) return false;
        return EquipmentUnitNetworkData.TryCreate(kind, bound, ArmorUpgradeLevel, catalog, out record, out error);
    }

    /// <summary>The ID-free instance of this unit for the template, with sockets and level bound to its kind.</summary>
    public bool TryToEquipmentInstance(LootDefinition definition, LootDefinitionCatalog catalog, out EquipmentInstance instance,
        out string error)
    {
        instance = null;
        if (definition == null || !EquipmentInstance.IsEquipment(definition))
        {
            error = "Loadout equipment unit references non-equipment loot.";
            return false;
        }

        if (definition.Category == LootCategory.Weapon)
        {
            if (!TryToUnitRecord(definition, catalog, out _, out error)) return false;
            instance = Modifiers.HasValue ? new EquipmentInstance(null, Modifiers) : EquipmentInstance.PlainCache(definition);
            return true;
        }

        if (!TryToUnitRecord(definition, catalog, out _, out error)) return false;
        GemSocketSet source = Modifiers.HasValue ? Modifiers.Value.GemSockets : GemSockets;
        GemSocketSet bound = default;
        if (source.Count > 0)
        {
            GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind);
            if (!TryRebind(source, kind, out bound, out error)) return false;
        }

        instance = new EquipmentInstance(null, null, ArmorUpgradeLevel, bound);
        return true;
    }

    private static bool TryRebind(GemSocketSet source, GemSocketPieceKind kind, out GemSocketSet bound, out string error)
    {
        bound = default;
        error = null;
        if (source.Count == 0) return true;
        var sockets = new List<WeaponGemSocket>(source.Count);
        for (int index = 0; index < source.Count; index++)
        {
            source.TryGetSocket(index, out WeaponGemSocket socket);
            sockets.Add(socket);
        }

        return GemSocketSet.TryCreate(kind, sockets, out bound, out error);
    }

    public bool Equals(LootEntry other) => LootId.Equals(other.LootId) && Amount == other.Amount &&
        IsEquipmentUnit == other.IsEquipmentUnit && Nullable.Equals(Modifiers, other.Modifiers) &&
        GemSockets.Equals(other.GemSockets) && ArmorUpgradeLevel == other.ArmorUpgradeLevel;

    public override bool Equals(object obj) => obj is LootEntry other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return ((((LootId.GetHashCode() * 397) ^ Amount) * 397 ^ IsEquipmentUnit.GetHashCode()) * 397 ^
                (Modifiers?.GetHashCode() ?? 0)) * 397 ^ GemSockets.GetHashCode() ^ ArmorUpgradeLevel;
        }
    }

    public static bool operator ==(LootEntry left, LootEntry right) => left.Equals(right);

    public static bool operator !=(LootEntry left, LootEntry right) => !left.Equals(right);
}
