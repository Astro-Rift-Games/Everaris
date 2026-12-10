using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

/// <summary>
/// Versioned, bounded binary codec for the private raid admission token.
/// The payload contains only the local player's reserved loadout.
/// </summary>
public static class RaidAdmissionDataCodec
{
    private const byte CanonicalVersion = 11;
    private const byte InstanceVersion = 12;

    /// <summary>
    /// Version 13 (TASK-344 T6a-4) carries every socket and the armor upgrade level of an equipment unit: weapons with up to
    /// four sockets, and shields and armor pieces with their sockets and level. It uses the version 12 entry layout with the
    /// full modifier block. A token is written as version 13 only when a unit needs it, so a token without such units stays
    /// readable by an older host, and one with them is refused by it (never decoded with the sockets dropped). Equipment is never
    /// an amount in version 13; versions 11 and 12 keep decoding and their legacy stacks are split by the catalog overload.
    /// </summary>
    private const byte RecordVersion = 13;

    /// <summary>
    /// Version 14 (TASK-348 T3) is version 13 plus the elemental imbuing of an equipment unit: the modifier block of an imbued unit
    /// carries <c>imbue { element }</c> (TASK-363 removed the level and kept version 14: a token is a private, short-lived admission
    /// value, and the strict imbue reader refuses the removed <c>{ element, level }</c> shape, so a peer of the other build is
    /// refused instead of reading the key with its level dropped). It is written only when a unit has an imbuing, so a token
    /// without one keeps its exact version 11, 12 or 13 bytes, and a host that does not know the imbuing refuses a version 14
    /// token instead of reading it with the key dropped. Versions 11 to 13 reject an <c>imbue</c> key.
    /// </summary>
    private const byte ImbueVersion = 14;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    public static bool TryEncode(in RaidAdmissionData data, out byte[] token)
    {
        token = null;
        if (!data.IsValid)
        {
            return false;
        }

        try
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Utf8, true);
            bool instanceFormat = false;
            bool recordFormat = false;
            bool imbueFormat = false;
            foreach (LootEntry entry in data.ReservedLoadout)
            {
                instanceFormat |= entry.IsEquipmentUnit;
                recordFormat |= entry.GemSockets.Count > 0 || entry.ArmorUpgradeLevel != 0 ||
                    entry.Modifiers.HasValue && entry.Modifiers.Value.GemSocketCount > WeaponInstanceModifiers.MaxGemSocketCount;
                imbueFormat |= entry.HasImbue;
            }
            recordFormat |= imbueFormat;
            instanceFormat |= recordFormat;
            writer.Write(imbueFormat ? ImbueVersion : recordFormat ? RecordVersion : instanceFormat ? InstanceVersion : CanonicalVersion);
            
            if (!TryWriteText(writer, data.RaidCode.Value))
            {
                return false;
            }

            if (!TryWriteText(writer, data.ProfileId.Value))
            {
                return false;
            }

            // Write ReservationId as raw GUID bytes (16 bytes) instead of 32-char string
            if (!Guid.TryParseExact(data.ReservationId, "N", out Guid reservationGuid))
            {
                return false;
            }
            writer.Write(reservationGuid.ToByteArray());

            writer.Write(data.Level);
            writer.Write(data.CurrentExperience);
            writer.Write(data.LastAppliedProgressionResultSequence);
            // Write CharacterAttributes as shorts (max value is well under 32767)
            writer.Write((short)data.CharacterAttributes.Vitality);
            writer.Write((short)data.CharacterAttributes.Resistance);
            writer.Write((short)data.CharacterAttributes.Strength);
            writer.Write((short)data.CharacterAttributes.Dexterity);
            writer.Write((short)data.CharacterAttributes.Intelligence);
            writer.Write((short)data.CharacterAttributes.Luck);
            writer.Write((short)data.CharacterAttributes.AvailablePoints);

            if (!TryWriteOptionalAbilityId(writer, data.PreparedAbilities.Slot1) ||
                !TryWriteOptionalAbilityId(writer, data.PreparedAbilities.Slot2))
            {
                return false;
            }

            writer.Write((byte)data.ReservedLoadout.Count);
            for (int index = 0; index < data.ReservedLoadout.Count; index++)
            {
                LootEntry entry = data.ReservedLoadout[index];
                if (!TryWriteText(writer, entry.LootId.Value))
                {
                    return false;
                }

                writer.Write(entry.Amount);
                if (instanceFormat)
                {
                    writer.Write(entry.IsEquipmentUnit);
                    Grimhold.Backend.WeaponInstanceModifiersData dto = ToDto(entry);
                    writer.Write(dto != null);
                    if (dto != null)
                    {
                        if (!TryParseDto(dto, recordFormat, imbueFormat, out _, out _, out _, out _, out _)) return false;
                        writer.Write(Newtonsoft.Json.JsonConvert.SerializeObject(dto));
                    }
                }
            }

