using System;
using Fusion;

/// <summary>
/// The Raid record of one equipment unit (ItemInstanceArchitecture section 6.4): two Fusion words that carry, for every piece
/// kind, the gem sockets (count and catalog indices), the weapon scaling, the armor upgrade level and the elemental imbuing
/// (TASK-348, <see cref="Imbue"/>). All-zero is the plain unit of every kind. Backend identity (instance id, gem origin,
/// secondary effect) never enters this value.
/// <list type="table">
/// <item><term>Word 0</term><description>bits 0-2 primary attribute, 3-5 primary grade, 6-8 secondary attribute, 9-11 secondary grade
/// (weapons only); 12-14 socket count 0..5; 15 reserved; 16-23 gem 1; 24-31 gem 2.</description></item>
/// <item><term>Word 1</term><description>bits 0-7 gem 3; 8-15 gem 4; 16-23 gem 5; 24-25 armor upgrade level 0..3 (Helmet, Armor,
/// Gloves and Boots only); 26 imbuing present flag (1 when the unit is imbued; it is what tells a Fire imbuing, element index 0,
/// from no imbuing); 27-28 reserved, must be 0 (they held the removed imbuing level: a former-layout record of level II to IV
/// is refused, and one of level I, whose bits equal the present flag, reads as the same element without level, as the owner's
/// migration decision keeps it); 29-30 imbuing element index (0 Fire, 1 Ice, 2 Lightning, 3 Toxic; must be 0
/// without the present flag); 31 reserved.</description></item>
/// </list>
/// A gem field holds the gem's loot catalog index plus one (zero is an empty socket), so the highest carried index is 254 and the
/// catalog must hold fewer than 256 entries. The record does not store its kind: the kind (and with it the socket maximum from
/// <see cref="GemSocketRules"/>) is an argument of every encode and decode. Every rule rejects with an explicit error and never
/// clamps or truncates. Gem to piece compatibility is not a transport rule: it is enforced when a gem is socketed. An imbuing
/// is valid for a non-training weapon, a shield, a Helmet, Armor, Gloves or Boots piece and a necklace (US-95 T7; its word 1
/// imbuing bits are the same as for any other kind and its armor level bits stay 0) (<see cref="GemImbuingRules"/>); the record alone cannot tell a training weapon, so <see cref="TryValidateFor"/>
/// (which holds the template) decides that and every storing owner calls it.
/// </summary>
public struct EquipmentUnitNetworkData : INetworkStruct, IEquatable<EquipmentUnitNetworkData>
{
    private int _word0;
    private int _word1;

    private const int ScalingMask = 0xFFF;
    private const int SocketCountShift = 12;
    private const int SocketCountMask = 7;
    private const int ReservedWord0 = 1 << 15;
    private const int GemFieldBits = 8;
    private const int GemFieldMask = (1 << GemFieldBits) - 1;
    private const int ArmorLevelShift = 24;
    private const int ArmorLevelMask = 3;
    private const int ImbuePresentBit = 1 << 26;
    private const int ImbueReservedShift = 27;
    private const int ImbueReservedMask = 3;
    private const int ImbueElementShift = 29;
    private const int ImbueElementMask = 3;
    private const int ImbueBitsMask = ImbuePresentBit | (ImbueReservedMask << ImbueReservedShift) | (ImbueElementMask << ImbueElementShift);
    private const int ReservedWord1 = 1 << 31;

    /// <summary>Highest gem catalog index the 8-bit index-plus-one field can carry (255 encoded).</summary>
    private const int MaximumGemCatalogIndex = GemFieldMask - 1;

    public readonly int Word0 => _word0;
    public readonly int Word1 => _word1;

    /// <summary>The plain unit of any kind: no scaling, no sockets, armor level 0.</summary>
    public readonly bool IsEmpty => _word0 == 0 && _word1 == 0;

    /// <summary>True when any imbuing bit (word 1, bits 26 to 30) is set; a set record may still be invalid, see <see cref="TryGetImbue"/>.</summary>
    public readonly bool HasImbue => (_word1 & ImbueBitsMask) != 0;

