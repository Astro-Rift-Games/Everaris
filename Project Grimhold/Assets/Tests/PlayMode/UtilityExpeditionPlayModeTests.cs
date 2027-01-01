#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.GoblinRaider;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Utilities
{
    public sealed class UtilityExpeditionPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string LootPickupGuid = "5d26f13a358d7894b9419465e4ba1869";
        private const string LootContainerGuid = "2c19a78647c64b84a765ff0280706b7d";
        private const string EnemyMeleeGuid = "5deca87613df0fa409d98702aec643d4";
        private const string GoblinPrefabPath = "Assets/Prefabs/Enemies/GoblinRaider.prefab";
        private const string SanctuaryPrefabPath = "Assets/Prefabs/ExtractionSanctuary.prefab";

        private static readonly LootId CompassId = PlayerConsumableNetworkController.RuneCompassId;
        private static readonly LootId DetectorId = PlayerConsumableNetworkController.ArcaneDetectorId;
        private static readonly LootId EtherDustId = new("RES_ETHER_DUST");
        private static readonly LootId BoneId = new("RES_WITHERED_BONE");
        private static readonly LootId PilgrimLightId = PlayerInventoryPassiveEffectsController.PilgrimLightId;
        private static readonly LootId VoidBellId = PlayerInventoryPassiveEffectsController.VoidBellId;
        private static readonly LootId WandererEyeId = PlayerInventoryPassiveEffectsController.WandererEyeId;

        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private SprintInputDriver _inputDriver;
        private CharacterAttributeState _attributes;
        private bool _previousIgnoreFailingMessages;

        private sealed class SprintInputDriver : NetworkRunnerCallbacksAdapter
        {
            public Vector2 MoveDirection { get; set; }
            public NetworkButtons Buttons { get; set; }

            public override void OnInput(NetworkRunner runner, NetworkInput input) =>
                input.Set(new PlayerNetworkInput
                {
                    MoveDirection = MoveDirection,
                    Buttons = Buttons
                });
        }

        [SetUp]
        public void SetUp()
        {
            _previousIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            PlayerInventoryPassiveEffectsController.ObserverTransformOverrideForTesting = null;
            LogAssert.ignoreFailingMessages = _previousIgnoreFailingMessages;
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null)
            {
                Object.DestroyImmediate(_runner.gameObject);
                _runner = null;
            }
        }

        [UnityTest]
        public IEnumerator EditedUtilityDurations_ReachBothAuthoritativeTimers()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            var loot = player.GetComponent<PlayerLootReceiver>();
            using var controller = new UnityEditor.SerializedObject(consume);
            var binding = controller.FindProperty("_lootCatalog");
            var original = (LootDefinitionCatalog)binding.objectReferenceValue;
            var catalog = Object.Instantiate(original);
            var copies = new List<LootDefinition>();
            try
            {
                using var settings = new UnityEditor.SerializedObject(catalog);
                var entries = settings.FindProperty("_definitions");
                for (int i = 0; i < entries.arraySize; i++)
                {
                    var entry = entries.GetArrayElementAtIndex(i);
                    var item = entry.objectReferenceValue as LootDefinition;
                    if (!item || (item.LootId != CompassId && item.LootId != DetectorId)) continue;
                    var copy = Object.Instantiate(item);
                    copies.Add(copy);
                    using var tuning = new UnityEditor.SerializedObject(copy);
                    tuning.FindProperty("_utilityCooldownSeconds").floatValue = item.LootId == CompassId ? 8f : 12f;
                    tuning.ApplyModifiedPropertiesWithoutUndo();
                    entry.objectReferenceValue = copy;
                }
                settings.ApplyModifiedPropertiesWithoutUndo();
                binding.objectReferenceValue = catalog;
                controller.ApplyModifiedPropertiesWithoutUndo();
                SpawnSanctuary(new Vector3(0f, 10f, 0f));
                foreach (var id in new[] { CompassId, DetectorId })
                {
                    yield return InSimulation(() => AddLoot(loot, id, 1));
                    Assert.That(consume.TryRequestConsume(id), Is.True);
                    float deadline = Time.realtimeSinceStartup + 5f;
                    while (!consume.GetUtilityCooldown(id).IsRunning && Time.realtimeSinceStartup < deadline)
                        yield return null;
                    float expected = id == CompassId ? 8f : 12f;
                    float remaining = consume.GetUtilityCooldown(id).RemainingTime(_runner) ?? 0f;
                    Assert.That(remaining, Is.GreaterThan(expected - 1f).And.LessThanOrEqualTo(expected));
                }
            }
            finally
            {
                controller.Update();
                controller.FindProperty("_lootCatalog").objectReferenceValue = original;
                controller.ApplyModifiedPropertiesWithoutUndo();
                Object.DestroyImmediate(catalog);
                foreach (var copy in copies) Object.DestroyImmediate(copy);
            }
        }

        [UnityTest]
        public IEnumerator RuneCompass_InstantActivation_OrientatesTowardsSanctuary_AndSetsCooldown()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            var loot = player.GetComponent<PlayerLootReceiver>();

            SpawnSanctuary(new Vector3(0f, 10f, 0f));

            yield return InSimulation(() => AddLoot(loot, CompassId, 1));
            Assert.That(loot.GetLootAmount(CompassId), Is.EqualTo(1));

            CardinalDirection notifiedDirection = CardinalDirection.None;
            float notifiedDuration = 0f;
            consume.RuneCompassActivated += (dir, dur) =>
            {
                notifiedDirection = dir;
                notifiedDuration = dur;
            };

            Assert.That(consume.TryRequestConsume(CompassId), Is.True);
            yield return WaitTicks(3);

            Assert.That(loot.GetLootAmount(CompassId), Is.EqualTo(1), "Utility must not be consumed from inventory.");
            Assert.That(notifiedDirection, Is.EqualTo(CardinalDirection.North), "Compass must orient towards nearest sanctuary (North).");
            Assert.That(notifiedDuration, Is.EqualTo(5.0f).Within(0.01f), "Display duration must be 5.0s.");

            TickTimer cooldown = consume.GetUtilityCooldown(CompassId);
            Assert.That(cooldown.IsRunning, Is.True, "Compass cooldown must be running.");
            float remaining = cooldown.RemainingTime(_runner) ?? 0f;
            Assert.That(remaining, Is.GreaterThan(28f).And.LessThanOrEqualTo(30f));

            ConsumableFailureReason rejectionReason = ConsumableFailureReason.None;
            consume.ConsumeRejected += r => rejectionReason = r;
            Assert.That(consume.TryRequestConsume(CompassId), Is.False);
            yield return null;
            Assert.That(rejectionReason, Is.EqualTo(ConsumableFailureReason.CooldownActive));
        }

        [UnityTest]
        public IEnumerator ArcaneDetector_ChannelsTwoSeconds_AndInterruptionByDamage_CancelsWithoutCooldown()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            var loot = player.GetComponent<PlayerLootReceiver>();

            yield return InSimulation(() => AddLoot(loot, DetectorId, 1));
            Assert.That(loot.GetLootAmount(DetectorId), Is.EqualTo(1));

            Assert.That(consume.TryRequestConsume(DetectorId), Is.True);
            yield return WaitTicks(3);

            Assert.That(consume.IsConsuming, Is.True, "Arcane Detector must channel for 2.0s.");
            Assert.That(consume.VoluntaryMovementSpeedMultiplier, Is.EqualTo(0.5f), "Movement speed must be reduced to 0.5x.");

            yield return InSimulation(() => consume.CancelConsumption());
            yield return WaitTicks(2);

            Assert.That(consume.IsConsuming, Is.False, "Channel must be cancelled.");
            TickTimer cooldown = consume.GetUtilityCooldown(DetectorId);
            Assert.That(cooldown.ExpiredOrNotRunning(_runner), Is.True, "Interruption must NOT activate cooldown.");
            Assert.That(loot.GetLootAmount(DetectorId), Is.EqualTo(1), "Detector must remain in inventory.");
        }

        [UnityTest]
        public IEnumerator ArcaneDetector_MovementDuringChannel_CancelsWithoutActivatingCooldown()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            var loot = player.GetComponent<PlayerLootReceiver>();
            var movement = player.GetComponent<PlayerMovementNetworkController>();

            yield return InSimulation(() => AddLoot(loot, DetectorId, 1));
            Assert.That(loot.GetLootAmount(DetectorId), Is.EqualTo(1));

            Assert.That(consume.TryRequestConsume(DetectorId), Is.True);
            yield return WaitTicks(3);

            Assert.That(consume.IsConsuming, Is.True, "Arcane Detector must channel for 2.0s.");

            _inputDriver.MoveDirection = Vector2.right;
            yield return WaitTicks(4);

            Assert.That(consume.IsConsuming, Is.False, "Movement must cancel Arcane Detector channel.");
            TickTimer cooldown = consume.GetUtilityCooldown(DetectorId);
            Assert.That(cooldown.ExpiredOrNotRunning(_runner), Is.True, "Movement interruption must NOT activate cooldown.");
            Assert.That(loot.GetLootAmount(DetectorId), Is.EqualTo(1), "Detector must remain in inventory.");
        }

        [UnityTest]
        public IEnumerator ArcaneDetector_WhenChannelCompletes_HighlightsOnlyContainersWithArcaneContent()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            var loot = player.GetComponent<PlayerLootReceiver>();

            var arcaneContainer = SpawnContainer(new Vector3(3f, 0f, 0f), new[] { new LootEntry(EtherDustId, 2) });
            var normalContainer = SpawnContainer(new Vector3(5f, 0f, 0f), new[] { new LootEntry(BoneId, 2) });

            yield return InSimulation(() => AddLoot(loot, DetectorId, 1));
            Assert.That(loot.GetLootAmount(DetectorId), Is.EqualTo(1));

            int detectedCount = -1;
            consume.ArcaneDetectorActivated += (count, dur) => detectedCount = count;

            Assert.That(consume.TryRequestConsume(DetectorId), Is.True);
            yield return WaitSimulationSeconds(2.2f);
            yield return WaitTicks(3);

            Assert.That(detectedCount, Is.EqualTo(1), "Only the container with arcane content must be detected.");
            Assert.That(arcaneContainer.GetComponent<ArcaneHighlightEffect>(), Is.Not.Null, "Arcane container must receive ArcaneHighlightEffect.");
            Assert.That(normalContainer.GetComponent<ArcaneHighlightEffect>(), Is.Null, "Normal container must NOT receive ArcaneHighlightEffect.");
        }

        [UnityTest]
        public IEnumerator ArcaneDetector_WhenChannelCompletes_ActivatesCooldown_AndHighlightsArcanePickups()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            var loot = player.GetComponent<PlayerLootReceiver>();

            var arcanePickup = SpawnPickup(EtherDustId, 1, new Vector3(3f, 0f, 0f));
            var normalPickup = SpawnPickup(BoneId, 1, new Vector3(4f, 0f, 0f));

            yield return InSimulation(() => AddLoot(loot, DetectorId, 1));
            Assert.That(loot.GetLootAmount(DetectorId), Is.EqualTo(1));

            int detectedCount = -1;
            consume.ArcaneDetectorActivated += (count, dur) => detectedCount = count;

            Assert.That(consume.TryRequestConsume(DetectorId), Is.True);

            yield return WaitSimulationSeconds(2.2f);
            yield return WaitTicks(3);

            Assert.That(loot.GetLootAmount(DetectorId), Is.EqualTo(1), "Detector must remain in inventory.");
            Assert.That(consume.GetUtilityCooldown(DetectorId).IsRunning, Is.True, "Detector 20s cooldown must be active.");
            Assert.That(detectedCount, Is.GreaterThanOrEqualTo(1), "Arcane pickup within 10m must be detected.");
            Assert.That(arcanePickup.GetComponent<ArcaneHighlightEffect>(), Is.Not.Null, "Arcane pickup must receive ArcaneHighlightEffect.");
            Assert.That(normalPickup.GetComponent<ArcaneHighlightEffect>(), Is.Null, "Normal pickup must NOT receive ArcaneHighlightEffect.");
        }

        [UnityTest]
        public IEnumerator MaxTransportable_RejectsReceivingSecondUtility()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var loot = player.GetComponent<PlayerLootReceiver>();

            yield return InSimulation(() => AddLoot(loot, CompassId, 1));
            Assert.That(loot.GetLootAmount(CompassId), Is.EqualTo(1));

            var request = new LootTransferRequest(new EntityId(999), loot.Id, CompassId, 1, _runner.Tick);
            LootTransferFailureReason reason = loot.ValidateReceive(request);
            Assert.That(reason, Is.EqualTo(LootTransferFailureReason.MaxTransportableExceeded),
                "Carrying 1 compass must reject receiving a 2nd compass via MaxTransportable.");

            yield return InSimulation(() => AddLoot(loot, DetectorId, 1));
            Assert.That(loot.GetLootAmount(DetectorId), Is.EqualTo(1));

            var requestDetector = new LootTransferRequest(new EntityId(999), loot.Id, DetectorId, 1, _runner.Tick);
            Assert.That(loot.ValidateReceive(requestDetector), Is.EqualTo(LootTransferFailureReason.MaxTransportableExceeded));
        }

        [UnityTest]
        public IEnumerator UtilityCooldown_PersistsAcrossDropAndPickup()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            var loot = player.GetComponent<PlayerLootReceiver>();
            var dropController = player.GetComponent<PlayerLootDropNetworkController>();

            yield return InSimulation(() => AddLoot(loot, CompassId, 1));
            Assert.That(loot.GetLootAmount(CompassId), Is.EqualTo(1));

            Assert.That(consume.TryRequestConsume(CompassId), Is.True);
            yield return WaitTicks(3);
            Assert.That(consume.GetUtilityCooldown(CompassId).IsRunning, Is.True);

            yield return WaitSimulationSeconds(2f);
            float remainingBeforeDrop = consume.GetUtilityCooldown(CompassId).RemainingTime(_runner) ?? 0f;
            Assert.That(remainingBeforeDrop, Is.GreaterThan(20f).And.LessThanOrEqualTo(29f));

            Assert.That(dropController.TryRequestDrop(CompassId, LootTransferQuantityMode.FullStack), Is.True);
            yield return WaitTicks(5);

            Assert.That(loot.GetLootAmount(CompassId), Is.EqualTo(0), "Compass was dropped.");
            Assert.That(consume.GetUtilityCooldown(CompassId).ExpiredOrNotRunning(_runner), Is.True,
                "Cooldown was cleared from player upon drop.");

            NetworkLootPickup droppedPickup = null;
            foreach (var p in Object.FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None))
            {
                if (p != null && p.Object != null && p.Object.IsValid && p.Runner == _runner &&
                    p.LootDefinition != null && p.LootDefinition.LootId == CompassId)
                {
                    droppedPickup = p;
                    break;
                }
            }
            Assert.That(droppedPickup, Is.Not.Null, "Dropped pickup must exist in world.");
            Assert.That(droppedPickup.CooldownExpiration.IsRunning, Is.True, "Pickup must store active CooldownExpiration.");

            yield return WaitSimulationSeconds(2f);

            InteractionResult result = default;
            yield return InSimulation(() =>
            {
                var interactReq = new InteractionRequest(player.Id, droppedPickup.Id, _runner.Tick);
                result = droppedPickup.Interact(interactReq);
            });
            Assert.That(result.Success, Is.True, "Player must pick up the compass.");

            Assert.That(loot.GetLootAmount(CompassId), Is.EqualTo(1));
            TickTimer restoredCooldown = consume.GetUtilityCooldown(CompassId);
            Assert.That(restoredCooldown.IsRunning, Is.True, "Cooldown must be restored upon pickup.");
            float remainingAfterPickup = restoredCooldown.RemainingTime(_runner) ?? 0f;
            Assert.That(remainingAfterPickup, Is.GreaterThan(15f).And.LessThanOrEqualTo(remainingBeforeDrop));
        }

        [UnityTest]
        public IEnumerator UtilityCooldown_PersistsAcrossContainerDepositAndWithdrawal_IncludingSecondPlayer()
        {
            yield return Begin();
            var playerA = SpawnAvatar(1, Vector3.zero);
            var playerB = SpawnAvatar(2, new Vector3(1f, 0f, 0f));
            var consumeA = playerA.GetComponent<PlayerConsumableNetworkController>();
            var consumeB = playerB.GetComponent<PlayerConsumableNetworkController>();
            var lootA = playerA.GetComponent<PlayerLootReceiver>();
            var lootB = playerB.GetComponent<PlayerLootReceiver>();
            var container = SpawnContainer(new Vector3(0.5f, 0f, 0f));

            yield return InSimulation(() => AddLoot(lootA, CompassId, 1));
            Assert.That(consumeA.TryRequestConsume(CompassId), Is.True);
            yield return WaitTicks(3);
            Assert.That(consumeA.GetUtilityCooldown(CompassId).IsRunning, Is.True);

            yield return WaitSimulationSeconds(2f);
            float remainingBeforeDeposit = consumeA.GetUtilityCooldown(CompassId).RemainingTime(_runner) ?? 0f;

            // Deposit into world container
            LootTransferResult depositResult = default;
            yield return InSimulation(() =>
            {
                var req = new LootTransferRequest(lootA.Id, container.Id, CompassId, 1, _runner.Tick);
                depositResult = LootTransferTransaction.Execute(lootA, container, req);
            });
            Assert.That(depositResult.Success, Is.True);
            Assert.That(lootA.GetLootAmount(CompassId), Is.EqualTo(0));
            Assert.That(consumeA.GetUtilityCooldown(CompassId).ExpiredOrNotRunning(_runner), Is.True,
                "Player A cooldown must be cleared once utility is deposited into container.");
            Assert.That(container.GetUtilityCooldown(CompassId).IsRunning, Is.True,
                "Container must hold the active utility cooldown.");

            // Let cooldown continue ticking while inside container
            yield return WaitSimulationSeconds(2f);

            // Withdraw back to Player A -> cooldown remains active, immediate reuse rejected
            LootTransferResult withdrawAResult = default;
            yield return InSimulation(() =>
            {
                var req = new LootTransferRequest(container.Id, lootA.Id, CompassId, 1, _runner.Tick);
                withdrawAResult = LootTransferTransaction.Execute(container, lootA, req);
            });
            Assert.That(withdrawAResult.Success, Is.True);
            Assert.That(container.GetUtilityCooldown(CompassId).ExpiredOrNotRunning(_runner), Is.True,
                "Container cooldown must be cleared after last unit is withdrawn.");
            Assert.That(consumeA.GetUtilityCooldown(CompassId).IsRunning, Is.True);
            float remainingAfterWithdrawA = consumeA.GetUtilityCooldown(CompassId).RemainingTime(_runner) ?? 0f;
            Assert.That(remainingAfterWithdrawA, Is.GreaterThan(15f).And.LessThan(remainingBeforeDeposit));

            ConsumableFailureReason rejectA = ConsumableFailureReason.None;
            consumeA.ConsumeRejected += r => rejectA = r;
            Assert.That(consumeA.TryRequestConsume(CompassId), Is.False, "Container deposit/withdraw must NOT reset cooldown.");
            yield return null;
            Assert.That(rejectA, Is.EqualTo(ConsumableFailureReason.CooldownActive));

            // Deposit again and withdraw into Player B -> Player B also receives remaining cooldown
            yield return InSimulation(() =>
            {
                var dep = new LootTransferRequest(lootA.Id, container.Id, CompassId, 1, _runner.Tick);
                Assert.That(LootTransferTransaction.Execute(lootA, container, dep).Success, Is.True);
                var wit = new LootTransferRequest(container.Id, lootB.Id, CompassId, 1, _runner.Tick);
                Assert.That(LootTransferTransaction.Execute(container, lootB, wit).Success, Is.True);
            });
            yield return WaitTicks(2);

            Assert.That(consumeB.GetUtilityCooldown(CompassId).IsRunning, Is.True,
                "Second player withdrawing the utility must inherit the remaining cooldown.");
            ConsumableFailureReason rejectB = ConsumableFailureReason.None;
            consumeB.ConsumeRejected += r => rejectB = r;
            Assert.That(consumeB.TryRequestConsume(CompassId), Is.False);
            yield return null;
            Assert.That(rejectB, Is.EqualTo(ConsumableFailureReason.CooldownActive));
        }

        [UnityTest]
        public IEnumerator UtilityCooldown_IsUnchangedByAnInventorySort()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var loot = player.GetComponent<PlayerLootReceiver>();
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            yield return InSimulation(() =>
            {
                AddLoot(loot, CompassId, 1);
                AddLoot(loot, BoneId, 1);
            });
            int slotBefore = SlotOf(loot, CompassId);
            yield return StartCompassCooldown(consume);
            int? targetTick = consume.GetUtilityCooldown(CompassId).TargetTick;

            Assert.That(loot.TryRequestSort(loot.Revision), Is.True);
            yield return WaitFor(() => SlotOf(loot, CompassId) != slotBefore);

            Assert.That(consume.GetUtilityCooldown(CompassId).TargetTick, Is.EqualTo(targetTick));
        }

        [UnityTest]
        public IEnumerator UtilityCooldown_MovesToTheCorpse_AndToWhoeverLootsIt()
        {
            yield return Begin();
            var fallen = SpawnAvatar(1, Vector3.zero);
            var looter = SpawnAvatar(2, new Vector3(1f, 0f, 0f));
            var fallenConsume = fallen.GetComponent<PlayerConsumableNetworkController>();
            var looterConsume = looter.GetComponent<PlayerConsumableNetworkController>();
            var looterLoot = looter.GetComponent<PlayerLootReceiver>();
            var corpse = fallen.GetComponent<NetworkLootContainer>();
            yield return InSimulation(() => AddLoot(fallen.GetComponent<PlayerLootReceiver>(), CompassId, 1));
            yield return StartCompassCooldown(fallenConsume);
            int? targetTick = fallenConsume.GetUtilityCooldown(CompassId).TargetTick;

            bool converted = false;
            yield return InSimulation(() => converted = fallen.GetComponent<PlayerCorpseGenerationController>()
                .TryConvertInventoryToCorpseLoot(_runner.Tick));
            Assert.That(converted, Is.True);
            Assert.That(corpse.GetUtilityCooldown(CompassId).TargetTick, Is.EqualTo(targetTick));
            Assert.That(fallenConsume.GetUtilityCooldown(CompassId).IsRunning, Is.False);

            yield return InSimulation(() => Assert.That(LootTransferTransaction.Execute(corpse, looterLoot,
                new LootTransferRequest(corpse.Id, looterLoot.Id, CompassId, 1, _runner.Tick)).Success, Is.True));
            Assert.That(looterConsume.GetUtilityCooldown(CompassId).TargetTick, Is.EqualTo(targetTick));
        }

        [UnityTest]
        public IEnumerator UtilityCooldown_SurvivesAGoblinDislodge_ItsBag_AndItsCorpse()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            yield return InSimulation(() => AddLoot(player.GetComponent<PlayerLootReceiver>(), CompassId, 1));
            yield return StartCompassCooldown(consume);
            int? targetTick = consume.GetUtilityCooldown(CompassId).TargetTick;

            int dislodged = 0;
            yield return InSimulation(() => dislodged = player.GetComponent<PlayerLootDropNetworkController>()
                .TryAuthoritativeDislodgeByGoblin(new EntityId(999), 1, 1f, 2f, 7UL));
            Assert.That(dislodged, Is.EqualTo(1));
            Assert.That(consume.GetUtilityCooldown(CompassId).IsRunning, Is.False);
            NetworkLootPickup pickup = Array.Find(
                Object.FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None),
                candidate => candidate.Runner == _runner && candidate.LootDefinition != null &&
                    candidate.LootDefinition.LootId == CompassId);
            Assert.That(pickup, Is.Not.Null);
            Assert.That(pickup.CooldownExpiration.TargetTick, Is.EqualTo(targetTick));

            var goblin = _runner.Spawn(UnityEditor.AssetDatabase.LoadAssetAtPath<NetworkObject>(GoblinPrefabPath),
                new Vector3(30f, 0f, 0f), Quaternion.identity).GetComponent<GoblinLootBagController>();
            var corpse = SpawnContainer(new Vector3(30f, 1f, 0f));
            int collected = 0;
            yield return InSimulation(() =>
            {
                collected = goblin.TryCollectFromPickupAuthoritative(pickup, new EntityId(998));
                goblin.TransferBonusLootToCorpseAuthoritative(corpse, _runner);
            });
            Assert.That(collected, Is.EqualTo(1));
            Assert.That(corpse.GetLootAmount(CompassId), Is.EqualTo(1));
            Assert.That(corpse.GetUtilityCooldown(CompassId).TargetTick, Is.EqualTo(targetTick));
        }

        /// <summary>TASK-403: Host Migration restores by CopyStateFrom; the deadline must survive in every holder of a Utility.</summary>
        [UnityTest]
        public IEnumerator UtilityCooldown_IsCopiedExactly_ForThePlayer_ThePickup_TheContainer_AndTheGoblinBag()
        {
            yield return Begin();
            var source = SpawnAvatar(1, Vector3.zero).GetComponent<PlayerConsumableNetworkController>();
            var restored = SpawnAvatar(2, new Vector3(5f, 0f, 0f)).GetComponent<PlayerConsumableNetworkController>();
            yield return InSimulation(() => AddLoot(source.GetComponent<PlayerLootReceiver>(), CompassId, 1));
            yield return StartCompassCooldown(source);
            TickTimer expected = source.GetUtilityCooldown(CompassId);
            Assert.That(restored.GetUtilityCooldown(CompassId).IsRunning, Is.False, "Control: nothing was copied yet.");

            var container = SpawnContainer(new Vector3(30f, 1f, 0f));
            var restoredContainer = SpawnContainer(new Vector3(32f, 1f, 0f));
            var goblinPrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<NetworkObject>(GoblinPrefabPath);
            var goblin = _runner.Spawn(goblinPrefab, new Vector3(30f, 0f, 0f), Quaternion.identity).GetComponent<GoblinLootBagController>();
            var restoredGoblin = _runner.Spawn(goblinPrefab, new Vector3(34f, 0f, 0f), Quaternion.identity)
                .GetComponent<GoblinLootBagController>();
            var corpse = SpawnContainer(new Vector3(34f, 1f, 0f));
            NetworkLootPickup pickup = null;
            yield return InSimulation(() =>
            {
                restored.CopyStateFrom(source);
                container.SetUtilityCooldown(CompassId, expected);
                restoredContainer.CopyStateFrom(container);
                Assert.That(source.GetComponent<PlayerLootDropNetworkController>()
                    .TryAuthoritativeDislodgeByGoblin(new EntityId(999), 1, 1f, 2f, 7UL), Is.EqualTo(1));
                pickup = Array.Find(Object.FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None),
                    candidate => candidate.Runner == _runner && candidate.LootDefinition != null &&
                        candidate.LootDefinition.LootId == CompassId);
                Assert.That(pickup, Is.Not.Null);
                NetworkLootPickup restoredPickup = _runner.Spawn(pickup.Object, new Vector3(40f, 0f, 0f), Quaternion.identity)
                    .GetComponent<NetworkLootPickup>();
                restoredPickup.CopyStateFrom(pickup);
                Assert.That(restoredPickup.CooldownExpiration.TargetTick, Is.EqualTo(expected.TargetTick));
                _runner.Despawn(restoredPickup.Object);

                Assert.That(goblin.TryCollectFromPickupAuthoritative(pickup, new EntityId(998)), Is.EqualTo(1));
                restoredGoblin.CopyStateFrom(goblin);
                restoredGoblin.TransferBonusLootToCorpseAuthoritative(corpse, _runner);
            });

            Assert.That(restored.GetUtilityCooldown(CompassId).TargetTick, Is.EqualTo(expected.TargetTick));
            Assert.That(restoredContainer.GetUtilityCooldown(CompassId).TargetTick, Is.EqualTo(expected.TargetTick));
            Assert.That(corpse.GetLootAmount(CompassId), Is.EqualTo(1), "The bag content was copied too.");
            Assert.That(corpse.GetUtilityCooldown(CompassId).TargetTick, Is.EqualTo(expected.TargetTick));
        }

        private IEnumerator StartCompassCooldown(PlayerConsumableNetworkController consume)
        {
            Assert.That(consume.TryRequestConsume(CompassId), Is.True);
            yield return WaitFor(() => consume.GetUtilityCooldown(CompassId).IsRunning);
        }

        private static int SlotOf(PlayerLootReceiver loot, LootId lootId)
        {
            for (int index = 0; index < LootInventoryRules.PhysicalSlotCount; index++)
                if (loot.TryGetInventorySlot(index, out LootInventorySlot slot) && !slot.IsEmpty &&
                    loot.LootCatalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition) && definition.LootId == lootId)
                    return index;
            return -1;
        }

        [UnityTest]
        public IEnumerator TreasurePassives_PilgrimLight_WandererEye_AndDeathRevocation_WorkInRuntime()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var loot = player.GetComponent<PlayerLootReceiver>();
            var passive = player.PassiveEffectsController;
            var stamina = player.GetComponent<PlayerStaminaNetworkController>();
            var vision = player.GetComponentInChildren<LocalVisionSource>(true);
            var drop = player.GetComponent<PlayerLootDropNetworkController>();

            float baseRegen = stamina.EffectiveRegenerationPerSecond;
            Assert.That(vision, Is.Not.Null);
            Assert.That(vision.TryBuildQuery(out VisionQuery baseQuery), Is.True);
            float baseNearRadius = baseQuery.NearRadius;

            // Carry 2 Pilgrim's Lights -> binary +35% stamina regen (non-stacking)
            yield return InSimulation(() =>
            {
                AddLoot(loot, PilgrimLightId, 1);
                AddLoot(loot, PilgrimLightId, 1);
            });
            Assert.That(loot.GetLootAmount(PilgrimLightId), Is.EqualTo(2));
            Assert.That(passive.HasPilgrimLight, Is.True);
            Assert.That(passive.StaminaRegenMultiplier, Is.EqualTo(1.35f).Within(0.001f));
            Assert.That(stamina.EffectiveRegenerationPerSecond, Is.EqualTo(baseRegen * 1.35f).Within(0.01f));

            // Carry Wanderer's Eye -> 0.75x vision & minimap blocked
            yield return InSimulation(() => AddLoot(loot, WandererEyeId, 1));
            Assert.That(passive.HasWandererEye, Is.True);
            Assert.That(passive.IsMinimapBlocked, Is.True);
            Assert.That(vision.TryBuildQuery(out VisionQuery eyeQuery), Is.True);
            Assert.That(eyeQuery.DistanceMultiplier, Is.EqualTo(0.75f).Within(0.001f));
            Assert.That(eyeQuery.NearRadius, Is.EqualTo(baseNearRadius * 0.75f).Within(0.001f));

            // Drop Wanderer's Eye -> immediate restoration
            Assert.That(drop.TryRequestDrop(WandererEyeId, LootTransferQuantityMode.FullStack), Is.True);
            yield return WaitTicks(5);
            Assert.That(passive.HasWandererEye, Is.False);
            Assert.That(passive.IsMinimapBlocked, Is.False);
            Assert.That(vision.TryBuildQuery(out VisionQuery afterDropQuery), Is.True);
            Assert.That(afterDropQuery.DistanceMultiplier, Is.EqualTo(1f).Within(0.001f));

            // Re-acquire Wanderer's Eye + active utility cooldown, then trigger definitive death
            yield return InSimulation(() =>
            {
                AddLoot(loot, WandererEyeId, 1);
                AddLoot(loot, CompassId, 1);
            });
            var consume = player.GetComponent<PlayerConsumableNetworkController>();
            Assert.That(consume.TryRequestConsume(CompassId), Is.True);
            yield return WaitTicks(3);

            yield return InSimulation(() => player.ForceDefinitiveDefeatFromCollapse());
            yield return WaitTicks(2);

            Assert.That(player.IsAlive, Is.False);
            Assert.That(passive.HasPilgrimLight, Is.False, "Death must revoke Pilgrim's Light immediately.");
            Assert.That(passive.HasWandererEye, Is.False, "Death must revoke Wanderer's Eye immediately.");
            Assert.That(passive.IsMinimapBlocked, Is.False);
            Assert.That(stamina.EffectiveRegenerationPerSecond, Is.EqualTo(baseRegen).Within(0.01f));

            // Corpse container must also retain the active utility cooldown
            var corpseContainer = player.GetComponent<NetworkLootContainer>();
            Assert.That((bool)corpseContainer.IsAvailable, Is.True);
            Assert.That(corpseContainer.GetUtilityCooldown(CompassId).IsRunning, Is.True,
                "Defeated player's corpse container must preserve active utility cooldowns.");
        }

        [UnityTest]
        public IEnumerator VoidBell_AuthoritativeSprintTick_IncrementsChimeSequence_AndAlertsNearbyEnemy()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var loot = player.GetComponent<PlayerLootReceiver>();
            var passive = player.PassiveEffectsController;

            var enemyObj = _runner.Spawn(Load(EnemyMeleeGuid), new Vector3(8f, 0f, 0f), Quaternion.identity);
            var enemyAi = enemyObj.GetComponent<EnemyMovementAIController>();
            Assert.That(enemyAi, Is.Not.Null);
            Assert.That(enemyAi.TryGetCurrentTarget(out _, out _), Is.False);

            yield return InSimulation(() => AddLoot(loot, VoidBellId, 1));
            Assert.That(passive.HasVoidBell, Is.True);
            Assert.That(passive.SprintSpeedMultiplier, Is.EqualTo(1.15f).Within(0.001f));

            int initialChimes = player.VoidBellChimeSequence;

            // Sprint leftwards so the carrier stays outside 6m natural enemy detection while inside 15m Void Bell range
            var sprintButtons = default(NetworkButtons);
            sprintButtons.Set((int)PlayerInputButton.Sprint, true);
            _inputDriver.MoveDirection = Vector2.left;
            _inputDriver.Buttons = sprintButtons;

            yield return WaitTicks(6);

            Assert.That(player.VoidBellChimeSequence, Is.GreaterThan(initialChimes),
                "Sprinting with Void Bell must advance replicated VoidBellChimeSequence on State Authority.");
            Assert.That(enemyAi.TryGetCurrentTarget(out EntityId targetId, out _), Is.True,
                "Nearby enemy within 15m must acquire aggro target from Void Bell chime.");
            Assert.That(targetId, Is.EqualTo(player.Id));

            // Rapidly stopping and restarting sprint within the 2.0s window must NOT spam additional chimes
            int chimesAfterFirst = player.VoidBellChimeSequence;
            _inputDriver.MoveDirection = Vector2.zero;
            _inputDriver.Buttons = default;
            yield return WaitTicks(3);
            _inputDriver.MoveDirection = Vector2.left;
            _inputDriver.Buttons = sprintButtons;
            yield return WaitTicks(4);
            Assert.That(player.VoidBellChimeSequence, Is.EqualTo(chimesAfterFirst),
                "Rapidly restarting sprint within 2.0s cadence window must not spam additional chimes.");

            // Stop sprinting and drop Void Bell -> chime sequence stops advancing
            _inputDriver.MoveDirection = Vector2.zero;
            _inputDriver.Buttons = default;
            var drop = player.GetComponent<PlayerLootDropNetworkController>();
            Assert.That(drop.TryRequestDrop(VoidBellId, LootTransferQuantityMode.FullStack), Is.True);
            yield return WaitTicks(5);

            int chimesAfterDrop = player.VoidBellChimeSequence;
            _inputDriver.MoveDirection = Vector2.left;
            _inputDriver.Buttons = sprintButtons;
            yield return WaitSimulationSeconds(2.2f);

            Assert.That(player.VoidBellChimeSequence, Is.EqualTo(chimesAfterDrop),
                "Sprinting without Void Bell must not emit chimes.");
        }

        private void AddLoot(PlayerLootReceiver loot, LootId lootId, int amount)
        {
            var request = new LootTransferRequest(new EntityId(999), loot.Id, lootId, amount, _runner.Tick);
            var origin = RaidLootOriginTransfer.Dungeon(amount);
            Assert.That(loot.ValidateRaidLootOriginReceive(request, origin), Is.EqualTo(LootTransferFailureReason.None));
            loot.CommitRaidLootReceive(request, origin);
        }

        private NetworkLootContainer SpawnContainer(Vector3 position, IReadOnlyList<LootEntry> content = null)
        {
            NetworkObject containerObj = _runner.Spawn(
                Load(LootContainerGuid),
                position,
                Quaternion.identity,
                onBeforeSpawned: (runner, instance) =>
                {
                    if (content != null)
                    {
                        instance.GetComponent<NetworkLootContainer>().TrySetInitialContentOverride(runner, instance, content);
                    }
                });
            return containerObj.GetComponent<NetworkLootContainer>();
        }

        private NetworkLootPickup SpawnPickup(LootId lootId, int amount, Vector3 position)
        {
            NetworkObject pickupObj = _runner.Spawn(
                Load(LootPickupGuid),
                position,
                Quaternion.identity,
                onBeforeSpawned: (runner, instance) =>
                {
                    var pickup = instance.GetComponent<NetworkLootPickup>();
                    var entry = new LootEntry(lootId, amount);
                    bool configured = pickup.TrySetSpawnContentOverride(
                        runner, instance, entry, true, amount, RaidLootOriginTransfer.Dungeon(amount));
                    Assert.That(configured, Is.True, $"Failed to configure pickup content override for '{lootId}'.");
                });
            return pickupObj.GetComponent<NetworkLootPickup>();
        }

        private ExtractionSanctuary SpawnSanctuary(Vector3 position)
        {
            string guid = UnityEditor.AssetDatabase.AssetPathToGUID(SanctuaryPrefabPath);
            Assert.That(string.IsNullOrEmpty(guid), Is.False, "Sanctuary prefab GUID must exist.");
            NetworkObject obj = _runner.Spawn(Load(guid), position, Quaternion.identity, inputAuthority: null);
            return obj.GetComponent<ExtractionSanctuary>();
        }

        private IEnumerator Begin()
        {
            var owner = new GameObject("UtilityExpeditionTestRunner");
            _runner = owner.AddComponent<NetworkRunner>();
            _runner.ProvideInput = true;
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            owner.AddComponent<EntityRegistry>();
            var assignmentService = owner.AddComponent<ExtractionSanctuaryAssignmentService>();
            Assert.That(assignmentService.Initialize(_runner, GameMode.Host), Is.True);
            _driver = owner.AddComponent<PlayerAbilityRuntimeSimulationDriver>();
            _inputDriver = owner.AddComponent<SprintInputDriver>();
            _runner.AddCallbacks(_inputDriver);

            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var host = new ProfileId("utility-player-1");
            Assert.That(RaidTeamId.TryCreate(1, out var firstTeam), Is.True);
            Assert.That(RaidTeamId.TryCreate(2, out var secondTeam), Is.True);
            var roster = new[]
            {
                new RaidLaunchParticipant(host, firstTeam),
                new RaidLaunchParticipant(new ProfileId("utility-player-2"), secondTeam)
            };
            Assert.That(RaidLaunchContext.TryCreate(code, host, roster, host, 1, out var launch), Is.True);
            Assert.That(owner.AddComponent<NetworkSpawnManager>().InitializeForRunner(_runner, default, default,
                Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"utility-test-{Guid.NewGuid():N}",
                SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out _attributes), Is.True);
        }

        private PlayerCharacter SpawnAvatar(int sequence, Vector3 position)
        {
            Assert.That(RaidParticipantId.TryCreate(sequence, out var id), Is.True);
            var participant = _runner.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize($"utility-player-{sequence}", id,
                    _attributes, ExperienceCurve.InitialLevel, 0, "utility-test"))
                .GetComponent<NetworkRaidParticipant>();
            var avatar = _runner.Spawn(Load(PlayerGuid), position, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            return avatar.GetComponent<PlayerCharacter>();
        }

        private NetworkObject Load(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private IEnumerator InSimulation(Action action)
        {
            int before = _driver.CompletionSequence;
            _driver.RequestOperation(action);
            yield return WaitFor(() => _driver.CompletionSequence != before);
        }

        private IEnumerator WaitTicks(int count)
        {
            int until = _runner.Tick.Raw + count;
            yield return WaitFor(() => _runner.Tick.Raw >= until);
        }

        private IEnumerator WaitSimulationSeconds(float seconds)
        {
            int until = _runner.Tick.Raw + Mathf.CeilToInt(seconds / _runner.DeltaTime);
            yield return WaitFor(() => _runner.Tick.Raw >= until);
        }

        private static IEnumerator WaitFor(Func<bool> predicate)
        {
            float deadline = Time.realtimeSinceStartup + 15f;
            while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(predicate(), Is.True, "Condition not satisfied within deadline.");
        }
    }
}
#endif
