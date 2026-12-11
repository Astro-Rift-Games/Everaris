#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// TASK-348 T3 (S7): the elemental imbuing crosses Raid admission whole. The wire contract published by the backend
/// (<c>backend/tests/fixtures/imbue-wire-contract.json</c>) is projected through the production admission path (ticket decode,
/// ticket to admission data, loadout projection, first catalog-aware bind to the Raid record); the admission token is version 14
/// only when a unit has an imbuing and keeps its exact version 11, 12 and 13 form otherwise; the reservation aggregate and the
/// equipped-versus-admitted matcher include the imbuing.
/// </summary>
public sealed class ImbuingAdmissionTransportTests
{
    private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private static string ContractPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "tests", "fixtures", "imbue-wire-contract.json"));

    private const string Attributes = "\"characterAttributes\":{\"vitality\":5,\"resistance\":5,\"strength\":5,\"dexterity\":5,\"intelligence\":5,\"luck\":5,\"availablePoints\":0},\"preparedAbilities\":{}";
    private const string ReservationId = "0123456789abcdef0123456789abcdef";

    private static readonly EquipmentImbue FireImbue = new(ImbueElement.Fire);
    private static readonly EquipmentImbue IceImbue = new(ImbueElement.Ice);
    private static readonly EquipmentImbue LightningImbue = new(ImbueElement.Lightning);
    private static readonly EquipmentImbue ToxicImbue = new(ImbueElement.Toxic);

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private static string RawTicket(string items, string prepared)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string json = "{\"characterId\":\"profile\",\"raidCode\":\"123456\",\"reservationId\":\"" + ReservationId + "\"," +
            "\"issuedAt\":" + now + ",\"expiresAt\":" + (now + 600) + ",\"snapshot\":{\"level\":1,\"experience\":0," + Attributes +
            ",\"items\":[" + items + "],\"preparedEquipment\":{" + prepared + "}}}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + new string('0', 64);
    }

    private static string Item(string lootId, string modifiers) =>
        "{\"lootId\":\"" + lootId + "\",\"amount\":1" + (modifiers != null ? ",\"modifiers\":" + modifiers : "") + "}";

    private static string Slot(string key, string lootId, string modifiers) =>
        "\"" + key + "\":{\"lootId\":\"" + lootId + "\"" + (modifiers != null ? ",\"modifiers\":" + modifiers : "") + "}";

    private static bool Admit(string items, string prepared, out RaidAdmissionData admission)
    {
        admission = default;
        return AuthoritativeRaidAdmissionTicketCodec.TryDecode(RawTicket(items, prepared), out var ticket) &&
            ticket.TryToRaidAdmissionData(out admission, default, Catalog);
    }

    private static EquipmentUnitNetworkData Bind(in LootEntry entry)
    {
        Assert.That(Catalog.TryGet(entry.LootId.Value, out LootDefinition definition), Is.True, entry.LootId.Value);
        Assert.That(entry.TryToUnitRecord(definition, Catalog, out EquipmentUnitNetworkData record, out string error), Is.True, error);
        return record;
    }

    private static string ImbueText(EquipmentImbue imbue) =>
        imbue.IsPresent ? GemImbuingRules.GetElementToken(imbue.Element) : "-";

    /// <summary>The sockets, level and imbuing a record stands for, by the kind of its template: "level|gem,-,gem|ELEMENT".</summary>
    private static string Describe(LootDefinition definition, in EquipmentUnitNetworkData record)
    {
        GemSocketSet sockets;
        int level = 0;
        EquipmentImbue imbue;
        if (definition.Category == LootCategory.Weapon)
        {
            Assert.That(record.TryResolveWeapon(definition.WeaponDefinition.NaturalScalingAttribute, Catalog,
                out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            sockets = modifiers.GemSockets;
            imbue = modifiers.Imbue;
        }
        else
        {
            Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
            Assert.That(record.TryResolve(kind, Catalog, out sockets, out level, out imbue, out string error), Is.True, error);
        }

        var parts = new List<string>();
        for (int i = 0; i < sockets.Count; i++)
        {
            sockets.TryGetSocket(i, out WeaponGemSocket socket);
            parts.Add(socket.IsOccupied ? socket.GemLootId.Value : "-");
        }

        return level + "|" + string.Join(",", parts) + "|" + ImbueText(imbue);
    }

    private static string DescribeSource(JObject modifiers)
    {
        if (modifiers == null) return "0||-";
        int level = (int?)modifiers["upgradeLevel"] ?? 0;
        var gems = modifiers["gems"] as JArray;
        string list = gems == null ? "" : string.Join(",", gems.Select(g =>
            g.Type == JTokenType.Null ? "-" : g.Type == JTokenType.String ? (string)g : (string)g["lootId"]));
        string imbue = modifiers["imbue"] is JObject block ? (string)block["element"] : "-";
        return level + "|" + list + "|" + imbue;
    }

    /// <summary>Stored gem entries (id and Origin) become the Raid shape: the catalog lootId of each installed gem.</summary>
    private static JObject ToRaidShape(JObject stored)
    {
        if (stored == null) return null;
        var raid = (JObject)stored.DeepClone();
        if (raid["gems"] is JArray gems)
            for (int i = 0; i < gems.Count; i++)
                if (gems[i] is JObject gem) gems[i] = (string)gem["lootId"];
        return raid;
    }

    private static WeaponInstanceModifiers ImbuedWeapon(EquipmentImbue imbue, int sockets = 0)
    {
        GemSocketSet set = default;
        if (sockets > 0) Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, sockets, out set, out string socketError), Is.True, socketError);
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set, imbue,
            out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
        return modifiers;
    }

    private static GemSocketSet Sockets(GemSocketPieceKind kind, int count)
    {
        Assert.That(GemSocketSet.TryCreate(kind, count, out GemSocketSet set, out string error), Is.True, error);
        return set;
    }

    private static RaidAdmissionData Data(IReadOnlyList<LootEntry> entries, params (EquipmentSlot Slot, int Entry)[] references)
    {
        RaidCode.TryParse("123456", out RaidCode code);
        var indices = new int[EquipmentSlotRules.AllSlots.Length];
        foreach (var reference in references) indices[Array.IndexOf(EquipmentSlotRules.AllSlots, reference.Slot)] = reference.Entry;
        return new RaidAdmissionData(code, new ProfileId("profile"), ReservationId, entries,
            ProgressionBalanceDefaults.InitialCharacterAttributeState, indices);
    }

    private static LootEntry[] ImbuedEntries() => new[]
    {
        new LootEntry(new LootId("arming_sword"), 1, ImbuedWeapon(FireImbue), isEquipmentUnit: true),                       // 1 set A main hand
        new LootEntry(new LootId("shield"), 1, imbue: IceImbue, pieceKind: GemSocketPieceKind.Shield),                      // 2 set A off hand
        new LootEntry(new LootId("heavy_armor_breastplate"), 1, armorUpgradeLevel: 2, imbue: ToxicImbue, pieceKind: GemSocketPieceKind.Chest), // 3
        new LootEntry(new LootId("heavy_armor_helmet"), 1, gemSockets: Sockets(GemSocketPieceKind.Helmet, 1), imbue: LightningImbue),         // 4
        new LootEntry(new LootId("RES_WITHERED_BONE"), 5)
    };

    private static RaidAdmissionData ImbuedData() =>
        Data(ImbuedEntries(), (EquipmentSlot.WeaponSetAMainHand, 1), (EquipmentSlot.WeaponSetAOffHand, 2), (EquipmentSlot.Armor, 3));

    // ---- the backend wire contract through the admission path ------------------------------------------------------------

    public static IEnumerable<TestCaseData> Entries(bool valid)
    {
        if (!File.Exists(ContractPath))
        {
            yield return new TestCaseData(null).SetName("ContractFileIsMissing");
            yield break;
        }

        foreach (JToken entry in JArray.Parse(File.ReadAllText(ContractPath)))
            // The Raid snapshot carries no inventory schema: the entries below schema 6 are only invalid because of the schema
            // gate, which the backend applies before it ever signs a ticket (an owner below schema 6 cannot hold an imbuing).
            if ((bool)entry["expected"] == valid && (int)entry["schema"] >= 6)
                yield return new TestCaseData(entry.ToString(Formatting.None)).SetName("Entry_" + (string)entry["name"]);
    }

    public static IEnumerable<TestCaseData> ValidEntries() => Entries(true);
    public static IEnumerable<TestCaseData> InvalidEntries() => Entries(false);

    [TestCaseSource(nameof(ValidEntries))]
    public void ContractTable_EveryValidPiece_ReachesTheRaidRecordWithItsImbuing_AsABackpackUnitAndAPreparedSlot(string entryJson)
    {
        Assert.That(entryJson, Is.Not.Null, "backend/tests/fixtures/imbue-wire-contract.json is missing");
        var entry = JObject.Parse(entryJson);
        string lootId = (string)entry["lootId"];
        var stored = (JObject)entry["inventory"]["stash"][0]["instance"]?["modifiers"];
        string raid = ToRaidShape(stored)?.ToString(Formatting.None);
        Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
        string expected = DescribeSource(stored);

        // As a backpack unit, with a plain sword prepared.
        Assert.That(Admit(Item(lootId, raid), "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission), Is.True, (string)entry["name"]);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out _, out string error), Is.True, error);
        Assert.That(backpack.Length, Is.EqualTo(1));
        Assert.That(Describe(definition, Bind(backpack[0])), Is.EqualTo(expected), (string)entry["name"]);

        // As a prepared slot, when the template can sit in one.
        EquipmentSlot? slot = definition.Category switch
        {
            LootCategory.Weapon => EquipmentSlot.WeaponSetBMainHand,
            LootCategory.Shield => EquipmentSlot.WeaponSetAOffHand,
            LootCategory.Helmet => EquipmentSlot.Helmet,
            LootCategory.Armor => EquipmentSlot.Armor,
            LootCategory.Gloves => EquipmentSlot.Gloves,
            LootCategory.Boots => EquipmentSlot.Boots,
            LootCategory.Necklace => EquipmentSlot.Necklace,
            _ => null
        };
        if (!slot.HasValue) return;
        string key = slot.Value switch
        {
            EquipmentSlot.WeaponSetBMainHand => "weaponSlot2", EquipmentSlot.WeaponSetAOffHand => "offHand1",
            EquipmentSlot.Helmet => "helmet", EquipmentSlot.Armor => "armor", EquipmentSlot.Gloves => "gloves", EquipmentSlot.Necklace => "necklace", _ => "boots"
        };
        Assert.That(Admit("", "\"weaponSlot1\":\"arming_sword\"," + Slot(key, lootId, raid), out admission), Is.True, (string)entry["name"]);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out backpack, out _, out error), Is.True, error);
        LootEntry prepared = admission.ReservedLoadout[admission.GetEntryIndexPlusOne(slot.Value) - 1];
        Assert.That(Describe(definition, Bind(prepared)), Is.EqualTo(expected), (string)entry["name"]);
    }

    [TestCaseSource(nameof(InvalidEntries))]
    public void ContractTable_EveryInvalidPiece_IsRejectedOnTheAdmissionPath_ABackpackUnitOrAPreparedSlot(string entryJson)
    {
        Assert.That(entryJson, Is.Not.Null, "backend/tests/fixtures/imbue-wire-contract.json is missing");
        var entry = JObject.Parse(entryJson);
        string lootId = (string)entry["lootId"];
        var stored = (JObject)entry["inventory"]["stash"][0]["instance"]?["modifiers"];
        string raid = ToRaidShape(stored)?.ToString(Formatting.None);

        bool asUnit = Admit(Item(lootId, raid), "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission) &&
            admission.TryProjectLoadout(Catalog, 30, out _, out _, out _);

        Assert.That(asUnit, Is.False, (string)entry["name"] + ": " + raid);

        // A prepared slot is no way around it: the slot of the piece, or a hand for a weapon.
        Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
        string key = definition.Category switch
        {
            LootCategory.Weapon => "weaponSlot2", LootCategory.Shield => "offHand1", LootCategory.Helmet => "helmet",
            LootCategory.Armor => "armor", LootCategory.Gloves => "gloves", LootCategory.Necklace => "necklace", _ => "boots"
        };
        bool asSlot = Admit("", "\"weaponSlot1\":\"arming_sword\"," + Slot(key, lootId, raid), out admission) &&
            admission.TryProjectLoadout(Catalog, 30, out _, out _, out _);
        Assert.That(asSlot, Is.False, (string)entry["name"] + " as a prepared slot: " + raid);
    }

    [Test]
    public void AnImbuingOnATrainingWeapon_IsRejectedAtAdmissionWithAClearError()
    {
        foreach (string lootId in new[] { "training_short_sword", "training_dagger", "training_wand" })
        {
            Assert.That(Admit(Item(lootId, "{\"gemSocketCount\":0,\"gems\":[],\"imbue\":{\"element\":\"FIRE\"}}"),
                "\"weaponSlot1\":\"arming_sword\"", out _), Is.False, lootId);

            // The same weapon, imbued, in a token that was assembled outside the ticket path.
            var entries = new[] { new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true),
                new LootEntry(new LootId(lootId), 1, ImbuedWeapon(FireImbue), isEquipmentUnit: true) };
            Assert.That(RaidAdmissionDataCodec.TryEncode(Data(entries, (EquipmentSlot.WeaponSetAMainHand, 1)), out byte[] token), Is.True, lootId);
            Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out RaidAdmissionData decoded), Is.True, lootId);
            Assert.That(decoded.TryProjectLoadout(Catalog, 30, out _, out _, out string error), Is.False, lootId);
            Assert.That(error, Does.Contain("imbuing"), lootId);
        }
    }

    [Test]
    public void AnImbuedWeapon_IsAdmitted_PhysicalOrMagic_S6()
    {
        Assert.That(Admit(Item("arming_sword", "{\"gemSocketCount\":0,\"gems\":[],\"imbue\":{\"element\":\"FIRE\"}}") + "," +
            Item("magic_wand", "{\"gemSocketCount\":0,\"gems\":[],\"imbue\":{\"element\":\"ICE\"}}") + "," +
            Item("magic_staff", "{\"gemSocketCount\":0,\"gems\":[]}"), "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission), Is.True);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out _, out string error), Is.True, error);
        Assert.That(Bind(backpack.Single(e => e.LootId.Value == "arming_sword")).Imbue, Is.EqualTo(FireImbue));
        Assert.That(Bind(backpack.Single(e => e.LootId.Value == "magic_wand")).Imbue, Is.EqualTo(IceImbue), "A magic weapon carries its imbuing too.");
        Assert.That(Bind(backpack.Single(e => e.LootId.Value == "magic_staff")).HasImbue, Is.False);
    }

    // ---- the admission token: version 14 only when a unit needs it -----------------------------------------------------------

    [Test]
    public void Version14_IsWrittenWhenAUnitCarriesAnImbuing_AndRoundTripsEveryKind()
    {
        RaidAdmissionData data = ImbuedData();

        Assert.That(RaidAdmissionDataCodec.TryEncode(data, out byte[] token), Is.True);
        Assert.That(token[0], Is.EqualTo(14));
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, out RaidAdmissionData decoded), Is.True);
        Assert.That(decoded.ReservedLoadout.Count, Is.EqualTo(data.ReservedLoadout.Count));
        for (int i = 0; i < data.ReservedLoadout.Count; i++)
        {
            Assert.That(decoded.ReservedLoadout[i].Imbue, Is.EqualTo(data.ReservedLoadout[i].Imbue), data.ReservedLoadout[i].LootId.Value);
            Assert.That(Bind(decoded.ReservedLoadout[i]), Is.EqualTo(Bind(data.ReservedLoadout[i])), data.ReservedLoadout[i].LootId.Value);
        }

        // The shield and the armor piece without sockets keep the wire shape they came in.
        Assert.That(decoded.ReservedLoadout[1], Is.EqualTo(data.ReservedLoadout[1]));
        Assert.That(decoded.ReservedLoadout[2], Is.EqualTo(data.ReservedLoadout[2]));
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out RaidAdmissionData bound), Is.True);
        Assert.That(bound.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out LootEntry[] equipment, out string error), Is.True, error);
        Assert.That(equipment.Length, Is.EqualTo(3));
        Assert.That(backpack.Length, Is.EqualTo(2));
        Assert.That(Bind(equipment.Single(e => e.LootId.Value == "shield")).Imbue, Is.EqualTo(IceImbue));
        Assert.That(Bind(equipment.Single(e => e.LootId.Value == "heavy_armor_breastplate")).Word1, Is.EqualTo(0x02000000 | 0x64000000), "Armor level 2, imbued flag (bit 26) and Toxic (index 3 in bits 29-30).");
        Assert.That(Bind(backpack.Single(e => e.LootId.Value == "heavy_armor_helmet")).Imbue, Is.EqualTo(LightningImbue));
    }

    [Test]
    public void Version14_IsWrittenForAWeaponImbuingAlone()
    {
        var entries = new[] { new LootEntry(new LootId("arming_sword"), 1, ImbuedWeapon(ToxicImbue, sockets: 3), isEquipmentUnit: true) };

        Assert.That(RaidAdmissionDataCodec.TryEncode(Data(entries, (EquipmentSlot.WeaponSetAMainHand, 1)), out byte[] token), Is.True);
        Assert.That(token[0], Is.EqualTo(14));
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, out RaidAdmissionData decoded), Is.True);
        Assert.That(decoded.ReservedLoadout[0].Modifiers.Value.Imbue, Is.EqualTo(ToxicImbue));
        Assert.That(decoded.ReservedLoadout[0].Modifiers.Value.GemSocketCount, Is.EqualTo(3));
    }

    [Test]
    public void VersionsElevenToThirteen_KeepTheirVersionAndCarryNoImbueKey_ForUnitsWithoutAnImbuing()
    {
        // Version 11: no unit flag at all.
        var canonical = Data(new[] { new LootEntry(new LootId("arming_sword"), 1), new LootEntry(new LootId("RES_WITHERED_BONE"), 2) },
            (EquipmentSlot.WeaponSetAMainHand, 1));
        // Version 12: a unit with weapon modifiers of two sockets.
        var instance = Data(new[] { new LootEntry(new LootId("arming_sword"), 1, ImbuedWeaponWithoutImbue(2), isEquipmentUnit: true) },
            (EquipmentSlot.WeaponSetAMainHand, 1));
        // Version 13: a socketed helmet and a leveled armor piece.
        var record = Data(new[]
        {
            new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true),
            new LootEntry(new LootId("heavy_armor_helmet"), 1, gemSockets: Sockets(GemSocketPieceKind.Helmet, 1)),
            new LootEntry(new LootId("heavy_armor_breastplate"), 1, armorUpgradeLevel: 3)
        }, (EquipmentSlot.WeaponSetAMainHand, 1));

        foreach (var (data, version) in new[] { (canonical, 11), (instance, 12), (record, 13) })
        {
            Assert.That(RaidAdmissionDataCodec.TryEncode(data, out byte[] token), Is.True, $"version {version}");
            Assert.That(token[0], Is.EqualTo(version));
            Assert.That(Encoding.UTF8.GetString(token), Does.Not.Contain("imbue"), $"version {version} carries no imbue key");
            Assert.That(RaidAdmissionDataCodec.TryDecode(token, out RaidAdmissionData decoded), Is.True, $"version {version}");
            Assert.That(decoded.ReservedLoadout.Select(e => e.HasImbue), Has.All.False);
            Assert.That(decoded.ReservedLoadout.Count, Is.EqualTo(data.ReservedLoadout.Count));
        }
    }

    private static WeaponInstanceModifiers ImbuedWeaponWithoutImbue(int sockets)
    {
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, Sockets(GemSocketPieceKind.Weapon, sockets),
            out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
        return modifiers;
    }

    [Test]
    public void AHostThatDoesNotKnowTheImbuing_RejectsAVersion14TokenInsteadOfDroppingTheKey()
    {
        Assert.That(RaidAdmissionDataCodec.TryEncode(ImbuedData(), out byte[] token), Is.True);

        foreach (byte older in new byte[] { 12, 13 })
        {
            byte[] relabelled = (byte[])token.Clone();
            relabelled[0] = older;
            Assert.That(RaidAdmissionDataCodec.TryDecode(relabelled, out _), Is.False, $"as version {older}");
        }

        // A version that nobody knows yet is rejected too.
        byte[] future = (byte[])token.Clone();
        future[0] = 15;
        Assert.That(RaidAdmissionDataCodec.TryDecode(future, out _), Is.False);
    }

    [Test]
    public void AVersion13TokenThatCarriesAnImbueKey_IsRejected_TheKeyIsOnlyReadInVersion14()
    {
        Assert.That(RaidAdmissionDataCodec.TryEncode(ImbuedData(), out byte[] token), Is.True);
        token[0] = 13;

        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out _), Is.False);
    }

    [Test]
    public void AnInvalidElementOrALevelInAToken_IsRejectedOnDecode()
    {
        var entries = new[]
        {
            new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true),
            new LootEntry(new LootId("shield"), 1, imbue: IceImbue, pieceKind: GemSocketPieceKind.Shield)
        };
        Assert.That(RaidAdmissionDataCodec.TryEncode(Data(entries, (EquipmentSlot.WeaponSetAMainHand, 1)), out byte[] token), Is.True);
        Encoding latin = Encoding.GetEncoding("ISO-8859-1");
        string text = latin.GetString(token);
        Assert.That(text, Does.Contain("{\"element\":\"ICE\"}"), "The imbuing travels as an element alone.");
        Assert.That(text, Does.Not.Contain("\"level\""));

        // A token of the former build still carries the level: refused, never read with the level dropped.
        Assert.That(RaidAdmissionDataCodec.TryDecode(latin.GetBytes(text.Replace("{\"element\":\"ICE\"}", "{\"element\":\"ICE\",\"level\":2}")), Catalog, out _), Is.False, "level 2");
        Assert.That(RaidAdmissionDataCodec.TryDecode(latin.GetBytes(text.Replace("{\"element\":\"ICE\"}", "{\"element\":\"ICE\",\"level\":0}")), Catalog, out _), Is.False, "level 0");
        Assert.That(RaidAdmissionDataCodec.TryDecode(latin.GetBytes(text.Replace("\"ICE\"", "\"ICX\"")), Catalog, out _), Is.False, "element ICX");
        Assert.That(RaidAdmissionDataCodec.TryDecode(latin.GetBytes(text.Replace("\"ICE\"", "\"ice\"")), Catalog, out _), Is.False, "lowercase element");
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out _), Is.True, "the untouched token still decodes");
    }

    [Test]
    public void AnInvalidImbuingValue_NeverEntersAToken_NorAValidAdmission()
    {
        foreach (var invalid in new[] { new EquipmentImbue((ImbueElement)99), new EquipmentImbue((ImbueElement)21 + 40) })
        {
            var entry = new LootEntry(new LootId("shield"), 1, imbue: invalid, pieceKind: GemSocketPieceKind.Shield);

            Assert.That(entry.IsValid, Is.False, invalid.ToString());
            Assert.That(RaidAdmissionDataCodec.TryEncode(Data(new[] { new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true), entry },
                (EquipmentSlot.WeaponSetAMainHand, 1)), out _), Is.False, invalid.ToString());
        }
    }

    [Test]
    public void ABoundShapeIsRejected_AShieldShapeOnArmorAndAnArmorShapeOnAShield()
    {
        var shieldShapeOnArmor = new LootEntry(new LootId("heavy_armor_helmet"), 1, imbue: FireImbue, pieceKind: GemSocketPieceKind.Shield);
        var armorShapeOnShield = new LootEntry(new LootId("shield"), 1, imbue: FireImbue, pieceKind: GemSocketPieceKind.Chest);
        var unspecified = new LootEntry(new LootId("shield"), 1, imbue: FireImbue);

        foreach (LootEntry entry in new[] { shieldShapeOnArmor, armorShapeOnShield })
        {
            Assert.That(Catalog.TryGet(entry.LootId.Value, out LootDefinition definition), Is.True);
            Assert.That(entry.TryToUnitRecord(definition, Catalog, out EquipmentUnitNetworkData record, out string error), Is.False, entry.LootId.Value);
            Assert.That(error, Does.Contain("shape"));
            Assert.That(record.IsEmpty, Is.True);
        }

        Assert.That(Bind(unspecified).Imbue, Is.EqualTo(FireImbue), "An entry built without a shape binds to its template.");
    }

    // ---- the reservation aggregate ---------------------------------------------------------------------------------------------

    [Test]
    public void TheReservationAggregate_CarriesTheImbuingOfEveryKind_AndNeverMergesUnitsThatDifferOnlyInIt()
    {
        string piece = new string('a', 23);
        var items = new List<StashItem>
        {
            new StashItem(new LootId("arming_sword"), 1, 0, new EquipmentInstance(piece + "1", ImbuedWeapon(FireImbue, 2))),
            new StashItem(new LootId("arming_sword"), 1, 1, new EquipmentInstance(piece + "2", ImbuedWeapon(IceImbue, 2))),
            new StashItem(new LootId("arming_sword"), 1, 2, new EquipmentInstance(piece + "3", ImbuedWeaponWithoutImbue(2))),
            new StashItem(new LootId("shield"), 1, 3, new EquipmentInstance(piece + "4", null, 0, default, FireImbue, GemSocketPieceKind.Shield)),
            new StashItem(new LootId("shield"), 1, 4, new EquipmentInstance(piece + "5", null, 0, default, IceImbue, GemSocketPieceKind.Shield)),
            new StashItem(new LootId("shield"), 1, 5, new EquipmentInstance(piece + "6")),
            new StashItem(new LootId("heavy_armor_breastplate"), 1, 6, new EquipmentInstance(piece + "7", null, 2, default, ToxicImbue, GemSocketPieceKind.Chest)),
            new StashItem(new LootId("heavy_armor_helmet"), 1, 7, new EquipmentInstance(piece + "8", null, 0, Sockets(GemSocketPieceKind.Helmet, 1), LightningImbue)),
            new StashItem(new LootId("RES_WITHERED_BONE"), 3, 8),
            new StashItem(new LootId("RES_WITHERED_BONE"), 2, 9)
        };

        Assert.That(ProfileInventoryRules.TryAggregate(items, out List<LootEntry> entries), Is.True);

        Assert.That(entries.Count, Is.EqualTo(9), "Nine units and the folded bone stack.");
        Assert.That(entries.Select(e => ImbueText(e.Imbue)), Is.EqualTo(new[]
            { "FIRE", "ICE", "-", "FIRE", "ICE", "-", "TOXIC", "LIGHTNING", "-" }));
        Assert.That(entries[3].PieceShape, Is.EqualTo(GemSocketPieceKind.Shield));
        Assert.That(entries[6].PieceShape, Is.EqualTo(GemSocketPieceKind.Chest));
        Assert.That(entries[6].ArmorUpgradeLevel, Is.EqualTo(2));
        Assert.That(entries[7].GemSockets.Count, Is.EqualTo(1));
        Assert.That(entries[0], Is.Not.EqualTo(entries[1]), "Two weapons that differ only in imbuing are different units.");
        Assert.That(entries[3], Is.Not.EqualTo(entries[4]));
        Assert.That(entries[0], Is.Not.EqualTo(entries[2]));
        Assert.That(entries[3], Is.Not.EqualTo(entries[5]));
        Assert.That(entries.Take(8).All(e => e.IsEquipmentUnit && e.Amount == 1), Is.True);
        Assert.That(entries.All(e => e.IsValid), Is.True);
        foreach (LootEntry entry in entries.Take(8))
            Assert.That(Bind(entry).IsEmpty, Is.EqualTo(!entry.CarriesUnitData), entry.LootId.Value);
    }

    [Test]
    public void AnImbuedPreparedPiece_BecomesItsOwnUnitEntryWithItsImbuing()
    {
        var instance = new EquipmentInstance(null, null, 0, default, IceImbue, GemSocketPieceKind.Shield);
        PreparedEquipmentLoadout prepared = default;
        prepared = prepared.With(EquipmentSlot.WeaponSetAMainHand, new LootId("arming_sword"), new EquipmentInstance(null, ImbuedWeapon(FireImbue)));
        prepared = prepared.With(EquipmentSlot.WeaponSetAOffHand, new LootId("shield"), instance);
        var entries = new List<LootEntry>();

        Assert.That(RaidAdmissionData.TryAppendPreparedEquipment(entries, prepared, out int[] indices), Is.True);

        Assert.That(entries.Count, Is.EqualTo(2));
        Assert.That(entries[0].Imbue, Is.EqualTo(FireImbue));
        Assert.That(entries[1].Imbue, Is.EqualTo(IceImbue));
        Assert.That(entries[1].PieceShape, Is.EqualTo(GemSocketPieceKind.Shield));
        Assert.That(indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAOffHand)], Is.EqualTo(2));
    }

    [Test]
    public void TheProjectionToBackpackAndEquipment_KeepsTheImbuingOfEachUnit()
    {
        Assert.That(ImbuedData().TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out LootEntry[] equipment, out string error), Is.True, error);

        Assert.That(equipment.Select(e => ImbueText(e.Imbue)), Is.EquivalentTo(new[] { "FIRE", "ICE", "TOXIC" }));
        Assert.That(backpack.Where(e => e.IsEquipmentUnit).Select(e => ImbueText(e.Imbue)), Is.EqualTo(new[] { "LIGHTNING" }));
        Assert.That(equipment.Single(e => e.LootId.Value == "shield").PieceShape, Is.EqualTo(GemSocketPieceKind.Shield));
    }

    // ---- the ticket builder and decoder --------------------------------------------------------------------------------------

    [Test]
    public void ATicketBuiltWithImbuedItemsAndImbuedPreparedPieces_DecodesToTheSameUnits()
    {
        RaidCode.TryParse("123456", out RaidCode code);
        PreparedEquipmentLoadout prepared = default;
        prepared = prepared.With(EquipmentSlot.WeaponSetAMainHand, new LootId("arming_sword"), new EquipmentInstance(null, ImbuedWeapon(FireImbue, 2)));
        prepared = prepared.With(EquipmentSlot.WeaponSetAOffHand, new LootId("shield"),
            new EquipmentInstance(null, null, 0, default, IceImbue, GemSocketPieceKind.Shield));
        prepared = prepared.With(EquipmentSlot.Armor, new LootId("heavy_armor_breastplate"),
            new EquipmentInstance(null, null, 1, default, ToxicImbue, GemSocketPieceKind.Chest));
        var items = new[]
        {
            new LootEntry(new LootId("heavy_armor_helmet"), 1, imbue: LightningImbue, pieceKind: GemSocketPieceKind.Helmet),
            new LootEntry(new LootId("shield"), 1, imbue: FireImbue, pieceKind: GemSocketPieceKind.Shield)
        };

        string raw = AuthoritativeRaidAdmissionTicketCodec.CreateTestTicket(new ProfileId("profile"), code, ReservationId, 1, 0,
            ProgressionBalanceDefaults.InitialCharacterAttributeState, default, items, prepared);

        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(raw, out AuthoritativeRaidAdmissionTicket ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out RaidAdmissionData admission, default, Catalog), Is.True);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out LootEntry[] equipment, out string error), Is.True, error);
        Assert.That(equipment.Select(e => ImbueText(e.Imbue)), Is.EquivalentTo(new[] { "FIRE", "ICE", "TOXIC" }));
        Assert.That(backpack.Select(e => ImbueText(e.Imbue)), Is.EquivalentTo(new[] { "LIGHTNING", "FIRE" }));
        Assert.That(Bind(equipment.Single(e => e.LootId.Value == "arming_sword")).TryResolveWeapon(CharacterAttribute.Strength, Catalog,
            out WeaponInstanceModifiers weapon, out error), Is.True, error);
        Assert.That(weapon.GemSocketCount, Is.EqualTo(2));
        Assert.That(weapon.Imbue, Is.EqualTo(FireImbue));
        Assert.That(ticket.PreparedEquipment.GetInstance(EquipmentSlot.WeaponSetAOffHand).Imbue, Is.EqualTo(IceImbue));
    }

    [Test]
    public void ATicketBuiltWithASocketlessImbuedNecklace_WritesTheImbueOnlyShape_AndDecodesToTheSameUnit()
    {
        // US-95 T7: a necklace has no upgrade level, so without sockets its imbuing travels as { imbue } alone, like a shield's.
        RaidCode.TryParse("123456", out RaidCode code);
        PreparedEquipmentLoadout prepared = default;
        prepared = prepared.With(EquipmentSlot.WeaponSetAMainHand, new LootId("arming_sword"), new EquipmentInstance(null, ImbuedWeapon(FireImbue, 2)));
        prepared = prepared.With(EquipmentSlot.Necklace, new LootId("vitality_necklace"),
            new EquipmentInstance(null, null, 0, default, IceImbue, GemSocketPieceKind.Necklace));

        string raw = AuthoritativeRaidAdmissionTicketCodec.CreateTestTicket(new ProfileId("profile"), code, ReservationId, 1, 0,
            ProgressionBalanceDefaults.InitialCharacterAttributeState, default, new LootEntry[0], prepared);

        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(raw, out AuthoritativeRaidAdmissionTicket ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out RaidAdmissionData admission, default, Catalog), Is.True);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out _, out LootEntry[] equipment, out string error), Is.True, error);
        LootEntry necklace = equipment.Single(e => e.LootId.Value == "vitality_necklace");
        Assert.That(necklace.Imbue, Is.EqualTo(IceImbue));
        Assert.That(necklace.ArmorUpgradeLevel, Is.Zero);
        Assert.That(ticket.PreparedEquipment.GetInstance(EquipmentSlot.Necklace).Imbue, Is.EqualTo(IceImbue));
    }

    // ---- the equipped-versus-admitted match ------------------------------------------------------------------------------------

    private sealed class Spawned
    {
        public RaidAdmissionData Admitted;
        public List<LootEntry> Combined;
        public List<ExpeditionEquipmentUnit> Units = new();
        public LootEntry?[] Slots = new LootEntry?[EquipmentSlotRules.AllSlots.Length];
        public EquipmentUnitNetworkData[] SlotRecords = new EquipmentUnitNetworkData[EquipmentSlotRules.AllSlots.Length];

        public bool Matches() => RaidAdmissionLoadoutMatcher.Matches(Admitted, Combined, Units, Slots, SlotRecords,
            Admitted.ActiveWeaponSet, Catalog);
    }

    /// <summary>What a faithful spawn of the admission leaves in the Raid state: backpack units, slot records and the totals.</summary>
    private static Spawned FaithfulSpawn(RaidAdmissionData admission)
    {
        var spawned = new Spawned { Admitted = admission };
        var totals = new List<StashItem>();
        for (int index = 0; index < admission.ReservedLoadout.Count; index++)
        {
            LootEntry entry = admission.ReservedLoadout[index];
            totals.Add(new StashItem(entry.LootId, entry.Amount, index));
            if (!EquipmentInstance.IsEquipment(Catalog.TryGet(entry.LootId.Value, out LootDefinition definition) ? definition : null)) continue;
            EquipmentUnitNetworkData record = Bind(entry);
            spawned.Units.Add(new ExpeditionEquipmentUnit(entry.LootId, RaidLootOrigin.Dungeon, record));
            for (int slot = 0; slot < EquipmentSlotRules.AllSlots.Length; slot++)
                if (admission.EntryIndicesPlusOne[slot] == index + 1)
                {
                    spawned.Slots[slot] = new LootEntry(entry.LootId, 1);
                    spawned.SlotRecords[slot] = record;
                }
        }

        Assert.That(ProfileInventoryRules.TryAggregate(totals, out spawned.Combined), Is.True);
        return spawned;
    }

    [Test]
    public void TheMatcher_AcceptsAFaithfulSpawnOfImbuedUnits()
    {
        Assert.That(FaithfulSpawn(ImbuedData()).Matches(), Is.True);
    }

    [Test]
    public void TheMatcher_RejectsASpawnWhoseSlotLostOrChangedItsImbuing()
    {
        int main = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand);
        int off = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAOffHand);
        int armor = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Armor);
        RaidAdmissionData admission = ImbuedData();

        Spawned lost = FaithfulSpawn(admission);
        lost.SlotRecords[off] = default;
        Assert.That(lost.Matches(), Is.False, "the shield slot lost its imbuing");

        Spawned changedElement = FaithfulSpawn(admission);
        changedElement.SlotRecords[main] = EquipmentUnitNetworkData.FromWords(changedElement.SlotRecords[main].Word0,
            (changedElement.SlotRecords[main].Word1 & ~(3 << 29)) | (1 << 29));
        Assert.That(changedElement.Matches(), Is.False, "Fire became Ice");

        Spawned unflagged = FaithfulSpawn(admission);
        unflagged.SlotRecords[armor] = EquipmentUnitNetworkData.FromWords(unflagged.SlotRecords[armor].Word0,
            unflagged.SlotRecords[armor].Word1 & ~(1 << 26));
        Assert.That(unflagged.Matches(), Is.False, "the imbued flag was cleared and only the element bits were left");
    }

    [Test]
    public void TheMatcher_RejectsASpawnWhoseBackpackUnitLostItsImbuing_OrWhoseUnitsWereSwapped()
    {
        RaidAdmissionData admission = ImbuedData();

        Spawned plainHelmet = FaithfulSpawn(admission);
        int helmet = plainHelmet.Units.FindIndex(u => u.LootId.Value == "heavy_armor_helmet");
        EquipmentUnitNetworkData withoutImbue = EquipmentUnitNetworkData.FromWords(plainHelmet.Units[helmet].Record.Word0, 0);
        plainHelmet.Units[helmet] = new ExpeditionEquipmentUnit(plainHelmet.Units[helmet].LootId, RaidLootOrigin.Dungeon, withoutImbue);
        Assert.That(plainHelmet.Matches(), Is.False);

        // Two units of one template that differ only in imbuing: the multiset of records must be the admitted one.
        var entries = new[]
        {
            new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true),
            new LootEntry(new LootId("shield"), 1, imbue: FireImbue, pieceKind: GemSocketPieceKind.Shield),
            new LootEntry(new LootId("shield"), 1, imbue: IceImbue, pieceKind: GemSocketPieceKind.Shield)
        };
        Spawned swapped = FaithfulSpawn(Data(entries, (EquipmentSlot.WeaponSetAMainHand, 1)));
        Assert.That(swapped.Matches(), Is.True);
        swapped.Units[2] = new ExpeditionEquipmentUnit(swapped.Units[2].LootId, RaidLootOrigin.Dungeon, swapped.Units[1].Record);
        Assert.That(swapped.Matches(), Is.False, "two Fire shields are not one Fire shield and one Ice shield");
    }

    [Test]
    public void TheMatcher_RejectsAPlainSpawnOfAnImbuedAdmission_AndAnImbuedSpawnOfAPlainOne()
    {
        var imbued = new[]
        {
            new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true),
            new LootEntry(new LootId("shield"), 1, imbue: FireImbue, pieceKind: GemSocketPieceKind.Shield)
        };
        var plain = new[]
        {
            new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true),
            new LootEntry(new LootId("shield"), 1, isEquipmentUnit: true)
        };
        Spawned plainSpawn = FaithfulSpawn(Data(plain, (EquipmentSlot.WeaponSetAMainHand, 1)));
        Spawned imbuedSpawn = FaithfulSpawn(Data(imbued, (EquipmentSlot.WeaponSetAMainHand, 1)));

        plainSpawn.Admitted = Data(imbued, (EquipmentSlot.WeaponSetAMainHand, 1));
        imbuedSpawn.Admitted = Data(plain, (EquipmentSlot.WeaponSetAMainHand, 1));

        Assert.That(plainSpawn.Matches(), Is.False);
        Assert.That(imbuedSpawn.Matches(), Is.False);
    }

    // ---- other admission rules still hold -------------------------------------------------------------------------------------

    [Test]
    public void ADuplicateOfAnImbuedUnit_IsStillAnotherUnit_NotAStack()
    {
        var entries = new[]
        {
            new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true),
            new LootEntry(new LootId("shield"), 1, imbue: FireImbue, pieceKind: GemSocketPieceKind.Shield),
            new LootEntry(new LootId("shield"), 1, imbue: FireImbue, pieceKind: GemSocketPieceKind.Shield)
        };
        RaidAdmissionData data = Data(entries, (EquipmentSlot.WeaponSetAMainHand, 1));

        Assert.That(data.IsValid, Is.True);
        Assert.That(RaidAdmissionDataCodec.TryEncode(data, out byte[] token), Is.True);
        Assert.That(token[0], Is.EqualTo(14));
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out RaidAdmissionData decoded), Is.True);
        Assert.That(decoded.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out _, out string error), Is.True, error);
        Assert.That(backpack.Count(e => e.LootId.Value == "shield"), Is.EqualTo(2));
    }

    [Test]
    public void TheWorstCaseLoadout_OfThirtyEightFullySocketedAndImbuedUnits_FitsTheTicketAndTheTokenBounds()
    {
        const string gem = "GEM_MAGIC_PROTECTION_PERFECT";
        const string imbue = ",\"imbue\":{\"element\":\"TOXIC\"}";
        string weapon = "{\"primary\":{\"attribute\":\"strength\",\"grade\":\"S\"},\"secondary\":{\"attribute\":\"intelligence\",\"grade\":\"S\"}," +
            "\"gemSocketCount\":4,\"gems\":[\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\"]" + imbue + "}";
        string chest = "{\"upgradeLevel\":3,\"gemSocketCount\":5,\"gems\":[\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\"]" + imbue + "}";
        string shield = "{\"gemSocketCount\":4,\"gems\":[\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\"]" + imbue + "}";
        string helmet = "{\"upgradeLevel\":3,\"gemSocketCount\":1,\"gems\":[\"" + gem + "\"]" + imbue + "}";
        string gloves = "{\"upgradeLevel\":3,\"gemSocketCount\":2,\"gems\":[\"" + gem + "\",\"" + gem + "\"]" + imbue + "}";
        var items = Enumerable.Range(0, 30).Select(i => i % 2 == 0 ? Item("arming_sword", weapon) : Item("heavy_armor_breastplate", chest));
        string prepared = Slot("weaponSlot1", "arming_sword", weapon) + "," + Slot("weaponSlot2", "arming_sword", weapon) + "," +
            Slot("offHand1", "shield", shield) + "," + Slot("offHand2", "shield", shield) + "," +
            Slot("armor", "heavy_armor_breastplate", chest) + "," + Slot("helmet", "heavy_armor_helmet", helmet) + "," +
            Slot("gloves", "light_armor_gloves", gloves) + "," + Slot("boots", "army_ranger_trousers", gloves);
        string raw = RawTicket(string.Join(",", items), prepared);

        int ticketBytes = Encoding.UTF8.GetByteCount(raw);
        TestContext.WriteLine($"Worst-case imbued ticket: {ticketBytes} bytes of {RaidAdmissionPayloadChunking.MaxPayloadBytes}.");
        Assert.That(ticketBytes, Is.LessThanOrEqualTo(RaidAdmissionPayloadChunking.MaxPayloadBytes));
        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(raw, out var ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out RaidAdmissionData admission, default, Catalog), Is.True);
        Assert.That(admission.ReservedLoadout.Count, Is.EqualTo(38));
        Assert.That(admission.ReservedLoadout.All(e => e.HasImbue), Is.True);

        Assert.That(RaidAdmissionDataCodec.TryEncode(admission, out byte[] token), Is.True);
        TestContext.WriteLine($"Worst-case imbued token: {token.Length} bytes of {RaidLoadoutRules.MaximumTokenBytes}.");
        Assert.That(token[0], Is.EqualTo(14));
        Assert.That(token.Length, Is.LessThanOrEqualTo(RaidLoadoutRules.MaximumTokenBytes));
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out RaidAdmissionData roundTrip), Is.True);
        for (int i = 0; i < admission.ReservedLoadout.Count; i++)
            Assert.That(Bind(roundTrip.ReservedLoadout[i]), Is.EqualTo(Bind(admission.ReservedLoadout[i])));
    }
}
#endif
