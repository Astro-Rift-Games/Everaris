using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Progression
{
    public sealed class KillExperiencePrefabTests
    {
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemy.prefab", 0f)]
        [TestCase("Assets/Prefabs/Enemies/Slimes/BlueSlime.prefab", 10f)]
        [TestCase("Assets/Prefabs/Enemies/Slimes/GreenSlime.prefab", 10f)]
        [TestCase("Assets/Prefabs/Enemies/Slimes/RedSlime.prefab", 12.5f)] // GD "Slime de Catacumbas" §9
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab", 15f)]
        public void EnemyPrefab_HasOneNetworkedKillSourceWithIndependentValue(
            string path,
            float expectedExperience)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);

            KillExperienceSource[] sources = prefab.GetComponents<KillExperienceSource>();
            ExtractionProgressDefeatSource extractionSource =
                prefab.GetComponent<ExtractionProgressDefeatSource>();
            NetworkObject networkObject = prefab.GetComponent<NetworkObject>();
            CombatContributionTracker[] trackers = prefab.GetComponents<CombatContributionTracker>();

            Assert.That(sources, Has.Length.EqualTo(1), path);
            // KillExperience also reads the networked population origin, which only exists once spawned.
            Assert.That(sources[0].BaseKillExperience, Is.EqualTo(expectedExperience), path);
            Assert.That(networkObject.NetworkedBehaviours, Does.Contain(sources[0]), path);
            Assert.That(extractionSource, Is.Not.Null, path);
            
            Assert.That(trackers, Has.Length.EqualTo(1), path);
            Assert.That(networkObject.NetworkedBehaviours, Does.Contain(trackers[0]), path);
        }

        [Test]
        public void PlayerPrefab_UsesPvpCreditProducerInsteadOfKillExperienceSource()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Prefabs/NetworkPlayer.prefab");

            Assert.That(prefab, Is.Not.Null);
            Assert.That(prefab.GetComponent<KillExperienceSource>(), Is.Null);
            Assert.That(prefab.GetComponent<CombatContributionTracker>(), Is.Not.Null);

            var credit = prefab.GetComponent<PlayerPvpCombatCreditNetworkController>();
            Assert.That(credit, Is.Not.Null);
            var serialized = new SerializedObject(credit);
            Assert.That(serialized.FindProperty("_pvpBaseExperience").longValue, Is.EqualTo(25));
            // 0 = unlimited assists per Downed cycle (GD 19 §6.2); default set in 5013e60e9.
            Assert.That(serialized.FindProperty("_maxAssistsPerTarget").intValue, Is.EqualTo(0));
        }
    }
}
