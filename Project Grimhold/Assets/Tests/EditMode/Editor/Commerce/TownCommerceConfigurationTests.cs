using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public class TownCommerceConfigurationTests
{
    private const string AssetPath = "Assets/Scriptable Objects/Commerce/TownCommerceConfiguration.asset";

    [Test]
    public void ConfigurationAsset_ExistsAndPassesValidation()
    {
        var config = AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>(AssetPath);
        Assert.That(config, Is.Not.Null, $"Expected TownCommerceConfiguration asset at {AssetPath}");

        bool isValid = config.TryValidate(out string error);
        Assert.That(isValid, Is.True, $"Configuration validation failed: {error}");
        Assert.That(error, Is.Empty);
    }

    [Test]
    public void ConfigurationAsset_ContainsDoc23AuthoritativePoolsAndMultipliers()
    {
        var config = AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>(AssetPath);
        Assert.That(config, Is.Not.Null);

        Assert.That(config.BuyPriceMultiplier, Is.EqualTo(2.0f));
        Assert.That(config.RegularSellMultiplier, Is.EqualTo(1.0f));
        Assert.That(config.DemandSellMultiplier, Is.EqualTo(1.2f));
        Assert.That(config.BuybackPriceMultiplier, Is.EqualTo(1.5f));
        Assert.That(config.MaxBuybackEntries, Is.EqualTo(16));

        Assert.That(config.NormalWeaponsCount, Is.EqualTo(3));
        Assert.That(config.SpecialWeaponsCount, Is.EqualTo(1));
        Assert.That(config.ArmorsCount, Is.EqualTo(3));
        Assert.That(config.UtilitiesCount, Is.EqualTo(2));
        Assert.That(config.DemandItemsCount, Is.EqualTo(3));

        Assert.That(config.PermanentOffers.Count, Is.EqualTo(4), "Expected 3 permanent offers (Doc 23 section 5.1) plus the Rune Fragment (TASK-350)");
        Assert.That(config.PhysicalWeaponsPool.Count, Is.EqualTo(7), "Expected 7 physical weapons (Doc 23 §6.1)");
        Assert.That(config.MagicalWeaponsPool.Count, Is.EqualTo(5), "Expected 5 magical weapons (Doc 23 §6.1)");
        Assert.That(config.ArmorsPool.Count, Is.EqualTo(24), "Expected 24 armor pieces (Doc 23 §6.2)");
        Assert.That(config.UtilitiesPool.Count, Is.EqualTo(3), "Expected 3 utilities (Doc 23 §5.5)");
        Assert.That(config.DemandCandidatesPool.Count, Is.EqualTo(29), "Expected 29 demand candidates (Doc 23 §7)");
        Assert.That(config.SpecialModifiers.Count, Is.EqualTo(4), "Expected 4 special modifier options (Doc 23 §5.6)");
    }

    [Test]
    public void ExportToJson_ProducesValidJsonStructure()
    {
        var config = AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>(AssetPath);
        Assert.That(config, Is.Not.Null);

        string json = config.ExportToJson();
        Assert.That(json, Is.Not.Null.And.Not.Empty);
        Assert.That(json, Does.Contain("\"multipliers\""));
        Assert.That(json, Does.Contain("\"pools\""));
        Assert.That(json, Does.Contain("\"physicalWeapons\""));
        Assert.That(json, Does.Contain("\"magicalWeapons\""));
        Assert.That(json, Does.Contain("\"armors\""));
        Assert.That(json, Does.Contain("\"utilities\""));
        Assert.That(json, Does.Contain("\"demandCandidates\""));
        Assert.That(json, Does.Contain("\"specialModifiers\""));
    }

    [Test]
    public void BuildInitialStockForMerchant_BuildsValidNonEmptyStockForEveryMerchantType()
    {
        var config = AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>(AssetPath);
        Assert.That(config, Is.Not.Null);

        // General Merchant
        var generalStock = config.BuildInitialStockForMerchant(TownMerchantType.General);
        Assert.That(generalStock.Count, Is.GreaterThan(0));
        Assert.That(generalStock.Count, Is.LessThanOrEqualTo(16));
        bool hasGeneralItems = generalStock.TrueForAll(s => MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.General, s.Item));
        Assert.That(hasGeneralItems, Is.True, "General merchant stock should contain only allowed general items");

        // Blacksmith
        var blacksmithStock = config.BuildInitialStockForMerchant(TownMerchantType.Blacksmith);
        Assert.That(blacksmithStock.Count, Is.GreaterThan(0));
        Assert.That(blacksmithStock.Count, Is.LessThanOrEqualTo(16));
        bool hasBlacksmithItems = blacksmithStock.TrueForAll(s => MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Blacksmith, s.Item));
        Assert.That(hasBlacksmithItems, Is.True, "Blacksmith stock should contain only allowed physical weapons and armors");

        // Arcanist
        var arcanistStock = config.BuildInitialStockForMerchant(TownMerchantType.Arcanist);
        Assert.That(arcanistStock.Count, Is.GreaterThan(0));
        Assert.That(arcanistStock.Count, Is.LessThanOrEqualTo(16));
        bool hasArcanistItems = arcanistStock.TrueForAll(s => MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Arcanist, s.Item));
        Assert.That(hasArcanistItems, Is.True, "Arcanist stock should contain only allowed magical weapons");
    }

    [Test]
    public void MerchantNetworkController_InitializesAppropriateStockForEveryMerchantType()
    {
        var config = AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>(AssetPath);
        Assert.That(config, Is.Not.Null);

        var go = new GameObject("TestMerchant");
        try
        {
            var merchant = go.AddComponent<TownMerchantNetworkController>();
            merchant.CommerceConfig = config;

            // 1. Blacksmith initialization
            merchant.MerchantType = TownMerchantType.Blacksmith;
            merchant.InitializeStockFromConfiguration();
            Assert.That(merchant.Stock, Is.Not.Null.And.Not.Empty);
            Assert.That(merchant.Stock.Count, Is.LessThanOrEqualTo(16));
            bool allBlacksmith = true;
            foreach (var item in merchant.Stock)
            {
                if (!MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Blacksmith, item.Item))
                {
                    allBlacksmith = false;
                    break;
                }
            }
            Assert.That(allBlacksmith, Is.True, "Blacksmith must only stock allowed weapons/armors");

            // 2. Arcanist initialization (switching merchant type must re-initialize because previous stock had blacksmith items)
            merchant.MerchantType = TownMerchantType.Arcanist;
            merchant.InitializeStockFromConfiguration();
            Assert.That(merchant.Stock, Is.Not.Null.And.Not.Empty);
            Assert.That(merchant.Stock.Count, Is.LessThanOrEqualTo(16));
            bool allArcanist = true;
            foreach (var item in merchant.Stock)
            {
                if (!MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.Arcanist, item.Item))
                {
                    allArcanist = false;
                    break;
                }
            }
            Assert.That(allArcanist, Is.True, "Arcanist must only stock allowed magical weapons");

            // 3. General Merchant initialization
            merchant.MerchantType = TownMerchantType.General;
            merchant.InitializeStockFromConfiguration();
            Assert.That(merchant.Stock, Is.Not.Null.And.Not.Empty);
            Assert.That(merchant.Stock.Count, Is.LessThanOrEqualTo(16));
            bool allGeneral = true;
            foreach (var item in merchant.Stock)
            {
                if (!MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(TownMerchantType.General, item.Item))
                {
                    allGeneral = false;
                    break;
                }
            }
            Assert.That(allGeneral, Is.True, "General merchant must only stock allowed general items");
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }

    // ---- US-95 T5 (S6, P1): the weekly necklace of the Arcanist --------------------------------------------------------------------

    private static readonly string[] NecklacePoolIds =
        { "vitality_necklace", "endurance_necklace", "arcane_necklace", "protection_necklace", "mystic_necklace" };

    private static string BackendConfigPath =>
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "backend", "src", "config", "commerceConfig.json"));

    private static TownCommerceConfiguration LoadAsset()
    {
        var config = AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>(AssetPath);
        Assert.That(config, Is.Not.Null, $"Expected TownCommerceConfiguration asset at {AssetPath}");
        return config;
    }

    private static LootDefinition NecklaceAsset(string id)
    {
        string name = string.Concat(id.Split('_').Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1)));
        var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>($"Assets/Scriptable Objects/Loot/Definitions/{name}.asset");
        Assert.That(definition, Is.Not.Null, name);
        return definition;
    }

    [Test]
    public void ConfigurationAsset_HoldsTheFiveNecklacesOfThePool_AndOneWeeklyOffer()
    {
        TownCommerceConfiguration config = LoadAsset();

        Assert.That(config.NecklacesPool.Select(d => d.Id), Is.EqualTo(NecklacePoolIds), "Doc 23 section 5.4.1: a pool of 5, in the backend's order");
        Assert.That(config.NecklacesPool.All(d => d.Category == LootCategory.Necklace), Is.True);
        Assert.That(config.NecklacesCount, Is.EqualTo(1), "one weekly offer");
        Assert.That(config.TryValidate(out string error), Is.True, error);
    }

    [Test]
    public void ExportToJson_EmitsTheNecklaceCountAndPool_LastInTheirObjects_WithTheBackendFilesValues()
    {
        TownCommerceConfiguration config = LoadAsset();
        JObject exported = JObject.Parse(config.ExportToJson());
        JObject file = JObject.Parse(File.ReadAllText(BackendConfigPath));

        Assert.That((int)exported["rotationCounts"]["necklaces"], Is.EqualTo(1));
        Assert.That(exported["pools"]["necklaces"].Select(t => (string)t), Is.EqualTo(NecklacePoolIds));
        Assert.That(((JObject)exported["rotationCounts"]).Properties().Last().Name, Is.EqualTo("necklaces"), "appended last, as in the backend file");
        Assert.That(((JObject)exported["pools"]).Properties().Last().Name, Is.EqualTo("necklaces"), "appended last, as in the backend file");

        // The sections the export owns are the backend file's own, key by key and in the same order.
        foreach (string section in new[] { "multipliers", "rotationCounts", "pools" })
        {
            Assert.That(((JObject)exported[section]).Properties().Select(p => p.Name), Is.EqualTo(((JObject)file[section]).Properties().Select(p => p.Name)),
                $"{section}: key order");
            Assert.That(JToken.DeepEquals(exported[section], file[section]), Is.True, $"{section}: values");
        }
    }

    [Test]
    public void TheArcanistsLocalStock_NeverHoldsANecklace_TheOfferIsTheBackends()
    {
        TownCommerceConfiguration config = LoadAsset();

        foreach (TownMerchantType merchant in new[] { TownMerchantType.General, TownMerchantType.Blacksmith, TownMerchantType.Arcanist })
        {
            Assert.That(config.BuildInitialStockForMerchant(merchant).Any(s => s.Item != null && s.Item.Category == LootCategory.Necklace), Is.False, merchant.ToString());
        }
    }

    [Test]
    public void Validation_AcceptsTheFiveNecklacesAndACountUpToThePoolSize()
    {
        foreach (int count in new[] { 1, 5 })
        {
            Assert.That(Validate(NecklacePoolIds.Select(NecklaceAsset).ToArray(), count, out string error), Is.True, $"count {count}: {error}");
        }
    }

    [Test]
    public void Validation_RejectsAnEmptyNecklacePool()
    {
        Assert.That(Validate(new LootDefinition[0], 1, out string error), Is.False);
        Assert.That(error, Does.Contain("NecklacesPool"));
    }

    [Test]
    public void Validation_RejectsAnUnassignedNecklaceReference()
    {
        LootDefinition[] pool = NecklacePoolIds.Select(NecklaceAsset).ToArray();
        pool[2] = null;

        Assert.That(Validate(pool, 1, out string error), Is.False);
        Assert.That(error, Does.Contain("NecklacesPool"));
    }

    [Test]
    public void Validation_RejectsADuplicateNecklace()
    {
        LootDefinition[] pool = NecklacePoolIds.Select(NecklaceAsset).ToArray();
        pool[4] = pool[0];

        Assert.That(Validate(pool, 1, out string error), Is.False);
        Assert.That(error, Does.Contain("NecklacesPool").And.Contain("vitality_necklace"));
    }

    [Test]
    public void Validation_RejectsAnItemThatIsNotANecklace()
    {
        LootDefinition[] pool = NecklacePoolIds.Select(NecklaceAsset).ToArray();
        pool[1] = LoadAsset().PhysicalWeaponsPool[0];

        Assert.That(Validate(pool, 1, out string error), Is.False);
        Assert.That(error, Does.Contain("NecklacesPool").And.Contain(LoadAsset().PhysicalWeaponsPool[0].Id));
    }

    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(6)]
    public void Validation_RejectsARotationCountBelowOneOrAboveThePoolSize(int count)
    {
        Assert.That(Validate(NecklacePoolIds.Select(NecklaceAsset).ToArray(), count, out string error), Is.False);
        Assert.That(error, Does.Contain("NecklacesCount"));
    }

    // Validates a copy of the asset with its necklace fields replaced; the asset itself is never touched.
    private static bool Validate(LootDefinition[] pool, int count, out string error)
    {
        TownCommerceConfiguration copy = Object.Instantiate(LoadAsset());
        try
        {
            var serialized = new SerializedObject(copy);
            SerializedProperty poolProperty = serialized.FindProperty("_necklacesPool");
            Assert.That(poolProperty, Is.Not.Null, "_necklacesPool is a serialized field");
            poolProperty.arraySize = pool.Length;
            for (int i = 0; i < pool.Length; i++) poolProperty.GetArrayElementAtIndex(i).objectReferenceValue = pool[i];
            SerializedProperty countProperty = serialized.FindProperty("_necklacesCount");
            Assert.That(countProperty, Is.Not.Null, "_necklacesCount is a serialized field");
            countProperty.intValue = count;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return copy.TryValidate(out error);
        }
        finally { Object.DestroyImmediate(copy); }
    }
}
