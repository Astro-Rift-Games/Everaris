#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    /// <summary>TASK-345 T5: the presenters that show gem effects get their values from the serialized GemEffectConfig.</summary>
    public sealed class GemEffectPresentationWiringTests
    {
        private const string ConfigPath = "Assets/Scriptable Objects/GemEffectConfig.asset";

        [TestCase("Assets/Prefabs/UI/StashInventory.prefab", typeof(LobbyStashPresenter))]
        [TestCase("Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab", typeof(RaidInventoryPresenter))]
        [TestCase("Assets/Prefabs/SocialPlayer.prefab", typeof(RaidInventoryPresenter))]
        [TestCase("Assets/Prefabs/SocialPlayer.prefab", typeof(TownAttributeAssignmentPresenter))]
        public void Prefab_AssignsTheGemEffectConfigToThePresenter(string prefabPath, System.Type presenterType)
        {
            var config = AssetDatabase.LoadAssetAtPath<GemEffectConfig>(ConfigPath);
            Assert.That(config, Is.Not.Null, ConfigPath);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, prefabPath);

            Component[] presenters = prefab.GetComponentsInChildren(presenterType, true);

            Assert.That(presenters, Has.Length.EqualTo(1), $"{presenterType.Name} in {prefabPath}");
            SerializedProperty reference = new SerializedObject(presenters[0]).FindProperty("_gemEffectConfig");
            Assert.That(reference, Is.Not.Null, $"{presenterType.Name} serializes _gemEffectConfig");
            Assert.That(reference.objectReferenceValue, Is.SameAs(config), $"{presenterType.Name} in {prefabPath}");
        }
    }
}
#endif
