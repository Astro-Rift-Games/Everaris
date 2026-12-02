using System;
using Fusion;

/// <summary>
/// The one-word weapon carrier that every Raid [Networked] field stores today (receiver backpack, the four hand slots, container
/// units, ground pickups and the transfer RPC argument). It is a compact projection of <see cref="EquipmentUnitNetworkData"/>,
/// the two-word record that owns every encode and decode rule: this type only fits a weapon with at most
/// <see cref="MaxCarriedSockets"/> sockets, no armor level and no gem 3 to 5, and rejects anything else instead of truncating.
/// The networked storage widens to the record in TASK-344 T6a-2 and T6a-3; until then this word keeps its exact layout, so no
/// [Networked] field, prefab or in-flight word changes.
/// Scaling slots use attribute(3)+grade(3) bits each, socket count uses 2 bits and gem catalog indices plus one use 8 bits each
/// (30 bits total; bits 30-31 are reserved and must be zero). Zero is a plain, unscaled, socketless instance. Backend identity
/// never enters this value. From the least significant bit: primary 0-5, secondary 6-11, socket count 12-13, first gem 14-21,
/// second gem 22-29.
/// </summary>
public struct WeaponInstanceModifiersNetworkData : INetworkStruct, IEquatable<WeaponInstanceModifiersNetworkData>
{
    /// <summary>Weapon sockets this one-word carrier can hold; the record holds up to the weapon maximum.</summary>
    public const int MaxCarriedSockets = 2;

    private int _packedValue;
    private const int ScalingMask = 0xFFF;
    private const int SocketCountShift = 12;
    private const int SocketCountMask = 3;
    private const int GemFieldBits = 8;
    private const int GemFieldMask = (1 << GemFieldBits) - 1;
    private const int FirstGemShift = 14;
    private const int SecondGemShift = FirstGemShift + GemFieldBits;
    private const int UsedBits = SecondGemShift + GemFieldBits;

    public int PackedValue => _packedValue;
    public bool IsEmpty => _packedValue == 0;

    /// <summary>Untrusted wire data must pass TryResolve before being committed.</summary>
    public static WeaponInstanceModifiersNetworkData FromPacked(int value) => new() { _packedValue = value };

    public static bool TryCreate(in WeaponInstanceModifiers modifiers, CharacterAttribute naturalAttribute,
        LootDefinitionCatalog catalog, out WeaponInstanceModifiersNetworkData data, out string error)
    {
        data = default;
        // Town data holds up to four weapon sockets, but this word carries two (the record lifts it): reject, never truncate.
        if (modifiers.GemSocketCount > MaxCarriedSockets)
        {
            error = $"The Raid carries at most {MaxCarriedSockets} weapon gem sockets, not {modifiers.GemSocketCount}.";
            return false;
        }

        return EquipmentUnitNetworkData.TryCreateWeapon(modifiers, naturalAttribute, catalog, out EquipmentUnitNetworkData record, out error) &&
            TryFromRecord(record, out data, out error);
    }

    public readonly bool TryResolve(LootDefinitionCatalog catalog, CharacterAttribute naturalAttribute,
        out WeaponInstanceModifiers modifiers, out string error)
    {
        modifiers = default;
        int socketCount = (_packedValue >> SocketCountShift) & SocketCountMask;
        if (socketCount > MaxCarriedSockets && ((uint)_packedValue >> UsedBits) == 0)
        {
            error = $"Weapon modifier word carries {socketCount} gem sockets; the Raid carries at most {MaxCarriedSockets}.";
            return false;
        }

        return TryWiden(out EquipmentUnitNetworkData record, out error) &&
            record.TryResolveWeapon(naturalAttribute, catalog, out modifiers, out error);
    }

    /// <summary>
    /// Lossless conversion to the record (the layouts differ, the content does not). Fails only for a word whose reserved bits are
    /// set. A word that carries more sockets than <see cref="MaxCarriedSockets"/> widens too: <see cref="TryResolve"/> is what
    /// enforces the carrier cap, the record enforces the piece maximum.
    /// </summary>
    public readonly bool TryWiden(out EquipmentUnitNetworkData record, out string error)
    {
        record = default;
        error = null;
        if (((uint)_packedValue >> UsedBits) != 0)
        {
            error = "Weapon modifier word contains reserved bits.";
            return false;
        }

        int word0 = (_packedValue & ScalingMask) | (((_packedValue >> SocketCountShift) & SocketCountMask) << 12) |
            (((_packedValue >> FirstGemShift) & GemFieldMask) << 16) | (((_packedValue >> SecondGemShift) & GemFieldMask) << 24);
        record = EquipmentUnitNetworkData.FromWords(word0, 0);
        return true;
    }

    /// <summary>
    /// Packs a record into this one-word carrier. Fails, naming the Raid, for everything the word cannot hold: more than
    /// <see cref="MaxCarriedSockets"/> sockets, a gem 3 to 5, an armor level, a reserved bit. Never truncates.
    /// The caller guarantees the record belongs to a weapon; the word does not store its kind.
    /// </summary>
    public static bool TryFromRecord(in EquipmentUnitNetworkData record, out WeaponInstanceModifiersNetworkData word, out string error)
    {
        word = default;
        error = null;
        int word0 = record.Word0;
        int count = (word0 >> 12) & 7;
        if (count > MaxCarriedSockets)
        {
            error = $"The Raid carries at most {MaxCarriedSockets} weapon gem sockets, not {count}.";
            return false;
        }

        if (record.Word1 != 0 || (word0 & (1 << 15)) != 0)
        {
            error = "The Raid weapon word carries only scaling and two gems; the record holds more (gem 3 to 5, an armor level or reserved bits).";
            return false;
        }

        word._packedValue = (word0 & ScalingMask) | (count << SocketCountShift) |
            (((word0 >> 16) & GemFieldMask) << FirstGemShift) | (((word0 >> 24) & GemFieldMask) << SecondGemShift);
        return true;
    }

    public bool Equals(WeaponInstanceModifiersNetworkData other) => _packedValue == other._packedValue;
    public override bool Equals(object obj) => obj is WeaponInstanceModifiersNetworkData other && Equals(other);
    public override int GetHashCode() => _packedValue;
}
