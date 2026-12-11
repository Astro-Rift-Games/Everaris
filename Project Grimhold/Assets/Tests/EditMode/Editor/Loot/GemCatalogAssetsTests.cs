#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// TASK-343 S1 over the production assets: "Cada una de las definiciones del catálogo existe con su tipo y
    /// tamaño, y los materiales no pueden engarzarse." Values stay designer-tunable and are not asserted here.
    /// </summary>
    public sealed class GemCatalogAssetsTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string ValueCatalogPath = "Assets/Scriptable Objects/RaidLootValueCatalog.asset";
        private const string GemDefinitionsFolder = "Assets/Scriptable Objects/Loot/Gems";

        private LootDefinitionCatalog _catalog;
        private List<LootDefinition> _gemLoots;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(_catalog, Is.Not.Null);
            _gemLoots = new List<LootDefinition>();
            for (int index = 0; index < _catalog.DefinitionCount; index++)
            {
                Assert.That(_catalog.TryGetByIndex(index, out LootDefinition definition), Is.True);
                if (definition.GemDefinition != null) _gemLoots.Add(definition);
            }
        }

        [Test]
        public void Catalog_HoldsExactlyTheFortyThreeGemDefinitions_WithUniqueMatchingIds()
        {
            Assert.That(_gemLoots.Count, Is.EqualTo(43));
            Assert.That(_gemLoots.Select(loot => loot.Id).Distinct().Count(), Is.EqualTo(43));
            CollectionAssert.AreEquivalent(
                GemCatalogRules.Entries.Select(entry => entry.Id).ToArray(),
                _gemLoots.Select(loot => loot.Id).ToArray());
        }

        [Test]
        public void EveryGemDefinition_ExistsWithItsTypeAndSize_AsANonStackableValidResource()
        {
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                Assert.That(_catalog.TryGet(entry.Id, out LootDefinition loot), Is.True, entry.Id);
                Assert.That(loot.TryValidate(out string error), Is.True, $"{entry.Id}: {error}");
                Assert.That(loot.Category, Is.EqualTo(LootCategory.Resource), entry.Id);
                Assert.That(loot.StackMax, Is.EqualTo(1), $"{entry.Id} gems are never stackable (Doc 14).");
                Assert.That(loot.GemDefinition.Type, Is.EqualTo(entry.Type), entry.Id);
                Assert.That(loot.GemDefinition.Size, Is.EqualTo(entry.Size), entry.Id);
                Assert.That(loot.GemDefinition.TryValidate(out error), Is.True, $"{entry.Id}: {error}");
                Assert.That(loot.IsSocketableGem, Is.EqualTo(GemCatalogRules.IsSocketable(entry.Type)), entry.Id);
                Assert.That(loot.DisplayName, Is.Not.Null.And.Not.Empty, entry.Id);
            }
        }

        [Test]
        public void EveryGemDescription_FollowsTheSocketingRuleOfItsType()
        {
            foreach (LootDefinition gem in _gemLoots)
                Assert.That(gem.Description, Is.EqualTo(GemSocketGuidance.CatalogDescription(gem.GemDefinition.Type)), gem.Id);
        }

        [Test]
        public void TheFourElementalGems_ListTheNecklaceAmongTheImbuablePieces_AsDoc25Section10Does()
        {
            var elemental = _gemLoots.Where(loot => GemCatalogRules.GetFamily(loot.GemDefinition.Type) == GemFamily.Elemental).ToArray();

            Assert.That(elemental, Has.Length.EqualTo(4));
            foreach (LootDefinition gem in elemental)
                Assert.That(gem.Description, Is.EqualTo("Imbuye armas físicas o mágicas, escudos, armaduras y collares con su elemento."), gem.Id);
        }

        [Test]
        public void SpecialGems_ExistOnlyAtGemSize()
        {
            GemDefinition[] specials = _gemLoots.Select(loot => loot.GemDefinition)
                .Where(gem => gem.Family == GemFamily.Special).ToArray();

            Assert.That(specials.Length, Is.EqualTo(3));
            Assert.That(specials.All(gem => gem.Size == GemSize.Gem), Is.True);
        }

        [Test]
        public void ConventionalAndSpecialGemsAreSocketable_ElementalGemsAreNot()
        {
            Assert.That(_gemLoots.Count(loot => loot.IsSocketableGem), Is.EqualTo(39));
            Assert.That(_gemLoots.Where(loot => loot.IsSocketableGem).All(CanInstall), Is.True);
            Assert.That(_gemLoots.Where(loot => !loot.IsSocketableGem).Any(CanInstall), Is.False);
            Assert.That(_gemLoots.Count(loot => !loot.IsSocketableGem), Is.EqualTo(4));
            Assert.That(
                _gemLoots.Where(loot => loot.GemDefinition.Family == GemFamily.Elemental).All(loot => !loot.IsSocketableGem),
                Is.True);
        }

        [TestCase("RES_ATTUNEMENT_GEM", 3)]
        [TestCase("RES_RUNE_FRAGMENT", 10)]
        public void SlotUnlockMaterials_RemainMaterialsAndCannotBeSocketed(string id, int stackMax)
        {
            Assert.That(_catalog.TryGet(id, out LootDefinition material), Is.True);
            Assert.That(material.GemDefinition, Is.Null);
            Assert.That(material.IsSocketableGem, Is.False);
            Assert.That(material.StackMax, Is.EqualTo(stackMax));
            Assert.That(CanInstall(material), Is.False, "No install path accepts a material.");
        }

        [Test]
        public void GemDefinitionAssets_AreExactlyTheFortyThreeReferencedByTheCatalog()
        {
            string[] guids = AssetDatabase.FindAssets("t:GemDefinition", new[] { GemDefinitionsFolder });
            var onDisk = guids.Select(guid => AssetDatabase.LoadAssetAtPath<GemDefinition>(AssetDatabase.GUIDToAssetPath(guid)))
                .ToArray();

            Assert.That(onDisk.Length, Is.EqualTo(43));
            CollectionAssert.AreEquivalent(onDisk, _gemLoots.Select(loot => loot.GemDefinition).ToArray());
        }

        [TestCase("Assets/Scriptable Objects/Loot/Definitions/RES_RUBY_GEM.asset")]
        [TestCase("Assets/Scriptable Objects/Loot/Definitions/RES_SAPPHIRE_GEM.asset")]
        [TestCase("Assets/Scriptable Objects/Loot/Gems/GEM_RUBY.asset")]
        [TestCase("Assets/Scriptable Objects/Loot/Gems/GEM_SAPPHIRE.asset")]
        [TestCase("Assets/Scriptable Objects/Loot/Gems/GEM_ATTUNEMENT.asset")]
        public void RetiredProvisionalGemAssets_NoLongerExist(string path)
        {
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.Null, path);
        }

        // TASK-362 S1: the four elementals keep only their Gem size; the Fragment, Shard and Perfect assets are deleted.
        private static IEnumerable<string> RetiredElementalAssetPaths()
        {
            foreach (string element in new[] { "FIRE", "ICE", "LIGHTNING", "TOXIC" })
            {
                foreach (string size in new[] { "FRAGMENT", "SHARD", "PERFECT" })
                {
                    yield return $"Assets/Scriptable Objects/Loot/Gems/GEM_{element}_{size}.asset";
                    yield return $"Assets/Scriptable Objects/Loot/Definitions/GEM_{element}_{size}.asset";
                }
            }
        }

        [TestCaseSource(nameof(RetiredElementalAssetPaths))]
        public void RetiredElementalSizeAssets_NoLongerExist(string path)
        {
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.Null, path);
        }

        [Test]
        public void LootDefinitionCatalog_HoldsNoMissingReferences()
        {
            SerializedProperty definitions = new SerializedObject(_catalog).FindProperty("_definitions");
            for (int index = 0; index < definitions.arraySize; index++)
            {
                Assert.That(definitions.GetArrayElementAtIndex(index).objectReferenceValue, Is.Not.Null,
                    $"Loot catalog entry {index} references a missing (retired) definition.");
            }
        }

        [Test]
        public void RaidLootValueCatalog_ValuesEveryGem_AndHoldsNoMissingReferences()
        {
            RaidLootValueCatalog values = AssetDatabase.LoadAssetAtPath<RaidLootValueCatalog>(ValueCatalogPath);
            Assert.That(values, Is.Not.Null);

            SerializedProperty entries = new SerializedObject(values).FindProperty("_entries");
            for (int index = 0; index < entries.arraySize; index++)
            {
                Assert.That(
                    entries.GetArrayElementAtIndex(index).FindPropertyRelative("_lootDefinition").objectReferenceValue,
                    Is.Not.Null, $"Raid loot Value entry {index} references a missing (retired) definition.");
            }

            foreach (LootDefinition gem in _gemLoots)
            {
                Assert.That(values.TryGetValuePerUnit(gem.LootId, out long value), Is.True, gem.Id);
                Assert.That(value, Is.GreaterThan(0), gem.Id);
            }
        }

        /// <summary>Exercises the public install entry point with a one-socket weapon.</summary>
        private static bool CanInstall(LootDefinition gem)
        {
            Assert.That(
                WeaponInstanceModifiers.TryCreate(
                    default, default, CharacterAttribute.Strength, 1, default, default,
                    out WeaponInstanceModifiers weapon, out string error),
                Is.True, error);
            return weapon.TryInstallGem(gem, out _, out _);
        }
    }
}
#endif
