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
/// TASK-344 T6a-4 (S7, S8, S10, S13): Raid admission carries every socket of every piece and the armor level, equipment is
/// never an amount, and whatever cannot be represented is rejected. The shared wire-contract table published by the backend
/// (<c>backend/tests/fixtures/socket-wire-contract.json</c>) is projected through the production admission path: ticket decode,
/// ticket to admission data, loadout projection and the first catalog-aware bind to the Raid record.
/// </summary>
public sealed class RaidAdmissionSocketTransportTests
{
    private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private static string ContractPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "tests", "fixtures", "socket-wire-contract.json"));

    private const string Attributes = "\"characterAttributes\":{\"vitality\":5,\"resistance\":5,\"strength\":5,\"dexterity\":5,\"intelligence\":5,\"luck\":5,\"availablePoints\":0},\"preparedAbilities\":{}";

    private static string RawTicket(string items, string prepared)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string json = "{\"characterId\":\"profile\",\"raidCode\":\"123456\",\"reservationId\":\"0123456789abcdef0123456789abcdef\"," +
            "\"issuedAt\":" + now + ",\"expiresAt\":" + (now + 600) + ",\"snapshot\":{\"level\":1,\"experience\":0," + Attributes +
            ",\"items\":[" + items + "],\"preparedEquipment\":{" + prepared + "}}}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + new string('0', 64);
    }

    private static string Item(string lootId, string modifiers) =>
        "{\"lootId\":\"" + lootId + "\",\"amount\":1" + (modifiers != null ? ",\"modifiers\":" + modifiers : "") + "}";

    private static string Slot(string key, string lootId, string modifiers) =>
        "\"" + key + "\":{\"lootId\":\"" + lootId + "\"" + (modifiers != null ? ",\"modifiers\":" + modifiers : "") + "}";

    private static string Gems(int count, string gem = "GEM_FORTITUDE_FRAGMENT") =>
        "[" + string.Join(",", Enumerable.Range(0, count).Select(i => i % 2 == 0 ? "\"" + gem + "\"" : "null")) + "]";

    private static string Block(int count, int? level = null, string gem = "GEM_FORTITUDE_FRAGMENT") =>
        "{" + (level.HasValue ? "\"upgradeLevel\":" + level + "," : "") + "\"gemSocketCount\":" + count + ",\"gems\":" + Gems(count, gem) + "}";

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

    /// <summary>The sockets and level a record stands for, by the kind of its template, as "level|gem,gem,-,gem".</summary>
    private static string Describe(LootDefinition definition, in EquipmentUnitNetworkData record)
    {
        var parts = new List<string>();
        GemSocketSet sockets;
        int level = 0;
        if (definition.Category == LootCategory.Weapon)
        {
            Assert.That(record.TryResolveWeapon(definition.WeaponDefinition.NaturalScalingAttribute, Catalog,
                out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            sockets = modifiers.GemSockets;
        }
        else
        {
            Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
            Assert.That(record.TryResolve(kind, Catalog, out sockets, out level, out string error), Is.True, error);
        }

        for (int i = 0; i < sockets.Count; i++)
        {
            sockets.TryGetSocket(i, out WeaponGemSocket socket);
            parts.Add(socket.IsOccupied ? socket.GemLootId.Value : "-");
        }

        return level + "|" + string.Join(",", parts);
    }

    private static string DescribeSource(JObject modifiers)
    {
        if (modifiers == null) return "0|";
        int level = (int?)modifiers["upgradeLevel"] ?? 0;
        var gems = modifiers["gems"] as JArray;
        string list = gems == null ? "" : string.Join(",", gems.Select(g =>
            g.Type == JTokenType.Null ? "-" : g.Type == JTokenType.String ? (string)g : (string)g["lootId"]));
        return level + "|" + list;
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

    public static IEnumerable<TestCaseData> Entries(bool valid)
    {
        if (!File.Exists(ContractPath))
        {
            yield return new TestCaseData(null).SetName("ContractFileIsMissing");
            yield break;
        }

        foreach (JToken entry in JArray.Parse(File.ReadAllText(ContractPath)))
            // The Raid snapshot carries no inventory schema: the "V4" entries are only invalid because of the schema 4 gate, which
            // the backend applies before it ever signs a ticket (a schema 4 owner cannot have those shapes).
            if ((bool)entry["expected"] == valid && !((string)entry["name"]).EndsWith("V4"))
                yield return new TestCaseData(entry.ToString(Formatting.None)).SetName("Entry_" + (string)entry["name"]);
    }

    public static IEnumerable<TestCaseData> ValidEntries() => Entries(true);
    public static IEnumerable<TestCaseData> InvalidEntries() => Entries(false);

    [TestCaseSource(nameof(ValidEntries))]
    public void ContractTable_EveryValidPiece_ReachesTheRaidRecordWithItsSocketsAndLevel_AsABackpackUnitAndAPreparedSlot(string entryJson)
    {
        Assert.That(entryJson, Is.Not.Null, "backend/tests/fixtures/socket-wire-contract.json is missing");
        var entry = JObject.Parse(entryJson);
        string lootId = (string)entry["lootId"];
        var stored = (JObject)entry["inventory"]["stash"][0]["instance"]?["modifiers"];
        string raid = ToRaidShape(stored)?.ToString(Formatting.None);
        Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
        string expected = DescribeSource(stored);

        // As a backpack unit, with a plain sword prepared.
        Assert.That(Admit(Item(lootId, raid), "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission), Is.True, (string)entry["name"]);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out LootEntry[] equipment, out string error), Is.True, error);
        Assert.That(backpack.Length, Is.EqualTo(1));
        Assert.That(backpack[0].Amount, Is.EqualTo(1));
        Assert.That(backpack[0].IsEquipmentUnit || raid == null, Is.True);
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
            _ => null
        };
        if (!slot.HasValue) return;
        string key = slot.Value switch
        {
            EquipmentSlot.WeaponSetBMainHand => "weaponSlot2", EquipmentSlot.WeaponSetAOffHand => "offHand1",
            EquipmentSlot.Helmet => "helmet", EquipmentSlot.Armor => "armor", EquipmentSlot.Gloves => "gloves", _ => "boots"
        };
        Assert.That(Admit("", "\"weaponSlot1\":\"arming_sword\"," + Slot(key, lootId, raid), out admission), Is.True, (string)entry["name"]);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out backpack, out equipment, out error), Is.True, error);
        LootEntry prepared = admission.ReservedLoadout[admission.GetEntryIndexPlusOne(slot.Value) - 1];
        Assert.That(Describe(definition, Bind(prepared)), Is.EqualTo(expected), (string)entry["name"]);
    }

    [TestCaseSource(nameof(InvalidEntries))]
    public void ContractTable_EveryInvalidPiece_IsRejectedOnTheAdmissionPath(string entryJson)
    {
        Assert.That(entryJson, Is.Not.Null, "backend/tests/fixtures/socket-wire-contract.json is missing");
        var entry = JObject.Parse(entryJson);
        string lootId = (string)entry["lootId"];
        var stored = (JObject)entry["inventory"]["stash"][0]["instance"]?["modifiers"];
        string raid = ToRaidShape(stored)?.ToString(Formatting.None);

        bool admitted = Admit(Item(lootId, raid), "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission) &&
            admission.TryProjectLoadout(Catalog, 30, out _, out _, out _);

        Assert.That(admitted, Is.False, (string)entry["name"] + ": " + raid);
    }

    [TestCase("arming_sword", 3, null)]
    [TestCase("arming_sword", 4, null)]
    [TestCase("shield", 1, null)]
    [TestCase("shield", 4, null)]
    [TestCase("heavy_armor_breastplate", 5, 3)]
    [TestCase("heavy_armor_breastplate", 0, 2)]
    [TestCase("light_armor_gloves", 2, 1)]
    [TestCase("heavy_armor_helmet", 1, 3)]
    [TestCase("heavy_armor_helmet", 0, 3)]
    public void WeaponsWithThreeOrFourSocketsAndSocketedOrLeveledPieces_AreAdmittedWhole(string lootId, int sockets, int? level)
    {
        Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True);
        bool armor = EquipmentInstance.IsArmorPiece(definition);
        string block = sockets == 0 ? "{\"upgradeLevel\":" + level + "}" : Block(sockets, armor ? level : null);

        Assert.That(Admit(Item(lootId, block), "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission), Is.True);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out _, out string error), Is.True, error);
        string expected = (level ?? 0) + "|" + string.Join(",", Enumerable.Range(0, sockets).Select(i => i % 2 == 0 ? "GEM_FORTITUDE_FRAGMENT" : "-"));
        Assert.That(Describe(definition, Bind(backpack[0])), Is.EqualTo(expected));
    }

    [TestCase("arming_sword", 5, null)]
    [TestCase("shield", 5, null)]
    [TestCase("heavy_armor_breastplate", 6, 0)]
    [TestCase("light_armor_gloves", 3, 0)]
    [TestCase("heavy_armor_helmet", 2, 0)]
    public void MoreSocketsThanThePieceHolds_AreRejectedNeverTruncated(string lootId, int sockets, int? level)
    {
        bool armor = EquipmentInstance.IsArmorPiece(Catalog.TryGet(lootId, out var definition) ? definition : null);
        Assert.That(Admit(Item(lootId, Block(sockets, armor ? level : null)), "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission) &&
            admission.TryProjectLoadout(Catalog, 30, out _, out _, out _), Is.False);
    }

    [Test]
    public void NonSocketableGemAndScalingOnAShield_AreRejected()
    {
        Assert.That(Admit(Item("heavy_armor_breastplate", Block(1, 0, "RES_WITHERED_BONE")), "\"weaponSlot1\":\"arming_sword\"", out _), Is.False);
        Assert.That(Admit(Item("shield", "{\"primary\":{\"attribute\":\"strength\",\"grade\":\"E\"},\"gemSocketCount\":1,\"gems\":[null]}"),
            "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission) &&
            admission.TryProjectLoadout(Catalog, 30, out _, out _, out _), Is.False);
    }

    [Test]
    public void AShieldWithAnExplicitEmptySocketBlock_IsRejected()
    {
        Assert.That(Admit(Item("shield", "{\"gemSocketCount\":0,\"gems\":[]}"), "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission) &&
            admission.TryProjectLoadout(Catalog, 30, out _, out _, out _), Is.False);
    }

    [Test]
    public void ArmorLevelReachesTheRaidRecord_AndLevelZeroAndNoSocketsStaysThePlainRecord()
    {
        Assert.That(Admit(Item("heavy_armor_breastplate", "{\"upgradeLevel\":3}") + "," + Item("heavy_armor_helmet", "{\"upgradeLevel\":0}"),
            "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission), Is.True);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out _, out string error), Is.True, error);
        Assert.That(Bind(backpack[0]).Word1 >> 24, Is.EqualTo(3));
        Assert.That(Bind(backpack[1]).IsEmpty, Is.True);
    }

    [Test]
    public void WeaponsWithZeroToTwoSockets_AndPlainArmor_AreAdmittedExactlyAsBefore()
    {
        Assert.That(Catalog.TryGet("arming_sword", out LootDefinition sword), Is.True);
        string two = Block(2);
        Assert.That(Admit(Item("arming_sword", "{\"gemSocketCount\":0,\"gems\":[]}") + "," + Item("arming_sword", two) + "," +
            Item("heavy_armor_breastplate", null) + "," + Item("shield", null), "\"weaponSlot1\":\"arming_sword\"", out RaidAdmissionData admission), Is.True);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out _, out string error), Is.True, error);

        // The weapon with two sockets is the very word the one-word carrier stored before TASK-344 T6a.
        Assert.That(backpack[1].Modifiers.HasValue, Is.True);
        Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(backpack[1].Modifiers.Value, sword.WeaponDefinition.NaturalScalingAttribute,
            Catalog, out WeaponInstanceModifiersNetworkData word, out error), Is.True, error);
        Assert.That(word.TryWiden(out EquipmentUnitNetworkData widened, out error), Is.True, error);
        Assert.That(Bind(backpack[1]), Is.EqualTo(widened));
        Assert.That(Bind(backpack[0]).IsEmpty, Is.True);
        Assert.That(Bind(backpack[2]).IsEmpty && Bind(backpack[3]).IsEmpty, Is.True);
    }

    // Equipment is never an amount -------------------------------------------------------------------------------------

    private static RaidAdmissionData Legacy(params LootEntry[] entries)
    {
        RaidCode.TryParse("123456", out RaidCode code);
        var indices = new int[EquipmentSlotRules.AllSlots.Length];
        indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
        var all = new List<LootEntry> { new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true) };
        all.AddRange(entries);
        return new RaidAdmissionData(code, new ProfileId("profile"), "0123456789abcdef0123456789abcdef", all,
            ProgressionBalanceDefaults.InitialCharacterAttributeState, indices);
    }

    [Test]
    public void ALegacyEquipmentStack_IsSplitIntoUnitsOnDecode_ForVersionEleven()
    {
        var boots = new LootId("army_ranger_trousers");
        RaidCode.TryParse("123456", out RaidCode code);
        int main = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand);
        int bootsSlot = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Boots);
        var indices = new int[EquipmentSlotRules.AllSlots.Length];
        indices[main] = 1;
        indices[bootsSlot] = 3;
        // The canonical token carries no unit flag: two swords (one prepared), bone and three boots (one prepared).
        var canonical = new RaidAdmissionData(code, new ProfileId("profile"), "0123456789abcdef0123456789abcdef",
            new[] { new LootEntry(new LootId("arming_sword"), 2), new LootEntry(new LootId("RES_WITHERED_BONE"), 4), new LootEntry(boots, 3) },
            ProgressionBalanceDefaults.InitialCharacterAttributeState, indices);
        Assert.That(RaidAdmissionDataCodec.TryEncode(canonical, out byte[] token), Is.True);
        Assert.That(token[0], Is.EqualTo(11));

        Assert.That(RaidAdmissionDataCodec.TryDecode(token, out RaidAdmissionData raw), Is.True);
        Assert.That(raw.ReservedLoadout.Count, Is.EqualTo(3), "without a catalog equipment cannot be told from an item");
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out RaidAdmissionData split), Is.True);

        Assert.That(split.ReservedLoadout.Count, Is.EqualTo(6));
        Assert.That(split.ReservedLoadout.Where(e => e.LootId.Value == "arming_sword").Select(e => e.Amount), Is.EqualTo(new[] { 1, 1 }));
        Assert.That(split.ReservedLoadout.Where(e => e.LootId == boots).Select(e => e.Amount), Is.EqualTo(new[] { 1, 1, 1 }));
        Assert.That(split.ReservedLoadout.Where(e => e.LootId == boots).All(e => e.IsEquipmentUnit), Is.True);
        Assert.That(split.ReservedLoadout.Single(e => e.LootId.Value == "RES_WITHERED_BONE").Amount, Is.EqualTo(4), "non-equipment keeps its stack");
        Assert.That(split.WeaponSetAMainHandEntryIndexPlusOne, Is.EqualTo(1));
        Assert.That(split.BootsEntryIndexPlusOne, Is.EqualTo(4), "the boots slot references the first boots unit");
        Assert.That(split.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out LootEntry[] equipment, out string error), Is.True, error);
        Assert.That(equipment.Length, Is.EqualTo(2));
        Assert.That(backpack.Count(e => e.LootId == boots), Is.EqualTo(2));
    }

    [Test]
    public void ALegacyEquipmentStack_IsAlsoSplitByTheProjection_WhenTheCallerNeverDecoded()
    {
        var boots = new LootId("army_ranger_trousers");
        RaidAdmissionData data = Legacy(new LootEntry(boots, 3));
        Assert.That(data.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out LootEntry[] equipment, out string error), Is.True, error);
        Assert.That(backpack.Where(e => e.LootId == boots).Select(e => e.Amount), Is.EqualTo(new[] { 1, 1, 1 }));
        Assert.That(equipment.Select(e => e.LootId.Value), Is.EqualTo(new[] { "arming_sword" }));
    }

    [Test]
    public void ALegacyStackBeyondTheLoadoutCapacity_IsStillRefused()
    {
        RaidAdmissionData data = Legacy(new LootEntry(new LootId("army_ranger_trousers"), RaidLoadoutRules.MaximumEntries + 1));
        Assert.That(data.TryProjectLoadout(Catalog, 30, out _, out _, out string error), Is.False);
        Assert.That(error, Is.EqualTo("Loadout exceeds physical stack capacity or item transport limits."));
    }

    [Test]
    public void ANewEquipmentStack_IsRejected_InATicketAndInTheRecordVersion()
    {
        // Ticket: an equipment amount other than 1.
        string stack = "{\"lootId\":\"army_ranger_trousers\",\"amount\":2}";
        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(RawTicket(stack, "\"weaponSlot1\":\"arming_sword\""), out var ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out _, default, Catalog), Is.False);

        // Record version: a socketed unit forces version 13, in which equipment is never an amount.
        RaidCode.TryParse("123456", out RaidCode code);
        GemSocketSet.TryCreate(GemSocketPieceKind.Helmet, 1, out GemSocketSet one, out _);
        var indices = new int[EquipmentSlotRules.AllSlots.Length];
        indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
        var data = new RaidAdmissionData(code, new ProfileId("profile"), "0123456789abcdef0123456789abcdef",
            new[]
            {
                new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true),
                new LootEntry(new LootId("heavy_armor_helmet"), 1, gemSockets: one),
                new LootEntry(new LootId("army_ranger_trousers"), 2)
            }, ProgressionBalanceDefaults.InitialCharacterAttributeState, indices);
        Assert.That(RaidAdmissionDataCodec.TryEncode(data, out byte[] token), Is.True);
        Assert.That(token[0], Is.EqualTo(13));
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out _), Is.False);
    }

    // The record version --------------------------------------------------------------------------------------------

    private static RaidAdmissionData Socketed(out LootEntry[] entries)
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 4, out GemSocketSet fourSockets, out _);
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, fourSockets, out var four, out _);
        GemSocketSet.TryCreate(GemSocketPieceKind.Shield, 3, out GemSocketSet shield, out _);
        GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 5, out GemSocketSet chest, out _);
        GemSocketSet.TryCreate(GemSocketPieceKind.Gloves, 2, out GemSocketSet gloves, out _);
        entries = new[]
        {
            new LootEntry(new LootId("arming_sword"), 1, four, isEquipmentUnit: true),
            new LootEntry(new LootId("shield"), 1, gemSockets: shield),
            new LootEntry(new LootId("heavy_armor_breastplate"), 1, gemSockets: chest, armorUpgradeLevel: 3),
            new LootEntry(new LootId("light_armor_gloves"), 1, gemSockets: gloves),
            new LootEntry(new LootId("heavy_armor_helmet"), 1, armorUpgradeLevel: 2),
            new LootEntry(new LootId("RES_WITHERED_BONE"), 5)
        };
        RaidCode.TryParse("123456", out RaidCode code);
        var indices = new int[EquipmentSlotRules.AllSlots.Length];
        indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
        return new RaidAdmissionData(code, new ProfileId("profile"), "0123456789abcdef0123456789abcdef", entries,
            ProgressionBalanceDefaults.InitialCharacterAttributeState, indices);
    }

    [Test]
    public void VersionThirteen_RoundTripsEverySocketAndTheLevel_AndVersionsElevenAndTwelveStillDecode()
    {
        RaidAdmissionData data = Socketed(out LootEntry[] entries);
        Assert.That(RaidAdmissionDataCodec.TryEncode(data, out byte[] token), Is.True);
        Assert.That(token[0], Is.EqualTo(13));
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, out RaidAdmissionData decoded), Is.True);
        // Without a catalog a shield and an armor piece keep their provisional shapes: compare what each binds to.
        Assert.That(decoded.ReservedLoadout.Count, Is.EqualTo(entries.Length));
        for (int i = 0; i < entries.Length; i++)
            Assert.That(Bind(decoded.ReservedLoadout[i]), Is.EqualTo(Bind(entries[i])), entries[i].LootId.Value);
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out RaidAdmissionData bound), Is.True);
        Assert.That(bound.ReservedLoadout.Count, Is.EqualTo(entries.Length));
        Assert.That(bound.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out _, out string error), Is.True, error);
        Assert.That(Bind(backpack.Single(e => e.LootId.Value == "heavy_armor_breastplate")).Word1 >> 24, Is.EqualTo(3));

        // Without a unit that needs it the token keeps its earlier version, so an older host still reads it.
        var plain = new LootEntry[] { new LootEntry(new LootId("arming_sword"), 1, isEquipmentUnit: true), new LootEntry(new LootId("RES_WITHERED_BONE"), 2) };
        RaidCode.TryParse("123456", out RaidCode code);
        var indices = new int[EquipmentSlotRules.AllSlots.Length];
        indices[0] = 1;
        Assert.That(RaidAdmissionDataCodec.TryEncode(new RaidAdmissionData(code, new ProfileId("profile"), "0123456789abcdef0123456789abcdef",
            plain, ProgressionBalanceDefaults.InitialCharacterAttributeState, indices), out byte[] twelve), Is.True);
        Assert.That(twelve[0], Is.EqualTo(12));
        Assert.That(RaidAdmissionDataCodec.TryDecode(twelve, out RaidAdmissionData old), Is.True);
        Assert.That(old.ReservedLoadout, Is.EqualTo(plain));
    }

    [Test]
    public void VersionTwelve_StillRefusesAWeaponOfThreeSockets_ItNeverCarriedOne()
    {
        // A version 12 token whose weapon block holds three sockets was never valid: only version 13 reads them.
        RaidAdmissionData data = Socketed(out _);
        Assert.That(RaidAdmissionDataCodec.TryEncode(data, out byte[] token), Is.True);
        token[0] = 12;
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, out _), Is.False);
    }

    // Worst-case size ------------------------------------------------------------------------------------------------

    [Test]
    public void WorstCaseLoadout_OfThirtyEightFullySocketedUnits_FitsTheTicketAndTheTokenBounds()
    {
        const string gem = "GEM_MAGIC_PROTECTION_PERFECT";
        string weapon = "{\"primary\":{\"attribute\":\"strength\",\"grade\":\"S\"},\"secondary\":{\"attribute\":\"intelligence\",\"grade\":\"S\"}," +
            "\"gemSocketCount\":4,\"gems\":[\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\"]}";
        string chest = "{\"upgradeLevel\":3,\"gemSocketCount\":5,\"gems\":[\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\"]}";
        var items = Enumerable.Range(0, 30).Select(i => i % 2 == 0 ? Item("arming_sword", weapon) : Item("heavy_armor_breastplate", chest));
        string prepared = Slot("weaponSlot1", "arming_sword", weapon) + "," + Slot("weaponSlot2", "arming_sword", weapon) + "," +
            Slot("offHand1", "shield", Block(4, null, gem)) + "," + Slot("offHand2", "shield", Block(4, null, gem)) + "," +
            Slot("armor", "heavy_armor_breastplate", chest) + "," + Slot("helmet", "heavy_armor_helmet", Block(1, 3, gem)) + "," +
            Slot("gloves", "light_armor_gloves", Block(2, 3, gem)) + "," + Slot("boots", "army_ranger_trousers", Block(2, 3, gem));
        string raw = RawTicket(string.Join(",", items), prepared);

        int ticketBytes = Encoding.UTF8.GetByteCount(raw);
        TestContext.WriteLine($"Worst-case ticket: {ticketBytes} bytes of {RaidAdmissionPayloadChunking.MaxPayloadBytes}.");
        Assert.That(ticketBytes, Is.LessThanOrEqualTo(RaidAdmissionPayloadChunking.MaxPayloadBytes));
        Assert.That(RaidAdmissionPayloadChunking.TrySplit(Encoding.UTF8.GetBytes(raw), out _), Is.True);
        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(raw, out var ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out RaidAdmissionData admission, default, Catalog), Is.True);
        Assert.That(admission.ReservedLoadout.Count, Is.EqualTo(38));
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out LootEntry[] equipment, out string error), Is.True, error);
        Assert.That(backpack.Length + equipment.Length, Is.EqualTo(38));

        Assert.That(RaidAdmissionDataCodec.TryEncode(admission, out byte[] token), Is.True);
        TestContext.WriteLine($"Worst-case token: {token.Length} bytes of {RaidLoadoutRules.MaximumTokenBytes}.");
        Assert.That(token.Length, Is.LessThanOrEqualTo(RaidLoadoutRules.MaximumTokenBytes));
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out RaidAdmissionData roundTrip), Is.True);
        for (int i = 0; i < admission.ReservedLoadout.Count; i++)
            Assert.That(Bind(roundTrip.ReservedLoadout[i]), Is.EqualTo(Bind(admission.ReservedLoadout[i])));
    }

    // US-95: a full backpack loadout (30) plus one piece per equipment slot is 39 entries with the Necklace; the entry cap follows the slot rules.
    [Test]
    public void WorstCaseLoadout_OfThirtyBackpackUnitsPlusNineEquippedPieces_FitsTheTicketAndTheTokenBounds_AndAFortiethEntryIsRefused()
    {
        Assert.That(RaidLoadoutRules.MaximumEntries, Is.EqualTo(LocalProfileSnapshot.MaxLoadoutSlots + EquipmentSlotRules.SlotCount));
        Assert.That(RaidLoadoutRules.MaximumEntries, Is.EqualTo(39));

        const string gem = "GEM_MAGIC_PROTECTION_PERFECT";
        string weapon = "{\"primary\":{\"attribute\":\"strength\",\"grade\":\"S\"},\"secondary\":{\"attribute\":\"intelligence\",\"grade\":\"S\"}," +
            "\"gemSocketCount\":4,\"gems\":[\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\"]}";
        string chest = "{\"upgradeLevel\":3,\"gemSocketCount\":5,\"gems\":[\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\",\"" + gem + "\"]}";
        string necklace = Block(1, null, gem);
        // The byte-heaviest backpack of the 30-unit case above (weapons with four sockets and scaling, five-socket chests); the
        // necklace is the ninth prepared piece.
        string Backpack(int count) => string.Join(",", Enumerable.Range(0, count).Select(i =>
            i % 2 == 0 ? Item("arming_sword", weapon) : Item("heavy_armor_breastplate", chest)));
        string prepared = Slot("weaponSlot1", "arming_sword", weapon) + "," + Slot("weaponSlot2", "arming_sword", weapon) + "," +
            Slot("offHand1", "shield", Block(4, null, gem)) + "," + Slot("offHand2", "shield", Block(4, null, gem)) + "," +
            Slot("armor", "heavy_armor_breastplate", chest) + "," + Slot("helmet", "heavy_armor_helmet", Block(1, 3, gem)) + "," +
            Slot("gloves", "light_armor_gloves", Block(2, 3, gem)) + "," + Slot("boots", "army_ranger_trousers", Block(2, 3, gem)) + "," +
            Slot("necklace", "vitality_necklace", necklace);
        string raw = RawTicket(Backpack(30), prepared);

        int ticketBytes = Encoding.UTF8.GetByteCount(raw);
        TestContext.WriteLine($"Worst-case ticket (30 + 9): {ticketBytes} bytes of {RaidAdmissionPayloadChunking.MaxPayloadBytes}.");
        Assert.That(ticketBytes, Is.LessThanOrEqualTo(RaidAdmissionPayloadChunking.MaxPayloadBytes));
        Assert.That(RaidAdmissionPayloadChunking.TrySplit(Encoding.UTF8.GetBytes(raw), out _), Is.True);
        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(raw, out var ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out RaidAdmissionData admission, default, Catalog), Is.True,
            "A full backpack plus nine equipped pieces is within the entry cap.");
        Assert.That(admission.ReservedLoadout.Count, Is.EqualTo(39));
        Assert.That(admission.NecklaceEntryIndexPlusOne, Is.GreaterThan(0));
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out LootEntry[] backpack, out LootEntry[] equipment, out string error), Is.True, error);
        Assert.That(backpack.Length + equipment.Length, Is.EqualTo(39));
        Assert.That(equipment.Length, Is.EqualTo(9));

        Assert.That(RaidAdmissionDataCodec.TryEncode(admission, out byte[] token), Is.True);
        TestContext.WriteLine($"Worst-case token (30 + 9): {token.Length} bytes of {RaidLoadoutRules.MaximumTokenBytes}.");
        Assert.That(token.Length, Is.LessThanOrEqualTo(RaidLoadoutRules.MaximumTokenBytes));
        Assert.That(RaidAdmissionDataCodec.TryDecode(token, Catalog, out RaidAdmissionData roundTrip), Is.True);
        Assert.That(roundTrip.ReservedLoadout.Count, Is.EqualTo(39));
        for (int i = 0; i < admission.ReservedLoadout.Count; i++)
            Assert.That(Bind(roundTrip.ReservedLoadout[i]), Is.EqualTo(Bind(admission.ReservedLoadout[i])));

        // One more entry than the cap is refused, at the shape check and at the ticket.
        Assert.That(RaidLoadoutRules.TryValidateShape(
            Enumerable.Repeat(new LootEntry(new LootId("arming_sword"), 1), RaidLoadoutRules.MaximumEntries + 1).ToArray(), out _), Is.False);
        Assert.That(Admit(Backpack(31), prepared, out _), Is.False, "31 backpack units plus nine pieces is 40 entries.");
    }

    [Test]
    public void ATokenOverTheBound_IsRefusedNeverTruncated()
    {
        RaidAdmissionData data = Socketed(out _);
        Assert.That(RaidAdmissionDataCodec.TryEncode(data, out byte[] token), Is.True);
        Assert.That(RaidAdmissionDataCodec.TryDecode(token.Concat(new byte[RaidLoadoutRules.MaximumTokenBytes]).ToArray(), Catalog, out _), Is.False);
    }
}
#endif
