#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>TASK-343 S1 and TASK-362 S1/S4: pure Doc 25 gem catalog rules (type, size, family, ids, values).</summary>
    public sealed class GemCatalogRulesTests
    {
        private static readonly GemType[] Conventional =
        {
            GemType.Swiftness, GemType.Fortitude, GemType.PhysicalProtection, GemType.MagicProtection,
            GemType.Guardian, GemType.Energy, GemType.Mana, GemType.Agility, GemType.Focus
        };

        private static readonly GemType[] Elemental = { GemType.Fire, GemType.Ice, GemType.Lightning, GemType.Toxic };
        private static readonly GemType[] Special = { GemType.Stability, GemType.Healing, GemType.Recovery };

        [Test]
        public void Entries_AreExactlyTheFortyThreeDoc25Definitions_WithUniqueIds()
        {
            IReadOnlyList<GemCatalogEntry> entries = GemCatalogRules.Entries;

            Assert.That(entries.Count, Is.EqualTo(43));
            Assert.That(GemCatalogRules.DefinitionCount, Is.EqualTo(43));
            Assert.That(entries.Select(entry => entry.Id).Distinct().Count(), Is.EqualTo(43));
            Assert.That(entries.Count(entry => GemCatalogRules.GetFamily(entry.Type) == GemFamily.Conventional), Is.EqualTo(36));
            Assert.That(entries.Count(entry => GemCatalogRules.GetFamily(entry.Type) == GemFamily.Elemental), Is.EqualTo(4));
            Assert.That(entries.Count(entry => GemCatalogRules.GetFamily(entry.Type) == GemFamily.Special), Is.EqualTo(3));
        }

        [Test]
        public void Entries_CoverEverySizeOfConventionalTypes_AndOnlyGemSizeOfElementalsAndSpecials()
        {
            foreach (GemType type in Conventional)
            {
                foreach (GemSize size in new[] { GemSize.Fragment, GemSize.Shard, GemSize.Gem, GemSize.Perfect })
                {
                    Assert.That(GemCatalogRules.IsValidCombination(type, size), Is.True, $"{type} {size}");
                    Assert.That(GemCatalogRules.TryGetEntry(type, size, out _), Is.True, $"{type} {size}");
                }
            }

            foreach (GemType type in Elemental.Concat(Special))
            {
                Assert.That(GemCatalogRules.IsValidCombination(type, GemSize.Gem), Is.True, type.ToString());
                Assert.That(GemCatalogRules.TryGetEntry(type, GemSize.Gem, out _), Is.True, type.ToString());
                foreach (GemSize size in new[] { GemSize.Fragment, GemSize.Shard, GemSize.Perfect })
                {
                    Assert.That(GemCatalogRules.IsValidCombination(type, size), Is.False, $"{type} {size}");
                    Assert.That(GemCatalogRules.TryGetEntry(type, size, out _), Is.False, $"{type} {size}");
                }
            }
        }

        // TASK-362 S1: the four elementals share one definition shape; the element never changes the values.
        [Test]
        public void ElementalGems_ExistInASingleSize_WithTheSameValuesForEveryElement()
        {
            foreach (GemType type in Elemental)
            {
                Assert.That(GemCatalogRules.TryGetEntry(type, GemSize.Gem, out GemCatalogEntry entry), Is.True, type.ToString());
                Assert.That(entry.ObjectValue, Is.EqualTo(180), type.ToString());
                Assert.That(entry.SellValuePerUnit, Is.EqualTo(225), type.ToString());
                Assert.That(GemCatalogRules.TryGetBuyPrice(entry.Id, out int buy), Is.True, type.ToString());
                Assert.That(buy, Is.EqualTo(750), type.ToString());
            }

            Assert.That(GemCatalogRules.Entries.Where(e => GemCatalogRules.GetFamily(e.Type) == GemFamily.Elemental).Select(e => e.Id),
                Is.EqualTo(new[] { "GEM_FIRE_GEM", "GEM_ICE_GEM", "GEM_LIGHTNING_GEM", "GEM_TOXIC_GEM" }));
        }

        [TestCase(GemType.None, GemSize.Gem)]
        [TestCase(GemType.Fire, GemSize.None)]
        [TestCase((GemType)99, GemSize.Gem)]
        [TestCase(GemType.Fire, (GemSize)99)]
        public void IsValidCombination_RejectsUndefinedValues(GemType type, GemSize size)
        {
            Assert.That(GemCatalogRules.IsValidCombination(type, size), Is.False);
            Assert.That(GemCatalogRules.TryGetEntry(type, size, out _), Is.False);
        }

        [Test]
        public void Family_IsDerivedFromTheType()
        {
            foreach (GemType type in Conventional) Assert.That(GemCatalogRules.GetFamily(type), Is.EqualTo(GemFamily.Conventional), type.ToString());
            foreach (GemType type in Elemental) Assert.That(GemCatalogRules.GetFamily(type), Is.EqualTo(GemFamily.Elemental), type.ToString());
            foreach (GemType type in Special) Assert.That(GemCatalogRules.GetFamily(type), Is.EqualTo(GemFamily.Special), type.ToString());
            Assert.That(GemCatalogRules.GetFamily(GemType.None), Is.EqualTo(GemFamily.None));
            Assert.That(GemCatalogRules.GetFamily((GemType)99), Is.EqualTo(GemFamily.None));
        }

        [Test]
        public void OnlyConventionalAndSpecialGemsAreSocketable()
        {
            foreach (GemType type in Conventional.Concat(Special)) Assert.That(GemCatalogRules.IsSocketable(type), Is.True, type.ToString());
            foreach (GemType type in Elemental) Assert.That(GemCatalogRules.IsSocketable(type), Is.False, type.ToString());
            Assert.That(GemCatalogRules.IsSocketable(GemType.None), Is.False);
        }

        [TestCase(GemType.Swiftness, GemSize.Fragment, "GEM_SWIFTNESS_FRAGMENT", "Fragmento de Rapidez")]
        [TestCase(GemType.Swiftness, GemSize.Shard, "GEM_SWIFTNESS_SHARD", "Esquirla de Rapidez")]
        [TestCase(GemType.Swiftness, GemSize.Gem, "GEM_SWIFTNESS_GEM", "Gema de Rapidez")]
        [TestCase(GemType.Swiftness, GemSize.Perfect, "GEM_SWIFTNESS_PERFECT", "Gema Perfecta de Rapidez")]
        [TestCase(GemType.PhysicalProtection, GemSize.Fragment, "GEM_PHYSICAL_PROTECTION_FRAGMENT", "Fragmento de Protección Física")]
        [TestCase(GemType.MagicProtection, GemSize.Shard, "GEM_MAGIC_PROTECTION_SHARD", "Esquirla de Protección Mágica")]
        [TestCase(GemType.Focus, GemSize.Perfect, "GEM_FOCUS_PERFECT", "Gema Perfecta de Concentración")]
        [TestCase(GemType.Fortitude, GemSize.Fragment, "GEM_FORTITUDE_FRAGMENT", "Fragmento de Fortaleza")]
        [TestCase(GemType.Mana, GemSize.Fragment, "GEM_MANA_FRAGMENT", "Fragmento de Maná")]
        [TestCase(GemType.Toxic, GemSize.Gem, "GEM_TOXIC_GEM", "Gema de Tóxico")]
        [TestCase(GemType.Lightning, GemSize.Gem, "GEM_LIGHTNING_GEM", "Gema de Electricidad")]
        [TestCase(GemType.Fire, GemSize.Gem, "GEM_FIRE_GEM", "Gema de Fuego")]
        [TestCase(GemType.Ice, GemSize.Gem, "GEM_ICE_GEM", "Gema de Hielo")]
        [TestCase(GemType.Stability, GemSize.Gem, "GEM_STABILITY_GEM", "Gema de Estabilidad")]
        [TestCase(GemType.Healing, GemSize.Gem, "GEM_HEALING_GEM", "Gema de Sanación")]
        [TestCase(GemType.Recovery, GemSize.Gem, "GEM_RECOVERY_GEM", "Gema de Recuperación")]
        public void Entry_HasTheContractIdAndSpanishDisplayName(GemType type, GemSize size, string id, string displayName)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry), Is.True);
            Assert.That(entry.Type, Is.EqualTo(type));
            Assert.That(entry.Size, Is.EqualTo(size));
            Assert.That(entry.Id, Is.EqualTo(id));
            Assert.That(entry.DisplayName, Is.EqualTo(displayName));
            Assert.That(GemCatalogRules.TryGetEntry(id, out GemCatalogEntry byId), Is.True);
            Assert.That(byId, Is.EqualTo(entry));
        }

        [Test]
        public void TryGetEntryById_RejectsUnknownAndLegacyIds()
        {
            foreach (string id in new[] { null, "", "GEM_RUBY", "RES_RUBY_GEM", "RES_ATTUNEMENT_GEM", "GEM_STABILITY_SHARD", "GEM_FIRE_FRAGMENT", "GEM_ICE_SHARD", "GEM_LIGHTNING_PERFECT", "GEM_TOXIC_PERFECT", "gem_swiftness_gem" })
            {
                Assert.That(GemCatalogRules.TryGetEntry(id, out _), Is.False, id ?? "null");
            }
        }

        // Doc 25 section 13 (Venta / ObjectValue); the Compra column is TryGetBuyPrice below.
        [TestCase(GemType.Fire, GemSize.Gem, 180, 225)]
        [TestCase(GemType.Swiftness, GemSize.Shard, 60, 60)]
        [TestCase(GemType.Swiftness, GemSize.Gem, 180, 225)]
        [TestCase(GemType.Agility, GemSize.Fragment, 20, 15)]
        [TestCase(GemType.Agility, GemSize.Perfect, 540, 825)]
        [TestCase(GemType.Stability, GemSize.Gem, 300, 450)]
        [TestCase(GemType.Healing, GemSize.Gem, 300, 450)]
        [TestCase(GemType.Recovery, GemSize.Gem, 300, 450)]
        public void Entry_ValuesFollowTheSectionThirteenTable(GemType type, GemSize size, int objectValue, int sellValue)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry), Is.True);
            Assert.That(entry.ObjectValue, Is.EqualTo(objectValue));
            Assert.That(entry.SellValuePerUnit, Is.EqualTo(sellValue));
        }

        // Doc 25 section 13 Compra column (TASK-350 S4): Fragmento 50, Esquirla 200, Gema 750 for conventional types; elementals only Gema 750 (TASK-362).
        [TestCase(GemType.Swiftness, GemSize.Fragment, 50)]
        [TestCase(GemType.Swiftness, GemSize.Shard, 200)]
        [TestCase(GemType.Swiftness, GemSize.Gem, 750)]
        [TestCase(GemType.Mana, GemSize.Fragment, 50)]
        [TestCase(GemType.Fire, GemSize.Gem, 750)]
        [TestCase(GemType.Toxic, GemSize.Gem, 750)]
        public void TryGetBuyPrice_FollowsTheSectionThirteenTable_ByTypeAndById(GemType type, GemSize size, int price)
        {
            Assert.That(GemCatalogRules.TryGetBuyPrice(type, size, out int bySize), Is.True);
            Assert.That(bySize, Is.EqualTo(price));
            Assert.That(GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry), Is.True);
            Assert.That(GemCatalogRules.TryGetBuyPrice(entry.Id, out int byId), Is.True);
            Assert.That(byId, Is.EqualTo(price));
        }

        [Test]
        public void TryGetBuyPrice_PerfectAndSpecialGemsAreNeverBuyable()
        {
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries.Where(e => e.Size == GemSize.Perfect ||
                GemCatalogRules.GetFamily(e.Type) == GemFamily.Special))
            {
                Assert.That(GemCatalogRules.TryGetBuyPrice(entry.Type, entry.Size, out int price), Is.False, entry.Id);
                Assert.That(price, Is.EqualTo(0), entry.Id);
                Assert.That(GemCatalogRules.TryGetBuyPrice(entry.Id, out _), Is.False, entry.Id);
            }
        }

        [Test]
        public void TryGetBuyPrice_ExactlyTheFragmentShardAndGemOfConventionalTypesAndTheElementalGemHaveOne()
        {
            Assert.That(GemCatalogRules.Entries.Count(e => GemCatalogRules.TryGetBuyPrice(e.Id, out _)), Is.EqualTo(9 * 3 + 4));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("RES_RUNE_FRAGMENT")]
        [TestCase("GEM_RUBY")]
        public void TryGetBuyPrice_RejectsIdsThatAreNotCatalogGems(string id)
        {
            Assert.That(GemCatalogRules.TryGetBuyPrice(id, out int price), Is.False);
            Assert.That(price, Is.EqualTo(0));
        }

        [TestCase(GemType.None, GemSize.Fragment)]
        [TestCase(GemType.Stability, GemSize.Fragment)]
        [TestCase(GemType.Fire, GemSize.Fragment)]
        [TestCase(GemType.Ice, GemSize.Shard)]
        [TestCase(GemType.Fire, GemSize.None)]
        public void TryGetBuyPrice_RejectsInvalidCombinations(GemType type, GemSize size)
        {
            Assert.That(GemCatalogRules.TryGetBuyPrice(type, size, out int price), Is.False);
            Assert.That(price, Is.EqualTo(0));
        }
    }
}
#endif
