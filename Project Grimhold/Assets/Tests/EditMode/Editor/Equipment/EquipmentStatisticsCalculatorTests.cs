#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    public sealed class EquipmentStatisticsCalculatorTests
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly List<ArmorDefinition> _created = new();
        private readonly List<NecklaceDefinition> _createdNecklaces = new();

        [TearDown]
        public void TearDown()
        {
            for (int index = 0; index < _created.Count; index++)
            {
                Object.DestroyImmediate(_created[index]);
            }

            _created.Clear();

            for (int index = 0; index < _createdNecklaces.Count; index++)
            {
                Object.DestroyImmediate(_createdNecklaces[index]);
            }

            _createdNecklaces.Clear();
        }

        [Test]
        public void Calculate_NoArmor_ReturnsZeroSnapshot()
        {
            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                null, null, null, null,
                out EquipmentStatisticsModifiers modifiers,
                out EquipmentStatisticsCalculationFailure failure), Is.True);

            Assert.That(failure, Is.EqualTo(EquipmentStatisticsCalculationFailure.None));
            Assert.That(modifiers, Is.EqualTo(default(EquipmentStatisticsModifiers)));
        }

        [Test]
        public void Calculate_FourPieces_AggregatesDefensesAndResourceBonuses()
        {
            ArmorDefinition helmet = CreateArmor(1, 2, MaximumResourceType.Health, 10);
            ArmorDefinition armor = CreateArmor(3, 4, MaximumResourceType.Stamina, 20);
            ArmorDefinition gloves = CreateArmor(5, 6, MaximumResourceType.Mana, 30);
            ArmorDefinition boots = CreateArmor(7, 8, MaximumResourceType.Health, 40);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                helmet, armor, gloves, boots,
                out EquipmentStatisticsModifiers modifiers,
                out EquipmentStatisticsCalculationFailure failure), Is.True);

            Assert.That(failure, Is.EqualTo(EquipmentStatisticsCalculationFailure.None));
            Assert.That(modifiers.PhysicalDefense, Is.EqualTo(16));
            Assert.That(modifiers.MagicalDefense, Is.EqualTo(20));
            Assert.That(modifiers.MaximumHealthModifier, Is.EqualTo(50));
            Assert.That(modifiers.MaximumStaminaModifier, Is.EqualTo(20));
            Assert.That(modifiers.MaximumManaModifier, Is.EqualTo(30));
        }

        [Test]
        public void T01_T02_T10_Calculate_FourArmorPieces_AddsKnockbackResistance()
        {
            ArmorDefinition helmet = CreateArmor(1, 2, MaximumResourceType.Health, 10);
            ArmorDefinition armor = CreateArmor(3, 4, MaximumResourceType.Stamina, 20);
            ArmorDefinition gloves = CreateArmor(5, 6, MaximumResourceType.Mana, 30);
            ArmorDefinition boots = CreateArmor(7, 8, MaximumResourceType.Health, 40);
            SetField(helmet, "_knockbackResistance", 2);
            SetField(armor, "_knockbackResistance", 3);
            SetField(gloves, "_knockbackResistance", 5);
            SetField(boots, "_knockbackResistance", 7);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                helmet, armor, gloves, boots,
                out EquipmentStatisticsModifiers modifiers, out _), Is.True);

            Assert.That(modifiers.KnockbackResistance, Is.EqualTo(17));
            Assert.That(modifiers.PhysicalDefense, Is.EqualTo(16));
        }

        [Test]
        public void T10_ArmorWithOnlyKnockbackResistance_ValidatesAndContributesResistance()
        {
            ArmorDefinition armor = ScriptableObject.CreateInstance<ArmorDefinition>();
            _created.Add(armor);
            SetField(armor, "_knockbackResistance", 20);

            Assert.That(armor.TryValidate(out string error), Is.True, error);
            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                null, armor, null, null,
                out EquipmentStatisticsModifiers modifiers, out _), Is.True);
            Assert.That(modifiers.KnockbackResistance, Is.EqualTo(20));
            Assert.That(modifiers.PhysicalDefense, Is.Zero);
            Assert.That(modifiers.MagicalDefense, Is.Zero);
            Assert.That(modifiers.MaximumHealthModifier, Is.Zero);
            Assert.That(modifiers.MaximumStaminaModifier, Is.Zero);
            Assert.That(modifiers.MaximumManaModifier, Is.Zero);
        }

        [Test]
        public void Calculate_RebuildsFromCurrentDefinitionsWithoutDrift()
        {
            ArmorDefinition previous = CreateArmor(10, 20, MaximumResourceType.Health, 30);
            ArmorDefinition replacement = CreateArmor(3, 4, MaximumResourceType.Mana, 5);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                previous, null, null, null, out EquipmentStatisticsModifiers first, out _), Is.True);
            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                replacement, null, null, null, out EquipmentStatisticsModifiers second, out _), Is.True);
            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                replacement, null, null, null, out EquipmentStatisticsModifiers repeated, out _), Is.True);

            Assert.That(second.PhysicalDefense, Is.EqualTo(3));
            Assert.That(second.MaximumHealthModifier, Is.Zero);
            Assert.That(second.MaximumManaModifier, Is.EqualTo(5));
            Assert.That(repeated, Is.EqualTo(second));
            Assert.That(second, Is.Not.EqualTo(first));
        }

        [Test]
        public void Calculate_DefenseOverflow_FailsExplicitly()
        {
            ArmorDefinition first = CreateArmor(int.MaxValue, 1, MaximumResourceType.Health, 1);
            ArmorDefinition second = CreateArmor(1, 1, MaximumResourceType.Health, 1);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                first, second, null, null,
                out EquipmentStatisticsModifiers modifiers,
                out EquipmentStatisticsCalculationFailure failure), Is.False);

            Assert.That(failure, Is.EqualTo(EquipmentStatisticsCalculationFailure.PhysicalDefenseOverflow));
            Assert.That(modifiers, Is.EqualTo(default(EquipmentStatisticsModifiers)));
        }

        [Test]
        public void Calculate_ResourceOverflow_FailsExplicitly()
        {
            ArmorDefinition first = CreateArmor(1, 1, MaximumResourceType.Mana, int.MaxValue);
            ArmorDefinition second = CreateArmor(1, 1, MaximumResourceType.Mana, 1);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                first, second, null, null,
                out _,
                out EquipmentStatisticsCalculationFailure failure), Is.False);

            Assert.That(failure, Is.EqualTo(
                EquipmentStatisticsCalculationFailure.MaximumManaModifierOverflow));
        }

        // US-95 / TASK-368 T2 (S2): the necklace is one more passive source, never upgraded -----------------------------

        [TestCase(NecklaceBonusType.MaximumHealth, 15)]
        [TestCase(NecklaceBonusType.MaximumStamina, 15)]
        [TestCase(NecklaceBonusType.MaximumMana, 15)]
        [TestCase(NecklaceBonusType.PhysicalDefense, 10)]
        [TestCase(NecklaceBonusType.MagicalDefense, 10)]
        public void Necklace_AddsExactlyItsBonusToTheFourPieceResult_WhateverTheArmorLevels(NecklaceBonusType type, int amount)
        {
            // Upgraded pieces make the baseline non-trivial: a level wrongly applied to the necklace would show in the delta.
            var helmet = new ArmorPieceStatistics(CreateArmor(16, 4, MaximumResourceType.Health, 5), 1);
            var armor = new ArmorPieceStatistics(CreateArmor(26, 6, MaximumResourceType.Stamina, 8), 2);
            var gloves = new ArmorPieceStatistics(CreateArmor(10, 2, MaximumResourceType.Mana, 3), 3);
            var boots = new ArmorPieceStatistics(CreateArmor(13, 3, MaximumResourceType.Health, 4), 0);
            NecklaceDefinition necklace = CreateNecklace(type, amount);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                helmet, armor, gloves, boots, out EquipmentStatisticsModifiers baseline, out _), Is.True);
            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                helmet, armor, gloves, boots, necklace,
                out EquipmentStatisticsModifiers withNecklace,
                out EquipmentStatisticsCalculationFailure failure), Is.True);

            Assert.That(failure, Is.EqualTo(EquipmentStatisticsCalculationFailure.None));
            Assert.That(EquipmentStatisticsModifiers.TryCreate(
                baseline.PhysicalDefense + (type == NecklaceBonusType.PhysicalDefense ? amount : 0),
                baseline.MagicalDefense + (type == NecklaceBonusType.MagicalDefense ? amount : 0),
                baseline.MaximumHealthModifier + (type == NecklaceBonusType.MaximumHealth ? amount : 0),
                baseline.MaximumStaminaModifier + (type == NecklaceBonusType.MaximumStamina ? amount : 0),
                baseline.MaximumManaModifier + (type == NecklaceBonusType.MaximumMana ? amount : 0),
                out EquipmentStatisticsModifiers expected,
                baseline.KnockbackResistance), Is.True);
            Assert.That(withNecklace, Is.EqualTo(expected));
            Assert.That(withNecklace, Is.Not.EqualTo(baseline), "The necklace must change the result.");
        }

        [Test]
        public void Necklace_AloneOnPlainPieceOverload_GivesExactlyItsBonus()
        {
            NecklaceDefinition necklace = CreateNecklace(NecklaceBonusType.PhysicalDefense, 10);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                null, null, null, null, necklace, out EquipmentStatisticsModifiers modifiers, out _), Is.True);

            Assert.That(modifiers.PhysicalDefense, Is.EqualTo(10));
            Assert.That(modifiers.MagicalDefense, Is.Zero);
            Assert.That(modifiers.MaximumHealthModifier, Is.Zero);
            Assert.That(modifiers.MaximumStaminaModifier, Is.Zero);
            Assert.That(modifiers.MaximumManaModifier, Is.Zero);
            Assert.That(modifiers.KnockbackResistance, Is.Zero);
        }

        [Test]
        public void NullNecklace_GivesTheSameResultAsTheExistingOverloads()
        {
            ArmorDefinition helmet = CreateArmor(1, 2, MaximumResourceType.Health, 10);
            ArmorDefinition armor = CreateArmor(3, 4, MaximumResourceType.Stamina, 20);
            ArmorDefinition gloves = CreateArmor(5, 6, MaximumResourceType.Mana, 30);
            ArmorDefinition boots = CreateArmor(7, 8, MaximumResourceType.Health, 40);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                helmet, armor, gloves, boots, out EquipmentStatisticsModifiers legacy, out _), Is.True);
            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                helmet, armor, gloves, boots, (NecklaceDefinition)null,
                out EquipmentStatisticsModifiers plain, out EquipmentStatisticsCalculationFailure plainFailure), Is.True);
            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                new ArmorPieceStatistics(helmet), new ArmorPieceStatistics(armor), new ArmorPieceStatistics(gloves),
                new ArmorPieceStatistics(boots), (NecklaceDefinition)null,
                out EquipmentStatisticsModifiers instance, out _), Is.True);

            Assert.That(plainFailure, Is.EqualTo(EquipmentStatisticsCalculationFailure.None));
            Assert.That(plain, Is.EqualTo(legacy));
            Assert.That(instance, Is.EqualTo(legacy));
        }

        [TestCase(NecklaceBonusType.None, 15)]
        [TestCase((NecklaceBonusType)99, 15)]
        [TestCase(NecklaceBonusType.MaximumHealth, 0)]
        [TestCase(NecklaceBonusType.MaximumHealth, -5)]
        public void InvalidNecklace_FailsTheCalculation_WithoutPartialModifiers(NecklaceBonusType type, int amount)
        {
            ArmorDefinition helmet = CreateArmor(1, 2, MaximumResourceType.Health, 10);
            NecklaceDefinition necklace = CreateNecklace(type, amount);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                helmet, null, null, null, necklace,
                out EquipmentStatisticsModifiers modifiers,
                out EquipmentStatisticsCalculationFailure failure), Is.False);

            Assert.That(failure, Is.Not.EqualTo(EquipmentStatisticsCalculationFailure.None));
            Assert.That(modifiers, Is.EqualTo(default(EquipmentStatisticsModifiers)));
        }

        [Test]
        public void Necklace_OverflowingTheTotal_FailsExplicitly()
        {
            ArmorDefinition helmet = CreateArmor(1, 1, MaximumResourceType.Health, int.MaxValue);
            NecklaceDefinition necklace = CreateNecklace(NecklaceBonusType.MaximumHealth, 1);

            Assert.That(EquipmentStatisticsCalculator.TryCalculate(
                helmet, null, null, null, necklace,
                out _, out EquipmentStatisticsCalculationFailure failure), Is.False);

            Assert.That(failure, Is.EqualTo(EquipmentStatisticsCalculationFailure.MaximumHealthModifierOverflow));
        }

        private NecklaceDefinition CreateNecklace(NecklaceBonusType type, int amount)
        {
            NecklaceDefinition definition = ScriptableObject.CreateInstance<NecklaceDefinition>();
            _createdNecklaces.Add(definition);
            SetField(definition, "_bonusType", type);
            SetField(definition, "_amount", amount);
            return definition;
        }

        private ArmorDefinition CreateArmor(
            int physicalDefense,
            int magicalDefense,
            MaximumResourceType resource,
            int amount)
        {
            ArmorDefinition definition = ScriptableObject.CreateInstance<ArmorDefinition>();
            _created.Add(definition);
            SetField(definition, "_physicalDefense", physicalDefense);
            SetField(definition, "_magicalDefense", magicalDefense);
            SetField(definition, "_maximumResourceModifier", new MaximumResourceModifier(resource, amount));
            return definition;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, PrivateInstance);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(target, value);
        }
    }
}
#endif
