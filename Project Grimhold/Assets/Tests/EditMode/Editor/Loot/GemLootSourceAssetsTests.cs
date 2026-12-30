#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// TASK-350 S1 and S2 over the production assets: the source profiles of Doc 25 section 4, their assignment to each loot
    /// source, and the two Altar materials in the tables. Material rates are provisional (the Doc gives none).
    /// </summary>
    public sealed class GemLootSourceAssetsTests
    {
        private const string ProfilesFolder = "Assets/Scriptable Objects/Loot/GemLoot/";
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string TablesFolder = "Assets/Scriptable Objects/Loot/Tables/";

        private static GemLootSourceProfile Profile(string name) =>
            AssetDatabase.LoadAssetAtPath<GemLootSourceProfile>($"{ProfilesFolder}GemLootProfile_{name}.asset");

        private static GameObject Prefab(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            return prefab;
        }

        // TASK-364: the family split of the current Doc 25 section 4 table; the chances are unchanged.
        [TestCase("CommonEnemy", 500, 9000, 1000, 0)]
        [TestCase("EliteEnemy", 1500, 7000, 2000, 1000)]
        [TestCase("CommonContainer", 800, 8500, 1500, 0)]
        [TestCase("ValuableContainer", 2000, 7500, 2500, 0)]
        [TestCase("PoiTreasure", 4500, 5000, 3000, 2000)]
        public void ProfileAsset_HoldsTheDocRow(string name, int chance, int conventional, int elemental, int special)
        {
            GemLootSourceProfile profile = Profile(name);

            Assert.That(profile, Is.Not.Null, name);
            Assert.That(profile.Values, Is.EqualTo(new GemLootProfileValues(chance, conventional, elemental, special)));
            Assert.That(profile.Values.TryValidate(out string error), Is.True, error);
        }

        [Test]
        public void EveryProfile_ResolvesAgainstTheProductionCatalog()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            foreach (string name in new[] { "CommonEnemy", "EliteEnemy", "CommonContainer", "ValuableContainer", "PoiTreasure" })
            {
                Assert.That(GemLootValidation.TryCreateSnapshot(Profile(name), catalog, out _, out string error), Is.True, $"{name}: {error}");
            }
        }

        [TestCase("Assets/Prefabs/LootContainer.prefab", "CommonContainer")]
        [TestCase("Assets/Prefabs/LockedChest.prefab", "ValuableContainer")]
        [TestCase("Assets/Prefabs/CoffinLootContainer.prefab", "ValuableContainer")]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemy.prefab", "CommonEnemy")]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab", "CommonEnemy")]
        [TestCase("Assets/Prefabs/Enemies/Slimes/BlueSlime.prefab", "CommonEnemy")]
        [TestCase("Assets/Prefabs/Enemies/Slimes/GreenSlime.prefab", "CommonEnemy")]
        [TestCase("Assets/Prefabs/Enemies/Slimes/RedSlime.prefab", "CommonEnemy")]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab", "EliteEnemy")]
        public void ContainerAndEnemyPrefabs_ReferenceTheProfileOfTheirSource(string path, string profileName)
        {
            var config = Prefab(path).GetComponent<LootContainerRandomContentConfig>();

            Assert.That(config, Is.Not.Null, path);
            Assert.That(config.GemProfile, Is.SameAs(Profile(profileName)), path);
        }

        [TestCase("Assets/Prefabs/BreakableObject.prefab", "CommonContainer")]
        [TestCase("Assets/Prefabs/JarBreakable.prefab", "CommonContainer")]
        public void BreakablePrefabs_ReferenceTheCommonContainerProfile(string path, string profileName)
        {
            var breakable = Prefab(path).GetComponent<BreakableObject>();

            Assert.That(breakable, Is.Not.Null, path);
            Assert.That(breakable.GemProfile, Is.SameAs(Profile(profileName)), path);
        }

        [Test]
        public void ValuableAndCommonContainers_ShareOneContentTable_ButNotOneProfile()
        {
            var common = Prefab("Assets/Prefabs/LootContainer.prefab").GetComponent<LootContainerRandomContentConfig>();
            var locked = Prefab("Assets/Prefabs/LockedChest.prefab").GetComponent<LootContainerRandomContentConfig>();

            Assert.That(locked.Table, Is.SameAs(common.Table));
            Assert.That(locked.GemProfile, Is.Not.SameAs(common.GemProfile));
        }

        [Test]
        public void NoSourceReferencesThePoiTreasureProfile_YetBecauseTheGameHasNoSuchSource()
        {
            GemLootSourceProfile poi = Profile("PoiTreasure");
            Assert.That(poi, Is.Not.Null);
            var referencing = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;
                foreach (LootContainerRandomContentConfig config in prefab.GetComponentsInChildren<LootContainerRandomContentConfig>(true))
                    if (config.GemProfile == poi) referencing.Add(path);
                foreach (BreakableObject breakable in prefab.GetComponentsInChildren<BreakableObject>(true))
                    if (breakable.GemProfile == poi) referencing.Add(path);
            }

            Assert.That(referencing, Is.Empty);
        }

        [TestCase("DefaultLootContainerContentTable")]
        [TestCase("EnemyLootContainerContentTable")]
        [TestCase("SpecterLootContainerContentTable")]
        public void ProductionTables_ListNoGemDefinition_BecauseGemsComeFromTheSourceProfile(string tableName)
        {
            var table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>($"{TablesFolder}{tableName}.asset");

            Assert.That(table.Entries.Where(entry => entry.Definition.GemDefinition != null).Select(entry => entry.Definition.Id),
                Is.Empty);
        }

        [TestCase("Assets/Prefabs/LootContainer.prefab")]
        [TestCase("Assets/Prefabs/LockedChest.prefab")]
        [TestCase("Assets/Prefabs/CoffinLootContainer.prefab")]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemy.prefab")]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab")]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab")]
        public void ProfiledContainerAndEnemyPrefabs_ValidateWithTheirTableAndTheProductionCatalog(string path)
        {
            GameObject prefab = Prefab(path);
            var config = prefab.GetComponent<LootContainerRandomContentConfig>();
            var container = prefab.GetComponent<NetworkLootContainer>()
                ?? Prefab("Assets/Prefabs/Enemies/EnemyCorpseLootContainer.prefab").GetComponent<NetworkLootContainer>();

            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                config.Table, container.LootCatalog, container.SlotCapacity, NetworkLootContainer.MaxDistinctLootTypes,
                config.GemProfile, out var snapshot, out GemLootSnapshot gem, out string error), Is.True, error);
            Assert.That(gem, Is.Not.Null);
            Assert.That(LootContainerContentTableValidation.HasAdditionalStackCapacity(snapshot, out error), Is.True, error);
        }

        [TestCase("Assets/Prefabs/BreakableObject.prefab")]
        [TestCase("Assets/Prefabs/JarBreakable.prefab")]
        public void ProfiledBreakablePrefabs_ValidateWithTheirTableAndTheProductionCatalog(string path)
        {
            var breakable = Prefab(path).GetComponent<BreakableObject>();

            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                breakable.LootTable, breakable.LootCatalog, breakable.DropCapacity, NetworkLootContainer.MaxDistinctLootTypes,
                breakable.GemProfile, out var snapshot, out GemLootSnapshot gem, out string error), Is.True, error);
            Assert.That(gem, Is.Not.Null);
            Assert.That(LootContainerContentTableValidation.HasAdditionalStackCapacity(snapshot, out error), Is.True, error);
        }

        [Test]
        public void DefaultAndEnemyTables_AlreadyDropBothMaterials_WithinTheirStackMax()
        {
            foreach (string table in new[] { "DefaultLootContainerContentTable", "EnemyLootContainerContentTable" })
            {
                foreach (string material in new[] { "RES_RUNE_FRAGMENT", "RES_ATTUNEMENT_GEM" })
                    AssertTableDrops(table, material);
            }
        }

        [Test]
        public void SpecterTable_ContainsOnlySpectralEssenceAndSoulFragment_WhileGemsComeFromProfile()
        {
            LootContainerContentTableEntry essence = AssertTableDrops("SpecterLootContainerContentTable", "RES_SPECTRAL_ESSENCE");
            LootContainerContentTableEntry soul = AssertTableDrops("SpecterLootContainerContentTable", "RES_SOUL_FRAGMENT");

            Assert.That(essence.MinimumAmount, Is.EqualTo(1));
            Assert.That(essence.MaximumAmount, Is.EqualTo(2));
            Assert.That(soul.MinimumAmount, Is.EqualTo(1));
            Assert.That(soul.MaximumAmount, Is.EqualTo(1));
        }

        [Test]
        public void MaterialsKeepTheirCatalogStackMax_AsTheAltarExpects()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(catalog.TryGet("RES_RUNE_FRAGMENT", out LootDefinition rune), Is.True);
            Assert.That(catalog.TryGet("RES_ATTUNEMENT_GEM", out LootDefinition attunement), Is.True);
            Assert.That(rune.StackMax, Is.EqualTo(10));
            Assert.That(attunement.StackMax, Is.EqualTo(3));
        }

        private static LootContainerContentTableEntry AssertTableDrops(string tableName, string lootId)
        {
            var table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>($"{TablesFolder}{tableName}.asset");
            Assert.That(table, Is.Not.Null, tableName);
            LootContainerContentTableEntry[] matches = table.Entries
                .Where(entry => entry.Definition != null && entry.Definition.Id == lootId)
                .ToArray();
            Assert.That(matches, Has.Length.EqualTo(1), $"{tableName} must list {lootId} once");
            LootContainerContentTableEntry match = matches[0];
            Assert.That(match.Weight, Is.GreaterThan(0UL), $"{tableName}/{lootId}");
            Assert.That(match.MinimumAmount, Is.GreaterThanOrEqualTo(1), $"{tableName}/{lootId}");
            Assert.That(match.MaximumAmount, Is.InRange(match.MinimumAmount, match.Definition.StackMax), $"{tableName}/{lootId}");
            return match;
        }
    }
}
#endif
