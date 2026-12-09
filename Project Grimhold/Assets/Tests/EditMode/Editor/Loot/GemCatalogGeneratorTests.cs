#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// TASK-343 S1 generator (TASK-362: 43 definitions): creates the 43 gem assets once, then only repairs structure so designers can tune
    /// every value in the Inspector. Runs against a scratch folder and in-memory catalogs, never production assets.
    /// </summary>
    public sealed class GemCatalogGeneratorTests
    {
        private const string ScratchParent = "Assets/Tests/EditMode/Editor/Loot";
        private const string ScratchName = "GemGeneratorScratch";
        private const string Scratch = ScratchParent + "/" + ScratchName;

        private LootDefinitionCatalog _catalog;
        private RaidLootValueCatalog _values;
        private GemCatalogGenerationTargets _targets;

        [SetUp]
        public void SetUp()
        {
            DeleteScratch();
            AssetDatabase.CreateFolder(ScratchParent, ScratchName);
            AssetDatabase.CreateFolder(Scratch, "Loot");
            AssetDatabase.CreateFolder(Scratch, "Gems");
            _catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _values = ScriptableObject.CreateInstance<RaidLootValueCatalog>();
            _targets = new GemCatalogGenerationTargets(
                Scratch + "/Loot", Scratch + "/Gems", _catalog, _values, null, null);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_catalog);
            Object.DestroyImmediate(_values);
            DeleteScratch();
        }

        [Test]
        public void Generate_OnEmptyTargets_CreatesTheFortyThreeGemAndLootAssetsWithRuleValues()
        {
            GemCatalogGenerationReport report = GemCatalogGenerator.Generate(_targets);

            Assert.That(report.CreatedGemDefinitions, Is.EqualTo(43));
            Assert.That(report.CreatedLootDefinitions, Is.EqualTo(43));
            Assert.That(report.RegisteredInCatalog, Is.EqualTo(43));
            Assert.That(report.RegisteredInValueCatalog, Is.EqualTo(43));
            Assert.That(report.RepairedLootDefinitions, Is.Zero);
            Assert.That(CatalogIds(), Is.EquivalentTo(GemCatalogRules.Entries.Select(entry => entry.Id)));

            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                LootDefinition loot = LoadLoot(entry.Id);
                Assert.That(loot, Is.Not.Null, entry.Id);
                Assert.That(loot.Id, Is.EqualTo(entry.Id));
                Assert.That(loot.DisplayName, Is.EqualTo(entry.DisplayName), entry.Id);
                Assert.That(loot.Category, Is.EqualTo(LootCategory.Resource), entry.Id);
                Assert.That(loot.StackMax, Is.EqualTo(1), entry.Id);
                Assert.That(loot.ObjectValue, Is.EqualTo(entry.ObjectValue), entry.Id);
                Assert.That(loot.ExtractionValuePerUnit, Is.EqualTo(entry.ObjectValue), entry.Id);
                Assert.That(loot.SellValuePerUnit, Is.EqualTo(entry.SellValuePerUnit), entry.Id);
                Assert.That(loot.BuyValuePerUnit, Is.Zero, $"{entry.Id}: buy prices belong to TASK-350.");
                Assert.That(loot.GemDefinition, Is.Not.Null, entry.Id);
                Assert.That(loot.GemDefinition.Type, Is.EqualTo(entry.Type), entry.Id);
                Assert.That(loot.GemDefinition.Size, Is.EqualTo(entry.Size), entry.Id);
                Assert.That(loot.IsSocketableGem, Is.EqualTo(GemCatalogRules.IsSocketable(entry.Type)), entry.Id);
                Assert.That(AssetDatabase.GetAssetPath(loot.GemDefinition), Is.EqualTo($"{Scratch}/Gems/{entry.Id}.asset"));
                Assert.That(_values.TryGetValuePerUnit(loot.LootId, out long value), Is.True, entry.Id);
                Assert.That(value, Is.EqualTo(entry.ObjectValue), entry.Id);
            }
        }

        [Test]
        public void Generate_Twice_ChangesNothingAndKeepsAssetIdentity()
        {
            GemCatalogGenerator.Generate(_targets);
            string[] guidsBefore = GemCatalogRules.Entries
                .Select(entry => AssetDatabase.AssetPathToGUID($"{Scratch}/Loot/{entry.Id}.asset")).ToArray();

            GemCatalogGenerationReport second = GemCatalogGenerator.Generate(_targets);

            Assert.That(second.HasChanges, Is.False);
            Assert.That(second.CreatedGemDefinitions + second.CreatedLootDefinitions + second.RepairedLootDefinitions
                + second.RegisteredInCatalog + second.RegisteredInValueCatalog, Is.Zero);
            Assert.That(CatalogIds().Count(), Is.EqualTo(43), "No duplicate catalog entries.");
            Assert.That(ValueEntryCount(), Is.EqualTo(43), "No duplicate value entries.");
            CollectionAssert.AreEqual(guidsBefore, GemCatalogRules.Entries
                .Select(entry => AssetDatabase.AssetPathToGUID($"{Scratch}/Loot/{entry.Id}.asset")).ToArray());
        }

        [Test]
        public void Generate_OnExistingAssets_NeverOverwritesDesignerTunedValues()
        {
            GemCatalogGenerator.Generate(_targets);
            LootDefinition loot = LoadLoot("GEM_SWIFTNESS_SHARD");
            var tuned = new SerializedObject(loot);
            tuned.FindProperty("_displayName").stringValue = "Esquirla veloz";
            tuned.FindProperty("_description").stringValue = "Texto del diseñador";
            tuned.FindProperty("_rarity").intValue = (int)LootRarity.Epic;
            tuned.FindProperty("_objectValue").intValue = 999;
            tuned.FindProperty("_sellValuePerUnit").intValue = 777;
            tuned.FindProperty("_buyValuePerUnit").intValue = 555;
            tuned.FindProperty("_tradable").boolValue = false;
            tuned.ApplyModifiedPropertiesWithoutUndo();
            var tunedValues = new SerializedObject(_values);
            SerializedProperty entries = tunedValues.FindProperty("_entries");
            for (int index = 0; index < entries.arraySize; index++)
            {
                SerializedProperty entry = entries.GetArrayElementAtIndex(index);
                if (entry.FindPropertyRelative("_lootDefinition").objectReferenceValue == loot)
                    entry.FindPropertyRelative("_valuePerUnit").longValue = 4242;
            }
            tunedValues.ApplyModifiedPropertiesWithoutUndo();

            GemCatalogGenerationReport report = GemCatalogGenerator.Generate(_targets);

            Assert.That(report.HasChanges, Is.False);
            Assert.That(loot.DisplayName, Is.EqualTo("Esquirla veloz"));
            Assert.That(loot.Description, Is.EqualTo("Texto del diseñador"));
            Assert.That(loot.Rarity, Is.EqualTo(LootRarity.Epic));
            Assert.That(loot.ObjectValue, Is.EqualTo(999));
            Assert.That(loot.SellValuePerUnit, Is.EqualTo(777));
            Assert.That(loot.BuyValuePerUnit, Is.EqualTo(555));
            Assert.That(loot.Tradable, Is.False);
            Assert.That(_values.TryGetValuePerUnit(loot.LootId, out long value), Is.True);
            Assert.That(value, Is.EqualTo(4242));
        }

        [Test]
        public void Generate_RepairsOnlyTheStructuralContract_OfAnExistingAsset()
        {
            GemCatalogGenerator.Generate(_targets);
            LootDefinition loot = LoadLoot("GEM_MANA_GEM");
            var drifted = new SerializedObject(loot);
            drifted.FindProperty("_stackMax").intValue = 5;
            drifted.FindProperty("_category").intValue = (int)LootCategory.Treasure;
            drifted.FindProperty("_gemDefinition").objectReferenceValue = null;
            drifted.FindProperty("_sellValuePerUnit").intValue = 1234;
            drifted.ApplyModifiedPropertiesWithoutUndo();

            GemCatalogGenerationReport report = GemCatalogGenerator.Generate(_targets);

            Assert.That(report.RepairedLootDefinitions, Is.EqualTo(1));
            Assert.That(report.CreatedLootDefinitions + report.CreatedGemDefinitions, Is.Zero);
            Assert.That(loot.StackMax, Is.EqualTo(1));
            Assert.That(loot.Category, Is.EqualTo(LootCategory.Resource));
            Assert.That(loot.GemDefinition, Is.Not.Null);
            Assert.That(loot.GemDefinition.Type, Is.EqualTo(GemType.Mana));
            Assert.That(loot.GemDefinition.Size, Is.EqualTo(GemSize.Gem));
            Assert.That(loot.SellValuePerUnit, Is.EqualTo(1234), "Tunable values survive a repair.");
        }

        [Test]
        public void Generate_RepairsAGemDefinitionWhoseTypeOrSizeDrifted()
        {
            GemCatalogGenerator.Generate(_targets);
            LootDefinition loot = LoadLoot("GEM_FIRE_GEM");
            var drifted = new SerializedObject(loot.GemDefinition);
            drifted.FindProperty("_type").intValue = (int)GemType.Ice;
            drifted.FindProperty("_size").intValue = (int)GemSize.Fragment;
            drifted.ApplyModifiedPropertiesWithoutUndo();

            GemCatalogGenerationReport report = GemCatalogGenerator.Generate(_targets);

            Assert.That(report.RepairedLootDefinitions, Is.EqualTo(1));
            Assert.That(loot.GemDefinition.Type, Is.EqualTo(GemType.Fire));
            Assert.That(loot.GemDefinition.Size, Is.EqualTo(GemSize.Gem));
        }

        [Test]
        public void Generate_ReRegistersAMissingCatalogEntry_AndLeavesUnrelatedEntriesAlone()
        {
            var unrelated = ScriptableObject.CreateInstance<LootDefinition>();
            try
            {
                var seeded = new SerializedObject(_catalog);
                SerializedProperty list = seeded.FindProperty("_definitions");
                list.InsertArrayElementAtIndex(0);
                list.GetArrayElementAtIndex(0).objectReferenceValue = unrelated;
                seeded.ApplyModifiedPropertiesWithoutUndo();
                GemCatalogGenerator.Generate(_targets);

                var removal = new SerializedObject(_catalog);
                SerializedProperty definitions = removal.FindProperty("_definitions");
                for (int index = definitions.arraySize - 1; index >= 0; index--)
                {
                    if (definitions.GetArrayElementAtIndex(index).objectReferenceValue == LoadLoot("GEM_ENERGY_SHARD"))
                    {
                        definitions.GetArrayElementAtIndex(index).objectReferenceValue = null;
                        definitions.DeleteArrayElementAtIndex(index);
                    }
                }
                removal.ApplyModifiedPropertiesWithoutUndo();

                GemCatalogGenerationReport report = GemCatalogGenerator.Generate(_targets);

                Assert.That(report.RegisteredInCatalog, Is.EqualTo(1));
                Assert.That(report.CreatedLootDefinitions, Is.Zero);
                var after = new SerializedObject(_catalog).FindProperty("_definitions");
                Assert.That(after.arraySize, Is.EqualTo(GemCatalogRules.DefinitionCount + 1));
                Assert.That(after.GetArrayElementAtIndex(0).objectReferenceValue, Is.SameAs(unrelated));
            }
            finally
            {
                Object.DestroyImmediate(unrelated);
            }
        }

        private LootDefinition LoadLoot(string id) =>
            AssetDatabase.LoadAssetAtPath<LootDefinition>($"{Scratch}/Loot/{id}.asset");

        private IEnumerable<string> CatalogIds()
        {
            SerializedProperty definitions = new SerializedObject(_catalog).FindProperty("_definitions");
            for (int index = 0; index < definitions.arraySize; index++)
            {
                var loot = definitions.GetArrayElementAtIndex(index).objectReferenceValue as LootDefinition;
                if (loot != null && loot.GemDefinition != null) yield return loot.Id;
            }
        }

        private int ValueEntryCount() => new SerializedObject(_values).FindProperty("_entries").arraySize;

        private static void DeleteScratch()
        {
            if (AssetDatabase.IsValidFolder(Scratch)) AssetDatabase.DeleteAsset(Scratch);
        }
    }
}
#endif
