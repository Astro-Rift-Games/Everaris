#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// US-95 / TASK-368 T2 (S2, Doc 09 §18.1 and §28.5): the five necklaces are real loot assets, registered in the production
    /// loot catalog and valid by the catalog's own validation. Backend ids are lowercase snake_case, as the armor templates.
    /// </summary>
    public sealed class NecklaceCatalogTests
    {
        private const string DefinitionFolder = "Assets/Scriptable Objects/Loot/Definitions/";
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string RaidLootValueCatalogPath = "Assets/Scriptable Objects/RaidLootValueCatalog.asset";
        private const long RaidLootPlaceholderValue = 100;
        private const int NecklaceObjectValue = 60;
        private const int NecklaceSellValue = 60;

        // The shop price follows "buyPrice = ceil(ObjectValue * 2.0)" of backend/src/config/shopCatalog.js, i.e. the 120 of S6.
        private const int NecklaceBuyValue = 120;

        private const string Vitality = "Collar de Vitalidad";
        private const string Endurance = "Collar de Resistencia";
        private const string Arcane = "Collar Arcano";
        private const string Protection = "Collar de Protección";
        private const string Mystic = "Collar Místico";

        [TestCase("vitality_necklace", "VitalityNecklace", Vitality, NecklaceBonusType.MaximumHealth, 15)]
        [TestCase("endurance_necklace", "EnduranceNecklace", Endurance, NecklaceBonusType.MaximumStamina, 15)]
        [TestCase("arcane_necklace", "ArcaneNecklace", Arcane, NecklaceBonusType.MaximumMana, 15)]
        [TestCase("protection_necklace", "ProtectionNecklace", Protection, NecklaceBonusType.PhysicalDefense, 10)]
        [TestCase("mystic_necklace", "MysticNecklace", Mystic, NecklaceBonusType.MagicalDefense, 10)]
        public void Necklace_HasItsExactBonusAndEconomy_AndIsRegisteredInTheCatalog(
            string id, string assetName, string displayName, NecklaceBonusType bonus, int amount)
        {
            var loot = AssetDatabase.LoadAssetAtPath<LootDefinition>($"{DefinitionFolder}{assetName}.asset");
            Assert.That(loot, Is.Not.Null, $"Missing loot asset {assetName}.");

            Assert.That(loot.Id, Is.EqualTo(id));
            Assert.That(loot.DisplayName, Is.EqualTo(displayName));
            Assert.That(loot.Category, Is.EqualTo(LootCategory.Necklace));
            Assert.That(loot.ObjectValue, Is.EqualTo(NecklaceObjectValue), "ObjectValue");
            Assert.That(loot.SellValuePerUnit, Is.EqualTo(NecklaceSellValue), "SellValuePerUnit");
            Assert.That(loot.BuyValuePerUnit, Is.EqualTo(NecklaceBuyValue), "BuyValuePerUnit");
            Assert.That(loot.StackMax, Is.EqualTo(1), "StackMax");
            Assert.That(loot.DefaultPickupQuantity, Is.EqualTo(1), "DefaultPickupQuantity");
            // Necklaces are obtained at the Arcanist only; no live document defines them as Dungeon loot (TASK-368 open decision).
            Assert.That(loot.CanBeFoundInDungeon, Is.False, "CanBeFoundInDungeon");
            Assert.That(loot.WorldSprite, Is.Not.Null, "WorldSprite");
            Assert.That(loot.Icon, Is.Not.Null, "Icon");
            Assert.That(loot.TryValidate(out string lootError), Is.True, lootError);

            Assert.That(loot.WeaponDefinition, Is.Null);
            Assert.That(loot.ShieldDefinition, Is.Null);
            Assert.That(loot.ArmorDefinition, Is.Null);
            NecklaceDefinition necklace = loot.NecklaceDefinition;
            Assert.That(necklace, Is.Not.Null, "NecklaceDefinition");
            Assert.That(necklace.BonusType, Is.EqualTo(bonus), "BonusType");
            Assert.That(necklace.Amount, Is.EqualTo(amount), "Amount");
            Assert.That(necklace.TryValidate(out string necklaceError), Is.True, necklaceError);
            Assert.That(AssetDatabase.GetAssetPath(necklace), Is.EqualTo($"{DefinitionFolder}{assetName}Definition.asset"));

            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(catalog, Is.Not.Null, "Missing LootDefinitionCatalog asset.");
            Assert.That(catalog.TryGet(id, out LootDefinition registered), Is.True, $"{id} is not registered in the loot catalog.");
            Assert.That(registered, Is.SameAs(loot));
        }

        [TestCase("VitalityNecklace")]
        [TestCase("EnduranceNecklace")]
        [TestCase("ArcaneNecklace")]
        [TestCase("ProtectionNecklace")]
        [TestCase("MysticNecklace")]
        public void Necklace_IsCoveredByTheRaidLootValueCatalog_AtThePlaceholderValue(string assetName)
        {
            // Every non-training loot needs a Raid loot Value entry; non-gem loot keeps the placeholder 100 (RaidLootValueCatalogTests).
            var loot = AssetDatabase.LoadAssetAtPath<LootDefinition>($"{DefinitionFolder}{assetName}.asset");
            Assert.That(loot, Is.Not.Null, $"Missing loot asset {assetName}.");
            var values = AssetDatabase.LoadAssetAtPath<RaidLootValueCatalog>(RaidLootValueCatalogPath);
            Assert.That(values, Is.Not.Null, "Missing RaidLootValueCatalog asset.");

            Assert.That(values.TryGetValuePerUnit(loot.LootId, out long value), Is.True, $"{loot.Id} has no Raid loot Value entry.");
            Assert.That(value, Is.EqualTo(RaidLootPlaceholderValue));
        }

        [Test]
        public void Catalog_StaysValid_AndHoldsExactlyTheFiveNecklaces()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(catalog, Is.Not.Null, "Missing LootDefinitionCatalog asset.");

            Assert.That(catalog.TryValidate(out string error), Is.True, error);

            var necklaceIds = new List<string>();
            for (int index = 0; index < catalog.DefinitionCount; index++)
            {
                Assert.That(catalog.TryGetByIndex(index, out LootDefinition definition), Is.True, index.ToString());
                if (definition.Category == LootCategory.Necklace) necklaceIds.Add(definition.Id);
            }

            Assert.That(necklaceIds, Is.EquivalentTo(new[]
            {
                "vitality_necklace", "endurance_necklace", "arcane_necklace", "protection_necklace", "mystic_necklace"
            }));
        }
    }
}
#endif
