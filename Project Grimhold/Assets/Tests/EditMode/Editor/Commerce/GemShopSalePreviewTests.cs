#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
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
/// TASK-350 T5 (S4, S5, S7): the sale preview prices the instance the sale will send, like the backend: a loose gem by its table
/// value with its secondary effect, a piece by the total ObjectValue of its Town instance (installed gems included), anything else as
/// before, with the weekly demand bonus where it applied. The preview is a prediction; the applied result is always the server's.
/// </summary>
public sealed class GemShopSalePreviewTests
{
    private const string Fragment = "GEM_SWIFTNESS_FRAGMENT";
    private const string PerfectFortitude = "GEM_FORTITUDE_PERFECT";
    private const string Breastplate = "heavy_armor_breastplate";
    private const string GemInstanceId = "aaaaaaaaaaaaaaaaaaaaaaa1";
    private const string PieceId = "bbbbbbbbbbbbbbbbbbbbbbb1";

    private LootDefinitionCatalog _realCatalog;
    private LootDefinitionCatalog _catalog;

    [OneTimeSetUp]
    public void LoadCatalog() => _realCatalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    [SetUp]
    public void SetUp()
    {
        // The asset values of the sizes, so the instance (not the template) is what makes a difference.
        _catalog = MerchantTestContent.CreateCatalog(
            MerchantTestContent.CreateDefinition(Fragment, buyValue: 0, sellValue: 15),
            MerchantTestContent.CreateDefinition(PerfectFortitude, buyValue: 0, sellValue: 825),
            MerchantTestContent.CreateDefinition("RES_WITHERED_BONE", buyValue: 5, sellValue: 10));
    }

    private static GemInstance Instance(string id, GemType secondary)
    {
        Assert.That(GemInstance.TryCreate(id, GemOrigin.Town, secondary, out GemInstance instance, out string error), Is.True, error);
        return instance;
    }

    private static StashItem GemAt(int slot, string lootId, string instanceId, GemType secondary = GemType.None) =>
        new(new LootId(lootId), 1, slot, null, string.Empty, string.Empty, Instance(instanceId, secondary));

    private static TownInventoryProjection Town(params StashItem[] items) =>
        new(items.Select(i => new LootEntry(i.LootId, i.Amount)).ToList(), items.ToList());

    private static string IdFor(int n) => n.ToString("x24");

    private static long SalePreview(LootDefinitionCatalog catalog, IReadOnlyList<LootEntry> inventory, string lootId, int amount = 1,
        TownMerchantType? merchant = null, Func<LootId, bool> isDemand = null, int capacity = 20)
    {
        var draft = new MerchantTradeDraft();
        Assert.That(draft.TryAddSale(new LootId(lootId), amount), Is.True);
        MerchantTradePreview preview = MerchantTradePreview.Calculate(inventory, capacity, 0, draft, _ => 0, catalog, null, merchant, isDemand);
        Assert.That(preview.Blocks, Is.Empty, string.Join(",", preview.Blocks.Select(b => b.Reason)));
        return preview.SaleTotal;
    }

    // ---- loose gems -------------------------------------------------------------------------------------------------------------

    [Test]
    public void AFragmento_PreviewsFifteen()
    {
        Assert.That(SalePreview(_catalog, Town(GemAt(0, Fragment, IdFor(1))), Fragment), Is.EqualTo(15));
    }

    [Test]
    public void APerfectaWithoutSecondary_PreviewsEightHundredTwentyFive()
    {
        Assert.That(SalePreview(_catalog, Town(GemAt(0, PerfectFortitude, IdFor(1))), PerfectFortitude), Is.EqualTo(825));
    }

    [Test]
    public void APerfectaWithAConventionalSecondary_PreviewsOneThousandFifty()
    {
        Assert.That(SalePreview(_catalog, Town(GemAt(0, PerfectFortitude, IdFor(1), GemType.Swiftness)), PerfectFortitude), Is.EqualTo(1050));
    }

    [Test]
    public void APerfectaWithASpecialSecondary_PreviewsOneThousandThreeHundred()
    {
        Assert.That(SalePreview(_catalog, Town(GemAt(0, PerfectFortitude, IdFor(1), GemType.Healing)), PerfectFortitude), Is.EqualTo(1300));
    }

    [Test]
    public void WithTwoPerfectas_ThePreviewPricesTheLowestSlot_TheOneTheSaleWillSend()
    {
        TownInventoryProjection secondaryFirst = Town(
            GemAt(2, PerfectFortitude, IdFor(1), GemType.Swiftness), GemAt(5, PerfectFortitude, IdFor(2)));
        TownInventoryProjection plainFirst = Town(
            GemAt(5, PerfectFortitude, IdFor(1), GemType.Swiftness), GemAt(2, PerfectFortitude, IdFor(2)));

        Assert.That(SalePreview(_catalog, secondaryFirst, PerfectFortitude), Is.EqualTo(1050));
        Assert.That(SalePreview(_catalog, plainFirst, PerfectFortitude), Is.EqualTo(825));
    }

