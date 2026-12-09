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
/// TASK-350 S4 and S5 (Doc 25 section 13): the shared gem-economy wire fixture published by the backend suite
/// (<c>backend/tests/fixtures/gem-economy-wire-contract.json</c>). For every row of <c>gems</c> and <c>materials</c> the client's buy
/// price, sell value and ObjectValue must equal the backend's, and for every piece of <c>equipment</c> the client's instance
/// ObjectValue (read through the real inventory wire reader and shown by the Town preview) must equal the server's. The client has
/// no function that predicts the NPC sale of one equipment instance (the merchant trade preview prices a loot id, not an instance), so
/// the fixture's <c>saleValue</c> is only compared with the ObjectValue the client computes, since the NPC pays the total ObjectValue.
/// </summary>
public sealed class GemEconomyWireContractTests
{
    private static string ContractPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "tests", "fixtures", "gem-economy-wire-contract.json"));

    private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private static JObject Contract()
    {
        Assert.That(File.Exists(ContractPath), Is.True, $"{ContractPath} is missing");
        return JObject.Parse(File.ReadAllText(ContractPath));
    }

    private static IEnumerable<TestCaseData> Cases(string section)
    {
        if (!File.Exists(ContractPath))
        {
            yield return new TestCaseData(null).SetName($"{section}_ContractFileIsMissing");
            yield break;
        }

        foreach (JToken row in (JArray)JObject.Parse(File.ReadAllText(ContractPath))[section])
        {
            string name = section == "equipment" ? (string)row["name"]
                : $"{(string)row["lootId"]}_{(string)row["secondary"] ?? "material"}";
            yield return new TestCaseData(row.ToString(Formatting.None)).SetName($"{section}_{name}");
        }
    }

    public static IEnumerable<TestCaseData> GemRows() => Cases("gems");
    public static IEnumerable<TestCaseData> MaterialRows() => Cases("materials");
    public static IEnumerable<TestCaseData> EquipmentRows() => Cases("equipment");

    [Test]
    public void TheFixtureExistsAndListsEveryGemMaterialAndPiece()
    {
        JObject contract = Contract();
        Assert.That((string)contract["contract"], Is.EqualTo("gem-economy-wire-contract"));
        Assert.That(((JArray)contract["gems"]).Count, Is.EqualTo(GemCatalogRules.DefinitionCount + 2 * 9),
            "43 gems plus a conventional and a special secondary row per conventional Perfecta");
        Assert.That(((JArray)contract["materials"]).Select(row => (string)row["lootId"]),
            Is.EquivalentTo(new[] { "RES_RUNE_FRAGMENT", "RES_ATTUNEMENT_GEM" }));
        Assert.That(((JArray)contract["equipment"]).Count, Is.GreaterThan(5));
        Assert.That(((JArray)contract["equipment"]).Select(row => (string)row["name"]).Distinct().Count(),
            Is.EqualTo(((JArray)contract["equipment"]).Count), "piece names are unique, so no case hides another");
        foreach (string section in new[] { "gems", "materials", "equipment" })
            Assert.That(Cases(section).Count(), Is.EqualTo(((JArray)contract[section]).Count), $"every {section} entry is one test case");
    }

    [TestCaseSource(nameof(GemRows))]
    public void AGemRow_HasTheBuySellAndObjectValueOfTheClient(string rowJson)
    {
        Assert.That(rowJson, Is.Not.Null, "backend/tests/fixtures/gem-economy-wire-contract.json is missing");
        JObject row = JObject.Parse(rowJson);
        string lootId = (string)row["lootId"];
        Assert.That(GemCatalogRules.TryGetEntry(lootId, out GemCatalogEntry entry), Is.True, lootId);
        GemType secondary = GemType.None;
        string token = (string)row["secondaryEffect"];
        if (token != null) Assert.That(GemCatalogRules.TryParseTypeToken(token, out secondary), Is.True, token);

        Assert.That(GemEconomyRules.GetSellValue(entry, secondary), Is.EqualTo((int)row["sellValue"]), "sell " + rowJson);
        Assert.That(GemEconomyRules.GetObjectValue(entry, secondary), Is.EqualTo((int)row["objectValue"]), "ObjectValue " + rowJson);
        bool buyable = GemCatalogRules.TryGetBuyPrice(lootId, out int buyPrice);
        if (row["buyPrice"].Type == JTokenType.Null) Assert.That(buyable, Is.False, "buy " + rowJson);
        else
        {
            Assert.That(buyable, Is.True, "buy " + rowJson);
            Assert.That(buyPrice, Is.EqualTo((int)row["buyPrice"]), "buy " + rowJson);
        }

        // The gem loot definition has no secondary, so its authored values are the base row.
        if (token != null) return;
        Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
        Assert.That(definition.SellValuePerUnit, Is.EqualTo((int)row["sellValue"]), "asset sell " + lootId);
        Assert.That(definition.ObjectValue, Is.EqualTo((int)row["objectValue"]), "asset ObjectValue " + lootId);
    }

    [TestCaseSource(nameof(MaterialRows))]
    public void AMaterialRow_HasTheSellAndObjectValueOfTheRealLootAsset(string rowJson)
    {
        Assert.That(rowJson, Is.Not.Null, "backend/tests/fixtures/gem-economy-wire-contract.json is missing");
        JObject row = JObject.Parse(rowJson);
        string lootId = (string)row["lootId"];
        Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);

        Assert.That(definition.SellValuePerUnit, Is.EqualTo((int)row["sellValue"]), "sell " + lootId);
        Assert.That(definition.ObjectValue, Is.EqualTo((int)row["objectValue"]), "ObjectValue " + lootId);
        // The buy price of a material belongs to the Arcanist offers (TASK-350 T5), so only "never buyable" is checked here.
        if (row["buyPrice"].Type == JTokenType.Null) Assert.That(definition.BuyValuePerUnit, Is.EqualTo(0), "buy " + lootId);
    }

    [TestCaseSource(nameof(EquipmentRows))]
    public void AnEquipmentPiece_HasTheInstanceObjectValueOfTheServer(string pieceJson)
    {
        Assert.That(pieceJson, Is.Not.Null, "backend/tests/fixtures/gem-economy-wire-contract.json is missing");
        JObject piece = JObject.Parse(pieceJson);
        int schema = (int)Contract()["schema"];
        string name = (string)piece["name"];
        string lootId = (string)piece["lootId"];
        Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);

        // Through the same wire reader the Town profile uses, so the instance is exactly what the client would hold.
        var item = new JObject { ["lootId"] = lootId, ["amount"] = 1, ["slot"] = 0, ["instance"] = piece["instance"] };
        var items = JsonConvert.DeserializeObject<InventoryItemData[]>(new JArray(item).ToString());
        Assert.That(ApplicationStashServiceBootstrapper.TryNormalizeItems(items, Catalog, "stash", out List<StashItem> normalized, schema),
            Is.True, name);
        Assert.That(normalized.Count, Is.EqualTo(1), name);
        EquipmentInstance instance = normalized[0].Instance;
        Assert.That(instance, Is.Not.Null, name);

        NpcUpgradeSubject subject = NpcUpgradeSubject.From(definition, instance, schema);
        NpcUpgradeOperation operation = definition.Category == LootCategory.Weapon ? NpcUpgradeOperation.PrimaryScaling
            : GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind) && kind == GemSocketPieceKind.Shield
                ? NpcUpgradeOperation.UnlockSocket : NpcUpgradeOperation.ArmorLevel;
        var plenty = new Dictionary<string, int>
        {
            ["RES_RUNE_FRAGMENT"] = 99, ["RES_ETHER_DUST"] = 99, ["RES_BLACK_IRON"] = 99, ["RES_ANCIENT_ARMOR"] = 99, ["RES_TANNED_LEATHER"] = 99
        };
        int clientValue = NpcUpgradeRules.Preview(TownMerchantType.Blacksmith, operation, subject, 9999, plenty,
            new Dictionary<string, int>()).CurrentObjectValue;

        Assert.That(clientValue, Is.EqualTo((int)piece["objectValue"]), $"{name}: ObjectValue");
        Assert.That(clientValue, Is.EqualTo((int)piece["saleValue"]), $"{name}: the NPC pays the total ObjectValue");
    }

    [Test]
    public void EveryFixturePieceWithGems_IsWorthMoreThanItsBareSelf_ByExactlyTheGems()
    {
        // The parity above pins the totals; this pins that the gems are what the fixture adds, so a piece cannot match by luck.
        int schema = (int)Contract()["schema"];
        foreach (JToken piece in (JArray)Contract()["equipment"])
        {
            JToken modifiers = piece["instance"]["modifiers"];
            var gems = modifiers?["gems"] as JArray;
            if (gems == null || !gems.Any(gem => gem.Type == JTokenType.Object)) continue;

            int expected = 0;
            foreach (JToken gem in gems.Where(g => g.Type == JTokenType.Object))
            {
                Assert.That(GemCatalogRules.TryGetEntry((string)gem["lootId"], out GemCatalogEntry entry), Is.True);
                GemType secondary = GemType.None;
                if ((string)gem["secondaryEffect"] != null) GemCatalogRules.TryParseTypeToken((string)gem["secondaryEffect"], out secondary);
                expected += GemEconomyRules.GetObjectValue(entry, secondary);
            }

            var bare = (JObject)piece.DeepClone();
            foreach (JToken gem in bare["instance"]["modifiers"]["gems"].ToList())
                if (gem.Type == JTokenType.Object) gem.Replace(JValue.CreateNull());
            string lootId = (string)piece["lootId"];
            Assert.That(Catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);
            var items = JsonConvert.DeserializeObject<InventoryItemData[]>(new JArray(new JObject
            {
                ["lootId"] = lootId, ["amount"] = 1, ["slot"] = 0, ["instance"] = bare["instance"]
            }).ToString());
            Assert.That(ApplicationStashServiceBootstrapper.TryNormalizeItems(items, Catalog, "stash", out List<StashItem> normalized, schema), Is.True);
            int bareValue = NpcUpgradeRules.Preview(TownMerchantType.Blacksmith,
                definition.Category == LootCategory.Weapon ? NpcUpgradeOperation.PrimaryScaling : NpcUpgradeOperation.ArmorLevel,
                NpcUpgradeSubject.From(definition, normalized[0].Instance, schema), 9999, new Dictionary<string, int>(),
                new Dictionary<string, int>()).CurrentObjectValue;

            Assert.That((int)piece["objectValue"] - bareValue, Is.EqualTo(expected), (string)piece["name"]);
        }
    }
}
#endif
