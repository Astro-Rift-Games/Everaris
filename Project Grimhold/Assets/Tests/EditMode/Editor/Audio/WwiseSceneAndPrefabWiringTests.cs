#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Audio
{
    /// <summary>
    /// Ensures every enabled build scene can initialize Wwise and load its SoundBanks directly
    /// (without depending on booting from MainMenu), and verifies Wwise component wiring on
    /// WwiseGlobal, NetworkPlayer and Gameplay Camera prefabs.
    /// </summary>
    public sealed class WwiseSceneAndPrefabWiringTests
    {
        private const string WwiseGlobalPrefabPath = "Assets/Prefabs/Audio/WwiseGlobal.prefab";
        private const string NetworkPlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string GameplayCameraPrefabPath = "Assets/Prefabs/Gameplay Camera.prefab";

        [Test]
        public void EveryEntryScene_ContainsExactlyOneWwiseGlobalPrefabInstance()
        {
            string prefabGuid = AssetDatabase.AssetPathToGUID(WwiseGlobalPrefabPath);
            Assert.That(prefabGuid, Is.Not.Empty, $"Missing prefab at {WwiseGlobalPrefabPath}.");

            var sourcePrefab = new Regex(
                @"m_SourcePrefab:\s*\{fileID:\s*\d+,\s*guid:\s*" + prefabGuid + @",");

            var problems = new List<string>();
            int sceneCount = 0;

            foreach (EditorBuildSettingsScene buildScene in EditorBuildSettings.scenes)
            {
                if (!buildScene.enabled) continue;

                sceneCount++;
                int instances = sourcePrefab.Matches(File.ReadAllText(buildScene.path)).Count;
                if (instances != 1)
                {
                    problems.Add($"{buildScene.path} has {instances} WwiseGlobal instances (expected 1)");
                }
            }

            Assert.That(sceneCount, Is.GreaterThan(0), "No enabled build scenes were found.");
            Assert.That(problems, Is.Empty,
                "Entry scenes without exactly one WwiseGlobal prefab instance:\n" + string.Join("\n", problems));
        }

        [Test]
        public void WwiseGlobalPrefab_HasSingletonGuard_AkInitializer_AndAkBank()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(WwiseGlobalPrefabPath);
            Assert.That(prefab, Is.Not.Null, $"Expected prefab at '{WwiseGlobalPrefabPath}'.");
            Assert.That(prefab.GetComponent<WwiseGlobalSingletonGuard>(), Is.Not.Null,
                "WwiseGlobal.prefab must carry WwiseGlobalSingletonGuard to prevent duplicate AkBank loads across scenes.");
            Assert.That(prefab.GetComponent<AkInitializer>(), Is.Not.Null,
                "WwiseGlobal.prefab must carry AkInitializer.");
            var bank = prefab.GetComponent<AkBank>();
            Assert.That(bank, Is.Not.Null, "WwiseGlobal.prefab must carry AkBank.");
            Assert.That(bank.data != null && bank.data.IsValid(), Is.True,
                "WwiseGlobal.prefab AkBank must reference a valid SoundBank.");
        }

        [Test]
        public void NetworkPlayerPrefab_HasNonEnvironmentAwareAkGameObj()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(NetworkPlayerPrefabPath);
            Assert.That(prefab, Is.Not.Null, $"Expected prefab at '{NetworkPlayerPrefabPath}'.");
            var akGameObj = prefab.GetComponent<AkGameObj>();
            Assert.That(akGameObj, Is.Not.Null,
                "NetworkPlayer.prefab must explicitly carry AkGameObj to avoid lazy AddComponent overhead.");
            Assert.That(akGameObj.isEnvironmentAware, Is.False,
                "NetworkPlayer AkGameObj should have isEnvironmentAware = false in 2D gameplay.");
        }

        [Test]
        public void GameplayCameraPrefab_HasPlanarAudioListener()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(GameplayCameraPrefabPath);
            Assert.That(prefab, Is.Not.Null, $"Expected prefab at '{GameplayCameraPrefabPath}'.");
            Assert.That(prefab.GetComponent<PlanarAudioListener>(), Is.Not.Null,
                "Gameplay Camera.prefab must carry PlanarAudioListener to keep AkAudioListener on z = 0.");
        }
    }
}
#endif
