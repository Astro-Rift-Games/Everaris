#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using Grimhold.Backend;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-343 S1: every install-validation path over the production catalog accepts only socketable gems;
    /// elemental gems and both slot-unlock materials are rejected.
    /// </summary>
    public sealed class GemInstallValidationTests
    {
        private const string InstanceId = "0123456789abcdef01234567";
        private LootDefinitionCatalog _catalog;
        private LootDefinition _weapon;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(_catalog, Is.Not.Null);
            Assert.That(_catalog.TryGet("rapier", out _weapon), Is.True);
        }

        [TestCase("GEM_SWIFTNESS_FRAGMENT")]
        [TestCase("GEM_PHYSICAL_PROTECTION_PERFECT")]
        [TestCase("GEM_STABILITY_GEM")]
        [TestCase("GEM_RECOVERY_GEM")]
        public void InstalledSocketableGem_IsAcceptedByTheBackendInstanceParser(string gemId)
        {
            Assert.That(Parse(gemId, out string error), Is.True, error);
        }

        [TestCase("GEM_FIRE_GEM")]
        [TestCase("GEM_ICE_GEM")]
        [TestCase("GEM_LIGHTNING_GEM")]
        [TestCase("GEM_TOXIC_GEM")]
        [TestCase("GEM_FIRE_FRAGMENT")]
        [TestCase("GEM_ICE_SHARD")]
        [TestCase("GEM_TOXIC_PERFECT")]
        [TestCase("RES_ATTUNEMENT_GEM")]
        [TestCase("RES_RUNE_FRAGMENT")]
        [TestCase("RES_BLACK_IRON")]
        [TestCase("RES_RUBY_GEM")]
        public void InstalledElementalGemOrMaterial_IsRejectedByTheBackendInstanceParser(string lootId)
        {
            Assert.That(Parse(lootId, out string error), Is.False);
            Assert.That(error, Is.EqualTo("Installed gem is not a catalog gem."));
        }

        [TestCase(GemType.Mana, GemSize.Shard, true)]
        [TestCase(GemType.Healing, GemSize.Gem, true)]
        [TestCase(GemType.Fire, GemSize.Gem, false)]
        [TestCase(GemType.Toxic, GemSize.Gem, false)]
        public void RaidNetworkData_PacksOnlySocketableGems(GemType type, GemSize size, bool packable)
        {
            LootDefinition gem = GemTestFactory.CreateLoot(type, size, out GemDefinition definition);
            LootDefinitionCatalog small = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            try
            {
                var serialized = new SerializedObject(small);
                SerializedProperty list = serialized.FindProperty("_definitions");
                list.InsertArrayElementAtIndex(0);
                list.GetArrayElementAtIndex(0).objectReferenceValue = gem;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                CharacterAttribute natural = _weapon.WeaponDefinition.NaturalScalingAttribute;
                Assert.That(WeaponGemSocket.TryCreateOccupied(gem.LootId, out WeaponGemSocket socket, out string error), Is.True, error);
                Assert.That(WeaponInstanceModifiers.TryCreate(
                    default, default, natural, 1, socket, default, out WeaponInstanceModifiers modifiers, out error), Is.True, error);

                bool created = WeaponInstanceModifiersNetworkData.TryCreate(
                    modifiers, natural, small, out WeaponInstanceModifiersNetworkData data, out error);

                Assert.That(created, Is.EqualTo(packable), error);
                if (packable)
                {
                    Assert.That(data.TryResolve(small, natural, out WeaponInstanceModifiers resolved, out error), Is.True, error);
                    Assert.That(resolved.TryGetGemSocket(0, out WeaponGemSocket restored), Is.True);
                    Assert.That(restored.GemLootId, Is.EqualTo(gem.LootId));
                }
                else
                {
                    Assert.That(data, Is.EqualTo(default(WeaponInstanceModifiersNetworkData)));
                }
            }
            finally
            {
                Object.DestroyImmediate(small);
                Object.DestroyImmediate(gem);
                Object.DestroyImmediate(definition);
            }
        }

        private bool Parse(string gemId, out string error)
        {
            string json = "{\"instanceId\":\"" + InstanceId + "\",\"modifiers\":{\"gemSocketCount\":1,\"gems\":[\"" + gemId + "\"]}}";
            var data = JsonConvert.DeserializeObject<EquipmentInstanceData>(json);
            return data.TryToInstance(_weapon, true, out _, out error, _catalog);
        }
    }
}
#endif
