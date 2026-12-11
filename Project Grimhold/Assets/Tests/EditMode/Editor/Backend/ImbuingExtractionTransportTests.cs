#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// TASK-348 T3 (S7): the extraction payload carries the elemental imbuing of every unit. The staged two-word records rebuild
/// instances with their imbuing and, for a shield or armor piece without sockets, with the piece kind of the template; the
/// id-free modifiers JSON of the result body has the canonical shapes of the backend wire contract
/// (<c>backend/tests/fixtures/imbue-wire-contract.json</c>: a shield without sockets is exactly <c>{ imbue }</c>, armor keeps
/// <c>upgradeLevel</c>, a weapon keeps declaring its sockets); an owner below schema 6 is rejected explicitly.
/// </summary>
public sealed class ImbuingExtractionTransportTests
{
    private static readonly EquipmentImbue FireImbue = new(ImbueElement.Fire);
    private static readonly EquipmentImbue IceImbue = new(ImbueElement.Ice);
    private static readonly EquipmentImbue LightningImbue = new(ImbueElement.Lightning);
    private static readonly EquipmentImbue ToxicImbue = new(ImbueElement.Toxic);

    private LootDefinitionCatalog _catalog;

    private static string ContractPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "tests", "fixtures", "imbue-wire-contract.json"));

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        Assert.That(_catalog, Is.Not.Null);
    }

    private LootDefinition Define(string id)
    {
        Assert.That(_catalog.TryGet(id, out LootDefinition definition), Is.True, id);
        return definition;
    }

    private int IndexOf(string id)
    {
        Assert.That(_catalog.TryGetIndex(new LootId(id), out int index), Is.True, id);
        return index;
    }

    private EquipmentUnitNetworkData Record(string lootId, EquipmentImbue imbue, int sockets = 0, int armorLevel = 0)
    {
        LootDefinition definition = Define(lootId);
        Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
        GemSocketSet set = default;
        if (sockets > 0) Assert.That(GemSocketSet.TryCreate(kind, sockets, out set, out string socketError), Is.True, socketError);
        string error;
        EquipmentUnitNetworkData record;
        if (kind == GemSocketPieceKind.Weapon)
        {
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, definition.WeaponDefinition.NaturalScalingAttribute, set, imbue,
                out WeaponInstanceModifiers modifiers, out error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, definition.WeaponDefinition.NaturalScalingAttribute, _catalog,
                out record, out error), Is.True, error);
        }
        else
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, armorLevel, imbue, _catalog, out record, out error), Is.True, error);
        return record;
    }

    private static int[] NoSlots() => new[] { -1, -1, -1, -1, -1, -1, -1, -1, -1 };
    private static int[] NoSlotWords() => new int[ExtractionPayloadBuilder.SlotWordCount];

    private static PublishExtractionResultRequest Request(IReadOnlyList<StashItem> items, PreparedEquipmentLoadout prepared)
    {
        var dto = new InventoryItemData[items.Count];
        for (int index = 0; index < dto.Length; index++)
            dto[index] = new InventoryItemData
            {
                lootId = items[index].LootId.Value, amount = items[index].Amount,
                instance = EquipmentInstanceData.FromInstance(items[index].Instance)
            };
        return new PublishExtractionResultRequest
        {
            raidId = "raid", resultId = "raid:profile:1", resultSequence = 1, targetCharacterId = "profile",
            items = dto, preparedEquipment = PreparedEquipmentData.FromLoadout(prepared),
            experienceGranted = 0, issuedAt = "now", hostSignature = ""
        };
    }

    // ---- the staged records rebuild instances with their imbuing ---------------------------------------------------------

    [TestCase("arming_sword", GemSocketPieceKind.Weapon)]
    [TestCase("shield", GemSocketPieceKind.Shield)]
    [TestCase("heavy_armor_breastplate", GemSocketPieceKind.Chest)]
    [TestCase("light_armor_gloves", GemSocketPieceKind.Gloves)]
    [TestCase("heavy_armor_helmet", GemSocketPieceKind.Helmet)]
    [TestCase("army_ranger_trousers", GemSocketPieceKind.Boots)]
    public void AStagedImbuedUnit_RebuildsAnInstanceWithItsImbuing_AndTheKindOfItsTemplate(string lootId, GemSocketPieceKind kind)
    {
        foreach (EquipmentImbue imbue in new[] { FireImbue, IceImbue, LightningImbue, ToxicImbue })
        {
            EquipmentUnitNetworkData record = Record(lootId, imbue);

            Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { IndexOf(lootId) },
                new[] { record.Word0, record.Word1 }, out List<StashItem> items), Is.True, $"{lootId} {imbue}");

            EquipmentInstance instance = items.Single().Instance;
            Assert.That(instance, Is.Not.Null);
            Assert.That(instance.Imbue, Is.EqualTo(imbue), $"{lootId} {imbue}");
            Assert.That(instance.PieceKind, Is.EqualTo(kind), "The kind comes from the template, never a provisional armor kind.");
            Assert.That(instance.HasIdentity, Is.False, "The Raid result stays id-free.");
        }
    }

    [Test]
    public void AStagedImbuedUnit_KeepsItsSocketsAndLevel_BesideTheImbuing()
    {
        EquipmentUnitNetworkData chest = Record("heavy_armor_breastplate", ToxicImbue, sockets: 5, armorLevel: 3);
        EquipmentUnitNetworkData sword = Record("arming_sword", FireImbue, sockets: 4);

        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0],
            new[] { IndexOf("heavy_armor_breastplate"), IndexOf("arming_sword") },
            new[] { chest.Word0, chest.Word1, sword.Word0, sword.Word1 }, out List<StashItem> items), Is.True);

        Assert.That(items[0].Instance.ArmorUpgradeLevel, Is.EqualTo(3));
        Assert.That(items[0].Instance.GemSocketCount, Is.EqualTo(5));
        Assert.That(items[0].Instance.Imbue, Is.EqualTo(ToxicImbue));
        Assert.That(items[1].Instance.Modifiers.Value.GemSocketCount, Is.EqualTo(4));
        Assert.That(items[1].Instance.Modifiers.Value.Imbue, Is.EqualTo(FireImbue));
    }

    [Test]
    public void AnEquippedImbuedUnit_ComesBackInItsSlot_WithItsImbuing()
    {
        int[] slots = NoSlots();
        int[] words = NoSlotWords();
        void Put(EquipmentSlot slot, string lootId, EquipmentUnitNetworkData record)
        {
            int position = System.Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, slot);
            slots[position] = IndexOf(lootId);
            words[position * 2] = record.Word0;
            words[position * 2 + 1] = record.Word1;
        }

        Put(EquipmentSlot.WeaponSetAMainHand, "arming_sword", Record("arming_sword", FireImbue));
        Put(EquipmentSlot.WeaponSetAOffHand, "shield", Record("shield", IceImbue));
        Put(EquipmentSlot.Armor, "heavy_armor_breastplate", Record("heavy_armor_breastplate", ToxicImbue, armorLevel: 1));
        Put(EquipmentSlot.Helmet, "heavy_armor_helmet", Record("heavy_armor_helmet", LightningImbue));

        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, words, out PreparedEquipmentLoadout prepared), Is.True);

        Assert.That(prepared.GetInstance(EquipmentSlot.WeaponSetAMainHand).Imbue, Is.EqualTo(FireImbue));
        Assert.That(prepared.GetInstance(EquipmentSlot.WeaponSetAOffHand).Imbue, Is.EqualTo(IceImbue));
        Assert.That(prepared.GetInstance(EquipmentSlot.WeaponSetAOffHand).PieceKind, Is.EqualTo(GemSocketPieceKind.Shield));
        Assert.That(prepared.GetInstance(EquipmentSlot.Armor).Imbue, Is.EqualTo(ToxicImbue));
        Assert.That(prepared.GetInstance(EquipmentSlot.Armor).ArmorUpgradeLevel, Is.EqualTo(1));
        Assert.That(prepared.GetInstance(EquipmentSlot.Helmet).Imbue, Is.EqualTo(LightningImbue));
        Assert.That(prepared.GetInstance(EquipmentSlot.Boots), Is.Null);
    }

    [TestCase("training_short_sword")]
    [TestCase("training_dagger")]
    [TestCase("training_wand")]
    public void AnImbuedRecordOnATrainingWeapon_IsRejectedByTheBuilder_NeverStripped(string lootId)
    {
        EquipmentUnitNetworkData imbued = Record("arming_sword", FireImbue);
        int[] slots = NoSlots();
        int[] words = NoSlotWords();
        slots[0] = IndexOf(lootId);
        words[0] = imbued.Word0;
        words[1] = imbued.Word1;

        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { IndexOf(lootId) },
            new[] { imbued.Word0, imbued.Word1 }, out List<StashItem> items), Is.False, lootId);
        Assert.That(items, Is.Null);
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, words, out _), Is.False, lootId);
    }

    [TestCase("magic_wand")]
    [TestCase("magic_staff")]
    [TestCase("spell_book")]
    public void AnImbuedRecordOnAMagicWeapon_IsBuiltWithItsImbuing_S6(string lootId)
    {
        EquipmentUnitNetworkData imbued = Record("arming_sword", FireImbue);

        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { IndexOf(lootId) },
            new[] { imbued.Word0, imbued.Word1 }, out List<StashItem> items), Is.True, lootId);
        Assert.That(items[0].Instance.Modifiers.Value.Imbue, Is.EqualTo(FireImbue));
    }

    [Test]
    public void ARecordWithInvalidImbuingBits_IsRejectedByTheBuilder()
    {
        foreach (int word1 in new[] { 2 << 26, 3 << 26, 5 << 26, 7 << 26, 1 << 29, 3 << 29, 1 << 31, (1 << 31) | 0x04000000 })
            foreach (string lootId in new[] { "arming_sword", "shield", "heavy_armor_helmet" })
                Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { IndexOf(lootId) },
                    new[] { 0, word1 }, out _), Is.False, $"{lootId} 0x{word1:X8}");
    }

    [Test]
    public void APlainUnit_IsStillAZeroRecordAndAPlainItem()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { IndexOf("shield") },
            new[] { 0, 0 }, out List<StashItem> items), Is.True);

        Assert.That(items.Single().Instance, Is.Null);
    }

    // ---- the result body -----------------------------------------------------------------------------------------------------

    [Test]
    public void TheResultBody_WritesTheCanonicalShapeOfEveryImbuedUnit()
    {
        var staged = new List<(string LootId, EquipmentUnitNetworkData Record)>
        {
            ("shield", Record("shield", FireImbue)),
            ("shield", Record("shield", IceImbue, sockets: 2)),
            ("heavy_armor_breastplate", Record("heavy_armor_breastplate", LightningImbue, armorLevel: 2)),
            ("heavy_armor_helmet", Record("heavy_armor_helmet", ToxicImbue)),
            ("heavy_armor_breastplate", Record("heavy_armor_breastplate", FireImbue, sockets: 1)),
            ("arming_sword", Record("arming_sword", IceImbue)),
            ("arming_sword", Record("arming_sword", ToxicImbue, sockets: 2)),
            ("arming_sword", Record("arming_sword", default, sockets: 1))
        };
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], staged.Select(s => IndexOf(s.LootId)).ToArray(),
            staged.SelectMany(s => new[] { s.Record.Word0, s.Record.Word1 }).ToArray(), out List<StashItem> items), Is.True);

        JObject body = JObject.Parse(InventoryRequestJson.Encode(Request(items, default)));

        var json = (JArray)body["items"];
        Assert.That(json, Has.Count.EqualTo(8));
        Assert.That(json[0]["modifiers"].ToString(Formatting.None), Is.EqualTo("{\"imbue\":{\"element\":\"FIRE\"}}"),
            "A shield without sockets is exactly { imbue }.");
        Assert.That(JToken.DeepEquals(json[1]["modifiers"], JObject.Parse(
            "{\"gemSocketCount\":2,\"gems\":[null,null],\"imbue\":{\"element\":\"ICE\"}}")), Is.True, json[1]["modifiers"].ToString());
        Assert.That(JToken.DeepEquals(json[2]["modifiers"], JObject.Parse(
            "{\"upgradeLevel\":2,\"imbue\":{\"element\":\"LIGHTNING\"}}")), Is.True, json[2]["modifiers"].ToString());
        Assert.That(JToken.DeepEquals(json[3]["modifiers"], JObject.Parse(
            "{\"upgradeLevel\":0,\"imbue\":{\"element\":\"TOXIC\"}}")), Is.True, "Armor keeps upgradeLevel, even at +0.");
        Assert.That(JToken.DeepEquals(json[4]["modifiers"], JObject.Parse(
            "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null],\"imbue\":{\"element\":\"FIRE\"}}")), Is.True);
        Assert.That(JToken.DeepEquals(json[5]["modifiers"], JObject.Parse(
            "{\"gemSocketCount\":0,\"gems\":[],\"imbue\":{\"element\":\"ICE\"}}")), Is.True, "A weapon keeps declaring its sockets.");
        Assert.That(JToken.DeepEquals(json[6]["modifiers"], JObject.Parse(
            "{\"gemSocketCount\":2,\"gems\":[null,null],\"imbue\":{\"element\":\"TOXIC\"}}")), Is.True);
        Assert.That(JToken.DeepEquals(json[7]["modifiers"], JObject.Parse("{\"gemSocketCount\":1,\"gems\":[null]}")), Is.True,
            "A weapon without an imbuing writes no imbue key.");
        Assert.That(json.Select(entry => entry["instanceId"]), Has.All.Null, "The result body stays id-free.");
    }

    [Test]
    public void TheResultBody_WritesTheImbuingOfAnEquippedShieldAndWeapon()
    {
        int[] slots = NoSlots();
        int[] words = NoSlotWords();
        void Put(EquipmentSlot slot, string lootId, EquipmentUnitNetworkData record)
        {
            int position = System.Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, slot);
            slots[position] = IndexOf(lootId);
            words[position * 2] = record.Word0;
            words[position * 2 + 1] = record.Word1;
        }

        Put(EquipmentSlot.WeaponSetAMainHand, "arming_sword", Record("arming_sword", FireImbue));
        Put(EquipmentSlot.WeaponSetAOffHand, "shield", Record("shield", IceImbue));
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, words, out PreparedEquipmentLoadout prepared), Is.True);

        JObject body = JObject.Parse(InventoryRequestJson.Encode(Request(new List<StashItem>(), prepared)));

        JToken equipment = body["preparedEquipment"];
        Assert.That(JToken.DeepEquals(equipment["weaponSlot1"]["modifiers"], JObject.Parse(
            "{\"gemSocketCount\":0,\"gems\":[],\"imbue\":{\"element\":\"FIRE\"}}")), Is.True);
        Assert.That(equipment["offHand1"]["modifiers"].ToString(Formatting.None), Is.EqualTo("{\"imbue\":{\"element\":\"ICE\"}}"));
        Assert.That(equipment["offHand1"]["instance"], Is.Null);
    }

    public static IEnumerable<TestCaseData> ValidContractEntries()
    {
        if (!File.Exists(ContractPath))
        {
            yield return new TestCaseData(null).SetName("ContractFileIsMissing");
            yield break;
        }

        foreach (JToken entry in JArray.Parse(File.ReadAllText(ContractPath)))
            if ((bool)entry["expected"] && (int)entry["schema"] >= 6)
                yield return new TestCaseData(entry.ToString(Formatting.None)).SetName("Entry_" + (string)entry["name"]);
    }

    /// <summary>
    /// The shapes the backend accepts for a stored piece, with the gem identity stripped (the Raid result is id-free), are exactly
    /// what the result body of the same piece looks like: parse the Raid shape into an instance and write it back.
    /// </summary>
    [TestCaseSource(nameof(ValidContractEntries))]
    public void TheResultBody_OfEveryValidContractPiece_IsTheCanonicalRaidShape(string entryJson)
    {
        Assert.That(entryJson, Is.Not.Null, "backend/tests/fixtures/imbue-wire-contract.json is missing");
        var entry = JObject.Parse(entryJson);
        string lootId = (string)entry["lootId"];
        var stored = (JObject)entry["inventory"]["stash"][0]["instance"]?["modifiers"];
        if (stored == null) return;
        JObject raid = (JObject)stored.DeepClone();
        if (raid["gems"] is JArray gems)
            for (int i = 0; i < gems.Count; i++)
                if (gems[i] is JObject gem) gems[i] = (string)gem["lootId"];
        LootDefinition definition = Define(lootId);

        var data = JsonConvert.DeserializeObject<EquipmentInstanceData>("{\"modifiers\":" + raid.ToString(Formatting.None) + "}");
        Assert.That(data.TryToInstance(definition, false, out EquipmentInstance instance, out string error, _catalog, false, true, true), Is.True,
            (string)entry["name"] + ": " + error);
        var items = new List<StashItem> { new StashItem(definition.LootId, 1, -1, instance) };

        JObject body = JObject.Parse(InventoryRequestJson.Encode(Request(items, default)));

        Assert.That(JToken.DeepEquals(body["items"][0]["modifiers"], raid), Is.True,
            (string)entry["name"] + ": " + body["items"][0]["modifiers"] + " versus " + raid);
    }

    // ---- the owner schema ------------------------------------------------------------------------------------------------------

    [Test]
    public void AnOwnerBelowSchema6_IsRejectedExplicitly_ForAnImbuedUnit()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog, new int[0], new int[0], new[] { IndexOf("shield") },
            new[] { Record("shield", FireImbue).Word0, Record("shield", FireImbue).Word1 }, out List<StashItem> items), Is.True);

        foreach (int schema in new[] { 3, 4, 5 })
        {
            Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(items, default, schema, out string error), Is.False, $"schema {schema}");
            Assert.That(error, Does.Contain("imbuing").And.Contain("6"), $"schema {schema}");
        }

        Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(items, default, 6, out string accepted), Is.True, accepted);
    }

    [Test]
    public void AnOwnerBelowSchema6_IsRejectedForAnImbuedEquippedUnit_AndSchema5StillHoldsSockets()
    {
        EquipmentUnitNetworkData chest = Record("heavy_armor_breastplate", ToxicImbue);
        int[] slots = NoSlots();
        int[] words = NoSlotWords();
        int armor = System.Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Armor);
        slots[armor] = IndexOf("heavy_armor_breastplate");
        words[armor * 2] = chest.Word0;
        words[armor * 2 + 1] = chest.Word1;
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, words, out PreparedEquipmentLoadout imbued), Is.True);
        EquipmentUnitNetworkData socketed = Record("heavy_armor_breastplate", default, sockets: 2);
        words[armor * 2] = socketed.Word0;
        words[armor * 2 + 1] = socketed.Word1;
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, words, out PreparedEquipmentLoadout plainSocketed), Is.True);

        Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(new List<StashItem>(), imbued, 5, out string error), Is.False);
        Assert.That(error, Does.Contain("imbuing"));
        Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(new List<StashItem>(), imbued, 6, out error), Is.True, error);
        // A socketed piece without an imbuing keeps its previous rule: schema 5 holds it, schema 4 does not.
        Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(new List<StashItem>(), plainSocketed, 5, out error), Is.True, error);
        Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(new List<StashItem>(), plainSocketed, 4, out error), Is.False);
        Assert.That(error, Does.Contain("gem sockets"));
    }
}
#endif
