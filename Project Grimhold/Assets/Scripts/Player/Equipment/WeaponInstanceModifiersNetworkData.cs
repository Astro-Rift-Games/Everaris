using System;
using Fusion;

/// <summary>
/// One Fusion word per weapon unit. Scaling slots use attribute(3)+grade(3) bits each,
/// socket count uses 2 bits and gem catalog indices plus one use 8 bits each (30 bits total; bits 30-31 are
/// reserved and must be zero). Zero is a plain, unscaled, socketless instance. Backend identity never enters this value.
/// From the least significant bit: primary 0-5, secondary 6-11, socket count 12-13, first gem 14-21, second gem 22-29.
/// </summary>
public struct WeaponInstanceModifiersNetworkData : INetworkStruct, IEquatable<WeaponInstanceModifiersNetworkData>
{
    private int _packedValue;
    private const int GemFieldBits = 8;
    private const int GemFieldMask = (1 << GemFieldBits) - 1;
    private const int FirstGemShift = 14;
    private const int SecondGemShift = FirstGemShift + GemFieldBits;
    private const int UsedBits = SecondGemShift + GemFieldBits;

    /// <summary>Highest gem catalog index the 8-bit index-plus-one field can carry (255 encoded).</summary>
    private const int MaximumGemCatalogIndex = GemFieldMask - 1;
    public int PackedValue => _packedValue;
    public bool IsEmpty => _packedValue == 0;

    /// <summary>Untrusted wire data must pass TryResolve before being committed.</summary>
    public static WeaponInstanceModifiersNetworkData FromPacked(int value) => new() { _packedValue = value };

    public static bool TryCreate(in WeaponInstanceModifiers modifiers, CharacterAttribute naturalAttribute,
        LootDefinitionCatalog catalog, out WeaponInstanceModifiersNetworkData data, out string error)
    {
        data = default;
        // Town data holds up to four weapon sockets, but this word carries two (TASK-344 T6 lifts it): reject, never truncate.
        if (modifiers.GemSocketCount > WeaponInstanceModifiers.MaxGemSocketCount)
        {
            error = $"The Raid carries at most {WeaponInstanceModifiers.MaxGemSocketCount} weapon gem sockets, not {modifiers.GemSocketCount}.";
            return false;
        }
        if (!ValidateCatalog(catalog, out error) || !modifiers.TryValidate(naturalAttribute, out error))
            return false;
        if (!TryEncodeGem(modifiers, 0, catalog, out int first, out error) ||
            !TryEncodeGem(modifiers, 1, catalog, out int second, out error))
            return false;
        data._packedValue = EncodeScaling(modifiers.Primary) | (EncodeScaling(modifiers.Secondary) << 6) |
            (modifiers.GemSocketCount << 12) | (first << FirstGemShift) | (second << SecondGemShift);
        return true;
    }

    public readonly bool TryResolve(LootDefinitionCatalog catalog, CharacterAttribute naturalAttribute,
        out WeaponInstanceModifiers modifiers, out string error)
    {
        modifiers = default;
        if (!ValidateCatalog(catalog, out error)) return false;
        if (((uint)_packedValue >> UsedBits) != 0)
        {
            error = "Weapon modifier word contains reserved bits.";
            return false;
        }
        int socketCount = (_packedValue >> 12) & 3;
        if (socketCount > WeaponInstanceModifiers.MaxGemSocketCount)
        {
            error = $"Weapon modifier word carries {socketCount} gem sockets; the Raid carries at most {WeaponInstanceModifiers.MaxGemSocketCount}.";
            return false;
        }
        if (!TryDecodeScaling(_packedValue & 63, out var primary, out error) ||
            !TryDecodeScaling((_packedValue >> 6) & 63, out var secondary, out error) ||
            !TryDecodeGem((_packedValue >> FirstGemShift) & GemFieldMask, catalog, out var first, out error) ||
            !TryDecodeGem((_packedValue >> SecondGemShift) & GemFieldMask, catalog, out var second, out error))
            return false;
        return WeaponInstanceModifiers.TryCreate(primary, secondary, naturalAttribute,
            socketCount, first, second, out modifiers, out error);
    }

    public bool Equals(WeaponInstanceModifiersNetworkData other) => _packedValue == other._packedValue;
    public override bool Equals(object obj) => obj is WeaponInstanceModifiersNetworkData other && Equals(other);
    public override int GetHashCode() => _packedValue;

    private static bool ValidateCatalog(LootDefinitionCatalog catalog, out string error)
    {
        error = null;
        if (catalog != null && catalog.DefinitionCount < RaidLootOriginPackedBuffer.MaximumCatalogEntries)
            return true;
        error = "Weapon modifier transport requires a loot catalog with fewer than 256 entries.";
        return false;
    }

    private static int EncodeScaling(WeaponScalingModifier value) =>
        value.IsPresent ? (int)value.Attribute | ((int)value.Grade << 3) : 0;

    private static bool TryDecodeScaling(int bits, out WeaponScalingModifier modifier, out string error)
    {
        modifier = default;
        error = null;
        if (bits == 0) return true;
        return WeaponScalingModifier.TryCreate((CharacterAttribute)(bits & 7),
            (WeaponScalingGrade)(bits >> 3), out modifier, out error);
    }

    private static bool TryEncodeGem(in WeaponInstanceModifiers modifiers, int socketIndex,
        LootDefinitionCatalog catalog, out int indexPlusOne, out string error)
    {
        indexPlusOne = 0;
        error = null;
        if (!modifiers.TryGetGemSocket(socketIndex, out var socket) || !socket.IsOccupied) return true;
        if (!catalog.TryGetIndex(socket.GemLootId, out int index) || index < 0 || index > MaximumGemCatalogIndex ||
            !catalog.TryGetByIndex(index, out LootDefinition gem) || !gem.IsSocketableGem)
        {
            error = $"Installed gem '{socket.GemLootId}' is missing or outside the packed catalog range.";
            return false;
        }
        indexPlusOne = index + 1;
        return true;
    }

    private static bool TryDecodeGem(int indexPlusOne, LootDefinitionCatalog catalog,
        out WeaponGemSocket socket, out string error)
    {
        socket = default;
        error = null;
        if (indexPlusOne == 0) return true;
        if (!catalog.TryGetByIndex(indexPlusOne - 1, out LootDefinition gem) || gem == null || !gem.IsSocketableGem)
        {
            error = $"Installed gem catalog index '{indexPlusOne - 1}' is not present in the loot catalog.";
            return false;
        }
        return WeaponGemSocket.TryCreateOccupied(gem.LootId, out socket, out error);
    }
}