    /// <summary>
    /// The imbuing bits of the record as an <see cref="EquipmentImbue"/>, <see cref="EquipmentImbue.None"/> when absent. This is
    /// the value the elemental combat reads from a State Authority slot record. It is a plain view of the present flag and the
    /// element bits: a record that also carries invalid bits (reserved bits, element bits without the flag) is not vouched for
    /// here, and every storing owner has already rejected such a record (<see cref="TryValidateFor"/>, <see cref="TryGetImbue"/>).
    /// </summary>
    public readonly EquipmentImbue Imbue =>
        (_word1 & ImbuePresentBit) == 0 ? EquipmentImbue.None : new EquipmentImbue(ElementOf((_word1 >> ImbueElementShift) & ImbueElementMask));

    /// <summary>
    /// The validated imbuing of the record: absent is valid; element bits without the present flag and set reserved bits (the
    /// removed imbuing level) are rejected, never clamped or ignored.
    /// </summary>
    public readonly bool TryGetImbue(out EquipmentImbue imbue, out string error)
    {
        imbue = default;
        error = null;
        if (!HasImbue) return true;
        if (((_word1 >> ImbueReservedShift) & ImbueReservedMask) != 0)
        {
            error = "Equipment unit record carries reserved imbuing bits (imbuings have no level).";
            return false;
        }

        if ((_word1 & ImbuePresentBit) == 0)
        {
            error = "Equipment unit record carries an imbuing element without the imbuing flag.";
            return false;
        }

        imbue = Imbue;
        return true;
    }

    /// <summary>Untrusted wire data must pass a TryResolve before being committed.</summary>
    public static EquipmentUnitNetworkData FromWords(int word0, int word1) => new() { _word0 = word0, _word1 = word1 };

    /// <summary>
    /// Encodes a weapon: its scaling, up to the weapon maximum of sockets and its elemental imbuing (carried by
    /// <paramref name="modifiers"/>). Whether the template may be imbued (training weapons may not) is decided by
    /// <see cref="TryValidateFor"/> and <see cref="LootEntry.TryToUnitRecord"/>, which hold the template.
    /// </summary>
    public static bool TryCreateWeapon(in WeaponInstanceModifiers modifiers, CharacterAttribute naturalAttribute,
        LootDefinitionCatalog catalog, out EquipmentUnitNetworkData data, out string error)
    {
        data = default;
        if (!ValidateCatalog(catalog, out error) || !modifiers.TryValidate(naturalAttribute, out error)) return false;
        if (!TryCheckSockets(GemSocketPieceKind.Weapon, modifiers.GemSockets, out error)) return false;
        if (!TryEncodeGems(modifiers.GemSockets, catalog, out EquipmentUnitNetworkData encoded, out error)) return false;
        if (!TryEncodeImbue(GemSocketPieceKind.Weapon, modifiers.Imbue, out int imbueBits, out error)) return false;
        encoded._word0 |= EncodeScaling(modifiers.Primary) | (EncodeScaling(modifiers.Secondary) << 6);
        encoded._word1 |= imbueBits;
        data = encoded;
        return true;
    }

    /// <summary>
    /// Encodes a shield, armor piece or necklace (<see cref="GemSocketPieceKind.Shield"/>, Chest, Gloves, Helmet, Boots, Necklace): its sockets and
    /// its armor upgrade level (a necklace has none), with no imbuing. A weapon goes through <see cref="TryCreateWeapon"/>, which also validates scaling.
    /// </summary>
    public static bool TryCreate(GemSocketPieceKind kind, in GemSocketSet sockets, int armorUpgradeLevel,
        LootDefinitionCatalog catalog, out EquipmentUnitNetworkData data, out string error) =>
        TryCreate(kind, sockets, armorUpgradeLevel, EquipmentImbue.None, catalog, out data, out error);

    /// <summary>
    /// Encodes a shield or armor piece with its elemental imbuing (<see cref="EquipmentImbue.None"/> for none). The imbuing is
    /// validated (a defined element) and must be allowed for the kind; it never travels beside a level the kind
    /// does not have. A weapon keeps its imbuing inside its <see cref="WeaponInstanceModifiers"/> (<see cref="TryCreateWeapon"/>).
    /// </summary>
    public static bool TryCreate(GemSocketPieceKind kind, in GemSocketSet sockets, int armorUpgradeLevel, EquipmentImbue imbue,
        LootDefinitionCatalog catalog, out EquipmentUnitNetworkData data, out string error)
    {
        data = default;
        if (kind == GemSocketPieceKind.Weapon)
        {
            error = "A weapon is encoded with TryCreateWeapon, which carries its scaling.";
            return false;
        }

        if (!ValidateCatalog(catalog, out error) || !TryCheckLevel(kind, armorUpgradeLevel, out error) ||
            !TryCheckSockets(kind, sockets, out error) ||
            !TryEncodeGems(sockets, catalog, out EquipmentUnitNetworkData encoded, out error) ||
            !TryEncodeImbue(kind, imbue, out int imbueBits, out error))
            return false;
        encoded._word1 |= (armorUpgradeLevel << ArmorLevelShift) | imbueBits;
        data = encoded;
        return true;
    }

