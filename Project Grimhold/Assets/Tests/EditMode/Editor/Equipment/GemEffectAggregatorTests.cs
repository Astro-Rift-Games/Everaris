#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-345 T1 (S1, S3, S4): totals of the installed conventional gems of the active pieces: sums, multiplicative
    /// reductions, caps and the Weapon Set activation rule (Doc 25 section 8).
    /// </summary>
    public sealed class GemEffectAggregatorTests
    {
        private const float Tolerance = 1e-5f;

        private readonly List<Object> _created = new();
        private readonly Dictionary<string, LootDefinition> _catalog = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--) Object.DestroyImmediate(_created[i]);
            _created.Clear();
            _catalog.Clear();
        }

        // --- Sums -----------------------------------------------------------------------------------------------

        [Test]
        public void FlatResources_SumAcrossGemsAndPieces()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Helmet] = Sockets(GemSocketPieceKind.Helmet, Gem(GemType.Fortitude, GemSize.Fragment)),
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest,
                    Gem(GemType.Fortitude, GemSize.Perfect), Gem(GemType.Energy, GemSize.Shard), Gem(GemType.Energy, GemSize.Gem),
                    Gem(GemType.Mana, GemSize.Perfect), Gem(GemType.Mana, GemSize.Fragment))
            };

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(totals.MaxHealthBonus, Is.EqualTo(40f).Within(Tolerance));
            Assert.That(totals.MaxStaminaBonus, Is.EqualTo(43f).Within(Tolerance));
            Assert.That(totals.MaxManaBonus, Is.EqualTo(80f).Within(Tolerance));
        }

        [Test]
        public void AttackSpeed_And_SprintBonuses_SumBelowTheirCaps()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest,
                    Gem(GemType.Swiftness, GemSize.Perfect), Gem(GemType.Swiftness, GemSize.Shard),
                    Gem(GemType.Agility, GemSize.Gem), Gem(GemType.Agility, GemSize.Fragment))
            };

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(totals.AttackSpeedBonus, Is.EqualTo(0.17f).Within(Tolerance));
            Assert.That(totals.SprintSpeedBonus, Is.EqualTo(0.065f).Within(Tolerance));
        }

        [Test]
        public void Protections_ComposeMultiplicatively_AndIndependently()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest,
                    Gem(GemType.PhysicalProtection, GemSize.Perfect), Gem(GemType.PhysicalProtection, GemSize.Gem),
                    Gem(GemType.MagicProtection, GemSize.Shard))
            };

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(totals.PhysicalProtection, Is.EqualTo(1f - 0.95f * 0.955f).Within(Tolerance));
            Assert.That(totals.MagicProtection, Is.EqualTo(0.035f).Within(Tolerance));
        }

        [Test]
        public void GuardianAndFocus_ComposeMultiplicatively_BelowTheirCaps()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest,
                    Gem(GemType.Guardian, GemSize.Perfect), Gem(GemType.Guardian, GemSize.Gem),
                    Gem(GemType.Focus, GemSize.Shard), Gem(GemType.Focus, GemSize.Fragment))
            };

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(totals.GuardianReduction, Is.EqualTo(1f - 0.92f * 0.935f).Within(Tolerance));
            Assert.That(totals.FocusReduction, Is.EqualTo(1f - 0.95f * 0.97f).Within(Tolerance));
        }

        // --- Caps -----------------------------------------------------------------------------------------------

        [TestCase(3, 0.30f)]
        [TestCase(4, 0.40f)]
        [TestCase(5, 0.40f)]
        public void AttackSpeed_IsCappedAtFortyPercent(int perfectGems, float expected)
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest, Repeat(GemType.Swiftness, GemSize.Perfect, perfectGems))
            };

            Assert.That(Aggregate(equipped, WeaponSetSlot.SetA).AttackSpeedBonus, Is.EqualTo(expected).Within(Tolerance));
        }

        [TestCase(3, 0.15f)]
        [TestCase(4, 0.20f)]
        [TestCase(5, 0.20f)]
        public void SprintSpeed_IsCappedAtTwentyPercent(int perfectGems, float expected)
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest, Repeat(GemType.Agility, GemSize.Perfect, perfectGems))
            };

            Assert.That(Aggregate(equipped, WeaponSetSlot.SetA).SprintSpeedBonus, Is.EqualTo(expected).Within(Tolerance));
        }

        [Test]
        public void Guardian_StaysBelowTheCap_WithSixPerfectGems_AndIsCappedWithSeven()
        {
            GemEffectTotals six = Aggregate(PerfectGemsOverChestAndBoots(GemType.Guardian, 6), WeaponSetSlot.SetA);
            GemEffectTotals seven = Aggregate(PerfectGemsOverChestAndBoots(GemType.Guardian, 7), WeaponSetSlot.SetA);

            Assert.That(six.GuardianReduction, Is.EqualTo(1f - Mathf.Pow(0.92f, 6)).Within(Tolerance));
            Assert.That(six.GuardianReduction, Is.LessThan(0.40f));
            Assert.That(seven.GuardianReduction, Is.EqualTo(0.40f).Within(Tolerance));
        }

        [Test]
        public void Focus_StaysBelowTheCap_WithSixPerfectGems_AndIsCappedWithSeven()
        {
            GemEffectTotals six = Aggregate(PerfectGemsOverChestAndBoots(GemType.Focus, 6), WeaponSetSlot.SetA);
            GemEffectTotals seven = Aggregate(PerfectGemsOverChestAndBoots(GemType.Focus, 7), WeaponSetSlot.SetA);

            Assert.That(six.FocusReduction, Is.EqualTo(1f - Mathf.Pow(0.92f, 6)).Within(Tolerance));
            Assert.That(six.FocusReduction, Is.LessThan(0.40f));
            Assert.That(seven.FocusReduction, Is.EqualTo(0.40f).Within(Tolerance));
        }

        [Test]
        public void ComposedReduction_ExactlyAtTheCap_IsKept_AndBeyondItIsCapped()
        {
            GemEffectTable table = TableWith(GemType.Guardian, GemSize.Perfect, 0.40f, GemType.Focus, GemSize.Perfect, 0.40f);
            var one = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Helmet] = Sockets(GemSocketPieceKind.Helmet, Gem(GemType.Guardian, GemSize.Perfect)),
                [EquipmentSlot.Gloves] = Sockets(GemSocketPieceKind.Gloves, Gem(GemType.Focus, GemSize.Perfect))
            };
            var two = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest,
                    Gem(GemType.Guardian, GemSize.Perfect), Gem(GemType.Guardian, GemSize.Perfect),
                    Gem(GemType.Focus, GemSize.Perfect), Gem(GemType.Focus, GemSize.Perfect))
            };

            GemEffectTotals atCap = GemEffectAggregator.Aggregate(one, WeaponSetSlot.SetA, Resolve, table);
            GemEffectTotals beyondCap = GemEffectAggregator.Aggregate(two, WeaponSetSlot.SetA, Resolve, table);

            Assert.That(atCap.GuardianReduction, Is.EqualTo(0.40f).Within(Tolerance));
            Assert.That(atCap.FocusReduction, Is.EqualTo(0.40f).Within(Tolerance));
            Assert.That(beyondCap.GuardianReduction, Is.EqualTo(0.40f).Within(Tolerance));
            Assert.That(beyondCap.FocusReduction, Is.EqualTo(0.40f).Within(Tolerance));
        }

        [Test]
        public void ConfiguredCaps_ReplaceTheBaselineCaps()
        {
            var caps = new GemEffectCaps(0.10f, 0.05f, 0.40f, 0.40f);
            Assert.That(GemEffectTable.TryCreate(GemEffectTable.Default.Values, caps, out GemEffectTable table, out string error), Is.True, error);
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest,
                    Gem(GemType.Swiftness, GemSize.Perfect), Gem(GemType.Swiftness, GemSize.Perfect), Gem(GemType.Agility, GemSize.Perfect),
                    Gem(GemType.Agility, GemSize.Perfect))
            };

            GemEffectTotals totals = GemEffectAggregator.Aggregate(equipped, WeaponSetSlot.SetA, Resolve, table);

            Assert.That(totals.AttackSpeedBonus, Is.EqualTo(0.10f).Within(Tolerance));
            Assert.That(totals.SprintSpeedBonus, Is.EqualTo(0.05f).Within(Tolerance));
        }

        [Test]
        public void Protections_AndFlatResources_HaveNoCap()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest,
                    Gem(GemType.PhysicalProtection, GemSize.Perfect), Gem(GemType.PhysicalProtection, GemSize.Perfect),
                    Gem(GemType.PhysicalProtection, GemSize.Perfect), Gem(GemType.PhysicalProtection, GemSize.Perfect),
                    Gem(GemType.PhysicalProtection, GemSize.Perfect)),
                [EquipmentSlot.Boots] = Sockets(GemSocketPieceKind.Boots,
                    Gem(GemType.PhysicalProtection, GemSize.Perfect), Gem(GemType.PhysicalProtection, GemSize.Perfect)),
                [EquipmentSlot.Gloves] = Sockets(GemSocketPieceKind.Gloves,
                    Gem(GemType.MagicProtection, GemSize.Perfect), Gem(GemType.MagicProtection, GemSize.Perfect)),
                [EquipmentSlot.Helmet] = Sockets(GemSocketPieceKind.Helmet, Gem(GemType.Fortitude, GemSize.Perfect)),
                [EquipmentSlot.WeaponSetAMainHand] = Sockets(GemSocketPieceKind.Weapon,
                    Repeat(GemType.Fortitude, GemSize.Perfect, 4))
            };

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(totals.PhysicalProtection, Is.EqualTo(1f - Mathf.Pow(0.95f, 7)).Within(Tolerance));
            Assert.That(totals.PhysicalProtection, Is.GreaterThan(0.30f));
            Assert.That(totals.MagicProtection, Is.EqualTo(1f - 0.95f * 0.95f).Within(Tolerance));
            Assert.That(totals.MaxHealthBonus, Is.EqualTo(150f).Within(Tolerance));
        }

        // --- Activation (S4) ------------------------------------------------------------------------------------

        [TestCase(WeaponSetSlot.SetA, 0.04f)]
        [TestCase(WeaponSetSlot.SetB, 0.07f)]
        public void WeaponAndShieldSockets_CountOnlyForTheActiveWeaponSet(WeaponSetSlot active, float expectedAttackSpeed)
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.WeaponSetAMainHand] = Sockets(GemSocketPieceKind.Weapon, Gem(GemType.Swiftness, GemSize.Fragment)),
                [EquipmentSlot.WeaponSetBMainHand] = Sockets(GemSocketPieceKind.Weapon, Gem(GemType.Swiftness, GemSize.Shard)),
                [EquipmentSlot.WeaponSetAOffHand] = Sockets(GemSocketPieceKind.Shield, Gem(GemType.Fortitude, GemSize.Fragment)),
                [EquipmentSlot.WeaponSetBOffHand] = Sockets(GemSocketPieceKind.Shield, Gem(GemType.Fortitude, GemSize.Perfect))
            };

            GemEffectTotals totals = Aggregate(equipped, active);

            Assert.That(totals.AttackSpeedBonus, Is.EqualTo(expectedAttackSpeed).Within(Tolerance));
            Assert.That(totals.MaxHealthBonus, Is.EqualTo(active == WeaponSetSlot.SetA ? 10f : 30f).Within(Tolerance));
        }

        [Test]
        public void WithoutAnActiveSet_NoWeaponOrShieldSocketCounts_ButArmorStillDoes()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.WeaponSetAMainHand] = Sockets(GemSocketPieceKind.Weapon, Gem(GemType.Swiftness, GemSize.Perfect)),
                [EquipmentSlot.WeaponSetBOffHand] = Sockets(GemSocketPieceKind.Shield, Gem(GemType.Mana, GemSize.Perfect)),
                [EquipmentSlot.Boots] = Sockets(GemSocketPieceKind.Boots, Gem(GemType.Energy, GemSize.Fragment))
            };

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.None);

            Assert.That(totals.AttackSpeedBonus, Is.EqualTo(0f));
            Assert.That(totals.MaxManaBonus, Is.EqualTo(0f));
            Assert.That(totals.MaxStaminaBonus, Is.EqualTo(10f).Within(Tolerance));
        }

        [TestCase(WeaponSetSlot.SetA)]
        [TestCase(WeaponSetSlot.SetB)]
        public void ArmorPieces_AlwaysCount_WhileEquipped_RegardlessOfTheActiveSet(WeaponSetSlot active)
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Helmet] = Sockets(GemSocketPieceKind.Helmet, Gem(GemType.Fortitude, GemSize.Fragment)),
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Fortitude, GemSize.Fragment)),
                [EquipmentSlot.Gloves] = Sockets(GemSocketPieceKind.Gloves, Gem(GemType.Fortitude, GemSize.Fragment)),
                [EquipmentSlot.Boots] = Sockets(GemSocketPieceKind.Boots, Gem(GemType.Fortitude, GemSize.Fragment))
            };

            Assert.That(Aggregate(equipped, active).MaxHealthBonus, Is.EqualTo(40f).Within(Tolerance));
        }

        [Test]
        public void UnequippedPiece_ContributesNothing()
        {
            GemSocketSet helmet = Sockets(GemSocketPieceKind.Helmet, Gem(GemType.Fortitude, GemSize.Perfect));
            GemSocketSet boots = Sockets(GemSocketPieceKind.Boots, Gem(GemType.Fortitude, GemSize.Fragment));
            var withHelmet = new Dictionary<EquipmentSlot, GemSocketSet> { [EquipmentSlot.Helmet] = helmet, [EquipmentSlot.Boots] = boots };
            var withoutHelmet = new Dictionary<EquipmentSlot, GemSocketSet> { [EquipmentSlot.Boots] = boots };

            Assert.That(Aggregate(withHelmet, WeaponSetSlot.SetA).MaxHealthBonus, Is.EqualTo(40f).Within(Tolerance));
            Assert.That(Aggregate(withoutHelmet, WeaponSetSlot.SetA).MaxHealthBonus, Is.EqualTo(10f).Within(Tolerance));
        }

        [Test]
        public void NoEquipment_YieldsNoEffect()
        {
            Assert.That(Aggregate(new Dictionary<EquipmentSlot, GemSocketSet>(), WeaponSetSlot.SetA), Is.EqualTo(GemEffectTotals.None));
            Assert.That(Aggregate(null, WeaponSetSlot.SetA), Is.EqualTo(GemEffectTotals.None));
        }

        [Test]
        public void ASlotThatIsNotAnEquipmentSlot_IsIgnored()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.None] = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Fortitude, GemSize.Perfect))
            };

            Assert.That(Aggregate(equipped, WeaponSetSlot.SetA), Is.EqualTo(GemEffectTotals.None));
        }

        // --- Gems that do not contribute ------------------------------------------------------------------------

        [Test]
        public void ElementalAndSpecialGems_EmptySockets_AndUnknownGems_ContributeNothing()
        {
            LootDefinition unknown = GemTestFactory.CreateLoot(GemType.Swiftness, GemSize.Perfect, out GemDefinition unknownGem);
            _created.Add(unknown);
            _created.Add(unknownGem);
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Fire, GemSize.Perfect), Gem(GemType.Toxic, GemSize.Fragment),
                    Gem(GemType.Stability, GemSize.Gem), Gem(GemType.Healing, GemSize.Gem), Gem(GemType.Recovery, GemSize.Gem)),
                [EquipmentSlot.Helmet] = Sockets(GemSocketPieceKind.Helmet, default(WeaponGemSocket)),
                [EquipmentSlot.Boots] = Sockets(GemSocketPieceKind.Boots, Occupied(unknown)) // not part of the resolver below
            };

            GemEffectTotals totals = Aggregate(equipped, WeaponSetSlot.SetA);

            Assert.That(totals, Is.EqualTo(GemEffectTotals.None));
        }

        [Test]
        public void ConventionalGems_Count_EvenNextToElementalSpecialAndEmptySockets()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>
            {
                [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Fire, GemSize.Perfect), default(WeaponGemSocket),
                    Gem(GemType.Stability, GemSize.Gem), Gem(GemType.Mana, GemSize.Shard))
            };

            Assert.That(Aggregate(equipped, WeaponSetSlot.SetA).MaxManaBonus, Is.EqualTo(36f).Within(Tolerance));
        }

        [Test]
        public void DefaultTotals_AreNeutral()
        {
            GemEffectTotals none = GemEffectTotals.None;

            Assert.That(none.MaxHealthBonus, Is.EqualTo(0f));
            Assert.That(none.MaxStaminaBonus, Is.EqualTo(0f));
            Assert.That(none.MaxManaBonus, Is.EqualTo(0f));
            Assert.That(none.AttackSpeedBonus, Is.EqualTo(0f));
            Assert.That(none.SprintSpeedBonus, Is.EqualTo(0f));
            Assert.That(none.PhysicalProtection, Is.EqualTo(0f));
            Assert.That(none.MagicProtection, Is.EqualTo(0f));
            Assert.That(none.GuardianReduction, Is.EqualTo(0f));
            Assert.That(none.FocusReduction, Is.EqualTo(0f));
        }

        [Test]
        public void ANullResolverOrTable_IsRejectedClearly()
        {
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet>();

            Assert.Throws<System.ArgumentNullException>(() => GemEffectAggregator.Aggregate(equipped, WeaponSetSlot.SetA, null, GemEffectTable.Default));
            Assert.Throws<System.ArgumentNullException>(() => GemEffectAggregator.Aggregate(equipped, WeaponSetSlot.SetA, Resolve, null));
        }

        // --- Helpers --------------------------------------------------------------------------------------------

        private GemEffectTotals Aggregate(IReadOnlyDictionary<EquipmentSlot, GemSocketSet> equipped, WeaponSetSlot active) =>
            GemEffectAggregator.Aggregate(equipped, active, Resolve, GemEffectTable.Default);

        private LootDefinition Resolve(LootId id) => _catalog.TryGetValue(id.Value, out LootDefinition loot) ? loot : null;

        /// <summary>Builds (and registers with the resolver) the catalog loot of a gem, then returns it as an occupied socket.</summary>
        private WeaponGemSocket Gem(GemType type, GemSize size)
        {
            GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry);
            if (!_catalog.TryGetValue(entry.Id, out LootDefinition loot))
            {
                loot = GemTestFactory.CreateLoot(type, size, out GemDefinition gem);
                _created.Add(loot);
                _created.Add(gem);
                _catalog[entry.Id] = loot;
            }

            return Occupied(loot);
        }

        private static WeaponGemSocket Occupied(LootDefinition loot)
        {
            Assert.That(WeaponGemSocket.TryCreateOccupied(loot.LootId, out WeaponGemSocket socket, out string error), Is.True, error);
            return socket;
        }

        private WeaponGemSocket[] Repeat(GemType type, GemSize size, int count)
        {
            var sockets = new WeaponGemSocket[count];
            for (int i = 0; i < count; i++) sockets[i] = Gem(type, size);
            return sockets;
        }

        private static GemSocketSet Sockets(GemSocketPieceKind kind, params WeaponGemSocket[] sockets)
        {
            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        /// <summary>The chest (5 sockets) plus the boots (2 sockets) hold up to seven gems of the given perfect type.</summary>
        private Dictionary<EquipmentSlot, GemSocketSet> PerfectGemsOverChestAndBoots(GemType type, int count)
        {
            WeaponGemSocket[] all = Repeat(type, GemSize.Perfect, count);
            int chestCount = System.Math.Min(count, 5);
            var chest = new WeaponGemSocket[chestCount];
            System.Array.Copy(all, chest, chestCount);
            var equipped = new Dictionary<EquipmentSlot, GemSocketSet> { [EquipmentSlot.Armor] = Sockets(GemSocketPieceKind.Chest, chest) };
            if (count > 5)
            {
                var boots = new WeaponGemSocket[count - 5];
                System.Array.Copy(all, 5, boots, 0, boots.Length);
                equipped[EquipmentSlot.Boots] = Sockets(GemSocketPieceKind.Boots, boots);
            }

            return equipped;
        }

        private static GemEffectTable TableWith(GemType typeA, GemSize sizeA, float valueA, GemType typeB, GemSize sizeB, float valueB)
        {
            var values = new List<GemEffectValue>();
            foreach (GemEffectValue baseline in GemEffectTable.Default.Values)
            {
                if (baseline.Type == typeA && baseline.Size == sizeA) values.Add(new GemEffectValue(typeA, sizeA, valueA));
                else if (baseline.Type == typeB && baseline.Size == sizeB) values.Add(new GemEffectValue(typeB, sizeB, valueB));
                else values.Add(baseline);
            }

            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out GemEffectTable table, out string error), Is.True, error);
            return table;
        }
    }
}
#endif
