#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// TASK-344 T6a-1 (S13): no equipment ever stacks in the Raid, so the six equipment categories must declare
    /// <c>StackMax</c> 1 and <c>DefaultPickupQuantity</c> 1. The rule is enforced by <see cref="LootDefinition.TryValidate"/>
    /// instead of being a data accident, and every current equipment asset satisfies it.
    /// </summary>
    public sealed class LootDefinitionEquipmentStackingTests
    {
        private static readonly LootCategory[] EquipmentCategories =
        {
            LootCategory.Weapon, LootCategory.Shield, LootCategory.Helmet,
            LootCategory.Armor, LootCategory.Gloves, LootCategory.Boots
        };

        private LootDefinition _loot;

        [SetUp]
        public void SetUp() => _loot = ScriptableObject.CreateInstance<LootDefinition>();

        [TearDown]
        public void TearDown()
        {
            if (_loot != null) Object.DestroyImmediate(_loot);
        }

        [TestCase(LootCategory.Weapon)]
        [TestCase(LootCategory.Shield)]
        [TestCase(LootCategory.Helmet)]
        [TestCase(LootCategory.Armor)]
        [TestCase(LootCategory.Gloves)]
        [TestCase(LootCategory.Boots)]
        public void EquipmentWithAStackMaxAboveOne_FailsValidation(LootCategory category)
        {
            Configure(category, stackMax: 2, pickupQuantity: 1);

            Assert.That(_loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("StackMax must be 1"));
            Assert.That(error, Does.Contain("test_piece"));
        }

        [TestCase(LootCategory.Weapon)]
        [TestCase(LootCategory.Shield)]
        [TestCase(LootCategory.Helmet)]
        [TestCase(LootCategory.Armor)]
        [TestCase(LootCategory.Gloves)]
        [TestCase(LootCategory.Boots)]
        public void EquipmentWithADefaultPickupQuantityAboveOne_FailsValidation(LootCategory category)
        {
            Configure(category, stackMax: 1, pickupQuantity: 2);

            Assert.That(_loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("DefaultPickupQuantity must be 1"));
            Assert.That(error, Does.Contain("test_piece"));
        }

        [TestCase(LootCategory.Resource)]
        [TestCase(LootCategory.Consumable)]
        [TestCase(LootCategory.Utility)]
        public void NonEquipmentKeepsItsStacks(LootCategory category)
        {
            Configure(category, stackMax: 20, pickupQuantity: 5);

            _loot.TryValidate(out string error);

            Assert.That(error, Does.Not.Contain("StackMax must be 1"));
            Assert.That(error, Does.Not.Contain("DefaultPickupQuantity must be 1"));
        }

        [Test]
        public void EveryCurrentEquipmentAsset_IsASingleUnitAndPassesValidation()
        {
            var perCategory = new Dictionary<LootCategory, int>();
            foreach (string guid in AssetDatabase.FindAssets("t:LootDefinition"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>(path);
                if (definition == null || System.Array.IndexOf(EquipmentCategories, definition.Category) < 0) continue;

                perCategory[definition.Category] = perCategory.GetValueOrDefault(definition.Category) + 1;
                Assert.That(definition.StackMax, Is.EqualTo(1), $"{path} StackMax");
                Assert.That(definition.DefaultPickupQuantity, Is.EqualTo(1), $"{path} DefaultPickupQuantity");
                Assert.That(definition.TryValidate(out string error), Is.True, $"{path}: {error}");
            }

            foreach (LootCategory category in EquipmentCategories)
                Assert.That(perCategory.GetValueOrDefault(category), Is.GreaterThan(0), $"no {category} asset was found");
        }

        private void Configure(LootCategory category, int stackMax, int pickupQuantity)
        {
            Set("_id", "test_piece");
            Set("_displayName", "Test Piece");
            Set("_category", category);
            Set("_stackMax", stackMax);
            Set("_defaultPickupQuantity", pickupQuantity);
        }

        private void Set(string name, object value)
        {
            FieldInfo field = typeof(LootDefinition).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(_loot, value);
        }
    }
}
#endif
