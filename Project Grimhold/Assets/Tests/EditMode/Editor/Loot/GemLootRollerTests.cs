#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// TASK-350 S1 and S8 (Doc 25 section 4): "Las probabilidades de gema se integran en las Loot Tables existentes de GD-07;
    /// no son tiradas independientes adicionales a la generación de loot." The gem is an outcome of the source's own roll:
    /// the chance is drawn from the source profile on a salted sub-stream of the same seeded roller, and a gem takes the place
    /// of one of the roll's stacks (or is the only stack when the roll had none). Sources without a profile roll exactly as before.
    /// </summary>
    public sealed class GemLootRollerTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string DefaultTablePath = "Assets/Scriptable Objects/Loot/Tables/DefaultLootContainerContentTable.asset";
        private const string EnemyTablePath = "Assets/Scriptable Objects/Loot/Tables/EnemyLootContainerContentTable.asset";
        private const string ContainerPrefabPath = "Assets/Prefabs/LootContainer.prefab";
        private const string EnemyCorpsePrefabPath = "Assets/Prefabs/Enemies/EnemyCorpseLootContainer.prefab";
        private const int Seeds = 40_000;

        private readonly List<UnityEngine.Object> _created = new();
        private LootDefinitionCatalog _catalog;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(_catalog, Is.Not.Null);
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(_created[i]);
            _created.Clear();
        }

        [Test]
        public void ContainerProfile_ThroughTheRealRoller_YieldsAGemAboutEightPercentOfTheRolls()
        {
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(DefaultTablePath);
            int slotCapacity = AssetDatabase.LoadAssetAtPath<GameObject>(ContainerPrefabPath)
                .GetComponent<NetworkLootContainer>().SlotCapacity;
            Prepare(table, slotCapacity, new GemLootProfileValues(800, 7000, 3000, 0), out var snapshot, out var gem);

            int gems = CountGemRolls(snapshot, gem, Seeds, out _);

            AssertRate(gems, Seeds, 0.08d);
        }

        [Test]
        public void EnemyProfile_ThroughTheRealRoller_YieldsAGemAboutFivePercentOfTheRolls()
        {
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(EnemyTablePath);
            int slotCapacity = AssetDatabase.LoadAssetAtPath<GameObject>(EnemyCorpsePrefabPath)
                .GetComponent<NetworkLootContainer>().SlotCapacity;
            Prepare(table, slotCapacity, new GemLootProfileValues(500, 7500, 2500, 0), out var snapshot, out var gem);

            int gems = CountGemRolls(snapshot, gem, Seeds, out int specials);

            AssertRate(gems, Seeds, 0.05d);
            Assert.That(specials, Is.Zero, "a common enemy never drops a special gem");
        }

        [Test]
        public void TheRolledGem_IsAPlainSingleUnitEntryOfAGemLootIdThatTheContainerAccepts()
        {
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(DefaultTablePath);
            int slotCapacity = AssetDatabase.LoadAssetAtPath<GameObject>(ContainerPrefabPath)
                .GetComponent<NetworkLootContainer>().SlotCapacity;
            Prepare(table, slotCapacity, new GemLootProfileValues(10_000, 4500, 3500, 2000), out var snapshot, out var gem);

            var seen = new HashSet<string>();
            for (ulong seed = 0; seed < 2_000; seed++)
            {
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, gem, seed, 0, false, out var result, out string error),
                    Is.True, error);
                LootEntry[] gems = result.Where(IsGem).ToArray();
                Assert.That(gems, Has.Length.EqualTo(1), "a certain profile yields exactly one gem per roll");
                Assert.That(gems[0].Amount, Is.EqualTo(1));
                Assert.That(gems[0].IsValid, Is.True);
                Assert.That(gems[0].IsEquipmentUnit, Is.False, "the Raid carries a loose gem as a plain loot id");
                Assert.That(gems[0].CarriesUnitData, Is.False, "no identity, Origin or secondary crosses the Raid");
                Assert.That(result.Select(e => e.LootId).Distinct().Count(), Is.EqualTo(result.Count));
                Assert.That(LootContainerInitializationRules.TryBuild(
                    result, _catalog, slotCapacity, NetworkLootContainer.MaxDistinctLootTypes, out _, out error), Is.True, error);
                seen.Add(gems[0].LootId.Value);
            }

            Assert.That(seen.Count, Is.GreaterThan(15));
        }

        [Test]
        public void SameSeed_YieldsTheSameContent()
        {
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(DefaultTablePath);
            Prepare(table, 8, new GemLootProfileValues(2000, 5500, 4500, 0), out var snapshot, out var gem);

            for (ulong seed = 0; seed < 3_000; seed++)
            {
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, gem, seed, 10_000, true, out var first, out string error), Is.True, error);
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, gem, seed, 10_000, true, out var second, out error), Is.True, error);
                Assert.That(second, Is.EqualTo(first));
            }
        }

        [Test]
        public void TheGemDecision_ComesFromTheSaltedSubStreamOfTheSameSeed()
        {
            var values = new GemLootProfileValues(2000, 5500, 4500, 0);
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(DefaultTablePath);
            Prepare(table, 8, values, out var snapshot, out var gem);

            for (ulong seed = 0; seed < 5_000; seed++)
            {
                var random = new LootContainerContentRoller.DeterministicRandom(seed ^ LootContainerContentRoller.GemLootSalt);
                bool expectsGem = GemLootRules.TryRoll(values, ref random, out GemLootDrop expected);

                Assert.That(LootContainerContentRoller.TryRoll(snapshot, gem, seed, 0, false, out var result, out string error), Is.True, error);
                LootEntry[] gems = result.Where(IsGem).ToArray();
                Assert.That(gems.Length, Is.EqualTo(expectsGem ? 1 : 0), $"seed {seed}");
                if (expectsGem) Assert.That(gems[0].LootId.Value, Is.EqualTo(expected.LootId));
            }
        }

        [Test]
        public void SeedsWithoutAGem_KeepExactlyTheUnprofiledContent_AndSeedsWithAGemLoseOneTableStack()
        {
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(DefaultTablePath);
            Prepare(table, 8, new GemLootProfileValues(2000, 5500, 4500, 0), out var snapshot, out var gem);
            int withGem = 0, withoutGem = 0;

            for (ulong seed = 0; seed < 5_000; seed++)
            {
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, seed, 0, false, out var plain, out string error), Is.True, error);
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, gem, seed, 0, false, out var profiled, out error), Is.True, error);

                LootEntry[] gems = profiled.Where(IsGem).ToArray();
                if (gems.Length == 0)
                {
                    withoutGem++;
                    Assert.That(profiled, Is.EqualTo(plain), $"seed {seed}: no gem, same content as the unprofiled roll");
                    continue;
                }

                withGem++;
                LootEntry[] rest = profiled.Where(e => !IsGem(e)).ToArray();
                Assert.That(profiled.Count, Is.EqualTo(plain.Count), "the gem takes the place of one stack");
                Assert.That(rest.Length, Is.EqualTo(plain.Count - 1));
                foreach (LootEntry entry in rest) Assert.That(plain, Does.Contain(entry), $"seed {seed}");
            }

            Assert.That(withGem, Is.GreaterThan(0));
            Assert.That(withoutGem, Is.GreaterThan(0));
        }

        [Test]
        public void SourceWithoutAProfile_RollsExactlyAsBefore_IncludingLuckAndChaosCoin()
        {
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(DefaultTablePath);
            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                table, _catalog, 8, NetworkLootContainer.MaxDistinctLootTypes, null, out var snapshot, out var gem, out string error),
                Is.True, error);
            Assert.That(gem, Is.Null, "no profile, no gem snapshot");

            for (ulong seed = 0; seed < 3_000; seed++)
            {
                foreach (int luck in new[] { 0, 5_000, 10_000 })
                {
                    foreach (bool chaos in new[] { false, true })
                    {
                        Assert.That(LootContainerContentRoller.TryRoll(snapshot, seed, luck, chaos, out var before, out error), Is.True, error);
                        Assert.That(LootContainerContentRoller.TryRoll(snapshot, null, seed, luck, chaos, out var after, out error), Is.True, error);
                        Assert.That(after, Is.EqualTo(before), $"seed {seed} luck {luck} chaos {chaos}");
                        Assert.That(after.Any(IsGem), Is.False);
                    }
                }
            }
        }

        [Test]
        public void TheGem_NeverExceedsTheStackCapacityOfTheRoll()
        {
            LootDefinition potion = Definition("CON_HEALTH_POTION");
            LootDefinition rune = Definition("RES_RUNE_FRAGMENT");
            LootDefinition attunement = Definition("RES_ATTUNEMENT_GEM");
            LootContainerContentTable table = CreateTable(2, 2, false,
                new LootContainerContentTableEntry(potion, 1, 1, 1),
                new LootContainerContentTableEntry(rune, 1, 1, 1),
                new LootContainerContentTableEntry(attunement, 1, 1, 1));
            Prepare(table, 2, new GemLootProfileValues(10_000, 10_000, 0, 0), out var snapshot, out var gem);

            for (ulong seed = 0; seed < 1_000; seed++)
            {
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, gem, seed, 0, false, out var result, out string error), Is.True, error);
                Assert.That(result.Count, Is.EqualTo(2), "the capacity of two stacks is respected");
                Assert.That(result.Count(IsGem), Is.EqualTo(1));
            }
        }

        [Test]
        public void ARollWithoutStacks_YieldsTheGemAsTheOnlyStack_AndNothingWithoutIt()
        {
            LootDefinition potion = Definition("CON_HEALTH_POTION");
            LootContainerContentTable table = CreateTable(0, 0, true, new LootContainerContentTableEntry(potion, 1, 1, 1));
            Prepare(table, 4, new GemLootProfileValues(10_000, 10_000, 0, 0), out var snapshot, out var gem);
            Prepare(table, 4, new GemLootProfileValues(0, 10_000, 0, 0), out var emptySnapshot, out var noGem);

            for (ulong seed = 0; seed < 500; seed++)
            {
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, gem, seed, 0, false, out var result, out string error), Is.True, error);
                Assert.That(result.Count, Is.EqualTo(1));
                Assert.That(IsGem(result[0]), Is.True);
                Assert.That(LootContainerContentRoller.TryRoll(emptySnapshot, noGem, seed, 0, false, out result, out error), Is.True, error);
                Assert.That(result, Is.Empty, "a 0% profile never adds a gem");
            }
        }

        [Test]
        public void LuckAndChaosCoin_StayWithinCapacityAndNeverDuplicateTheGem()
        {
            LootContainerContentTable table = AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(DefaultTablePath);
            Prepare(table, 4, new GemLootProfileValues(10_000, 4500, 3500, 2000), out var snapshot, out var gem);

            for (ulong seed = 0; seed < 2_000; seed++)
            {
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, gem, seed, 10_000, true, out var result, out string error), Is.True, error);
                Assert.That(result.Count, Is.LessThanOrEqualTo(4));
                Assert.That(result.Count(IsGem), Is.EqualTo(1));
                Assert.That(result.Select(e => e.LootId).Distinct().Count(), Is.EqualTo(result.Count));
            }
        }

        [Test]
        public void ProfiledSource_RejectsATableThatListsAGemDefinition_WhileAnUnprofiledOneStillAcceptsIt()
        {
            LootDefinition gemLoot = Definition("GEM_FORTITUDE_FRAGMENT");
            LootDefinition potion = Definition("CON_HEALTH_POTION");
            LootContainerContentTable table = CreateTable(1, 1, false,
                new LootContainerContentTableEntry(potion, 1, 1, 1),
                new LootContainerContentTableEntry(gemLoot, 1, 1, 1));
            GemLootSourceProfile profile = CreateProfile(new GemLootProfileValues(800, 7000, 3000, 0));

            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                table, _catalog, 8, NetworkLootContainer.MaxDistinctLootTypes, profile, out var snapshot, out var gem, out string error),
                Is.False);
            Assert.That(snapshot, Is.Null);
            Assert.That(gem, Is.Null);
            Assert.That(error, Does.Contain("gem"));

            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                table, _catalog, 8, NetworkLootContainer.MaxDistinctLootTypes, out snapshot, out error), Is.True, error);
            Assert.That(snapshot.EntryCount, Is.EqualTo(2));
        }

        [Test]
        public void Snapshot_ResolvesAllFortyThreeGemsToTheirCatalogIndices()
        {
            GemLootSourceProfile profile = CreateProfile(new GemLootProfileValues(4500, 4500, 3500, 2000));

            Assert.That(GemLootValidation.TryCreateSnapshot(profile, _catalog, out GemLootSnapshot snapshot, out string error), Is.True, error);

            Assert.That(snapshot.Values, Is.EqualTo(profile.Values));
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                Assert.That(snapshot.TryGetCatalogIndex(entry.Id, out int index), Is.True, entry.Id);
                Assert.That(_catalog.TryGetByIndex(index, out LootDefinition definition), Is.True);
                Assert.That(definition.Id, Is.EqualTo(entry.Id));
            }
        }

        [Test]
        public void Snapshot_IsRejectedWhenTheCatalogLacksAGemOrTheProfileIsInvalid()
        {
            LootDefinition potion = Definition("CON_HEALTH_POTION");
            var small = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(small);
            var serialized = new SerializedObject(small);
            SerializedProperty values = serialized.FindProperty("_definitions");
            values.arraySize = 1;
            values.GetArrayElementAtIndex(0).objectReferenceValue = potion;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(GemLootValidation.TryCreateSnapshot(
                CreateProfile(new GemLootProfileValues(800, 7000, 3000, 0)), small, out GemLootSnapshot snapshot, out string error), Is.False);
            Assert.That(snapshot, Is.Null);
            Assert.That(error, Does.Contain("GEM_"));

            Assert.That(GemLootValidation.TryCreateSnapshot(
                CreateProfile(new GemLootProfileValues(800, 5000, 3000, 0)), _catalog, out snapshot, out error), Is.False);
            Assert.That(snapshot, Is.Null);
        }

        private static bool IsGem(LootEntry entry) => entry.LootId.Value.StartsWith("GEM_", StringComparison.Ordinal);

        private static void AssertRate(int hits, int total, double expected)
        {
            double sigma = Math.Sqrt(expected * (1d - expected) / total);
            Assert.That((double)hits / total, Is.EqualTo(expected).Within(5d * sigma));
        }

        private int CountGemRolls(
            ValidatedLootContainerContentSnapshot snapshot, GemLootSnapshot gem, int seeds, out int specials)
        {
            int gems = 0;
            specials = 0;
            for (ulong seed = 0; seed < (ulong)seeds; seed++)
            {
                Assert.That(LootContainerContentRoller.TryRoll(snapshot, gem, seed * 7919UL + 13UL, 0, false, out var result, out string error),
                    Is.True, error);
                foreach (LootEntry entry in result)
                {
                    if (!IsGem(entry)) continue;
                    gems++;
                    Assert.That(_catalog.TryGet(entry.LootId.Value, out LootDefinition definition), Is.True);
                    if (definition.GemDefinition.Family == GemFamily.Special) specials++;
                }
            }

            return gems;
        }

        private void Prepare(
            LootContainerContentTable table, int slotCapacity, GemLootProfileValues values,
            out ValidatedLootContainerContentSnapshot snapshot, out GemLootSnapshot gem)
        {
            GemLootSourceProfile profile = CreateProfile(values);
            Assert.That(LootContainerContentTableValidation.TryCreateSnapshot(
                table, _catalog, slotCapacity, NetworkLootContainer.MaxDistinctLootTypes, profile, out snapshot, out gem, out string error),
                Is.True, error);
            Assert.That(gem, Is.Not.Null);
        }

        private GemLootSourceProfile CreateProfile(GemLootProfileValues values)
        {
            var profile = ScriptableObject.CreateInstance<GemLootSourceProfile>();
            _created.Add(profile);
            var serialized = new SerializedObject(profile);
            serialized.FindProperty("_gemChanceBasisPoints").intValue = values.ChanceBasisPoints;
            serialized.FindProperty("_conventionalBasisPoints").intValue = values.ConventionalBasisPoints;
            serialized.FindProperty("_elementalBasisPoints").intValue = values.ElementalBasisPoints;
            serialized.FindProperty("_specialBasisPoints").intValue = values.SpecialBasisPoints;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return profile;
        }

        private LootDefinition Definition(string id)
        {
            Assert.That(_catalog.TryGet(id, out LootDefinition definition), Is.True, id);
            return definition;
        }

        private LootContainerContentTable CreateTable(
            int minimum, int maximum, bool allowEmpty, params LootContainerContentTableEntry[] entries)
        {
            var table = ScriptableObject.CreateInstance<LootContainerContentTable>();
            _created.Add(table);
            var serialized = new SerializedObject(table);
            serialized.FindProperty("_minimumDistinctStacks").intValue = minimum;
            serialized.FindProperty("_maximumDistinctStacks").intValue = maximum;
            serialized.FindProperty("_allowEmpty").boolValue = allowEmpty;
            SerializedProperty values = serialized.FindProperty("_entries");
            values.arraySize = entries.Length;
            for (int i = 0; i < entries.Length; i++)
            {
                SerializedProperty value = values.GetArrayElementAtIndex(i);
                value.FindPropertyRelative("_definition").objectReferenceValue = entries[i].Definition;
                value.FindPropertyRelative("_weight").ulongValue = entries[i].Weight;
                value.FindPropertyRelative("_minimumAmount").intValue = entries[i].MinimumAmount;
                value.FindPropertyRelative("_maximumAmount").intValue = entries[i].MaximumAmount;
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
            return table;
        }
    }
}
#endif
