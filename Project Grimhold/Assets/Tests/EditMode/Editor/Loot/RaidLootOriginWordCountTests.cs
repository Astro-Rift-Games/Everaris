using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Loot
{
    public sealed class RaidLootOriginWordCountTests
    {
        // Player's old exact 1884-word layout included the removed packed Inventory.
        // Report the actual newly woven layout; retain the approved upper bound, not a guessed total.
        // TASK-283 S18: container, enemy and pickup ceilings are the measured sizes with weapon instance
        // modifiers (receiver array, hand words, 34 container weapon units, pickup word).
        // FIX-39: Container and player origin buffers expand from 30 to 38 stacks to accommodate
        // full corpse loot capacity (30 inventory + 8 equipped), adding 183 words to ContainerRaidLootOriginState.
        // TASK-330: enemy re-measured at 1490 = 1488 from enemy networked state added after the 1474 pin
        // + 2 words for the Encounter identity (EncounterIdValue, EncounterMemberKey).
        // TASK-343 S7: the Raid catalog index widened from 7 to 8 bits, so every compact origin bucket grows from
        // 43 to 44 bits (+20 words per packed origin state: 646 buckets). Measured on this branch before the change:
        // player 1977, container 1416, enemy 1518, pickup 27; after: player 1997, container 1436, enemy 1538,
        // pickup 27. The earlier pins (container 1413, enemy 1490, pickup 24, player < 1884) were already stale on
        // the base: 62 commits since the last pin added networked state (elevation, traps, PvP) before this task.
        // TASK-344 T6a-2: the player stores the two-word equipment unit record per Inventory slot (30 x 1 more word), per hand
        // (4 x 1 more word) and for Helmet, Armor, Gloves and Boots (4 x 2 new words): 1997 + 30 + 4 + 8 = 2039, measured. The
        // container, enemy and pickup pins stay at their one-word values until T6a-3 widens them. The 2048 ceiling is a test
        // pin, not a Fusion limit (unverified: per-array overhead and snapshot compression).
        [TestCase("Assets/Prefabs/NetworkPlayer.prefab", 1289, 2039, 2048)]
        [TestCase("Assets/Prefabs/LootContainer.prefab", 820, 1436, 1436)]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemy.prefab", 844, 1538, 1538)]
        [TestCase("Assets/Prefabs/LootPickup.prefab", 6, 27, 192)]
        public void ProductivePrefab_UsesMeasuredCompactBudget(
            string prefabPath,
            int baselineWords,
            int? expectedFinalWords,
            int maximumWords)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, prefabPath);
            NetworkObject networkObject = prefab.GetComponent<NetworkObject>();
            Assert.That(networkObject, Is.Not.Null, prefabPath);

            int actualWords = 0;
            for (int index = 0; index < networkObject.NetworkedBehaviours.Length; index++)
            {
                NetworkBehaviour behaviour = networkObject.NetworkedBehaviours[index];
                Assert.That(behaviour, Is.Not.Null, $"{prefabPath} behaviour {index}");
                // The approved TASK-133.1 baselines measure baked gameplay behaviours and
                // exclude Fusion's invariant 21-word NetworkTransform/TRSP contribution.
                if (behaviour is NetworkTransform)
                {
                    continue;
                }
                int words = NetworkBehaviourUtils.GetWordCount(behaviour);
                actualWords += words;
                if (behaviour is PlayerLootReceiver || behaviour is PlayerRaidLootOriginState)
                    TestContext.Out.WriteLine($"TASK-227 {behaviour.GetType().Name}: {words} woven words");
            }
            TestContext.Out.WriteLine(
                $"TASK-133.1 {prefabPath}: baseline={baselineWords}, final={actualWords}, delta={actualWords - baselineWords}");
            if (expectedFinalWords.HasValue)
                Assert.That(actualWords, Is.EqualTo(expectedFinalWords.Value), prefabPath);
            else
                Assert.That(actualWords, Is.LessThan(1884), "Physical Inventory must remove the old parallel packed-state cost.");
            Assert.That(actualWords, Is.GreaterThan(0), prefabPath);
            Assert.That(actualWords, Is.LessThanOrEqualTo(maximumWords), prefabPath);
        }

        [Test]
        public void IsolatedCandidates_ReportExactWovenWordCounts()
        {
            int directEndpoint = MeasureCandidateWords<RaidLootOriginDirectEndpointWeaverCandidate>();
            int directPlayer = MeasureCandidateWords<RaidLootOriginDirectPlayerWeaverCandidate>();
            int directPickup = MeasureCandidateWords<RaidLootOriginDirectPickupWeaverCandidate>();
            int packedEndpoint = MeasureCandidateWords<ContainerRaidLootOriginState>();
            int packedPlayer = MeasureCandidateWords<PlayerRaidLootOriginState>();
            int tableEndpoint = MeasureCandidateWords<RaidParticipantIdTableEndpointWeaverCandidate>();
            int tablePlayer = MeasureCandidateWords<RaidParticipantIdTablePlayerWeaverCandidate>();
            int tablePickup = MeasureCandidateWords<RaidParticipantIdTablePickupWeaverCandidate>();

            Assert.That(directEndpoint, Is.GreaterThan(packedEndpoint));
            Assert.That(directPlayer, Is.GreaterThan(packedPlayer));
            Assert.That(directPickup, Is.GreaterThan(16));
            Assert.That(tableEndpoint, Is.GreaterThan(packedEndpoint));
            Assert.That(tablePlayer, Is.GreaterThan(packedPlayer));
            Assert.That(tablePickup, Is.GreaterThan(16));
        }

        [Test]
        public void WeaponInstanceTransport_ReportsPackedStrideAndCurrentPrefabSizes()
        {
            // Current measurements only: productive ceilings change after component integration.
            int modifiers = NetworkStructUtils.GetWordCount<WeaponInstanceModifiersNetworkData>();
            int inventorySlot = NetworkStructUtils.GetWordCount<LootInventorySlot>();
            Assert.That(modifiers, Is.EqualTo(1));
            Assert.That(inventorySlot, Is.EqualTo(2));
            TestContext.Out.WriteLine($"F5 modifiers per unit: {modifiers} words");
            TestContext.Out.WriteLine($"F5 receiver parallel array (30): +{30 * modifiers} words");
            TestContext.Out.WriteLine($"F5 four equipment hands: +{4 * modifiers} words");
            TestContext.Out.WriteLine($"F5 pickup: +{modifiers} words");

            // Candidate separate weapon storage: catalog/origin key, eligibility flag, modifiers.
            // Amount is implicitly one. Existing non-weapon aggregates/provenance are retained.
            int weaponUnit = 2 + modifiers;
            foreach (int capacity in new[] { 6, 34 })
                TestContext.Out.WriteLine(
                    $"F5 separate weapon array ({capacity}): +{capacity * weaponUnit} words " +
                    $"({weaponUnit} per unit), before any additional lifecycle fields");

            foreach (string prefabPath in new[]
            {
                "Assets/Prefabs/NetworkPlayer.prefab",
                "Assets/Prefabs/LootContainer.prefab",
                "Assets/Prefabs/Enemies/NetworkEnemy.prefab",
                "Assets/Prefabs/LootPickup.prefab"
            })
            {
                NetworkObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath)
                    .GetComponent<NetworkObject>();
                int total = 0;
                foreach (NetworkBehaviour behaviour in prefab.NetworkedBehaviours)
                {
                    if (behaviour is NetworkTransform)
                        continue;
                    int words = NetworkBehaviourUtils.GetWordCount(behaviour);
                    total += words;
                    if (behaviour is PlayerLootReceiver ||
                        behaviour is PlayerWeaponEquipmentNetworkController ||
                        behaviour is NetworkLootContainer ||
                        behaviour is ContainerRaidLootOriginState)
                        TestContext.Out.WriteLine($"F5 {prefabPath} {behaviour.GetType().Name}: {words} words");
                }
                TestContext.Out.WriteLine($"F5 {prefabPath} current total: {total} words (excluding TRSP)");
            }
        }

        private static void AssertCandidateWords<T>(int expectedWords) where T : NetworkBehaviour
        {
            var gameObject = new GameObject(typeof(T).Name);
            try
            {
                T behaviour = gameObject.AddComponent<T>();
                int actualWords = NetworkBehaviourUtils.GetWordCount(behaviour);
                TestContext.Out.WriteLine($"TASK-133.1 {typeof(T).Name}: {actualWords} words");
                Assert.That(actualWords, Is.EqualTo(expectedWords), typeof(T).Name);
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        private static int MeasureCandidateWords<T>() where T : NetworkBehaviour
        {
            var gameObject = new GameObject(typeof(T).Name);
            try
            {
                T behaviour = gameObject.AddComponent<T>();
                int words = NetworkBehaviourUtils.GetWordCount(behaviour);
                TestContext.Out.WriteLine($"TASK-133.1 {typeof(T).Name}: {words} words");
                return words;
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }
    }
}
