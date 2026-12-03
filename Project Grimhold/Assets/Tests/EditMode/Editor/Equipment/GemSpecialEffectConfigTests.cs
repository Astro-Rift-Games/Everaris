#if UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-346 T1 (S1, S2, S3): the ScriptableObject that holds the tunable baselines of the three special gems (Doc 25 section 14).
    /// </summary>
    public sealed class GemSpecialEffectConfigTests
    {
        private const string AssetPath = "Assets/Scriptable Objects/GemEffectConfig.asset";
        private const float Tolerance = 1e-6f;
        private GemEffectConfig _config;

        [TearDown]
        public void TearDown()
        {
            if (_config != null) Object.DestroyImmediate(_config);
        }

        [Test]
        public void NewInstance_BuildsTheDoc25SpecialBaseline()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();

            Assert.That(_config.TryBuildTable(out GemEffectTable table, out string error), Is.True, error);

            Assert.That(table.SpecialValues, Is.EqualTo(new GemSpecialEffectValues(0.25f, 0.25f, 0.25f)));
            Assert.That(table.Caps.Stability, Is.EqualTo(0.75f).Within(Tolerance));
            Assert.That(table.Caps.Healing, Is.EqualTo(0.50f).Within(Tolerance));
            Assert.That(table.Caps.Recovery, Is.EqualTo(0.50f).Within(Tolerance));
        }

        [Test]
        public void ChangingTheSerializedSpecialFields_ChangesTheBuiltTable_WithoutTouchingCode()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            var serialized = new SerializedObject(_config);
            serialized.FindProperty("_stabilityPerGem").floatValue = 0.10f;
            serialized.FindProperty("_healingPerGem").floatValue = 0.15f;
            serialized.FindProperty("_recoveryPerGem").floatValue = 0.20f;
            serialized.FindProperty("_stabilityCap").floatValue = 0.60f;
            serialized.FindProperty("_healingCap").floatValue = 0.30f;
            serialized.FindProperty("_recoveryCap").floatValue = 0.35f;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(_config.TryBuildTable(out GemEffectTable table, out string error), Is.True, error);

            Assert.That(table.SpecialValues, Is.EqualTo(new GemSpecialEffectValues(0.10f, 0.15f, 0.20f)));
            Assert.That(table.Caps.Stability, Is.EqualTo(0.60f));
            Assert.That(table.Caps.Healing, Is.EqualTo(0.30f));
            Assert.That(table.Caps.Recovery, Is.EqualTo(0.35f));
            Assert.That(table.GetValue(GemType.Mana, GemSize.Perfect), Is.EqualTo(60f), "The conventional values are untouched.");
        }

        [TestCase("_stabilityPerGem", 1.5f)]
        [TestCase("_healingPerGem", -0.1f)]
        [TestCase("_recoveryPerGem", float.NaN)]
        public void InvalidSerializedSpecialValue_FailsTableBuildingWithTheAssetNameAndAReason(string field, float invalid)
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            _config.name = "BrokenSpecialConfig";
            var serialized = new SerializedObject(_config);
            serialized.FindProperty(field).floatValue = invalid;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(_config.TryBuildTable(out GemEffectTable table, out string error), Is.False);

            Assert.That(table, Is.Null);
            Assert.That(error, Does.Contain("BrokenSpecialConfig"));
        }

        [Test]
        public void ResolveTable_ABuildableConfigYieldsItsSpecialValues()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();

            Assert.That(GemEffectConfig.TryResolveTable(_config, out GemEffectTable table, out string error), Is.True, error);

            Assert.That(table.SpecialValues, Is.EqualTo(GemSpecialEffectValues.Default));
        }

        [Test]
        public void TheCommittedAsset_HoldsTheDoc25SpecialBaseline()
        {
            var asset = AssetDatabase.LoadAssetAtPath<GemEffectConfig>(AssetPath);
            Assert.That(asset, Is.Not.Null, $"Missing {AssetPath}.");

            Assert.That(asset.TryBuildTable(out GemEffectTable table, out string error), Is.True, error);

            Assert.That(table.SpecialValues.Stability, Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(table.SpecialValues.Healing, Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(table.SpecialValues.Recovery, Is.EqualTo(0.25f).Within(Tolerance));
            Assert.That(table.Caps.Stability, Is.EqualTo(0.75f).Within(Tolerance));
            Assert.That(table.Caps.Healing, Is.EqualTo(0.50f).Within(Tolerance));
            Assert.That(table.Caps.Recovery, Is.EqualTo(0.50f).Within(Tolerance));
        }
    }
}
#endif
