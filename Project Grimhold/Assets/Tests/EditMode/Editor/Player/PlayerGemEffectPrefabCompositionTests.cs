#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Player
{
    /// <summary>
    /// TASK-345 T2: the player prefab hands the Equipment controller the shared <see cref="GemEffectConfig"/> asset through a
    /// serialized reference, so the gem effect table is never searched for or defaulted at runtime.
    /// </summary>
    public sealed class PlayerGemEffectPrefabCompositionTests
    {
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string ConfigPath = "Assets/Scriptable Objects/GemEffectConfig.asset";

        [Test]
        public void NetworkPlayer_AssignsTheCommittedGemEffectConfigToItsEquipmentController()
        {
            var player = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.That(player, Is.Not.Null, PlayerPrefabPath);
            var config = AssetDatabase.LoadAssetAtPath<GemEffectConfig>(ConfigPath);
            Assert.That(config, Is.Not.Null, ConfigPath);

            var equipment = player.GetComponentInChildren<PlayerWeaponEquipmentNetworkController>(true);
            Assert.That(equipment, Is.Not.Null);
            SerializedProperty reference = new SerializedObject(equipment).FindProperty("_gemEffectConfig");

            Assert.That(reference, Is.Not.Null, "The Equipment controller must expose a serialized _gemEffectConfig.");
            Assert.That(reference.objectReferenceValue, Is.SameAs(config));
            Assert.That(GemEffectConfig.TryResolveTable(config, out _, out string error), Is.True, error);
        }
    }
}
#endif
