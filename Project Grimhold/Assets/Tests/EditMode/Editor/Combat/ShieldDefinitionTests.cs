#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Combat
{
    public sealed class ShieldDefinitionTests
    {
        private const string ShieldLootPath =
            "Assets/Scriptable Objects/Loot/Definitions/Shield.asset";
        private const string LootContentTablePath =
            "Assets/Scriptable Objects/Loot/Tables/DefaultLootContainerContentTable.asset";

        [Test]
        public void Shield_HasValidatedTaskConfiguration()
        {
            LootDefinition loot = AssetDatabase.LoadAssetAtPath<LootDefinition>(ShieldLootPath);

            Assert.That(loot, Is.Not.Null);
            Assert.That(loot.Category, Is.EqualTo(LootCategory.Shield));
            Assert.That(loot.WeaponDefinition, Is.Null);
            Assert.That(loot.ShieldDefinition, Is.Not.Null);
            Assert.That(loot.TryValidate(out string error), Is.True, error);
            Assert.That(loot.ShieldDefinition.DamageReduction, Is.EqualTo(0.65f));
            Assert.That(loot.ShieldDefinition.PhysicalAbsorption, Is.EqualTo(0.65f));
            Assert.That(loot.ShieldDefinition.MagicalAbsorption, Is.EqualTo(0.35f));
            Assert.That(loot.ShieldDefinition.GuardStability, Is.EqualTo(0.4f));
            Assert.That(loot.ShieldDefinition.DefensiveConeDegrees, Is.EqualTo(120f));
            Assert.That(loot.ShieldDefinition.BlockMovementSpeedMultiplier, Is.EqualTo(0.6f));
            Assert.That(loot.ShieldDefinition.BlockStaminaRegenMultiplier, Is.EqualTo(0.5f));
        }

        [Test]
        public void Shield_IsObtainableFromRaidLootContainers()
        {
            LootDefinition shield = AssetDatabase.LoadAssetAtPath<LootDefinition>(ShieldLootPath);
            LootContainerContentTable table =
                AssetDatabase.LoadAssetAtPath<LootContainerContentTable>(LootContentTablePath);

            Assert.That(shield, Is.Not.Null);
            Assert.That(table, Is.Not.Null);

            SerializedProperty entries = new SerializedObject(table).FindProperty("_entries");
            for (int index = 0; index < entries.arraySize; index++)
            {
                SerializedProperty entry = entries.GetArrayElementAtIndex(index);
                if (entry.FindPropertyRelative("_definition").objectReferenceValue != shield)
                {
                    continue;
                }

                Assert.That(entry.FindPropertyRelative("_weight").intValue, Is.EqualTo(5));
                Assert.That(entry.FindPropertyRelative("_minimumAmount").intValue, Is.EqualTo(1));
                Assert.That(entry.FindPropertyRelative("_maximumAmount").intValue, Is.EqualTo(1));
                return;
            }

            Assert.Fail("Shield is not present in the Raid loot container table.");
        }

        [TestCase(0f, 0.35f, 0.4f, 120f, 0.6f, 0.5f)]
        [TestCase(1f, 0.35f, 0.4f, 120f, 0.6f, 0.5f)]
        [TestCase(float.NaN, 0.35f, 0.4f, 120f, 0.6f, 0.5f)]
        [TestCase(0.65f, -0.1f, 0.4f, 120f, 0.6f, 0.5f)]
        [TestCase(0.65f, 1f, 0.4f, 120f, 0.6f, 0.5f)]
        [TestCase(0.65f, 0.35f, -0.1f, 120f, 0.6f, 0.5f)]
        [TestCase(0.65f, 0.35f, 1.1f, 120f, 0.6f, 0.5f)]
        [TestCase(0.65f, 0.35f, 0.4f, 0f, 0.6f, 0.5f)]
        [TestCase(0.65f, 0.35f, 0.4f, 361f, 0.6f, 0.5f)]
        [TestCase(0.65f, 0.35f, 0.4f, float.PositiveInfinity, 0.6f, 0.5f)]
        [TestCase(0.65f, 0.35f, 0.4f, 120f, 0f, 0.5f)]
        [TestCase(0.65f, 0.35f, 0.4f, 120f, 1.1f, 0.5f)]
        [TestCase(0.65f, 0.35f, 0.4f, 120f, 0.6f, -0.1f)]
        [TestCase(0.65f, 0.35f, 0.4f, 120f, 0.6f, 1.1f)]
        public void InvalidConfiguration_IsRejected(
            float physicalAbsorption,
            float magicalAbsorption,
            float guardStability,
            float cone,
            float movementMultiplier,
            float regenMultiplier)
        {
            ShieldDefinition definition = ScriptableObject.CreateInstance<ShieldDefinition>();
            try
            {
                definition.ConfigureForTest(
                    physicalAbsorption,
                    magicalAbsorption,
                    guardStability,
                    cone,
                    movementMultiplier,
                    regenMultiplier);

                Assert.That(definition.TryValidate(out _), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(definition);
            }
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            field.SetValue(target, value);
        }
    }
}
#endif