            IReadOnlyList<int> indices = data.EntryIndicesPlusOne;
            for (int index = 0; index < indices.Count; index++)
            {
                writer.Write((byte)indices[index]);
            }
            writer.Write((byte)data.ActiveWeaponSet);

            writer.Flush();
            if (stream.Length > RaidLoadoutRules.MaximumTokenBytes)
            {
                return false;
            }

            token = stream.ToArray();
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    public static bool TryDecode(byte[] token, out RaidAdmissionData data) => TryDecode(token, null, out data);

    /// <summary>
    /// Decodes a token and, with the catalog, makes equipment never an amount (TASK-344 S13): a legacy stack of version 11 or
    /// 12 is split into one unit per piece with its prepared references remapped, and a version 13 or 14 token that holds an
    /// equipment stack is rejected. Without a catalog, equipment cannot be told from an item and nothing is split.
    /// </summary>
    public static bool TryDecode(byte[] token, LootDefinitionCatalog catalog, out RaidAdmissionData data)
    {
        if (!TryDecodeRaw(token, out data, out byte version)) return false;
        if (catalog == null) return true;
        if (version >= RecordVersion)
        {
            foreach (LootEntry entry in data.ReservedLoadout)
                if (RaidAdmissionData.IsEquipmentStack(entry, catalog)) { data = default; return false; }
            return true;
        }
        if (!data.TryNormalizeEquipmentUnits(catalog, out RaidAdmissionData normalized, out _)) { data = default; return false; }
        data = normalized;
        return data.IsValid;
    }

    private static bool TryDecodeRaw(byte[] token, out RaidAdmissionData data, out byte version)
    {
        data = default;
        version = 0;
        if (token == null || token.Length == 0 || token.Length > RaidLoadoutRules.MaximumTokenBytes)
        {
            return false;
        }

        try
        {
            using var stream = new MemoryStream(token, false);
            using var reader = new BinaryReader(stream, Utf8, true);
            version = reader.ReadByte();
            if (version != CanonicalVersion && version != InstanceVersion && version != RecordVersion && version != ImbueVersion)
            {
                return false;
            }

            if (!TryReadText(reader, out string codeValue) ||
                !RaidCode.TryParse(codeValue, out RaidCode raidCode))
            {
                return false;
            }

            if (!TryReadText(reader, out string profileId))
            {
                return false;
            }

            // Read ReservationId from raw GUID bytes
            byte[] guidBytes = reader.ReadBytes(16);
            if (guidBytes.Length != 16)
            {
                return false;
            }
            string reservationId = new Guid(guidBytes).ToString("N");

            int level = reader.ReadInt32();
            long currentExperience = reader.ReadInt64();
            int lastAppliedProgressionResultSequence = reader.ReadInt32();
            // Read CharacterAttributes as shorts
            if (!CharacterAttributeState.TryCreate(
                    reader.ReadInt16(),
                    reader.ReadInt16(),
                    reader.ReadInt16(),
                    reader.ReadInt16(),
                    reader.ReadInt16(),
                    reader.ReadInt16(),
                    reader.ReadInt16(),
                    out CharacterAttributeState characterAttributes))
            {
                return false;
            }

            if (!TryReadOptionalAbilityId(reader, out AbilityId abilitySlot1) ||
                !TryReadOptionalAbilityId(reader, out AbilityId abilitySlot2))
            {
                return false;
            }
            var preparedAbilities = new PreparedAbilityLoadout(abilitySlot1, abilitySlot2);
            if (!PreparedAbilityLoadout.TryValidateTransportShape(preparedAbilities, out _))
            {
                return false;
            }

            int entryCount = reader.ReadByte();
            if (entryCount > RaidLoadoutRules.MaximumEntries)
            {
                return false;
            }

            var entries = new LootEntry[entryCount];
            for (int index = 0; index < entryCount; index++)
            {
                if (!TryReadText(reader, out string lootIdValue))
                {
                    return false;
                }

                int amount = reader.ReadInt32();
                bool isUnit = false;
                WeaponInstanceModifiers? modifiers = null;
                GemSocketSet sockets = default;
                int armorLevel = 0;
                EquipmentImbue pieceImbue = default;
                GemSocketPieceKind? pieceShape = null;
                if (version != CanonicalVersion)
                {
                    int unitFlag = reader.ReadByte();
                    int modifierFlag = reader.ReadByte();
                    if (unitFlag > 1 || modifierFlag > 1 || modifierFlag == 1 && unitFlag != 1) return false;
                    isUnit = unitFlag == 1;
                    if (modifierFlag == 1)
                    {
                        var dto = Newtonsoft.Json.JsonConvert.DeserializeObject<Grimhold.Backend.WeaponInstanceModifiersData>(reader.ReadString());
                        if (dto == null || !TryParseDto(dto, version >= RecordVersion, version == ImbueVersion, out modifiers,
                                out sockets, out armorLevel, out pieceImbue, out pieceShape)) return false;
                    }
                }
                entries[index] = new LootEntry(new LootId(lootIdValue), amount, modifiers, isUnit, sockets, armorLevel,
                    pieceImbue, pieceShape);
            }

            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            for (int index = 0; index < indices.Length; index++)
            {
                indices[index] = reader.ReadByte();
            }
            WeaponSetSlot activeWeaponSet = (WeaponSetSlot)reader.ReadByte();

            if (stream.Position != stream.Length)
            {
                return false;
            }

            data = new RaidAdmissionData(
                raidCode,
                new ProfileId(profileId),
                reservationId,
                entries,
                characterAttributes,
                indices,
                level,
                currentExperience,
                lastAppliedProgressionResultSequence,
                activeWeaponSet,
                preparedAbilities);
            return data.IsValid;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return false;
        }
    }

