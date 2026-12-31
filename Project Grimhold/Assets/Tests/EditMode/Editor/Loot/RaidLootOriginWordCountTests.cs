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
        // (4 x 1 more word) and for Helmet, Armor, Gloves and Boots (4 x 2 new words): 1997 + 30 + 4 + 8 = 2039, measured.
        // TASK-344 T6a-3: the container holds 38 units (30 Inventory slots plus the 8 Equipment slots) of one origin word and
        // a two-word record, so 34 x 2 = 68 words become 38 x 3 = 114 (+46): container 1436 -> 1482, enemy 1538 -> 1584 (the
        // enemy composes the same container component, measured), and the pickup holds a two-word record, 27 -> 28. The player
        // prefab also carries the container component (its own corpse), so it grows by the same 46 words: 2039 -> 2085, which is
        // above the 2048 ceiling of T6a-2. The ceiling is a test pin, not a Fusion limit, and moves to the measured value on
        // purpose. Checked for T6a-3: Fusion 2.1.1 Stable 2177 (Assets/Photon/Fusion/build_info.txt) documents no maximum size per
        // NetworkObject or NetworkBehaviour (Photon manual, "Networked Properties" and "Network Collections": memory is allocated
        // for the declared Capacity whether used or not; "Bandwidth Limits and Best Practices": a send carries about 2,200 bytes
        // shared by changed state, RPCs and input, and excess is spread over later sends, nothing is lost), and the vendored
        // runtime assemblies hold no per-object word limit (searched). 2085 words is 8,340 bytes of state; the documented traffic rule
        // is that collection elements generate traffic only when they change (delta replication of the rest is assumed, not
        // verified), so the join cost, not a hard limit, is the open point. The container, enemy and pickup pins are equality pins re-set to the
        // measured values.
        // TASK-344 T6b: the player replicates one more int, PlayerCharacter.LastDamageTickPlusOne (the tick of the last damage
        // received, written by State Authority), because Raid gem socketing needs five seconds since the last damage and a remote
        // client's avatar is the one place that tick can live: 2085 -> 2086 (+1 word, +4 B). The container, enemy and pickup
        // prefabs do not hold a PlayerCharacter and stay as measured above.
        // TASK-344 T6b correction (user decision "Habilidades y arrojables (Recomendado)"): any ability use and any thrown consumable
        // also restart the five seconds, so the combat controller replicates one more int,
        // PlayerCombatNetworkController.LastUtilityOffensiveTickPlusOne, written by State Authority at the accepted action:
        // 2086 -> 2087 (+1 word, +4 B). Measured.
        // TASK-348 T4: the player replicates the elemental part of a weapon swing or shot so an attack accepted before a Host
        // Migration keeps its imbuing: the ElementalElement (one word) and ElementalLevel (one word, removed by TASK-363) of ten networked attack
        // release structs, PendingMeleeRelease and PendingRangedRelease plus the melee and ranged releases of the four HandAttacks
        // entries: 10 x 2 = +20 words, 2087 -> 2107 (+80 B). Measured. The container, enemy and pickup pins
        // are unchanged.
        // TASK-363: an imbuing has no level, so MeleeAttackRelease (now 10 words) and RangedAttackRelease (now 18 words) drop
        // ElementalLevel and keep only ElementalElement: ten release structs lose one word each, -10 words. The audio commit
        // b78728773 had already grown ObservedImpactSnapshot from 5 to 9 words (+4) without re-pinning, so the real base was 2111:
        // 2111 -> 2101 (-10 words, -40 B). Measured. The container, enemy and pickup pins are unchanged.
        // US-95 / TASK-368 (the Necklace, a ninth Equipment slot): the player replicates one more catalog index (one int) and one more
        // two-word unit record in PlayerWeaponEquipmentNetworkController, and its own corpse container component holds one more
        // three-word unit (39 units): 2101 -> 2107 (+1 +2 +3 words). The container and the enemy, which composes the same container
        // component, grow by the one extra unit: container 1482 -> 1485, enemy 1585 -> 1588. The pickup is unchanged.
        // US-95 correction: the distinct-template ceiling RaidLootOriginPackedBuffer.MaximumStacks (a corpse holds everything a player
        // carries) follows the slot rules, 30 + 8 = 38 -> 30 + 9 = 39 stacks, as FIX-39 did from 30 to 38. Measured before -> after: the
        // packed origin state 646 buckets -> 663 (889 -> 912 words, +23); player 2107 -> 2130 (+23), container 1485 -> 1508 (+23),
        // enemy 1588 -> 1611 (+23), pickup 28 -> 28. The two NetworkDictionary<int,int> of the container (capacity 38 -> 39) add no
        // word, which is also why the participant's Results dictionary (capacity 38 -> 39 with MaximumSnapshotEntries) stays at 576.
        // TASK-375: EnemyCharacter replicates the threat cost it was spawned with (EnemyCharacter.ThreatCost, one int written
        // before spawn by State Authority and restored by the state copy on Host Migration) so the population tracker discounts
        // exactly what the reinforcement plan accounted for: enemy 1584 -> 1585 (+1 word, +4 B). Measured. The player,
        // container and pickup pins are unchanged.
        // Decoupled enemy corpse container: living enemies no longer carry NetworkLootContainer (557),
        // ContainerRaidLootOriginState (913), or NetworkLootContainerInteractable (35), adding only 5 words on
        // EnemyCharacter (seed, luck, disabled flag, corpse container id): 1611 - 1505 + 5 = 111 words (measured).
        // Guard break (9cb1b519c) and Mana Fountain (34a9c4771): the player replicates GuardBreakSequence, IsChannelingManaFountain,
        // ManaFountainDisplayTimer and ManaFountainDisplayDuration, one word each: 2130 -> 2134 (+4 words, +16 B). Measured.
        // US-104 (445791395, 924847153): the enemy replicates EnemyCombatAIController.RecoveryTimer plus IsDormant, IsActivating,
        // ActivationTimer, SlowTimer and SlowSpeedMultiplier on EnemyMovementAIController: 111 -> 117 (+6 words, +24 B). Measured.
        // TASK-400: AbilityExecutionSnapshot.NextPeriodicCost, one TickTimer in each of the two ability slots of the player:
        // 2134 -> 2136 (+2 words, +8 B). Measured.
        [TestCase("Assets/Prefabs/NetworkPlayer.prefab", 1289, 2136, 2136)]
        [TestCase("Assets/Prefabs/LootContainer.prefab", 820, 1508, 1508)]
        [TestCase("Assets/Prefabs/Enemies/NetworkEnemy.prefab", 844, 117, 117)]
        [TestCase("Assets/Prefabs/Enemies/EnemyCorpseLootContainer.prefab", 820, 1508, 1508)]
        [TestCase("Assets/Prefabs/LootPickup.prefab", 6, 28, 192)]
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
        public void OriginBuffer_CoversThirtyBackpackStacksPlusOnePerEquipmentSlot_AndPinsItsWords()
        {
            // US-95: 39 distinct stacks (30 + 9 equipment slots) of 17 origins each, 44 bits per bucket.
            Assert.That(RaidLootOriginPackedBuffer.MaximumStacks, Is.EqualTo(39));
            Assert.That(RaidLootOriginPackedBuffer.MaximumBuckets, Is.EqualTo(39 * 17));
            Assert.That(RaidLootOriginPackedBuffer.WordCapacity, Is.EqualTo(912), "663 buckets x 44 bits = 29,172 bits: 912 words (889 for 38 stacks).");
        }

        [Test]
        public void RaidParticipant_WordCount_IsPinned_ItsResultsDictionaryHoldsOneEntryPerRaidSlot()
        {
            // The Results carrier is a NetworkDictionary<int, int> of PlayerExtractionLootSaver.MaximumSnapshotEntries (39 with the Necklace).
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/NetworkRaidParticipant.prefab");
            Assert.That(prefab, Is.Not.Null);
            int words = 0;
            foreach (NetworkBehaviour behaviour in prefab.GetComponent<NetworkObject>().NetworkedBehaviours)
            {
                if (behaviour is NetworkTransform) continue;
                words += NetworkBehaviourUtils.GetWordCount(behaviour);
            }

            Assert.That(PlayerExtractionLootSaver.MaximumSnapshotEntries, Is.EqualTo(39));
            Assert.That(words, Is.EqualTo(576), "576 words with 38 or 39 entries: Fusion sizes a NetworkDictionary<int,int> to the same words for both capacities.");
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
        public void EquipmentUnitTransport_PinsTheRecordAndTheContainerUnitStride()
        {
            // TASK-344 T6a-3 (S12): one two-word record for every piece, three words per container unit (origin word plus record),
            // 39 units (30 + 9 slots). Derived from the same structs the prefab totals above weave, so a layout change shows here first.
            int record = NetworkStructUtils.GetWordCount<EquipmentUnitNetworkData>();
            int unit = NetworkStructUtils.GetWordCount<ContainerWeaponUnit>();
            Assert.That(record, Is.EqualTo(2));
            Assert.That(unit, Is.EqualTo(3));
            Assert.That(NetworkLootContainer.MaxWeaponUnits, Is.EqualTo(39), "30 Inventory slots plus the 9 Equipment slots (the necklace is the ninth).");
            Assert.That(NetworkLootContainer.MaxWeaponUnits, Is.EqualTo(LootInventoryRules.PhysicalSlotCount + EquipmentSlotRules.SlotCount), "Derived from the slot rules, never a literal.");
            Assert.That(NetworkLootContainer.MaxWeaponUnits * unit - 34 * 2, Is.EqualTo(49),
                "The container grows by 49 words: 34 two-word weapon units become 39 three-word equipment units.");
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
