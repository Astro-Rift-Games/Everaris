using System;
using System.Linq;
using System.Text;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>Decodes the ID-free admission shape. Authenticity remains the backend verifier's responsibility.</summary>
public static class AuthoritativeRaidAdmissionTicketCodec
{
    private sealed class TicketPayloadJson
    {
        public string characterId;
        public string raidCode;
        public string reservationId;
        public AuthoritativeRaidAdmissionSnapshotDto snapshot;
        public long issuedAt;
        public long expiresAt;
    }

    public static bool TryDecode(byte[] payloadBytes, out AuthoritativeRaidAdmissionTicket ticket)
    {
        ticket = default;
        return payloadBytes != null && payloadBytes.Length > 0 &&
            payloadBytes.Length <= RaidAdmissionPayloadChunking.MaxPayloadBytes &&
            TryDecode(Encoding.UTF8.GetString(payloadBytes), out ticket);
    }

    public static bool TryDecode(string rawTicket, out AuthoritativeRaidAdmissionTicket ticket)
    {
        ticket = default;
        if (string.IsNullOrWhiteSpace(rawTicket) || Encoding.UTF8.GetByteCount(rawTicket) > RaidAdmissionPayloadChunking.MaxPayloadBytes)
            return false;
        int dotIndex = rawTicket.IndexOf('.');
        if (dotIndex <= 0 || dotIndex >= rawTicket.Length - 1 || rawTicket.IndexOf('.', dotIndex + 1) >= 0) return false;
        try
        {
            string body = rawTicket.Substring(0, dotIndex).Replace('-', '+').Replace('_', '/');
            body = body.PadRight((body.Length + 3) / 4 * 4, '=');
            var json = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(body)));
            // Do not silently discard identity fields while retaining them in RawTicket.
            if (json["snapshot"] is not JObject snapshot || snapshot.Descendants().OfType<JProperty>()
                .Any(property => property.Name == "instanceId" || property.Name == "instance")) return false;
            var data = json.ToObject<TicketPayloadJson>();
            if (data == null || string.IsNullOrWhiteSpace(data.characterId) || string.IsNullOrWhiteSpace(data.reservationId) ||
                !RaidCode.TryParse(data.raidCode, out var code) ||
                !RaidAdmissionSnapshotMapper.TryProject(data.snapshot, out var attributes, out var abilities,
                    out var items, out var equipment)) return false;
            // Optional display data: a missing or non-string claim never rejects the ticket.
            JToken nameClaim = json["characterName"];
            string characterName = nameClaim?.Type == JTokenType.String ? (string)nameClaim : string.Empty;
            ticket = new AuthoritativeRaidAdmissionTicket(rawTicket, new ProfileId(data.characterId), code,
                data.reservationId, data.snapshot.level > 0 ? data.snapshot.level : 1, data.snapshot.experience,
                attributes, abilities, items, equipment, data.snapshot.lastAppliedProgressionResultSequence, data.expiresAt,
                characterName,
                RaidAdmissionSnapshotMapper.ProjectCarriedProvenance(data.snapshot),
                RaidAdmissionSnapshotMapper.ProjectCarriedTraceability(data.snapshot));
            return ticket.IsValid;
        }
        catch (FormatException) { return false; }
        catch (ArgumentException) { return false; }
        catch (JsonException) { return false; }
    }

    public static string CreateTestTicket(ProfileId profileId, RaidCode raidCode, string reservationId,
        int level, long experience, in CharacterAttributeState attributes, in PreparedAbilityLoadout abilities,
        LootEntry[] items, in PreparedEquipmentLoadout equipment, int sequence = 0, long ttlSeconds = 600)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var prepared = new PreparedEquipmentDto();
        foreach (var slot in EquipmentSlotRules.AllSlots)
        {
            prepared.Definitions.Set(slot, equipment.Get(slot).Value);
            var instance = equipment.GetInstance(slot);
            if (instance == null) continue;
            // The ticket carries every socket, the armor level and the elemental imbuing; refuse to build one the Raid record could not hold.
            if (!instance.TryValidateRaidTransport(out string transportError)) throw new InvalidOperationException(transportError);
            prepared.Units ??= new System.Collections.Generic.Dictionary<EquipmentSlot, WeaponInstanceModifiersData>();
            prepared.Units[slot] = ToModifiersData(instance.Modifiers, instance.GemSockets, instance.ArmorUpgradeLevel,
                instance.Modifiers.HasValue ? default : instance.Imbue,
                // A shield and a necklace share the imbue-only shape: neither has an armor level.
                instance.PieceKind == GemSocketPieceKind.Shield || instance.PieceKind == GemSocketPieceKind.Necklace);
        }
        var itemData = new LootEntryDto[items?.Length ?? 0];
        for (int index = 0; index < itemData.Length; index++)
            itemData[index] = new LootEntryDto { lootId = items[index].LootId.Value, amount = items[index].Amount,
                modifiers = ToModifiersData(items[index].Modifiers, items[index].GemSockets, items[index].ArmorUpgradeLevel,
                    items[index].PieceImbue, items[index].PieceShape == GemSocketPieceKind.Shield) };
        var payload = new TicketPayloadJson { characterId = profileId.Value,
            raidCode = raidCode.Value, reservationId = reservationId, issuedAt = now, expiresAt = now + ttlSeconds,
            snapshot = new AuthoritativeRaidAdmissionSnapshotDto { level = level, experience = experience,
                characterAttributes = new CharacterAttributeStateDto { vitality = (short)attributes.Vitality,
                    resistance = (short)attributes.Resistance, strength = (short)attributes.Strength, dexterity = (short)attributes.Dexterity,
                    intelligence = (short)attributes.Intelligence, luck = (short)attributes.Luck, availablePoints = (short)attributes.AvailablePoints },
                preparedAbilities = new PreparedAbilitiesDto { slot1 = abilities.Slot1.IsValid ? abilities.Slot1.Value : null,
                    slot2 = abilities.Slot2.IsValid ? abilities.Slot2.Value : null }, items = itemData,
                preparedEquipment = prepared, lastAppliedProgressionResultSequence = sequence } };
        string json = JsonConvert.SerializeObject(payload, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
        string body = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return body + "." + new string('0', 64);
    }

    private static WeaponInstanceModifiersData ToModifiersData(WeaponInstanceModifiers? modifiers, GemSocketSet sockets, int armorLevel,
        EquipmentImbue pieceImbue, bool shieldShape) =>
        modifiers.HasValue ? WeaponInstanceModifiersData.FromModifiers(modifiers.Value)
        : sockets.Count > 0 ? WeaponInstanceModifiersData.FromPieceSockets(sockets, armorLevel, imbue: pieceImbue)
        : shieldShape && pieceImbue.IsPresent ? WeaponInstanceModifiersData.FromShieldImbue(pieceImbue)
        : WeaponInstanceModifiersData.FromArmorLevel(armorLevel, pieceImbue);
}