    [Test]
    public void AGemWithoutInstanceData_PreviewsItsSizeValue()
    {
        var plain = new List<LootEntry> { new(new LootId(PerfectFortitude), 1) };
        Assert.That(SalePreview(_catalog, plain, PerfectFortitude), Is.EqualTo(825));
    }

    // ---- pieces -----------------------------------------------------------------------------------------------------------------

    private EquipmentInstance PieceWith(GemSize? installed)
    {
        GemSocketSet sockets;
        if (installed.HasValue)
        {
            Assert.That(GemCatalogRules.TryGetEntry(GemType.Fortitude, installed.Value, out GemCatalogEntry entry), Is.True);
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), Instance(GemInstanceId, GemType.None),
                out WeaponGemSocket socket, out string error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { socket, default }, out sockets, out error), Is.True, error);
        }
        else
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new WeaponGemSocket[] { default, default }, out sockets,
                out string error), Is.True, error);
        }

        return new EquipmentInstance(PieceId, null, 0, sockets);
    }

    private static TownInventoryProjection PieceInventory(EquipmentInstance instance) =>
        Town(new StashItem(new LootId(Breastplate), 1, 0, instance));

    [Test]
    public void APieceWithAnInstalledGema_PreviewsItsTotalObjectValue_TheGemAdding180()
    {
        Assert.That(_realCatalog.TryGet(Breastplate, out LootDefinition definition), Is.True);

        long withGem = SalePreview(_realCatalog, PieceInventory(PieceWith(GemSize.Gem)), Breastplate, merchant: TownMerchantType.Blacksmith);
        long bare = SalePreview(_realCatalog, PieceInventory(PieceWith(null)), Breastplate, merchant: TownMerchantType.Blacksmith);

        Assert.That(withGem, Is.EqualTo(definition.ObjectValue + 180));
        Assert.That(withGem - bare, Is.EqualTo(180));
    }

    [Test]
    public void APieceWithoutGems_PreviewsWhatItPreviewedBefore()
    {
        Assert.That(_realCatalog.TryGet(Breastplate, out LootDefinition definition), Is.True);
        var withoutInstanceData = new List<LootEntry> { new(new LootId(Breastplate), 1) };

        Assert.That(SalePreview(_realCatalog, withoutInstanceData, Breastplate, merchant: TownMerchantType.Blacksmith),
            Is.EqualTo(definition.SellValuePerUnit));
        Assert.That(SalePreview(_realCatalog, PieceInventory(PieceWith(null)), Breastplate, merchant: TownMerchantType.Blacksmith),
            Is.EqualTo(definition.SellValuePerUnit), "a bare instance is worth its template");
    }

    [Test]
    public void ANonGemItem_PreviewsItsTemplateSellValue_AndTheDemandBonusStillApplies()
    {
        var bones = new List<LootEntry> { new(new LootId("RES_WITHERED_BONE"), 3) };

        Assert.That(SalePreview(_catalog, bones, "RES_WITHERED_BONE", 2), Is.EqualTo(20));
        Assert.That(SalePreview(_catalog, bones, "RES_WITHERED_BONE", 2, isDemand: id => id.Value == "RES_WITHERED_BONE"),
            Is.EqualTo(24), "floor(ObjectValue 10 x 1.2) x 2");
    }

    // ---- the demand bonus is over the listed sale value, like the server (unitSaleValue) -----------------------------------------

    [TestCase("RES_RUNE_FRAGMENT", 12, 14)]
    [TestCase("RES_ATTUNEMENT_GEM", 75, 90)]
    public void TheGemMaterials_PreviewTheirListedValue_AndTheDemandBonusOverIt(string id, int listed, int inDemand)
    {
        var inventory = new List<LootEntry> { new(new LootId(id), 1) };

        Assert.That(SalePreview(_realCatalog, inventory, id), Is.EqualTo(listed));
        Assert.That(SalePreview(_realCatalog, inventory, id, isDemand: lootId => lootId.Value == id), Is.EqualTo(inDemand),
            "floor(listed x 1.2): the server pays the bonus over the sale value, not over the ObjectValue");
    }

    [Test]
    public void EveryDemandCandidateOfTheConfiguration_PreviewsOverItsListedValue_AndOnlyTheTwoGemMaterialsMoved()
    {
        var config = AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>("Assets/Scriptable Objects/Commerce/TownCommerceConfiguration.asset");
        Assert.That(config.DemandCandidatesPool, Is.Not.Empty);
        var moved = new HashSet<string> { "RES_RUNE_FRAGMENT", "RES_ATTUNEMENT_GEM" };
        int checkedMaterials = 0;

        foreach (LootDefinition definition in config.DemandCandidatesPool)
        {
            var entry = new StashItem(new LootId(definition.Id), 1);
            int previous = (int)Math.Floor(definition.ObjectValue * 1.2f);

            Assert.That(MerchantSalePricing.UnitSellValue(definition, entry, isDemand: true),
                Is.EqualTo((int)Math.Floor(definition.SellValuePerUnit * 1.2f)), definition.Id);
            Assert.That(MerchantSalePricing.UnitSellValue(definition, entry, isDemand: false), Is.EqualTo(definition.SellValuePerUnit), definition.Id);
            if (moved.Contains(definition.Id))
            {
                checkedMaterials++;
                Assert.That(definition.SellValuePerUnit, Is.Not.EqualTo(definition.ObjectValue), definition.Id);
            }
            else
            {
                Assert.That(MerchantSalePricing.UnitSellValue(definition, entry, isDemand: true), Is.EqualTo(previous),
                    $"{definition.Id} previews exactly what it previewed before");
            }
        }

        Assert.That(checkedMaterials, Is.GreaterThan(0), "the Attunement Gem is a demand candidate (Game Design decision pending)");
    }

    // ---- the Town instance value (backend parity) -------------------------------------------------------------------------------

    private static string ContractPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "tests", "fixtures", "gem-economy-wire-contract.json"));

    private static IEnumerable<TestCaseData> EquipmentRows()
    {
        if (!File.Exists(ContractPath))
        {
            yield return new TestCaseData(null).SetName("ContractFileIsMissing");
            yield break;
        }

        foreach (JToken row in (JArray)JObject.Parse(File.ReadAllText(ContractPath))["equipment"])
            yield return new TestCaseData(row.ToString(Formatting.None)).SetName($"equipment_{(string)row["name"]}");
    }

    [TestCaseSource(nameof(EquipmentRows))]
    public void TheTownInstanceValue_EqualsTheServersSaleValue_ForEveryFixturePiece(string pieceJson)
    {
        Assert.That(pieceJson, Is.Not.Null, "backend/tests/fixtures/gem-economy-wire-contract.json is missing");
        JObject piece = JObject.Parse(pieceJson);
        int schema = (int)JObject.Parse(File.ReadAllText(ContractPath))["schema"];
        string lootId = (string)piece["lootId"];
        Assert.That(_realCatalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);

        var item = new JObject { ["lootId"] = lootId, ["amount"] = 1, ["slot"] = 0, ["instance"] = piece["instance"] };
        var items = JsonConvert.DeserializeObject<InventoryItemData[]>(new JArray(item).ToString());
        Assert.That(ApplicationStashServiceBootstrapper.TryNormalizeItems(items, _realCatalog, "stash", out List<StashItem> normalized, schema),
            Is.True);

        int value = NpcUpgradeRules.GetObjectValue(NpcUpgradeSubject.From(definition, normalized[0].Instance, schema));
        Assert.That(value, Is.EqualTo((int)piece["saleValue"]), (string)piece["name"]);
        Assert.That(MerchantSalePricing.UnitSellValue(definition, normalized[0], isDemand: false), Is.EqualTo((int)piece["saleValue"]),
            (string)piece["name"]);
    }

    // ---- who accepts gems ---------------------------------------------------------------------------------------------------------

    [Test]
    public void TheArcanistAcceptsEveryGemSale_TheBlacksmithDoesNot_TheGeneralAsBefore()
    {
        foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
        {
            Assert.That(_realCatalog.TryGet(entry.Id, out LootDefinition gem), Is.True, entry.Id);
            Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Arcanist, gem), Is.True, entry.Id);
            Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Blacksmith, gem), Is.False, entry.Id);
            Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.General, gem), Is.True, entry.Id);
        }
    }

    [Test]
    public void TheArcanistStillRejectsNonGemMaterials_AndKeepsBuyingMagicalWeapons()
    {
        Assert.That(_realCatalog.TryGet("RES_RUNE_FRAGMENT", out LootDefinition material), Is.True);
        Assert.That(_realCatalog.TryGet("magic_wand", out LootDefinition wand), Is.True);

        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Arcanist, material), Is.False);
        Assert.That(MerchantSpecializationPolicy.IsAllowedToSellToMerchant(TownMerchantType.Arcanist, wand), Is.True);
    }
}
#endif
