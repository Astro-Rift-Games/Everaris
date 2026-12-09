#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>TASK-347 S1, S2, S3, S4: pure Doc 25 section 5 Arcanist fusion rules (costs, ladder, rejections, shown chance).</summary>
    public sealed class GemFusionRulesTests
    {
        private const string IdA = "1123456789abcdef01234567";
        private const string IdB = "2123456789abcdef01234567";
        private const string IdC = "3123456789abcdef01234567";

        private static GemFusionRules.Input[] Three(string lootId) => new[]
        {
            new GemFusionRules.Input(lootId, IdA), new GemFusionRules.Input(lootId, IdB), new GemFusionRules.Input(lootId, IdC)
        };

        [Test]
        public void Constants_AreTheDoc25EconomyValues()
        {
            Assert.That(GemFusionRules.FragmentFusionGoldCost, Is.EqualTo(50));
            Assert.That(GemFusionRules.ShardFusionGoldCost, Is.EqualTo(150));
            Assert.That(GemFusionRules.GemFusionGoldCost, Is.EqualTo(350));
            Assert.That(GemFusionRules.ConventionalSecondaryChance, Is.EqualTo(0.12f));
            Assert.That(GemFusionRules.SpecialSecondaryChance, Is.EqualTo(0.03f));
            Assert.That(GemFusionRules.PerfectSecondaryChance, Is.EqualTo(0.15f).Within(1e-6f));
            Assert.That(GemFusionRules.GemsRequired, Is.EqualTo(3));
        }

        [Test]
        public void DirectedSecondary_StaysDisabledByConfiguration()
        {
            Assert.That(GemFusionRules.DirectedSecondaryEnabled, Is.False);
        }

        [TestCase(GemSize.Fragment, 50, GemSize.Shard)]
        [TestCase(GemSize.Shard, 150, GemSize.Gem)]
        [TestCase(GemSize.Gem, 350, GemSize.Perfect)]
        public void ConventionalFusion_CostsGoldAndYieldsTheNextSize(GemSize input, int gold, GemSize output)
        {
            Assert.That(GemCatalogRules.TryGetEntry(GemType.Fortitude, input, out GemCatalogEntry entry), Is.True);

            GemFusionRules.Preview preview = GemFusionRules.Evaluate(Three(entry.Id));

            Assert.That(preview.CanFuse, Is.True);
            Assert.That(preview.Rejection, Is.EqualTo(GemFusionRules.Reason.None));
            Assert.That(preview.Type, Is.EqualTo(GemType.Fortitude));
            Assert.That(preview.InputSize, Is.EqualTo(input));
            Assert.That(preview.OutputSize, Is.EqualTo(output));
            Assert.That(preview.GoldCost, Is.EqualTo(gold));
            Assert.That(GemCatalogRules.TryGetEntry(GemType.Fortitude, output, out GemCatalogEntry expected), Is.True);
            Assert.That(preview.OutputLootId, Is.EqualTo(expected.Id));
        }

        [TestCase("GEM_FORTITUDE_FRAGMENT", "GEM_FORTITUDE_SHARD")]
        [TestCase("GEM_MANA_SHARD", "GEM_MANA_GEM")]
        [TestCase("GEM_PHYSICAL_PROTECTION_GEM", "GEM_PHYSICAL_PROTECTION_PERFECT")]
        public void Fusion_ReturnsTheCatalogIdOfTheNextSize(string inputId, string outputId)
        {
            Assert.That(GemFusionRules.Evaluate(Three(inputId)).OutputLootId, Is.EqualTo(outputId));
        }

        // TASK-362 S2: elementals have a single size and never fuse; the rejection charges nothing and names no output.
        [TestCase("GEM_FIRE_GEM")]
        [TestCase("GEM_ICE_GEM")]
        [TestCase("GEM_LIGHTNING_GEM")]
        [TestCase("GEM_TOXIC_GEM")]
        public void ElementalFusion_IsRejectedAsMaxSize_WithNoGoldNoOutput(string lootId)
        {
            GemFusionRules.Preview preview = GemFusionRules.Evaluate(Three(lootId));

            Assert.That(preview.CanFuse, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemFusionRules.Reason.MaxSize));
            Assert.That(preview.GoldCost, Is.EqualTo(0));
            Assert.That(preview.OutputLootId, Is.Null);
            Assert.That(preview.SecondaryChance, Is.EqualTo(0f));
        }

        [Test]
        public void ElementalFusion_IsRejectedEvenWithTheInventoryCapacityOverload()
        {
            Assert.That(GemFusionRules.Evaluate(Three("GEM_FIRE_GEM"), 0).Rejection, Is.EqualTo(GemFusionRules.Reason.MaxSize));
        }

        // The retired elemental sizes no longer exist in the catalog, so they are unknown ids, not fusable gems.
        [TestCase("GEM_FIRE_FRAGMENT")]
        [TestCase("GEM_ICE_SHARD")]
        [TestCase("GEM_LIGHTNING_PERFECT")]
        public void RetiredElementalSizes_AreInvalidInput(string lootId)
        {
            Assert.That(GemFusionRules.Evaluate(Three(lootId)).Rejection, Is.EqualTo(GemFusionRules.Reason.InvalidInput));
        }

        [Test]
        public void ConventionalPerfectOutput_ShowsTheFifteenPercentTotalSecondaryChance()
        {
            GemFusionRules.Preview preview = GemFusionRules.Evaluate(Three("GEM_AGILITY_GEM"));

            Assert.That(preview.OutputSize, Is.EqualTo(GemSize.Perfect));
            Assert.That(preview.SecondaryChance, Is.EqualTo(0.15f).Within(1e-6f));
        }

        [TestCase("GEM_FORTITUDE_FRAGMENT")]
        [TestCase("GEM_FORTITUDE_SHARD")]
        public void NonPerfectOutput_ShowsNoSecondaryChance(string inputId)
        {
            Assert.That(GemFusionRules.Evaluate(Three(inputId)).SecondaryChance, Is.EqualTo(0f));
        }

        [TestCase("GEM_FORTITUDE_PERFECT")]
        [TestCase("GEM_STABILITY_GEM")]
        [TestCase("GEM_HEALING_GEM")]
        [TestCase("GEM_RECOVERY_GEM")]
        public void PerfectAndSpecialGems_AreRejectedAsMaxSize(string lootId)
        {
            GemFusionRules.Preview preview = GemFusionRules.Evaluate(Three(lootId));

            Assert.That(preview.CanFuse, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemFusionRules.Reason.MaxSize));
            Assert.That(preview.GoldCost, Is.EqualTo(0));
            Assert.That(preview.OutputLootId, Is.Null);
            Assert.That(preview.SecondaryChance, Is.EqualTo(0f));
        }

        [Test]
        public void DifferentTypes_AreRejectedAsMismatch()
        {
            var gems = new[]
            {
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdA),
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdB),
                new GemFusionRules.Input("GEM_MANA_FRAGMENT", IdC)
            };

            GemFusionRules.Preview preview = GemFusionRules.Evaluate(gems);

            Assert.That(preview.CanFuse, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemFusionRules.Reason.Mismatch));
        }

        [Test]
        public void DifferentSizes_AreRejectedAsMismatch()
        {
            var gems = new[]
            {
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdA),
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdB),
                new GemFusionRules.Input("GEM_FORTITUDE_SHARD", IdC)
            };

            Assert.That(GemFusionRules.Evaluate(gems).Rejection, Is.EqualTo(GemFusionRules.Reason.Mismatch));
        }

        [Test]
        public void ElementalAndConventionalOfTheSameSize_AreRejectedAsMismatch()
        {
            var gems = new[]
            {
                new GemFusionRules.Input("GEM_FORTITUDE_GEM", IdA),
                new GemFusionRules.Input("GEM_FIRE_GEM", IdB),
                new GemFusionRules.Input("GEM_FIRE_GEM", IdC)
            };

            Assert.That(GemFusionRules.Evaluate(gems).Rejection, Is.EqualTo(GemFusionRules.Reason.Mismatch));
        }

        [Test]
        public void MismatchTakesPrecedenceOverMaxSize()
        {
            var gems = new[]
            {
                new GemFusionRules.Input("GEM_FORTITUDE_PERFECT", IdA),
                new GemFusionRules.Input("GEM_FORTITUDE_PERFECT", IdB),
                new GemFusionRules.Input("GEM_FORTITUDE_GEM", IdC)
            };

            Assert.That(GemFusionRules.Evaluate(gems).Rejection, Is.EqualTo(GemFusionRules.Reason.Mismatch));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(4)]
        public void AnythingButExactlyThreeGems_IsInvalidInput(int count)
        {
            var gems = new List<GemFusionRules.Input>();
            string[] ids = { IdA, IdB, IdC, "4123456789abcdef01234567" };
            for (int i = 0; i < count; i++) gems.Add(new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", ids[i]));

            GemFusionRules.Preview preview = GemFusionRules.Evaluate(gems);

            Assert.That(preview.CanFuse, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemFusionRules.Reason.InvalidInput));
        }

        [Test]
        public void NullGemList_IsInvalidInput()
        {
            Assert.That(GemFusionRules.Evaluate(null).Rejection, Is.EqualTo(GemFusionRules.Reason.InvalidInput));
        }

        [Test]
        public void RepeatedInstance_IsInvalidInput()
        {
            var gems = new[]
            {
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdA),
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdA),
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdB)
            };

            Assert.That(GemFusionRules.Evaluate(gems).Rejection, Is.EqualTo(GemFusionRules.Reason.InvalidInput));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not-an-instance-id")]
        public void MissingOrMalformedInstanceId_IsInvalidInput(string instanceId)
        {
            var gems = new[]
            {
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdA),
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdB),
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", instanceId)
            };

            Assert.That(GemFusionRules.Evaluate(gems).Rejection, Is.EqualTo(GemFusionRules.Reason.InvalidInput));
        }

        [TestCase("RES_WITHERED_BONE")]
        [TestCase("GEM_NOPE_FRAGMENT")]
        [TestCase(null)]
        public void UnknownOrNonGemLootId_IsInvalidInput(string lootId)
        {
            Assert.That(GemFusionRules.Evaluate(Three(lootId)).Rejection, Is.EqualTo(GemFusionRules.Reason.InvalidInput));
        }

        [Test]
        public void InvalidInputTakesPrecedenceOverMismatch()
        {
            var gems = new[]
            {
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdA),
                new GemFusionRules.Input("GEM_MANA_SHARD", IdB),
                new GemFusionRules.Input("GEM_FORTITUDE_FRAGMENT", IdA)
            };

            Assert.That(GemFusionRules.Evaluate(gems).Rejection, Is.EqualTo(GemFusionRules.Reason.InvalidInput));
        }

        private const int Capacity = LocalProfileSnapshot.MaxLoadoutSlots;

        private static GemFusionRules.Input[] FromLoadout(string lootId, int inLoadout) => new[]
        {
            new GemFusionRules.Input(lootId, IdA, inLoadout >= 1),
            new GemFusionRules.Input(lootId, IdB, inLoadout >= 2),
            new GemFusionRules.Input(lootId, IdC, inLoadout >= 3)
        };

        [Test]
        public void Capacity_ThreeStashInputsAndAFullInventory_AreRejectedAsInventoryFull()
        {
            GemFusionRules.Preview preview = GemFusionRules.Evaluate(FromLoadout("GEM_FORTITUDE_FRAGMENT", 0), Capacity);

            Assert.That(preview.CanFuse, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemFusionRules.Reason.InventoryFull));
            Assert.That(preview.GoldCost, Is.EqualTo(0));
            Assert.That(preview.OutputLootId, Is.Null);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void Capacity_AnInventoryInputFreesTheSlotForTheResult(int inLoadout)
        {
            GemFusionRules.Preview preview = GemFusionRules.Evaluate(FromLoadout("GEM_FORTITUDE_FRAGMENT", inLoadout), Capacity);

            Assert.That(preview.CanFuse, Is.True);
            Assert.That(preview.OutputLootId, Is.EqualTo("GEM_FORTITUDE_SHARD"));
        }

        [Test]
        public void Capacity_OneFreeSlotIsEnoughForThreeStashInputs()
        {
            Assert.That(GemFusionRules.Evaluate(FromLoadout("GEM_FORTITUDE_FRAGMENT", 0), Capacity - 1).CanFuse, Is.True);
        }

        [Test]
        public void Capacity_DefaultInputsSitInTheStash()
        {
            Assert.That(GemFusionRules.Evaluate(Three("GEM_FORTITUDE_FRAGMENT"), Capacity).Rejection,
                Is.EqualTo(GemFusionRules.Reason.InventoryFull));
        }

        [Test]
        public void Capacity_NeverHidesTheInputRejections()
        {
            Assert.That(GemFusionRules.Evaluate(FromLoadout("GEM_TOXIC_GEM", 0), Capacity).Rejection,
                Is.EqualTo(GemFusionRules.Reason.MaxSize));
            Assert.That(GemFusionRules.Evaluate(FromLoadout("GEM_FORTITUDE_PERFECT", 0), Capacity).Rejection,
                Is.EqualTo(GemFusionRules.Reason.MaxSize));
            Assert.That(GemFusionRules.Evaluate(null, Capacity).Rejection, Is.EqualTo(GemFusionRules.Reason.InvalidInput));
        }

        [TestCase(GemSize.Fragment, true, 50)]
        [TestCase(GemSize.Shard, true, 150)]
        [TestCase(GemSize.Gem, true, 350)]
        [TestCase(GemSize.Perfect, false, 0)]
        [TestCase(GemSize.None, false, 0)]
        public void TryGetGoldCost_KnowsOnlyTheFusableSizes(GemSize size, bool known, int gold)
        {
            Assert.That(GemFusionRules.TryGetGoldCost(size, out int cost), Is.EqualTo(known));
            Assert.That(cost, Is.EqualTo(gold));
        }

        [Test]
        public void EveryFusableConventionalGem_HasACatalogOutput_AndEveryElementalOrSpecialIsRejected()
        {
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                GemFamily family = GemCatalogRules.GetFamily(entry.Type);
                if (family != GemFamily.Conventional)
                {
                    Assert.That(GemFusionRules.Evaluate(Three(entry.Id)).CanFuse, Is.False, entry.Id);
                    continue;
                }

                if (entry.Size == GemSize.Perfect) continue;

                GemFusionRules.Preview preview = GemFusionRules.Evaluate(Three(entry.Id));

                Assert.That(preview.CanFuse, Is.True, entry.Id);
                Assert.That(GemCatalogRules.TryGetEntry(preview.OutputLootId, out GemCatalogEntry output), Is.True, entry.Id);
                Assert.That(output.Type, Is.EqualTo(entry.Type), entry.Id);
                Assert.That(output.Size, Is.EqualTo(preview.OutputSize), entry.Id);
            }
        }
    }
}
#endif
