using System;
using Fusion;

/// <summary>
/// The one-word weapon carrier that the container units, ground pickups, the transfer RPC argument and the extraction ints
/// still store. The player (the Inventory slots and the nine Equipment slots) stores the two-word record since TASK-344 T6a-2 / US-95,
/// and widens this word into it losslessly. This word is a compact projection of <see cref="EquipmentUnitNetworkData"/>, the
/// record that owns every encode and decode rule: it only fits a weapon with at most <see cref="MaxCarriedSockets"/> sockets,
/// no armor level, no elemental imbuing (TASK-348) and no gem 3 to 5, and rejects anything else instead of truncating
/// (<see cref="TryFromUnit"/> also rejects a shield or armor record that carries anything). An imbued weapon is therefore
/// unrepresentable here exactly like a weapon with three or four sockets, and travels through the two-word record. The container, pickup and extraction storage widens in T6a-3 and T6a-5; until
/// then this word keeps its exact layout, so no such [Networked] field, prefab or in-flight word changes.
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
        if (modifiers.HasImbue)
        {
            error = "The Raid weapon word cannot carry an elemental imbuing; the two-word record does.";
            return false;
        }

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
            error = "The Raid weapon word carries only scaling and two gems; the record holds more (gem 3 to 5, an armor level, an elemental imbuing or reserved bits).";
            return false;
        }

        word._packedValue = (word0 & ScalingMask) | (count << SocketCountShift) |
            (((word0 >> 16) & GemFieldMask) << FirstGemShift) | (((word0 >> 24) & GemFieldMask) << SecondGemShift);
        return true;
    }

    /// <summary>
    /// The one place a unit record of a known piece kind becomes this one-word carrier. The word is read by containers, pickups
    /// and the transfer RPC as weapon modifiers, so a shield or armor record that carries anything (sockets or an armor level)
    /// is rejected here instead of travelling as a weapon word, and the zero record of any kind narrows to the empty word.
    /// A weapon record goes through <see cref="TryFromRecord"/>. Never truncates: a failure leaves <paramref name="word"/> empty.
    /// </summary>
    public static bool TryFromUnit(in EquipmentUnitNetworkData unit, GemSocketPieceKind kind,
        out WeaponInstanceModifiersNetworkData word, out string error)
    {
        word = default;
        if (kind == GemSocketPieceKind.Weapon) return TryFromRecord(unit, out word, out error);
        if (unit.IsEmpty)
        {
            error = null;
            return true;
        }

        error = $"A {kind} record with sockets, an armor level or an elemental imbuing cannot cross into the one-word weapon carrier of the Raid.";
        return false;
    }

    /// <summary>
    /// The word answered by a read-only compatibility view of a record this word cannot hold (see
    /// <see cref="FromRecordOrUnrepresentable"/>). It sets a reserved bit, so it never decodes (<see cref="TryWiden"/> and
    /// <see cref="TryResolve"/> fail) and it never equals a real word: a reader that only knows the word rejects the unit
    /// instead of reading it as plain.
    /// </summary>
    public static WeaponInstanceModifiersNetworkData Unrepresentable => FromPacked(1 << UsedBits);

    /// <summary>
    /// The one-word view of a record for readers that still hold a word: the exact word when the record is a weapon
    /// record that fits it (<see cref="TryFromRecord"/>), otherwise <see cref="Unrepresentable"/>. Never empty by mistake.
    /// </summary>
    public static WeaponInstanceModifiersNetworkData FromRecordOrUnrepresentable(in EquipmentUnitNetworkData record) =>
        TryFromRecord(record, out WeaponInstanceModifiersNetworkData word, out _) ? word : Unrepresentable;

    public bool Equals(WeaponInstanceModifiersNetworkData other) => _packedValue == other._packedValue;
    public override bool Equals(object obj) => obj is WeaponInstanceModifiersNetworkData other && Equals(other);
    public override int GetHashCode() => _packedValue;
}