    /// <summary>
    /// Decodes a weapon record: scaling is validated against <paramref name="naturalAttribute"/> and the imbuing, when present,
    /// is part of the result (<see cref="WeaponInstanceModifiers.Imbue"/>).
    /// </summary>
    public readonly bool TryResolveWeapon(CharacterAttribute naturalAttribute, LootDefinitionCatalog catalog,
        out WeaponInstanceModifiers modifiers, out string error)
    {
        modifiers = default;
        if (!TryDecode(GemSocketPieceKind.Weapon, catalog, out GemSocketSet sockets, out _, out EquipmentImbue imbue, out error) ||
            !TryDecodeScaling(_word0 & 63, out WeaponScalingModifier primary, out error) ||
            !TryDecodeScaling((_word0 >> 6) & 63, out WeaponScalingModifier secondary, out error))
            return false;
        return WeaponInstanceModifiers.TryCreate(primary, secondary, naturalAttribute, sockets, imbue, out modifiers, out error);
    }

    /// <summary>
    /// Decodes a shield or armor record into its sockets and armor upgrade level. A valid imbuing is accepted and ignored by this
    /// view (a reader that only projects sockets, such as the gem effects); a reader that re-encodes the piece must use the
    /// overload that returns the imbuing, so it is never dropped.
    /// </summary>
    public readonly bool TryResolve(GemSocketPieceKind kind, LootDefinitionCatalog catalog, out GemSocketSet sockets,
        out int armorUpgradeLevel, out string error) =>
        TryResolve(kind, catalog, out sockets, out armorUpgradeLevel, out _, out error);

    /// <summary>Decodes a shield or armor record into its sockets, armor upgrade level and elemental imbuing.</summary>
    public readonly bool TryResolve(GemSocketPieceKind kind, LootDefinitionCatalog catalog, out GemSocketSet sockets,
        out int armorUpgradeLevel, out EquipmentImbue imbue, out string error)
    {
        sockets = default;
        armorUpgradeLevel = 0;
        imbue = default;
        if (kind == GemSocketPieceKind.Weapon)
        {
            error = "A weapon record is decoded with TryResolveWeapon, which resolves its scaling.";
            return false;
        }

        if (!TryDecode(kind, catalog, out GemSocketSet decoded, out int level, out EquipmentImbue decodedImbue, out error)) return false;
        sockets = decoded;
        armorUpgradeLevel = level;
        imbue = decodedImbue;
        return true;
    }

    /// <summary>
    /// Whether this record decodes against the template of an equipment piece: weapon scaling and sockets for a weapon, the
    /// sockets and armor level of a shield or armor piece for every other kind. The zero record is the plain unit of every
    /// equipment template; a non-equipment template never has a unit record. Never clamps (TASK-344 S8).
    /// </summary>
    public readonly bool TryValidateFor(LootDefinition definition, LootDefinitionCatalog catalog, out string error)
    {
        error = null;
        if (definition == null || !EquipmentInstance.IsEquipment(definition))
        {
            error = "A unit record belongs to an equipment template.";
            return false;
        }

        if (IsEmpty) return true;
        bool decoded;
        if (definition.Category == LootCategory.Weapon)
        {
            if (definition.WeaponDefinition == null)
            {
                error = "A weapon template without a weapon definition cannot carry a unit record.";
                return false;
            }

            decoded = TryResolveWeapon(definition.WeaponDefinition.NaturalScalingAttribute, catalog, out _, out error);
        }
        else if (GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind))
            decoded = TryResolve(kind, catalog, out _, out _, out _, out error);
        else
        {
            error = $"Category '{definition.Category}' has no gem socket piece kind.";
            return false;
        }

