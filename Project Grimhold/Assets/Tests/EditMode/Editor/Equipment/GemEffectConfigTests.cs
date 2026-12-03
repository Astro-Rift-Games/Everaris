#if UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>TASK-345 T1 (S1): the ScriptableObject that holds the tunable baselines of the conventional gems (Doc 25 section 14).</summary>
    public sealed class GemEffectConfigTests
    {
        private const string AssetPath = "Assets/Scriptable Objects/GemEffectConfig.asset";
        private GemEffectConfig _config;

        [TearDown]
        public void TearDown()
        {
            if (_config != null) Object.DestroyImmediate(_config);
        }

        [Test]
        public void NewInstance_BuildsTheDoc25Baseline()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();

            Assert.That(_config.TryBuildTable(out GemEffectTable table, out string error), Is.True, error);

            foreach (GemEffectValue expected in GemEffectTable.Default.Values)
                Assert.That(table.GetValue(expected.Type, expected.Size), Is.EqualTo(expected.Value).Within(1e-6f), $"{expected.Type} {expected.Size}");
            Assert.That(table.Caps.Swiftness, Is.EqualTo(0.40f).Within(1e-6f));
            Assert.That(table.Caps.Agility, Is.EqualTo(0.20f).Within(1e-6f));
        }

        [Test]
        public void ChangingTheSerializedValue_ChangesTheBuiltTable_WithoutTouchingCode()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            var serialized = new SerializedObject(_config);
            SerializedProperty values = serialized.FindProperty("_values");
            Assert.That(values, Is.Not.Null);
            Assert.That(values.arraySize, Is.EqualTo(36));
            for (int i = 0; i < values.arraySize; i++)
            {
                SerializedProperty element = values.GetArrayElementAtIndex(i);
                if (element.FindPropertyRelative("_type").intValue != (int)GemType.Mana ||
                    element.FindPropertyRelative("_size").intValue != (int)GemSize.Perfect) continue;
                element.FindPropertyRelative("_value").floatValue = 75f;
            }
            serialized.FindProperty("_swiftnessCap").floatValue = 0.5f;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(_config.TryBuildTable(out GemEffectTable table, out string error), Is.True, error);

            Assert.That(table.GetValue(GemType.Mana, GemSize.Perfect), Is.EqualTo(75f));
            Assert.That(table.Caps.Swiftness, Is.EqualTo(0.5f));
        }

        [Test]
        public void InvalidSerializedValues_FailTableBuildingWithAReason()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            var serialized = new SerializedObject(_config);
            serialized.FindProperty("_values").arraySize = 35;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(_config.TryBuildTable(out GemEffectTable table, out string error), Is.False);

            Assert.That(error, Is.Not.Empty);
            Assert.That(table, Is.Null);
        }

        // TASK-345 T2: the runtime owner resolves its serialized reference through this and fails clearly, never falling back.
        [Test]
        public void ResolveTable_ABuildableConfigYieldsItsTable()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();

            Assert.That(GemEffectConfig.TryResolveTable(_config, out GemEffectTable table, out string error), Is.True, error);

            Assert.That(error, Is.Null);
            Assert.That(table.GetValue(GemType.Fortitude, GemSize.Perfect), Is.EqualTo(30f));
        }

        [Test]
        public void ResolveTable_AMissingConfigIsReportedAsNotAssigned_WithoutADefaultTable()
        {
            Assert.That(GemEffectConfig.TryResolveTable(null, out GemEffectTable table, out string error), Is.False);

            Assert.That(table, Is.Null, "A missing reference must not be replaced by the baseline.");
            Assert.That(error, Does.Contain(nameof(GemEffectConfig)).And.Contain("not assigned"));
        }

        [Test]
        public void ResolveTable_AnInvalidConfigIsReportedWithItsReason()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            _config.name = "BrokenConfig";
            var serialized = new SerializedObject(_config);
            serialized.FindProperty("_values").arraySize = 35;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(GemEffectConfig.TryResolveTable(_config, out GemEffectTable table, out string error), Is.False);

            Assert.That(table, Is.Null);
            Assert.That(error, Does.Contain("BrokenConfig"));
        }

        [Test]
        public void TheCommittedAsset_HoldsTheDoc25Baseline()
        {
            var asset = AssetDatabase.LoadAssetAtPath<GemEffectConfig>(AssetPath);
            Assert.That(asset, Is.Not.Null, $"Missing {AssetPath}.");

            Assert.That(asset.TryBuildTable(out GemEffectTable table, out string error), Is.True, error);

            foreach (GemEffectValue expected in GemEffectTable.Default.Values)
                Assert.That(table.GetValue(expected.Type, expected.Size), Is.EqualTo(expected.Value).Within(1e-6f), $"{expected.Type} {expected.Size}");
            Assert.That(table.Caps.Guardian, Is.EqualTo(0.40f).Within(1e-6f));
            Assert.That(table.Caps.Focus, Is.EqualTo(0.40f).Within(1e-6f));
        }
    }
}
#endif
