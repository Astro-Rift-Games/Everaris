#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// TASK-350 S1 (Doc 25 section 4): the pure gem loot rule. A source profile and a deterministic random source decide
    /// whether a roll yields a gem and resolve it: family by the profile split, then the type uniformly inside the family,
    /// then the size, which selects the loot id <c>GEM_TYPE_SIZE</c>. The secondary effect of a Perfect obtained as loot is
    /// not rolled here: the Raid carries no gem identity, so the backend rolls it at the extraction commit.
    /// </summary>
    public sealed class GemLootRulesTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private const string ProfilesFolder = "Assets/Scriptable Objects/Loot/GemLoot/";
        private const int Samples = 200_000;

        // The five rows of the Doc 25 section 4 table (TASK-364), in basis points: chance, conventional, elemental, special.
        private static readonly GemLootProfileValues CommonEnemy = new(500, 9000, 1000, 0);
        private static readonly GemLootProfileValues EliteEnemy = new(1500, 7000, 2000, 1000);
        private static readonly GemLootProfileValues CommonContainer = new(800, 8500, 1500, 0);
        private static readonly GemLootProfileValues ValuableContainer = new(2000, 7500, 2500, 0);
        private static readonly GemLootProfileValues PoiTreasure = new(4500, 5000, 3000, 2000);

        private static IEnumerable<TestCaseData> Profiles()
        {
            yield return new TestCaseData(CommonEnemy).SetName("CommonEnemy");
            yield return new TestCaseData(EliteEnemy).SetName("EliteEnemy");
            yield return new TestCaseData(CommonContainer).SetName("CommonContainer");
            yield return new TestCaseData(ValuableContainer).SetName("ValuableContainer");
            yield return new TestCaseData(PoiTreasure).SetName("PoiTreasure");
        }

        // Each production profile asset paired with the Doc row it must roll (TASK-364).
        private static IEnumerable<TestCaseData> ProductionProfiles()
        {
            yield return new TestCaseData("CommonEnemy", CommonEnemy).SetName("ProductionAsset_CommonEnemy");
            yield return new TestCaseData("EliteEnemy", EliteEnemy).SetName("ProductionAsset_EliteEnemy");
            yield return new TestCaseData("CommonContainer", CommonContainer).SetName("ProductionAsset_CommonContainer");
            yield return new TestCaseData("ValuableContainer", ValuableContainer).SetName("ProductionAsset_ValuableContainer");
            yield return new TestCaseData("PoiTreasure", PoiTreasure).SetName("ProductionAsset_PoiTreasure");
        }

        private static LootContainerContentRoller.DeterministicRandom RandomFor(int sample) =>
            new(LootContainerSeedRules.Derive(0x5EEDC0DEUL, 1, 350, sample));

        private static List<GemLootDrop> Collect(in GemLootProfileValues profile, int samples, out int attempts)
        {
            attempts = samples;
            var drops = new List<GemLootDrop>();
            for (int sample = 0; sample < samples; sample++)
            {
                LootContainerContentRoller.DeterministicRandom random = RandomFor(sample);
                if (GemLootRules.TryRoll(profile, ref random, out GemLootDrop drop)) drops.Add(drop);
            }

            return drops;
        }

        private static void AssertRate(int hits, int total, double expected, string what)
        {
            double sigma = Math.Sqrt(expected * (1d - expected) / total);
            Assert.That((double)hits / total, Is.EqualTo(expected).Within(5d * sigma + 1e-9), what);
        }

        [TestCaseSource(nameof(Profiles))]
        public void Chance_MatchesTheProfileOverManySeeds(GemLootProfileValues profile)
        {
            List<GemLootDrop> drops = Collect(profile, Samples, out int attempts);

            AssertRate(drops.Count, attempts, profile.ChanceBasisPoints / 10000d, "gem chance");
        }

        [TestCaseSource(nameof(Profiles))]
        public void FamilySplit_MatchesTheProfile_AndZeroRowsNeverProduceThatFamily(GemLootProfileValues profile)
        {
            List<GemLootDrop> drops = Collect(profile, Samples, out _);

            AssertFamilySplit(drops, profile);
        }

        /// <summary>
        /// TASK-364: the shipped profile asset of every source, rolled through the real rule, yields the chance and the family
        /// split of its Doc 25 section 4 row. The rows above only prove the rule; this proves the configured data.
        /// </summary>
        [TestCaseSource(nameof(ProductionProfiles))]
        public void ProductionProfileAsset_RollsTheChanceAndFamilySplitOfItsDocRow(string assetName, GemLootProfileValues docRow)
        {
            var asset = AssetDatabase.LoadAssetAtPath<GemLootSourceProfile>($"{ProfilesFolder}GemLootProfile_{assetName}.asset");
            Assert.That(asset, Is.Not.Null, assetName);

            List<GemLootDrop> drops = Collect(asset.Values, Samples, out int attempts);

            AssertRate(drops.Count, attempts, docRow.ChanceBasisPoints / 10000d, "gem chance");
            AssertFamilySplit(drops, docRow);
        }

        private static void AssertFamilySplit(List<GemLootDrop> drops, in GemLootProfileValues expected)
        {
            int conventional = 0, elemental = 0, special = 0;
            foreach (GemLootDrop drop in drops)
            {
                switch (GemCatalogRules.GetFamily(drop.Type))
                {
                    case GemFamily.Conventional: conventional++; break;
                    case GemFamily.Elemental: elemental++; break;
                    case GemFamily.Special: special++; break;
                }
            }

            Assert.That(conventional + elemental + special, Is.EqualTo(drops.Count), "every drop has a family");
            AssertRate(conventional, drops.Count, expected.ConventionalBasisPoints / 10000d, "conventional share");
            AssertRate(elemental, drops.Count, expected.ElementalBasisPoints / 10000d, "elemental share");
            AssertRate(special, drops.Count, expected.SpecialBasisPoints / 10000d, "special share");
            if (expected.SpecialBasisPoints == 0) Assert.That(special, Is.Zero, "a 0% row never drops a special gem");
        }

        [Test]
        public void CommonEnemyAndContainers_NeverDropSpecialGems()
        {
            foreach (GemLootProfileValues profile in new[] { CommonEnemy, CommonContainer, ValuableContainer })
            {
                List<GemLootDrop> drops = Collect(profile, Samples, out _);
                Assert.That(drops, Is.Not.Empty, "a profile that drops nothing proves nothing");
                foreach (GemLootDrop drop in drops)
                {
                    Assert.That(GemCatalogRules.GetFamily(drop.Type), Is.Not.EqualTo(GemFamily.Special));
                }
            }
        }

        [Test]
        public void TypeIsUniformInsideEachFamily_AndComesFromTheCatalogLists()
        {
            // The poi row has every family, so the three lists are exercised with the largest chance.
            List<GemLootDrop> drops = Collect(PoiTreasure, Samples, out _);
            var counts = new Dictionary<GemType, int>();
            var familyTotals = new Dictionary<GemFamily, int>();
            foreach (GemLootDrop drop in drops)
            {
                GemFamily family = GemCatalogRules.GetFamily(drop.Type);
                counts[drop.Type] = counts.GetValueOrDefault(drop.Type) + 1;
                familyTotals[family] = familyTotals.GetValueOrDefault(family) + 1;
            }

            foreach (GemFamily family in new[] { GemFamily.Conventional, GemFamily.Elemental, GemFamily.Special })
            {
                IReadOnlyList<GemType> types = GemCatalogRules.GetTypes(family);
                Assert.That(types.Count, Is.EqualTo(family == GemFamily.Conventional ? 9 : family == GemFamily.Elemental ? 4 : 3));
                foreach (GemType type in types)
                {
                    Assert.That(counts.ContainsKey(type), Is.True, $"{type} appears");
                    AssertRate(counts[type], familyTotals[family], 1d / types.Count, $"{type} share of its family");
                }
            }

            foreach (GemType type in counts.Keys) Assert.That(GemCatalogRules.GetFamily(type), Is.Not.EqualTo(GemFamily.None));
        }

        [Test]
        public void SizeSplit_ForConventional_Is55_30_12_3()
        {
            List<GemLootDrop> drops = Collect(PoiTreasure, Samples, out _);
            var bySize = new Dictionary<GemSize, int>();
            int ladderDrops = 0;
            foreach (GemLootDrop drop in drops)
            {
                if (GemCatalogRules.GetFamily(drop.Type) != GemFamily.Conventional) continue;
                ladderDrops++;
                bySize[drop.Size] = bySize.GetValueOrDefault(drop.Size) + 1;
            }

            AssertRate(bySize.GetValueOrDefault(GemSize.Fragment), ladderDrops, 0.55d, "Fragmento");
            AssertRate(bySize.GetValueOrDefault(GemSize.Shard), ladderDrops, 0.30d, "Esquirla");
            AssertRate(bySize.GetValueOrDefault(GemSize.Gem), ladderDrops, 0.12d, "Gema");
            AssertRate(bySize.GetValueOrDefault(GemSize.Perfect), ladderDrops, 0.03d, "Perfecta");
            Assert.That(bySize.Count, Is.EqualTo(4), "no other size exists");
        }

        // TASK-362 S3: an elemental gem is single-size (no size roll) and its type is uniform among the four elements.
        [Test]
        public void ElementalGems_AreAlwaysSizeGem_AndTheFourTypesAreEquallyLikely()
        {
            var elementalOnly = new GemLootProfileValues(10_000, 0, 10_000, 0);
            List<GemLootDrop> drops = Collect(elementalOnly, Samples, out _);
            Assert.That(drops.Count, Is.EqualTo(Samples), "a certain elemental-only profile always drops");

            var counts = new Dictionary<GemType, int>();
            foreach (GemLootDrop drop in drops)
            {
                Assert.That(GemCatalogRules.GetFamily(drop.Type), Is.EqualTo(GemFamily.Elemental));
                Assert.That(drop.Size, Is.EqualTo(GemSize.Gem));
                Assert.That(drop.LootId, Is.EqualTo($"GEM_{GemCatalogRules.GetTypeToken(drop.Type)}_GEM"));
                counts[drop.Type] = counts.GetValueOrDefault(drop.Type) + 1;
            }

            Assert.That(counts.Count, Is.EqualTo(4), "Fire, Ice, Lightning and Toxic all appear");
            foreach (KeyValuePair<GemType, int> pair in counts) AssertRate(pair.Value, drops.Count, 0.25d, $"{pair.Key} share");
        }

        [Test]
        public void SpecialGems_AreAlwaysSizeGem()
        {
            List<GemLootDrop> drops = Collect(EliteEnemy, Samples, out _);
            Assert.That(drops, Is.Not.Empty);
            List<GemLootDrop> special = drops.FindAll(drop => GemCatalogRules.GetFamily(drop.Type) == GemFamily.Special);
            Assert.That(special, Is.Not.Empty, "the elite row has a 10% special share, so special gems must be among the drops");
            foreach (GemLootDrop drop in special) Assert.That(drop.Size, Is.EqualTo(GemSize.Gem));
        }

        [Test]
        public void EveryDropIsAValidCatalogCombination_WithTheContractLootId()
        {
            List<GemLootDrop> drops = Collect(PoiTreasure, 20_000, out _);
            Assert.That(drops, Is.Not.Empty);
            foreach (GemLootDrop drop in drops)
            {
                Assert.That(GemCatalogRules.IsValidCombination(drop.Type, drop.Size), Is.True);
                Assert.That(GemCatalogRules.TryGetEntry(drop.Type, drop.Size, out GemCatalogEntry entry), Is.True);
                Assert.That(drop.LootId, Is.EqualTo(entry.Id));
                Assert.That(drop.LootId, Does.StartWith("GEM_"));
            }
        }

        [Test]
        public void ResolvedLootIds_ExistInTheCatalogAsGemDefinitionsOfTheSameTypeAndSize()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(catalog, Is.Not.Null);
            List<GemLootDrop> drops = Collect(PoiTreasure, 20_000, out _);
            Assert.That(drops, Is.Not.Empty);
            foreach (GemLootDrop drop in drops)
            {
                Assert.That(catalog.TryGet(drop.LootId, out LootDefinition definition), Is.True, drop.LootId);
                Assert.That(definition.GemDefinition, Is.Not.Null, drop.LootId);
                Assert.That(definition.GemDefinition.Type, Is.EqualTo(drop.Type));
                Assert.That(definition.GemDefinition.Size, Is.EqualTo(drop.Size));
            }
        }

        [Test]
        public void SameSeed_YieldsTheSameGem_AndDifferentSeedsYieldDifferentGems()
        {
            var distinct = new HashSet<string>();
            for (int sample = 0; sample < 5_000; sample++)
            {
                LootContainerContentRoller.DeterministicRandom first = RandomFor(sample);
                LootContainerContentRoller.DeterministicRandom second = RandomFor(sample);
                bool a = GemLootRules.TryRoll(PoiTreasure, ref first, out GemLootDrop dropA);
                bool b = GemLootRules.TryRoll(PoiTreasure, ref second, out GemLootDrop dropB);
                Assert.That(b, Is.EqualTo(a));
                Assert.That(dropB, Is.EqualTo(dropA));
                if (a) distinct.Add(dropA.LootId);
            }

            Assert.That(distinct.Count, Is.GreaterThan(20), "the seeds spread over many different gems");
        }

        [Test]
        public void GemsOfOneRoll_ResolveIndependently()
        {
            // Two gems drawn one after the other from the same stream must not be tied to each other.
            var certain = new GemLootProfileValues(10_000, 4500, 3500, 2000);
            int sameType = 0, sameSize = 0, pairs = 4_000;
            for (int sample = 0; sample < pairs; sample++)
            {
                LootContainerContentRoller.DeterministicRandom random = RandomFor(sample);
                Assert.That(GemLootRules.TryRoll(certain, ref random, out GemLootDrop first), Is.True);
                Assert.That(GemLootRules.TryRoll(certain, ref random, out GemLootDrop second), Is.True);
                if (first.Type == second.Type) sameType++;
                if (first.Size == second.Size) sameSize++;
            }

            // 16 types with an uneven family split: two independent gems share a type well under half of the time,
            // and a size more often than not (the Fragmento share) but never always.
            Assert.That(sameType, Is.GreaterThan(0).And.LessThan(pairs / 4));
            Assert.That(sameSize, Is.GreaterThan(pairs / 4).And.LessThan(pairs * 9 / 10));
        }

        [Test]
        public void ChanceZeroNeverDrops_AndChanceTenThousandAlwaysDrops()
        {
            var never = new GemLootProfileValues(0, 10_000, 0, 0);
            var always = new GemLootProfileValues(10_000, 10_000, 0, 0);
            for (int sample = 0; sample < 2_000; sample++)
            {
                LootContainerContentRoller.DeterministicRandom a = RandomFor(sample);
                LootContainerContentRoller.DeterministicRandom b = RandomFor(sample);
                Assert.That(GemLootRules.TryRoll(never, ref a, out _), Is.False);
                Assert.That(GemLootRules.TryRoll(always, ref b, out GemLootDrop drop), Is.True);
                Assert.That(GemCatalogRules.GetFamily(drop.Type), Is.EqualTo(GemFamily.Conventional));
            }
        }

        [Test]
        public void Profile_ValidationRejectsOutOfRangeChanceAndASplitThatDoesNotAddUp()
        {
            Assert.That(new GemLootProfileValues(500, 7500, 2500, 0).TryValidate(out string error), Is.True, error);
            Assert.That(new GemLootProfileValues(-1, 7500, 2500, 0).TryValidate(out error), Is.False);
            Assert.That(error, Does.Contain("chance"));
            Assert.That(new GemLootProfileValues(10_001, 7500, 2500, 0).TryValidate(out error), Is.False);
            Assert.That(new GemLootProfileValues(500, 7000, 2500, 0).TryValidate(out error), Is.False);
            Assert.That(error, Does.Contain("10000"));
            Assert.That(new GemLootProfileValues(500, 11_000, -1000, 0).TryValidate(out error), Is.False);
        }
    }
}
#endif