        if (!decoded) return false;
        if (HasImbue && !GemImbuingRules.IsEligible(definition))
        {
            error = $"'{definition.LootId.Value}' cannot carry an elemental imbuing (training weapons are excluded).";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Packs this record into the one-word weapon carrier that every Raid [Networked] field still stores
    /// (<see cref="WeaponInstanceModifiersNetworkData"/>). Fails, naming the Raid, for anything the word cannot hold: more than two
    /// sockets, a gem 3 to 5, an armor level, an elemental imbuing, a reserved bit. Never truncates.
    /// </summary>
    public readonly bool TryNarrow(out WeaponInstanceModifiersNetworkData word, out string error) =>
        WeaponInstanceModifiersNetworkData.TryFromRecord(this, out word, out error);

    public bool Equals(EquipmentUnitNetworkData other) => _word0 == other._word0 && _word1 == other._word1;
    public override bool Equals(object obj) => obj is EquipmentUnitNetworkData other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(_word0, _word1);

    private static bool ValidateCatalog(LootDefinitionCatalog catalog, out string error)
    {
        error = null;
        if (catalog != null && catalog.DefinitionCount < RaidLootOriginPackedBuffer.MaximumCatalogEntries) return true;
        error = "Equipment unit transport requires a loot catalog with fewer than 256 entries.";
        return false;
    }

    private static bool TryCheckLevel(GemSocketPieceKind kind, int level, out string error)
    {
        error = null;
        if (level < 0 || level > EquipmentInstance.MaxArmorUpgradeLevel)
        {
            error = $"An armor upgrade level must be between 0 and {EquipmentInstance.MaxArmorUpgradeLevel}, not '{level}'.";
            return false;
        }

        if (level != 0 && !IsArmorKind(kind))
        {
            error = $"A {kind} has no armor upgrade level, but level '{level}' was given.";
            return false;
        }

        return true;
    }

    private static bool TryCheckSockets(GemSocketPieceKind kind, in GemSocketSet sockets, out string error)
    {
        error = null;
        int max = GemSocketRules.MaxSockets(kind);
        if (sockets.Count > max || sockets.Count > GemSocketSet.AbsoluteMaxCount)
        {
            error = $"A {kind} carries at most {max} gem sockets, not {sockets.Count}.";
            return false;
        }

        if (sockets.Count > 0 && sockets.Kind != kind)
        {
            error = $"A {sockets.Kind} socket set cannot be carried by a {kind}.";
            return false;
        }

        return sockets.TryValidate(out error);
    }

    private static bool TryEncodeGems(in GemSocketSet sockets, LootDefinitionCatalog catalog,
        out EquipmentUnitNetworkData data, out string error)
    {
        data = default;
        error = null;
        EquipmentUnitNetworkData encoded = default;
        encoded._word0 = sockets.Count << SocketCountShift;
        for (int index = 0; index < sockets.Count; index++)
        {
            if (!sockets.TryGetSocket(index, out WeaponGemSocket socket) || !socket.IsOccupied) continue;
            if (!catalog.TryGetIndex(socket.GemLootId, out int catalogIndex) || catalogIndex < 0 ||
                catalogIndex > MaximumGemCatalogIndex || !catalog.TryGetByIndex(catalogIndex, out LootDefinition gem) ||
                !gem.IsSocketableGem)
            {
                error = $"Installed gem '{socket.GemLootId}' is missing, not socketable or outside the packed catalog range.";
                return false;
            }

            encoded.WriteGem(index, catalogIndex + 1);
        }

        data = encoded;
        return true;
    }

    private readonly bool TryDecode(GemSocketPieceKind kind, LootDefinitionCatalog catalog, out GemSocketSet sockets,
        out int armorUpgradeLevel, out EquipmentImbue imbue, out string error)
    {
        sockets = default;
        armorUpgradeLevel = 0;
        imbue = default;
        if (!ValidateCatalog(catalog, out error)) return false;
        if ((_word0 & ReservedWord0) != 0 || (_word1 & ReservedWord1) != 0)
        {
            error = "Equipment unit record contains reserved bits.";
            return false;
        }

        int count = (_word0 >> SocketCountShift) & SocketCountMask;
        int max = GemSocketRules.MaxSockets(kind);
        if (count > GemSocketSet.AbsoluteMaxCount || count > max)
        {
            error = $"Equipment unit record carries {count} gem sockets; a {kind} carries at most {Math.Min(max, GemSocketSet.AbsoluteMaxCount)}.";
            return false;
        }

        int level = (_word1 >> ArmorLevelShift) & ArmorLevelMask;
        if (level != 0 && !IsArmorKind(kind))
        {
            error = $"Equipment unit record carries armor level {level}, but a {kind} has no armor upgrade level.";
            return false;
        }

        if (kind != GemSocketPieceKind.Weapon && (_word0 & ScalingMask) != 0)
        {
            error = $"Equipment unit record carries weapon scaling, but a {kind} has none.";
            return false;
        }

        if (!TryGetImbue(out EquipmentImbue decodedImbue, out error)) return false;
        if (decodedImbue.IsPresent && !GemImbuingRules.IsEligiblePiece(kind))
        {
            error = $"Equipment unit record carries an elemental imbuing, but a {kind} cannot be imbued.";
            return false;
        }

        var gems = new WeaponGemSocket[GemSocketSet.AbsoluteMaxCount];
        for (int index = 0; index < GemSocketSet.AbsoluteMaxCount; index++)
        {
            int field = ReadGem(index);
            if (index >= count)
            {
                if (field == 0) continue;
                error = $"Equipment unit record with {count} gem sockets holds a gem beyond its last socket.";
                return false;
            }

            if (field == 0) continue;
            if (!catalog.TryGetByIndex(field - 1, out LootDefinition gem) || gem == null)
            {
                error = $"Installed gem catalog index '{field - 1}' is not present in the loot catalog.";
                return false;
            }

            if (!gem.IsSocketableGem)
            {
                error = $"Installed gem catalog index '{field - 1}' is not a socketable gem.";
                return false;
            }

            if (!WeaponGemSocket.TryCreateOccupied(gem.LootId, out gems[index], out error)) return false;
        }

        GemSocketSet set = GemSocketSet.CreateUnchecked(kind, count, gems[0], gems[1], gems[2], gems[3], gems[4]);
        if (!set.TryValidate(out error)) return false;
        sockets = set;
        armorUpgradeLevel = level;
        imbue = decodedImbue;
        return true;
    }

    /// <summary>The word 1 bits of an imbuing: validated, allowed for the kind, never clamped. None encodes as zero bits.</summary>
    private static bool TryEncodeImbue(GemSocketPieceKind kind, EquipmentImbue imbue, out int bits, out string error)
    {
        bits = 0;
        if (!imbue.TryValidate(out error)) return false;
        if (!imbue.IsPresent) return true;
        if (!GemImbuingRules.IsEligiblePiece(kind))
        {
            error = $"A {kind} cannot carry an elemental imbuing.";
            return false;
        }

        int index = imbue.Element switch
        {
            ImbueElement.Fire => 0,
            ImbueElement.Ice => 1,
            ImbueElement.Lightning => 2,
            ImbueElement.Toxic => 3,
            _ => -1
        };
        if (index < 0)
        {
            error = $"'{(int)imbue.Element}' is not an imbuing element.";
            return false;
        }

        bits = ImbuePresentBit | (index << ImbueElementShift);
        return true;
    }

    private static ImbueElement ElementOf(int index) => index switch
    {
        0 => ImbueElement.Fire,
        1 => ImbueElement.Ice,
        2 => ImbueElement.Lightning,
        _ => ImbueElement.Toxic
    };

    private static bool IsArmorKind(GemSocketPieceKind kind) =>
        kind == GemSocketPieceKind.Chest || kind == GemSocketPieceKind.Gloves ||
        kind == GemSocketPieceKind.Helmet || kind == GemSocketPieceKind.Boots;

    private static int EncodeScaling(WeaponScalingModifier value) =>
        value.IsPresent ? (int)value.Attribute | ((int)value.Grade << 3) : 0;

    private static bool TryDecodeScaling(int bits, out WeaponScalingModifier modifier, out string error)
    {
        modifier = default;
        error = null;
        if (bits == 0) return true;
        return WeaponScalingModifier.TryCreate((CharacterAttribute)(bits & 7), (WeaponScalingGrade)(bits >> 3),
            out modifier, out error);
    }

    private readonly int ReadGem(int index) => index switch
    {
        0 => (_word0 >> 16) & GemFieldMask,
        1 => (_word0 >> 24) & GemFieldMask,
        2 => _word1 & GemFieldMask,
        3 => (_word1 >> 8) & GemFieldMask,
        4 => (_word1 >> 16) & GemFieldMask,
        _ => 0
    };

    private void WriteGem(int index, int indexPlusOne)
    {
        switch (index)
        {
            case 0: _word0 |= indexPlusOne << 16; break;
            case 1: _word0 |= indexPlusOne << 24; break;
            case 2: _word1 |= indexPlusOne; break;
            case 3: _word1 |= indexPlusOne << 8; break;
            case 4: _word1 |= indexPlusOne << 16; break;
        }
    }
}