    private static Grimhold.Backend.WeaponInstanceModifiersData ToDto(in LootEntry entry) =>
        entry.Modifiers.HasValue ? Grimhold.Backend.WeaponInstanceModifiersData.FromModifiers(entry.Modifiers.Value)
        : entry.GemSockets.Count > 0 ? Grimhold.Backend.WeaponInstanceModifiersData.FromPieceSockets(entry.GemSockets, entry.ArmorUpgradeLevel,
            imbue: entry.PieceImbue)
        : entry.PieceImbue.IsPresent && entry.PieceShape == GemSocketPieceKind.Shield
            ? Grimhold.Backend.WeaponInstanceModifiersData.FromShieldImbue(entry.PieceImbue)
        : Grimhold.Backend.WeaponInstanceModifiersData.FromArmorLevel(entry.ArmorUpgradeLevel, entry.PieceImbue);

    /// <summary>
    /// Catalog-free parse of a modifier block: version 13 and 14 read the armor and shield shapes and up to four weapon sockets,
    /// earlier versions the weapon shape with at most two sockets. Only version 14 (<paramref name="imbues"/>) reads an
    /// <c>imbue</c> block; in an earlier version the key is rejected. An imbued piece without sockets reports the wire shape it
    /// came in (<paramref name="pieceShape"/>), so the bind to its template can reject the other kind's shape.
    /// </summary>
    private static bool TryParseDto(Grimhold.Backend.WeaponInstanceModifiersData dto, bool records, bool imbues,
        out WeaponInstanceModifiers? modifiers, out GemSocketSet sockets, out int armorLevel, out EquipmentImbue pieceImbue,
        out GemSocketPieceKind? pieceShape)
    {
        modifiers = null;
        sockets = default;
        armorLevel = 0;
        pieceImbue = default;
        pieceShape = null;
        if (!records)
        {
            if (!dto.TryToTransportModifiers(out var parsedWeapon, out _)) return false;
            modifiers = parsedWeapon;
            return true;
        }
        if (dto.IsArmorShape)
        {
            if (!dto.TryToArmorShape(GemSocketPieceKind.Chest, null, false, out armorLevel, out sockets, out pieceImbue, out _, imbues))
                return false;
            if (pieceImbue.IsPresent && sockets.Count == 0) pieceShape = GemSocketPieceKind.Chest;
            return true;
        }
        if (imbues && dto.IsShieldImbueShape)
        {
            if (!dto.TryToShieldSockets(null, false, out sockets, out pieceImbue, out _, true)) return false;
            pieceShape = GemSocketPieceKind.Shield;
            return true;
        }
        if (!dto.TryToTransportModifiers(out var parsed, out _, extendedSockets: true, allowImbue: imbues)) return false;
        modifiers = parsed;
        return true;
    }

    private static bool TryWriteText(BinaryWriter writer, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        byte[] bytes = Utf8.GetBytes(value);
        if (bytes.Length > RaidLoadoutRules.MaximumTextBytes)
        {
            return false;
        }

        writer.Write((byte)bytes.Length);
        writer.Write(bytes);
        return true;
    }

    private static bool TryWriteOptionalAbilityId(BinaryWriter writer, AbilityId abilityId)
    {
        writer.Write(abilityId.IsValid);
        return !abilityId.IsValid || TryWriteText(writer, abilityId.Value);
    }

    private static bool TryReadOptionalAbilityId(BinaryReader reader, out AbilityId abilityId)
    {
        abilityId = default;
        int presence = reader.ReadByte();
        if (presence == 0)
        {
            return true;
        }

        return presence == 1 &&
               TryReadText(reader, out string value) &&
               AbilityId.TryCreate(value, out abilityId);
    }

    private static bool TryReadText(BinaryReader reader, out string value)
    {
        value = null;
        int length = reader.ReadByte();
        if (length <= 0 || length > RaidLoadoutRules.MaximumTextBytes)
        {
            return false;
        }

        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
        {
            return false;
        }

        value = Utf8.GetString(bytes);
        return !string.IsNullOrWhiteSpace(value);
    }
}
