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
    /// WwiseGlobal, NetworkPlayer, SocialPlayer and Gameplay Camera prefabs plus the single
    /// persistent AkAudioListener transfer between WwiseGlobal and the local player.
    /// </summary>
    public sealed class WwiseSceneAndPrefabWiringTests
    {
        private const string WwiseGlobalPrefabPath = "Assets/Prefabs/Audio/WwiseGlobal.prefab";
        private const string NetworkPlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string SocialPlayerPrefabPath = "Assets/Prefabs/SocialPlayer.prefab";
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
        public void NetworkPlayerPrefab_HasNonEnvironmentAwareAkGameObj_ListenerAnchor_AndShieldWiring()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(NetworkPlayerPrefabPath);
            Assert.That(prefab, Is.Not.Null, $"Expected prefab at '{NetworkPlayerPrefabPath}'.");
            var akGameObj = prefab.GetComponent<AkGameObj>();
            Assert.That(akGameObj, Is.Not.Null,
                "NetworkPlayer.prefab must explicitly carry AkGameObj to avoid lazy AddComponent overhead.");
            Assert.That(akGameObj.isEnvironmentAware, Is.False,
                "NetworkPlayer AkGameObj should have isEnvironmentAware = false in 2D gameplay.");
            Assert.That(prefab.GetComponent<LocalPlayerWwiseListenerAnchor>(), Is.Not.Null,
                "NetworkPlayer.prefab must carry LocalPlayerWwiseListenerAnchor.");

            var playerAudio = prefab.GetComponent<PlayerAudio>();
            Assert.That(playerAudio, Is.Not.Null);
            var shieldProp = new SerializedObject(playerAudio).FindProperty("_shieldDefenseController");
            Assert.That(shieldProp, Is.Not.Null);
            Assert.That(shieldProp.objectReferenceValue, Is.SameAs(prefab.GetComponent<PlayerShieldDefenseNetworkController>()),
                "PlayerAudio._shieldDefenseController must be wired to PlayerShieldDefenseNetworkController.");
        }

        [Test]
        public void SocialPlayerPrefab_HasNonEnvironmentAwareAkGameObj_AndListenerAnchor()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPrefabPath);
            Assert.That(prefab, Is.Not.Null, $"Expected prefab at '{SocialPlayerPrefabPath}'.");
            var akGameObj = prefab.GetComponent<AkGameObj>();
            Assert.That(akGameObj, Is.Not.Null,
                "SocialPlayer.prefab must carry AkGameObj for Town Player_Step.");
            Assert.That(akGameObj.isEnvironmentAware, Is.False);
            Assert.That(prefab.GetComponent<LocalPlayerWwiseListenerAnchor>(), Is.Not.Null,
                "SocialPlayer.prefab must carry LocalPlayerWwiseListenerAnchor.");
        }

        [Test]
        public void PersistentWwiseListener_MovesBetweenWwiseGlobalAndPlayer_WithoutDestruction()
        {
            WwisePersistentAudioListener.ResetForTests();
            var wwiseGlobalGo = new GameObject("TestWwiseGlobal");
            var playerGo = new GameObject("TestLocalPlayer");

            try
            {
                AkAudioListener listener = WwisePersistentAudioListener.EnsureHost(wwiseGlobalGo.transform);
                Assert.That(listener, Is.Not.Null);
                Assert.That(listener.transform.parent, Is.SameAs(wwiseGlobalGo.transform));
                Assert.That(listener.isDefaultListener, Is.True);

                AkAudioListener attached = WwisePersistentAudioListener.AttachToLocalPlayer(playerGo.transform);
                Assert.That(attached, Is.SameAs(listener), "Must reuse the exact same AkAudioListener instance.");
                Assert.That(listener.transform.parent, Is.SameAs(playerGo.transform));
                Assert.That(listener.transform.localPosition, Is.EqualTo(Vector3.zero));

                // Returning to WwiseGlobal before player destruction preserves the listener
                WwisePersistentAudioListener.DetachFromPlayer(playerGo.transform);
                Object.DestroyImmediate(playerGo);
                playerGo = null;

                Assert.That(listener != null, Is.True, "Single AkAudioListener must survive player destruction.");
                Assert.That(listener.transform.parent, Is.SameAs(wwiseGlobalGo.transform));
            }
            finally
            {
                if (playerGo != null) Object.DestroyImmediate(playerGo);
                WwisePersistentAudioListener.ResetForTests();
                if (wwiseGlobalGo != null) Object.DestroyImmediate(wwiseGlobalGo);
            }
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
