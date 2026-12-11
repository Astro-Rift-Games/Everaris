#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    public sealed class TownCharacterStatisticsBuilderTests
    {
        private readonly List<Object> _createdObjects = new();
        private readonly Dictionary<string, LootDefinition> _catalog = new();
        private readonly CharacterDerivedStatisticsConfiguration _configuration =
            ProgressionBalanceDefaults.InitialCharacterDerivedStatisticsConfiguration;

        [TearDown]
        public void TearDown()
        {
            for (int index = _createdObjects.Count - 1; index >= 0; index--)
            {
                Object.DestroyImmediate(_createdObjects[index]);
            }

            _createdObjects.Clear();
            _catalog.Clear();
        }

        [Test]
        public void TryBuild_NoEquipment_DerivesResourcesFromAttributesOnly()
        {
            CharacterAttributeState attributes = Attributes(vitality: 10, resistance: 8);

            TownCharacterStatisticsPresentation result = Build(attributes, default);

            Assert.That(result.MaximumHealth.Total, Is.EqualTo(125));
            Assert.That(result.MaximumHealth.FromAttributes, Is.EqualTo(125));
            Assert.That(result.MaximumHealth.FromEquipment, Is.Zero);
            Assert.That(result.MaximumMana.Total, Is.EqualTo(100));
            Assert.That(result.MaximumMana.FromEquipment, Is.Zero);
            Assert.That(result.MaximumStamina.Total, Is.EqualTo(115));
            Assert.That(result.MaximumStamina.FromAttributes, Is.EqualTo(115));
            Assert.That(result.MaximumStamina.FromEquipment, Is.Zero);
            Assert.That(result.PhysicalDefense, Is.Zero);
            Assert.That(result.MagicalDefense, Is.Zero);
            Assert.That(result.PhysicalMitigationPercent, Is.Zero);
            Assert.That(result.MagicalMitigationPercent, Is.Zero);
        }

        [Test]
        public void TryBuild_ArmorHealthModifier_AddsEquipmentContributionToTotal()
        {
            Register("helm", CreateArmorLoot("Helm", LootCategory.Helmet, 0, 0, MaximumResourceType.Health, 20));
            var loadout = new PreparedEquipmentLoadout(default, default, helmet: new LootId("helm"));

            TownCharacterStatisticsPresentation result = Build(Attributes(vitality: 10), loadout);

            Assert.That(result.MaximumHealth.Total, Is.EqualTo(145));
            Assert.That(result.MaximumHealth.FromAttributes, Is.EqualTo(125));
            Assert.That(result.MaximumHealth.FromEquipment, Is.EqualTo(20));
        }

        [Test]
        public void TryBuild_ArmorStaminaAndManaModifiers_AreSplitFromAttributeContribution()
        {
            Register("armor", CreateArmorLoot("Armor", LootCategory.Armor, 0, 0, MaximumResourceType.Stamina, 15));
            Register("gloves", CreateArmorLoot("Gloves", LootCategory.Gloves, 0, 0, MaximumResourceType.Mana, 30));
            var loadout = new PreparedEquipmentLoadout(
                default, default, armor: new LootId("armor"), gloves: new LootId("gloves"));

            TownCharacterStatisticsPresentation result = Build(Attributes(resistance: 8), loadout);

            Assert.That(result.MaximumStamina.Total, Is.EqualTo(130));
            Assert.That(result.MaximumStamina.FromAttributes, Is.EqualTo(115));
            Assert.That(result.MaximumStamina.FromEquipment, Is.EqualTo(15));
            Assert.That(result.MaximumMana.Total, Is.EqualTo(130));
            Assert.That(result.MaximumMana.FromAttributes, Is.EqualTo(100));
            Assert.That(result.MaximumMana.FromEquipment, Is.EqualTo(30));
        }

        [Test]
        public void TryBuild_Defense_IsSummedAcrossTheFourArmorPieces()
        {
            Register("helm", CreateArmorLoot("Helm", LootCategory.Helmet, 40, 1, MaximumResourceType.Health, 1));
            Register("armor", CreateArmorLoot("Armor", LootCategory.Armor, 30, 2, MaximumResourceType.Health, 1));
            Register("gloves", CreateArmorLoot("Gloves", LootCategory.Gloves, 20, 3, MaximumResourceType.Health, 1));
            Register("boots", CreateArmorLoot("Boots", LootCategory.Boots, 10, 4, MaximumResourceType.Health, 1));
            var loadout = new PreparedEquipmentLoadout(
                default, default,
                new LootId("helm"), new LootId("armor"), new LootId("gloves"), new LootId("boots"));

            TownCharacterStatisticsPresentation result = Build(Attributes(), loadout);

            Assert.That(result.PhysicalDefense, Is.EqualTo(100));
            Assert.That(result.MagicalDefense, Is.EqualTo(10));
            Assert.That(result.PhysicalMitigationPercent, Is.EqualTo(50f).Within(0.0001f));
            Assert.That(result.MagicalMitigationPercent, Is.EqualTo(10f / 110f * 100f).Within(0.0001f));
        }

        [Test]
        public void TryBuild_UpgradedArmorInstances_UseFlooredUpgradedDefensePerPiece()
        {
            // TASK-303 S7 / Doc 23 §9.2: DefensaFinal = floor(DefensaBase × (1 + 5/10/15 %)) per piece.
            Register("helm", CreateArmorLoot("Helm", LootCategory.Helmet, 40, 1, MaximumResourceType.Health, 1));
            Register("armor", CreateArmorLoot("Armor", LootCategory.Armor, 30, 2, MaximumResourceType.Health, 1));
            Register("gloves", CreateArmorLoot("Gloves", LootCategory.Gloves, 20, 3, MaximumResourceType.Health, 1));
            Register("boots", CreateArmorLoot("Boots", LootCategory.Boots, 10, 4, MaximumResourceType.Health, 1));
            var loadout = new PreparedEquipmentLoadout(
                    default, default,
                    new LootId("helm"), new LootId("armor"), new LootId("gloves"), new LootId("boots"))
                .With(EquipmentSlot.Helmet, new LootId("helm"), new EquipmentInstance(null, null, 1))
                .With(EquipmentSlot.Armor, new LootId("armor"), new EquipmentInstance(null, null, 3));

            TownCharacterStatisticsPresentation result = Build(Attributes(), loadout);

            Assert.That(result.PhysicalDefense, Is.EqualTo(42 + 34 + 20 + 10));
            Assert.That(result.MagicalDefense, Is.EqualTo(1 + 2 + 3 + 4));
            Assert.That(result.MaximumHealth.FromEquipment, Is.EqualTo(4), "upgrades change defense only");
        }

        [Test]
        public void TryBuild_ZeroDefense_HasZeroMitigation()
        {
            TownCharacterStatisticsPresentation result = Build(Attributes(), default);

            Assert.That(result.PhysicalMitigationPercent, Is.Zero);
            Assert.That(result.MagicalMitigationPercent, Is.Zero);
        }

        [Test]
        public void TryBuild_MitigationUsesTheSuppliedConstant()
        {
            Register("armor", CreateArmorLoot("Armor", LootCategory.Armor, 100, 0, MaximumResourceType.Health, 1));
            var loadout = new PreparedEquipmentLoadout(default, default, armor: new LootId("armor"));

            TownCharacterStatisticsPresentation result = Build(Attributes(), loadout, mitigationConstant: 300f);

            Assert.That(result.PhysicalMitigationPercent, Is.EqualTo(25f).Within(0.0001f));
        }

        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void TryBuild_InvalidMitigationConstant_FailsWithoutThrowing(float constant)
        {
            CharacterAttributeState attributes = Attributes();
            PreparedEquipmentLoadout loadout = default;

            bool built = TownCharacterStatisticsBuilder.TryBuild(
                attributes, loadout, Resolve, _configuration, GemEffectTable.Default, constant,
                out TownCharacterStatisticsPresentation presentation, out string failure);

            Assert.That(built, Is.False);
            Assert.That(failure, Is.Not.Null.And.Not.Empty);
            Assert.That(presentation, Is.EqualTo(default(TownCharacterStatisticsPresentation)));
        }

        [Test]
        public void TryBuild_MissingConfiguration_FailsWithoutThrowing()
        {
            CharacterAttributeState attributes = Attributes();
            PreparedEquipmentLoadout loadout = default;

            bool built = TownCharacterStatisticsBuilder.TryBuild(
                attributes, loadout, Resolve, null, GemEffectTable.Default,
                TownCharacterStatisticsBuilder.DefaultDefenseMitigationConstant,
                out _, out string failure);

            Assert.That(built, Is.False);
            Assert.That(failure, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void TryBuild_InvalidArmorDefinition_FailsExplicitly()
        {
            LootDefinition broken = CreateArmorLoot("Broken", LootCategory.Helmet, 0, 0, MaximumResourceType.None, 0);
            Register("broken", broken);
            var loadout = new PreparedEquipmentLoadout(default, default, helmet: new LootId("broken"));
            CharacterAttributeState attributes = Attributes();

            bool built = TownCharacterStatisticsBuilder.TryBuild(
                attributes, loadout, Resolve, _configuration, GemEffectTable.Default,
                TownCharacterStatisticsBuilder.DefaultDefenseMitigationConstant,
                out _, out string failure);

            Assert.That(built, Is.False);
            Assert.That(failure, Is.Not.Null.And.Not.Empty);
        }

        [TestCase(0, 0f)]
        [TestCase(10, 10f)]
        [TestCase(25, 25f)]
        [TestCase(40, 30f)]
        public void TryBuild_Luck_ConvertsBasisPointsToCappedPercent(int luck, float expectedPercent)
        {
            TownCharacterStatisticsPresentation result = Build(Attributes(luck: luck), default);

            Assert.That(result.LootBonusPercent, Is.EqualTo(expectedPercent).Within(0.0001f));
        }

        [Test]
        public void TryBuild_Equipment_DoesNotChangeLootBonus()
        {
            Register("helm", CreateArmorLoot("Helm", LootCategory.Helmet, 10, 10, MaximumResourceType.Health, 50));
            var loadout = new PreparedEquipmentLoadout(default, default, helmet: new LootId("helm"));
            CharacterAttributeState attributes = Attributes(luck: 10);

            TownCharacterStatisticsPresentation without = Build(attributes, default);
            TownCharacterStatisticsPresentation with = Build(attributes, loadout);

            Assert.That(with.LootBonusPercent, Is.EqualTo(10f).Within(0.0001f));
            Assert.That(with.LootBonusPercent, Is.EqualTo(without.LootBonusPercent));
        }

        // TASK-345 S5/S6: conventional gems never add weapon damage, so every gem count yields the plain value, and each
        // installed Fortaleza Fragmento of the active Weapon Set adds its +10 HP to the character sheet.
        [TestCase(0, 42f, 0)]
        [TestCase(1, 42f, 10)]
        [TestCase(2, 42f, 20)]
        public void TryBuild_ConfirmedInstanceOverridesTemplateAndMatchesTooltip(int gemCount, float expected, int healthFromGems)
        {
            LootDefinition loot = CreateWeaponLoot("Sword", 30f, DamageType.Physical,
                WeaponHandedness.OneHanded, CharacterAttribute.Strength, 0f);
            SetPrivateField(loot, "_id", "sword");
            MeleeAttackConfig attack = Create<MeleeAttackConfig>();
            SetPrivateField(attack, "_targetLayerMask", new LayerMask { value = 1 });
            SetPrivateField(loot.WeaponDefinition, "_primaryAttack", attack);
            SetPrivateField(loot.WeaponDefinition, "_range", 1.5f);
            Register("sword", loot);
            LootDefinition gem = CreateLoot("Ruby", LootCategory.Resource);
            SetPrivateField(gem, "_id", "ruby");
            GemDefinition gemDefinition = Create<GemDefinition>();
            SetPrivateField(gemDefinition, "_type", GemType.Fortitude);
            SetPrivateField(gemDefinition, "_size", GemSize.Fragment);
            SetPrivateField(gem, "_gemDefinition", gemDefinition);
            Register("ruby", gem);
            LootDefinitionCatalog catalog = Create<LootDefinitionCatalog>();
            SetPrivateField(catalog, "_definitions", new List<LootDefinition> { loot, gem });
            SetPrivateField(catalog, "_isCacheDirty", true);
            Assert.That(WeaponScalingModifier.TryCreate(CharacterAttribute.Strength, WeaponScalingGrade.S,
                out var primary, out _), Is.True);
            Assert.That(WeaponScalingModifier.TryCreate(CharacterAttribute.Vitality, WeaponScalingGrade.D,
                out var secondary, out _), Is.True);
            Assert.That(WeaponGemSocket.TryCreateOccupied(gem.LootId, out var occupied, out _), Is.True);
            Assert.That(WeaponInstanceModifiers.TryCreate(primary, secondary, CharacterAttribute.Strength,
                2, gemCount > 0 ? occupied : default, gemCount > 1 ? occupied : default,
                out var modifiers, out _), Is.True);
            var instance = new EquipmentInstance("0123456789abcdef01234567", modifiers);
            var loadout = new PreparedEquipmentLoadout(loot.LootId, default, mainAInstance: instance);
            CharacterAttributeState attributes = Attributes(strength: 20, vitality: 50);

            TownCharacterStatisticsPresentation statistics = Build(attributes, loadout);
            var tooltip = EquipmentTooltipPresentationBuilder.Build(loot, modifiers, attributes, catalog);

            Assert.That(statistics.Weapons.Count, Is.EqualTo(1));
            Assert.That(statistics.Weapons[0].EffectiveDamage, Is.EqualTo(expected));
            Assert.That(statistics.MaximumHealth.FromEquipment, Is.EqualTo(healthFromGems));
            Assert.That(statistics.GemEffects.MaxHealthBonus, Is.EqualTo((float)healthFromGems));
            Assert.That(tooltip.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(tooltip.Body, Does.Contain($"Daño efectivo: {statistics.Weapons[0].EffectiveDamage}"));
            Assert.That(loadout.GetInstance(EquipmentSlot.WeaponSetAMainHand), Is.SameAs(instance));
        }

        [Test]
        public void TryBuild_PlainInstancePreservesTemplateDamage()
        {
            LootDefinition loot = CreateWeaponLoot("Sword", 30f, DamageType.Physical,
                WeaponHandedness.OneHanded, CharacterAttribute.Strength, 0.70f);
            Register("sword", loot);
            var plain = EquipmentInstance.PlainCache(loot);
            var loadout = new PreparedEquipmentLoadout(new LootId("sword"), default, mainAInstance: plain);
            Assert.That(Build(Attributes(strength: 20), loadout).Weapons[0].EffectiveDamage, Is.EqualTo(34f));
        }

        [Test]
        public void TryBuild_WeaponWithScaling_UsesTheRuntimeDamageFormula()
        {
            Register("sword", CreateWeaponLoot(
                "Sword", 30f, DamageType.Physical, WeaponHandedness.OneHanded,
                CharacterAttribute.Strength, 0.70f));
            var loadout = new PreparedEquipmentLoadout(new LootId("sword"), default);

            TownCharacterStatisticsPresentation result = Build(Attributes(strength: 20), loadout);

            Assert.That(result.Weapons.Count, Is.EqualTo(1));
            TownWeaponStatistics weapon = result.Weapons[0];
            Assert.That(weapon.Slot, Is.EqualTo(EquipmentSlot.WeaponSetAMainHand));
            Assert.That(weapon.LootId, Is.EqualTo(new LootId("sword")));
            Assert.That(weapon.DisplayName, Is.EqualTo("Sword"));
            Assert.That(weapon.DamageType, Is.EqualTo(DamageType.Physical));
            Assert.That(weapon.BaseDamage, Is.EqualTo(30f));
            Assert.That(weapon.EffectiveDamage, Is.EqualTo(34f));
        }

        [Test]
        public void TryBuild_WeaponWithoutScaling_EffectiveDamageEqualsBase()
        {
            Register("dagger", CreateWeaponLoot(
                "Dagger", 12f, DamageType.Magical, WeaponHandedness.OneHanded,
                CharacterAttribute.Strength, 0f));
            var loadout = new PreparedEquipmentLoadout(default, new LootId("dagger"));

            TownCharacterStatisticsPresentation result = Build(Attributes(strength: 25), loadout);

            Assert.That(result.Weapons.Count, Is.EqualTo(1));
            Assert.That(result.Weapons[0].Slot, Is.EqualTo(EquipmentSlot.WeaponSetBMainHand));
            Assert.That(result.Weapons[0].DamageType, Is.EqualTo(DamageType.Magical));
            Assert.That(result.Weapons[0].EffectiveDamage, Is.EqualTo(12f));
        }

        [Test]
        public void TryBuild_Shield_IsNotListedAsWeapon()
        {
            Register("sword", CreateWeaponLoot(
                "Sword", 30f, DamageType.Physical, WeaponHandedness.OneHanded,
                CharacterAttribute.Strength, 0.70f));
            Register("shield", CreateShieldLoot("Shield"));
            var loadout = new PreparedEquipmentLoadout(
                new LootId("sword"), default, weaponSetAOffHand: new LootId("shield"));

            TownCharacterStatisticsPresentation result = Build(Attributes(strength: 20), loadout);

            Assert.That(result.Weapons.Count, Is.EqualTo(1));
            Assert.That(result.Weapons[0].Slot, Is.EqualTo(EquipmentSlot.WeaponSetAMainHand));
            TownEquipmentSlotEntry offHand = FindSlot(result, EquipmentSlot.WeaponSetAOffHand);
            Assert.That(offHand.IsEmpty, Is.False);
            Assert.That(offHand.DisplayName, Is.EqualTo("Shield"));
        }

        [Test]
        public void TryBuild_TwoHandedWeapon_AppearsOnce()
        {
            Register("greatsword", CreateWeaponLoot(
                "Greatsword", 40f, DamageType.Physical, WeaponHandedness.TwoHanded,
                CharacterAttribute.Strength, 0.70f));
            var loadout = new PreparedEquipmentLoadout(new LootId("greatsword"), default);

            TownCharacterStatisticsPresentation result = Build(Attributes(strength: 20), loadout);

            Assert.That(result.Weapons.Count, Is.EqualTo(1));
            Assert.That(result.Weapons[0].Slot, Is.EqualTo(EquipmentSlot.WeaponSetAMainHand));
            Assert.That(result.Weapons[0].EffectiveDamage, Is.EqualTo(45f));
        }

        [Test]
        public void TryBuild_TwoHandedWeapon_BlocksTheOffHandOfItsSet()
        {
            Register("greatsword", CreateWeaponLoot(
                "Greatsword", 50f, DamageType.Physical, WeaponHandedness.TwoHanded,
                CharacterAttribute.Strength, 0f));
            Register("dagger", CreateWeaponLoot(
                "Dagger", 12f, DamageType.Physical, WeaponHandedness.OneHanded,
                CharacterAttribute.Strength, 0f));
            var loadout = new PreparedEquipmentLoadout(
                new LootId("greatsword"), default, weaponSetAOffHand: new LootId("dagger"));

            TownCharacterStatisticsPresentation result = Build(Attributes(), loadout);

            Assert.That(result.Weapons.Count, Is.EqualTo(1));
            Assert.That(result.Weapons[0].Slot, Is.EqualTo(EquipmentSlot.WeaponSetAMainHand));
        }

        [Test]
        public void TryBuild_TwoWeaponSets_ListsEveryEquippedWeapon()
        {
            Register("sword", CreateWeaponLoot(
                "Sword", 30f, DamageType.Physical, WeaponHandedness.OneHanded,
                CharacterAttribute.Strength, 0f));
            Register("bow", CreateWeaponLoot(
                "Bow", 25f, DamageType.Physical, WeaponHandedness.TwoHanded,
                CharacterAttribute.Dexterity, 0.55f));
            var loadout = new PreparedEquipmentLoadout(new LootId("sword"), new LootId("bow"));

            TownCharacterStatisticsPresentation result = Build(Attributes(dexterity: 20), loadout);

            Assert.That(result.Weapons.Count, Is.EqualTo(2));
            Assert.That(result.Weapons[0].Slot, Is.EqualTo(EquipmentSlot.WeaponSetAMainHand));
            Assert.That(result.Weapons[1].Slot, Is.EqualTo(EquipmentSlot.WeaponSetBMainHand));
            Assert.That(result.Weapons[1].EffectiveDamage, Is.EqualTo(27f));
        }

        [Test]
        public void TryBuild_UnknownLootId_DoesNotThrowAndContributesNothing()
        {
            var loadout = new PreparedEquipmentLoadout(
                new LootId("ghost_weapon"), default, helmet: new LootId("ghost_helm"));

            TownCharacterStatisticsPresentation result = Build(Attributes(vitality: 10), loadout);

            Assert.That(result.Weapons, Is.Empty);
            Assert.That(result.MaximumHealth.Total, Is.EqualTo(125));
            Assert.That(result.MaximumHealth.FromEquipment, Is.Zero);
            Assert.That(result.PhysicalDefense, Is.Zero);
            TownEquipmentSlotEntry weaponSlot = FindSlot(result, EquipmentSlot.WeaponSetAMainHand);
            Assert.That(weaponSlot.IsEmpty, Is.False);
            Assert.That(weaponSlot.LootId, Is.EqualTo(new LootId("ghost_weapon")));
            Assert.That(weaponSlot.DisplayName, Is.EqualTo("ghost_weapon"));
            Assert.That(weaponSlot.Icon, Is.Null);
            Assert.That(FindSlot(result, EquipmentSlot.Helmet).DisplayName, Is.EqualTo("ghost_helm"));
        }

        [Test]
        public void TryBuild_NullResolver_DoesNotThrowAndShowsLootIds()
        {
            var loadout = new PreparedEquipmentLoadout(new LootId("sword"), default);
            CharacterAttributeState attributes = Attributes(vitality: 10);

            bool built = TownCharacterStatisticsBuilder.TryBuild(
                attributes, loadout, null, _configuration, GemEffectTable.Default,
                TownCharacterStatisticsBuilder.DefaultDefenseMitigationConstant,
                out TownCharacterStatisticsPresentation result, out string failure);

            Assert.That(built, Is.True, failure);
            Assert.That(result.Weapons, Is.Empty);
            Assert.That(result.MaximumHealth.Total, Is.EqualTo(125));
            Assert.That(FindSlot(result, EquipmentSlot.WeaponSetAMainHand).DisplayName, Is.EqualTo("sword"));
        }

        [Test]
        public void TryBuild_Slots_ListAllNineInCanonicalOrder()
        {
            Register("helm", CreateArmorLoot("Helm", LootCategory.Helmet, 5, 0, MaximumResourceType.Health, 1));
            var loadout = new PreparedEquipmentLoadout(default, default, helmet: new LootId("helm"));

            TownCharacterStatisticsPresentation result = Build(Attributes(), loadout);

            EquipmentSlot[] expected =
            {
                EquipmentSlot.Helmet, EquipmentSlot.Armor, EquipmentSlot.Gloves, EquipmentSlot.Boots,
                EquipmentSlot.WeaponSetAMainHand, EquipmentSlot.WeaponSetAOffHand,
                EquipmentSlot.WeaponSetBMainHand, EquipmentSlot.WeaponSetBOffHand, EquipmentSlot.Necklace
            };
            Assert.That(result.Slots.Count, Is.EqualTo(expected.Length));
            for (int index = 0; index < expected.Length; index++)
            {
                Assert.That(result.Slots[index].Slot, Is.EqualTo(expected[index]));
            }

            Assert.That(result.Slots[0].IsEmpty, Is.False);
            Assert.That(result.Slots[0].DisplayName, Is.EqualTo("Helm"));
            Assert.That(result.Slots[1].IsEmpty, Is.True);
            Assert.That(result.Slots[1].DisplayName, Is.Empty);
        }

        [Test]
        public void TryBuild_SameInputs_ProduceTheSameOutputs()
        {
            Register("helm", CreateArmorLoot("Helm", LootCategory.Helmet, 40, 5, MaximumResourceType.Health, 20));
            Register("sword", CreateWeaponLoot(
                "Sword", 30f, DamageType.Physical, WeaponHandedness.OneHanded,
                CharacterAttribute.Strength, 0.70f));
            var loadout = new PreparedEquipmentLoadout(
                new LootId("sword"), default, helmet: new LootId("helm"));
            CharacterAttributeState attributes = Attributes(vitality: 10, strength: 20, luck: 7);

            TownCharacterStatisticsPresentation first = Build(attributes, loadout);
            TownCharacterStatisticsPresentation second = Build(attributes, loadout);

            Assert.That(second.MaximumHealth, Is.EqualTo(first.MaximumHealth));
            Assert.That(second.MaximumStamina, Is.EqualTo(first.MaximumStamina));
            Assert.That(second.MaximumMana, Is.EqualTo(first.MaximumMana));
            Assert.That(second.PhysicalDefense, Is.EqualTo(first.PhysicalDefense));
            Assert.That(second.MagicalDefense, Is.EqualTo(first.MagicalDefense));
            Assert.That(second.PhysicalMitigationPercent, Is.EqualTo(first.PhysicalMitigationPercent));
            Assert.That(second.LootBonusPercent, Is.EqualTo(first.LootBonusPercent));
            Assert.That(second.Weapons.Count, Is.EqualTo(first.Weapons.Count));
            Assert.That(second.Weapons[0], Is.EqualTo(first.Weapons[0]));
            Assert.That(second.Slots.Count, Is.EqualTo(first.Slots.Count));
            for (int index = 0; index < first.Slots.Count; index++)
            {
                Assert.That(second.Slots[index], Is.EqualTo(first.Slots[index]));
            }
        }

        // TASK-345 T5 (S6): the Town sheet adds the conventional gem effects of the equipped pieces, with the same
        // calculators and caps the Raid uses.
        [Test]
        public void TryBuild_ArmorGems_AddTheFlatMaximaToTheEquipmentContribution()
        {
            Register("armor", CreateArmorLoot("Armor", LootCategory.Armor, 0, 0, MaximumResourceType.Health, 20));
            LootDefinition fortitude = RegisterGem(GemType.Fortitude, GemSize.Gem);
            LootDefinition energy = RegisterGem(GemType.Energy, GemSize.Shard);
            LootDefinition mana = RegisterGem(GemType.Mana, GemSize.Perfect);
            var loadout = new PreparedEquipmentLoadout(default, default, armor: new LootId("armor"),
                armorInstance: PieceWith(GemSocketPieceKind.Chest, 3, fortitude, energy, mana));

            TownCharacterStatisticsPresentation result = Build(Attributes(vitality: 10, resistance: 8), loadout);

            Assert.That(result.MaximumHealth.Total, Is.EqualTo(170));
            Assert.That(result.MaximumHealth.FromAttributes, Is.EqualTo(125));
            Assert.That(result.MaximumHealth.FromEquipment, Is.EqualTo(45), "armor +20 and Fortaleza +25");
            Assert.That(result.MaximumStamina.Total, Is.EqualTo(133));
            Assert.That(result.MaximumStamina.FromEquipment, Is.EqualTo(18));
            Assert.That(result.MaximumMana.Total, Is.EqualTo(160));
            Assert.That(result.MaximumMana.FromEquipment, Is.EqualTo(60));
            Assert.That(result.GemEffects, Is.EqualTo(new GemEffectTotals(25f, 18f, 60f, 0f, 0f, 0f, 0f, 0f, 0f)));
        }

        [Test]
        public void TryBuild_WithoutGems_HasNoGemEffects()
        {
            Register("armor", CreateArmorLoot("Armor", LootCategory.Armor, 0, 0, MaximumResourceType.Health, 20));
            var loadout = new PreparedEquipmentLoadout(default, default, armor: new LootId("armor"),
                armorInstance: PieceWith(GemSocketPieceKind.Chest, 3));

            TownCharacterStatisticsPresentation result = Build(Attributes(vitality: 10), loadout);

            Assert.That(result.GemEffects, Is.EqualTo(GemEffectTotals.None));
            Assert.That(result.MaximumHealth.FromEquipment, Is.EqualTo(20));
        }

        [Test]
        public void TryBuild_SwiftnessAndAgility_AreShownWithTheirCapApplied()
        {
            Register("armor", CreateArmorLoot("Armor", LootCategory.Armor, 0, 0, MaximumResourceType.Health, 1));
            Register("boots", CreateArmorLoot("Boots", LootCategory.Boots, 0, 0, MaximumResourceType.Health, 1));
            LootDefinition swiftness = RegisterGem(GemType.Swiftness, GemSize.Perfect);
            LootDefinition agility = RegisterGem(GemType.Agility, GemSize.Perfect);
            var loadout = new PreparedEquipmentLoadout(default, default, armor: new LootId("armor"), boots: new LootId("boots"),
                armorInstance: PieceWith(GemSocketPieceKind.Chest, 5, swiftness, swiftness, swiftness, swiftness, swiftness),
                bootsInstance: PieceWith(GemSocketPieceKind.Boots, 2, agility, agility));

            TownCharacterStatisticsPresentation capped = Build(Attributes(), loadout);

            Assert.That(capped.GemEffects.AttackSpeedBonus, Is.EqualTo(0.40f).Within(1e-6f), "5 x 10% is capped at 40%");
            Assert.That(capped.GemEffects.SprintSpeedBonus, Is.EqualTo(0.10f).Within(1e-6f), "2 x 5% is under the 20% cap");

            var overCap = new PreparedEquipmentLoadout(default, default, armor: new LootId("armor"),
                armorInstance: PieceWith(GemSocketPieceKind.Chest, 5, agility, agility, agility, agility, agility));
            Assert.That(Build(Attributes(), overCap).GemEffects.SprintSpeedBonus, Is.EqualTo(0.20f).Within(1e-6f),
                "5 x 5% is capped at 20%");
        }

        [Test]
        public void TryBuild_ProtectionsGuardianAndFocus_ComposeMultiplicatively()
        {
            Register("armor", CreateArmorLoot("Armor", LootCategory.Armor, 0, 0, MaximumResourceType.Health, 1));
            LootDefinition physical = RegisterGem(GemType.PhysicalProtection, GemSize.Perfect);
            LootDefinition magic = RegisterGem(GemType.MagicProtection, GemSize.Perfect);
            LootDefinition guardian = RegisterGem(GemType.Guardian, GemSize.Perfect);
            LootDefinition focus = RegisterGem(GemType.Focus, GemSize.Perfect);
            var loadout = new PreparedEquipmentLoadout(default, default, armor: new LootId("armor"),
                armorInstance: PieceWith(GemSocketPieceKind.Chest, 5, physical, physical, magic, guardian, focus));

            GemEffectTotals effects = Build(Attributes(), loadout).GemEffects;

            Assert.That(effects.PhysicalProtection, Is.EqualTo(1f - 0.95f * 0.95f).Within(1e-6f));
            Assert.That(effects.MagicProtection, Is.EqualTo(0.05f).Within(1e-6f));
            Assert.That(effects.GuardianReduction, Is.EqualTo(0.08f).Within(1e-6f));
            Assert.That(effects.FocusReduction, Is.EqualTo(0.08f).Within(1e-6f));
        }

        [Test]
        public void TryBuild_OnlyTheStartingWeaponSetCountsItsWeaponGems()
        {
            Register("sword", CreateWeaponLoot("Sword", 30f, DamageType.Physical, WeaponHandedness.OneHanded,
                CharacterAttribute.Strength, 0f));
            Register("bow", CreateWeaponLoot("Bow", 25f, DamageType.Physical, WeaponHandedness.TwoHanded,
                CharacterAttribute.Dexterity, 0f));
            LootDefinition fortitude = RegisterGem(GemType.Fortitude, GemSize.Perfect);
            LootDefinition energy = RegisterGem(GemType.Energy, GemSize.Perfect);
            var loadout = new PreparedEquipmentLoadout(new LootId("sword"), new LootId("bow"),
                mainAInstance: WeaponWith(fortitude), mainBInstance: WeaponWith(energy));

            TownCharacterStatisticsPresentation result = Build(Attributes(), loadout);

            Assert.That(result.GemEffects.MaxHealthBonus, Is.EqualTo(30f), "Set A is the active Weapon Set");
            Assert.That(result.GemEffects.MaxStaminaBonus, Is.Zero, "Set B is inactive");
            Assert.That(result.MaximumStamina.FromEquipment, Is.Zero);
        }

        [Test]
        public void TryBuild_WhenOnlySetBHasAWeapon_SetBIsTheActiveWeaponSet()
        {
            Register("bow", CreateWeaponLoot("Bow", 25f, DamageType.Physical, WeaponHandedness.TwoHanded,
                CharacterAttribute.Dexterity, 0f));
            LootDefinition energy = RegisterGem(GemType.Energy, GemSize.Perfect);
            var loadout = new PreparedEquipmentLoadout(default, new LootId("bow"), mainBInstance: WeaponWith(energy));

            TownCharacterStatisticsPresentation result = Build(Attributes(resistance: 8), loadout);

            Assert.That(result.GemEffects.MaxStaminaBonus, Is.EqualTo(30f));
            Assert.That(result.MaximumStamina.Total, Is.EqualTo(145));
        }

        [Test]
        public void TryBuild_ShieldGemsCountOnlyForTheActiveWeaponSet()
        {
            Register("sword", CreateWeaponLoot("Sword", 30f, DamageType.Physical, WeaponHandedness.OneHanded,
                CharacterAttribute.Strength, 0f));
            Register("shield", CreateShieldLoot("Shield"));
            LootDefinition energy = RegisterGem(GemType.Energy, GemSize.Gem);
            LootDefinition mana = RegisterGem(GemType.Mana, GemSize.Gem);
            var loadout = new PreparedEquipmentLoadout(new LootId("sword"), default,
                weaponSetAOffHand: new LootId("shield"), weaponSetBOffHand: new LootId("shield"),
                offAInstance: PieceWith(GemSocketPieceKind.Shield, 2, energy),
                offBInstance: PieceWith(GemSocketPieceKind.Shield, 2, mana));

            GemEffectTotals effects = Build(Attributes(), loadout).GemEffects;

            Assert.That(effects.MaxStaminaBonus, Is.EqualTo(25f), "the Set A shield is active");
            Assert.That(effects.MaxManaBonus, Is.Zero, "the Set B shield is inactive");
        }

        [Test]
        public void TryBuild_ArmorGemsApplyWhateverTheWeaponSet()
        {
            Register("helm", CreateArmorLoot("Helm", LootCategory.Helmet, 0, 0, MaximumResourceType.Health, 1));
            LootDefinition fortitude = RegisterGem(GemType.Fortitude, GemSize.Fragment);
            var loadout = new PreparedEquipmentLoadout(default, default, helmet: new LootId("helm"),
                helmetInstance: PieceWith(GemSocketPieceKind.Helmet, 1, fortitude));

            Assert.That(Build(Attributes(), loadout).GemEffects.MaxHealthBonus, Is.EqualTo(10f));
        }

        [Test]
        public void TryBuild_UnresolvedPieceWithGems_ContributesNothing()
        {
            LootDefinition fortitude = RegisterGem(GemType.Fortitude, GemSize.Perfect);
            var loadout = new PreparedEquipmentLoadout(default, default, helmet: new LootId("ghost_helm"),
                helmetInstance: PieceWith(GemSocketPieceKind.Helmet, 1, fortitude));

            TownCharacterStatisticsPresentation result = Build(Attributes(vitality: 10), loadout);

            Assert.That(result.GemEffects, Is.EqualTo(GemEffectTotals.None));
            Assert.That(result.MaximumHealth.Total, Is.EqualTo(125));
        }

        [Test]
        public void TryBuild_GemValuesComeFromTheSuppliedTable()
        {
            Register("helm", CreateArmorLoot("Helm", LootCategory.Helmet, 0, 0, MaximumResourceType.Health, 1));
            LootDefinition fortitude = RegisterGem(GemType.Fortitude, GemSize.Fragment);
            GemEffectValue[] values = GemEffectTable.CreateDefaultValues();
            for (int index = 0; index < values.Length; index++)
            {
                if (values[index].Type == GemType.Fortitude && values[index].Size == GemSize.Fragment)
                    values[index] = new GemEffectValue(GemType.Fortitude, GemSize.Fragment, 77f);
            }

            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out GemEffectTable tuned, out string error), Is.True, error);
            var loadout = new PreparedEquipmentLoadout(default, default, helmet: new LootId("helm"),
                helmetInstance: PieceWith(GemSocketPieceKind.Helmet, 1, fortitude));

            bool built = TownCharacterStatisticsBuilder.TryBuild(Attributes(vitality: 10), loadout, Resolve, _configuration, tuned,
                TownCharacterStatisticsBuilder.DefaultDefenseMitigationConstant, out TownCharacterStatisticsPresentation result, out string failure);

            Assert.That(built, Is.True, failure);
            Assert.That(result.MaximumHealth.Total, Is.EqualTo(125 + 1 + 77));
        }

        [Test]
        public void TryBuild_MissingGemEffectTable_FailsExplicitly()
        {
            bool built = TownCharacterStatisticsBuilder.TryBuild(Attributes(), default, Resolve, _configuration, null,
                TownCharacterStatisticsBuilder.DefaultDefenseMitigationConstant, out TownCharacterStatisticsPresentation presentation, out string failure);

            Assert.That(built, Is.False);
            Assert.That(failure, Does.Contain(nameof(GemEffectTable)));
            Assert.That(presentation, Is.EqualTo(default(TownCharacterStatisticsPresentation)));
        }

        private LootDefinition RegisterGem(GemType type, GemSize size)
        {
            LootDefinition loot = Tests.EditMode.Equipment.GemTestFactory.CreateLoot(type, size, out GemDefinition gem);
            _createdObjects.Add(gem);
            _createdObjects.Add(loot);
            Register(loot.Id, loot);
            return loot;
        }

        private static WeaponGemSocket[] SocketsOf(int count, LootDefinition[] gems)
        {
            var sockets = new WeaponGemSocket[count];
            for (int index = 0; index < gems.Length; index++)
            {
                Assert.That(WeaponGemSocket.TryCreateOccupied(gems[index].LootId, out sockets[index], out string error), Is.True, error);
            }

            return sockets;
        }

        private static EquipmentInstance PieceWith(GemSocketPieceKind kind, int sockets, params LootDefinition[] gems)
        {
            Assert.That(GemSocketSet.TryCreate(kind, SocketsOf(sockets, gems), out GemSocketSet set, out string error), Is.True, error);
            return new EquipmentInstance(null, null, 0, set);
        }

        private static EquipmentInstance WeaponWith(params LootDefinition[] gems)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, SocketsOf(2, gems), out GemSocketSet set, out string setError),
                Is.True, setError);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set,
                out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            return new EquipmentInstance(null, modifiers);
        }

        private TownCharacterStatisticsPresentation Build(
            CharacterAttributeState attributes,
            PreparedEquipmentLoadout loadout,
            float mitigationConstant = TownCharacterStatisticsBuilder.DefaultDefenseMitigationConstant)
        {
            bool built = TownCharacterStatisticsBuilder.TryBuild(
                attributes, loadout, Resolve, _configuration, GemEffectTable.Default, mitigationConstant,
                out TownCharacterStatisticsPresentation presentation, out string failure);
            Assert.That(built, Is.True, failure);
            return presentation;
        }

        private LootDefinition Resolve(LootId lootId) =>
            _catalog.TryGetValue(lootId.Value, out LootDefinition definition) ? definition : null;

        private void Register(string id, LootDefinition definition) => _catalog[id] = definition;

        private static CharacterAttributeState Attributes(
            int vitality = 5,
            int resistance = 5,
            int strength = 5,
            int dexterity = 5,
            int intelligence = 5,
            int luck = 5)
        {
            bool created = CharacterAttributeState.TryCreate(
                vitality, resistance, strength, dexterity, intelligence, luck, 0,
                out CharacterAttributeState state);
            Assert.That(created, Is.True);
            return state;
        }

        private static TownEquipmentSlotEntry FindSlot(
            TownCharacterStatisticsPresentation presentation,
            EquipmentSlot slot)
        {
            for (int index = 0; index < presentation.Slots.Count; index++)
            {
                if (presentation.Slots[index].Slot == slot) return presentation.Slots[index];
            }

            Assert.Fail($"Slot {slot} is missing.");
            return default;
        }

        private LootDefinition CreateArmorLoot(
            string displayName,
            LootCategory category,
            int physicalDefense,
            int magicalDefense,
            MaximumResourceType resource,
            int amount)
        {
            ArmorDefinition armor = Create<ArmorDefinition>();
            SetPrivateField(armor, "_physicalDefense", physicalDefense);
            SetPrivateField(armor, "_magicalDefense", magicalDefense);
            SetPrivateField(armor, "_maximumResourceModifier", new MaximumResourceModifier(resource, amount));
            LootDefinition loot = CreateLoot(displayName, category);
            SetPrivateField(loot, "_armorDefinition", armor);
            return loot;
        }

        private LootDefinition CreateShieldLoot(string displayName)
        {
            ShieldDefinition shield = Create<ShieldDefinition>();
            LootDefinition loot = CreateLoot(displayName, LootCategory.Shield);
            SetPrivateField(loot, "_shieldDefinition", shield);
            return loot;
        }

        private LootDefinition CreateWeaponLoot(
            string displayName,
            float baseDamage,
            DamageType damageType,
            WeaponHandedness handedness,
            CharacterAttribute scalingAttribute,
            float coefficient)
        {
            WeaponDefinition weapon = Create<WeaponDefinition>();
            SetPrivateField(weapon, "_baseDamage", baseDamage);
            SetPrivateField(weapon, "_damageType", damageType);
            SetPrivateField(weapon, "_handedness", handedness);
            SetPrivateField(weapon, "_naturalScalingAttribute", scalingAttribute);
            SetPrivateField(
                weapon,
                "_offensiveScaling",
                new WeaponOffensiveScaling(scalingAttribute, coefficient));
            LootDefinition loot = CreateLoot(displayName, LootCategory.Weapon);
            SetPrivateField(loot, "_weaponDefinition", weapon);
            return loot;
        }

        private LootDefinition CreateLoot(string displayName, LootCategory category)
        {
            LootDefinition loot = Create<LootDefinition>();
            SetPrivateField(loot, "_displayName", displayName);
            SetPrivateField(loot, "_category", category);
            return loot;
        }

        private T Create<T>() where T : ScriptableObject
        {
            T instance = ScriptableObject.CreateInstance<T>();
            _createdObjects.Add(instance);
            return instance;
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            System.Type type = target.GetType();
            FieldInfo field = null;
            while (type != null && field == null)
            {
                field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
                type = type.BaseType;
            }

            Assert.That(field, Is.Not.Null, fieldName);
            field.SetValue(target, value);
        }
    }
}
#endif
