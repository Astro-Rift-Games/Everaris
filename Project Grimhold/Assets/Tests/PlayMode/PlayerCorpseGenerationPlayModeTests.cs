#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Loot
{
    public sealed class PlayerCorpseGenerationPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private NetworkRunner _runner;
        private NetworkObject _playerPrefab;
        private PlayerCorpseGenerationSimulationDriver _driver;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            yield return ShutdownRunner(_runner);
        }

        [UnityTest]
        public IEnumerator EmptyInventory_MakesTheCoLocatedContainerAvailableWithoutSpawningAnotherObject()
        {
            yield return StartRunnerAndLoadPlayer();
            NetworkObject playerObject = _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, playerObject);
            PlayerCharacter player = playerObject.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = playerObject.GetComponent<PlayerLootReceiver>();
            NetworkLootContainer container = playerObject.GetComponent<NetworkLootContainer>();
            NetworkLootContainerInteractable interactable =
                playerObject.GetComponent<NetworkLootContainerInteractable>();

            AssertAliveContainerState(playerObject, player, receiver, container, interactable);

            _driver.Target = player;
            _driver.Receiver = receiver;
            _driver.SetEntries(Array.Empty<LootEntry>());
            _driver.IsRequested = true;
            yield return WaitForDefeat(player);

            Assert.That(container.Object, Is.SameAs(playerObject));
            Assert.That((bool)container.IsAvailable, Is.True);
            Assert.That(container.IsEmpty, Is.True);
            Assert.That(interactable.Id, Is.EqualTo(player.Id));
            Assert.That(interactable.CanInteract(new InteractionRequest(
                new EntityId(int.MaxValue),
                player.Id,
                _runner.Tick)), Is.True);
            Assert.That(UnityEngine.Object.FindObjectsByType<NetworkObject>(FindObjectsInactive.Exclude), Has.Length.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator TrainingWeapon_IsClearedFromThePlayerButNeverLoadedIntoTheCorpse()
        {
            yield return StartRunnerAndLoadPlayer();
            NetworkObject playerObject = _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, playerObject);
            PlayerCharacter player = playerObject.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = playerObject.GetComponent<PlayerLootReceiver>();
            NetworkLootContainer container = playerObject.GetComponent<NetworkLootContainer>();
            var bones = new LootEntry(new LootId("RES_WITHERED_BONE"), 2);

            _driver.Target = player;
            _driver.Receiver = receiver;
            _driver.SetEntries(new[] { new LootEntry(new LootId("training_dagger"), 1, isEquipmentUnit: true), bones });
            _driver.IsRequested = true;
            yield return WaitForDefeat(player);

            Assert.That((bool)container.IsAvailable, Is.True);
            Assert.That(container.GetLootAmount(new LootId("training_dagger")), Is.Zero);
            Assert.That(container.TryGetLootContent(out IReadOnlyList<LootEntry> content), Is.True);
            Assert.That(content, Is.EquivalentTo(new[] { bones }));
            Assert.That(receiver.TryGetLootContent(out IReadOnlyList<LootEntry> inventory), Is.True);
            Assert.That(inventory, Is.Empty);
        }

        [UnityTest]
        public IEnumerator TrainingWeapon_IsNeverListedInTheLostResultsLootOfTheDefeatedParticipant()
        {
            yield return StartRunnerAndLoadPlayer();
            NetworkObject playerObject = _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, playerObject);
            PlayerCharacter player = playerObject.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = playerObject.GetComponent<PlayerLootReceiver>();
            NetworkRaidParticipant participant = SpawnLinkedParticipant(playerObject);
            var bones = new LootEntry(new LootId("RES_WITHERED_BONE"), 2);
            var trainingDagger = new LootId("training_dagger");

            _driver.Target = player;
            _driver.Receiver = receiver;
            _driver.SetEntries(new[] { new LootEntry(trainingDagger, 1, isEquipmentUnit: true), bones });
            _driver.IsRequested = true;
            yield return WaitForDefeat(player);

            Assert.That(participant.ResultsLootKind, Is.EqualTo(RaidResultsLootKind.Lost));
            Assert.That(participant.TryGetResultsLoot(receiver.LootCatalog, out RaidResultsLootSummary lost), Is.True);
            Assert.That(lost.Kind, Is.EqualTo(RaidResultsLootKind.Lost));
            Assert.That(lost.Entries, Is.EqualTo(new[] { new RaidResultsLootEntry(bones.LootId, bones.Amount) }));
        }

        private NetworkRaidParticipant SpawnLinkedParticipant(NetworkObject avatar)
        {
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(ParticipantPrefabGuid));
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId participantId), Is.True);
            NetworkObject participantObject = _runner.Spawn(
                prefab,
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        "training-lost-results-profile",
                        participantId,
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel,
                        0,
                        "training-lost-results-generation"));
            NetworkRaidParticipant participant = participantObject.GetComponent<NetworkRaidParticipant>();
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            avatar.GetComponent<RaidAvatarParticipantLink>().SetRestoredParticipant(participantObject.Id);
            return participant;
        }

        [UnityTest]
        public IEnumerator MultipleStacks_AreLoadedThenThePlayerInventoryIsClearedOnce()
        {
            yield return StartRunnerAndLoadPlayer();
            NetworkObject playerObject = _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, playerObject);
            PlayerCharacter player = playerObject.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = playerObject.GetComponent<PlayerLootReceiver>();
            NetworkLootContainer container = playerObject.GetComponent<NetworkLootContainer>();
            NetworkLootContainerInteractable interactable =
                playerObject.GetComponent<NetworkLootContainerInteractable>();
            var entries = new[] { new LootEntry(new LootId("RES_WITHERED_BONE"), 2), new LootEntry(new LootId("coins"), 7) };

            AssertAliveContainerState(playerObject, player, receiver, container, interactable);
            Transform body = playerObject.transform.Find("VisualRoot/Body");
            Assert.That(body, Is.Not.Null);
            SpriteRenderer[] bodyRenderers = body.GetComponentsInChildren<SpriteRenderer>(true);
            Assert.That(bodyRenderers, Is.Not.Empty);
            // Empty equipment slots (e.g. ArmorVisual) are disabled while alive; defeat must not hide what was shown.
            SpriteRenderer[] visibleBodyRenderers = Array.FindAll(bodyRenderers, renderer => renderer.enabled);
            Assert.That(visibleBodyRenderers, Is.Not.Empty);

            _driver.Target = player;
            _driver.Receiver = receiver;
            _driver.SetEntries(entries);
            _driver.RepeatFatalDamage = true;
            _driver.IsRequested = true;
            yield return WaitForDefeat(player);
            yield return null;

            Assert.That(_driver.FirstResult.IsFatal, Is.True);
            Assert.That(_driver.SecondResult.IsFatal, Is.False);
            Assert.That((bool)container.IsAvailable, Is.True);
            Assert.That(container.TryGetLootContent(out IReadOnlyList<LootEntry> content), Is.True);
            Assert.That(content, Is.EquivalentTo(entries));
            Assert.That(receiver.TryGetLootContent(out IReadOnlyList<LootEntry> inventory), Is.True);
            Assert.That(inventory, Is.Empty);
            Assert.That(receiver.LootChangeSequence, Is.EqualTo(entries.Length + 1));
            Assert.That(player.Id, Is.EqualTo(receiver.Id));
            Assert.That(player.Id, Is.EqualTo(container.Id));
            Assert.That(player.Id, Is.EqualTo(interactable.Id));
            Assert.That(player.Object, Is.SameAs(playerObject));
            Assert.That(receiver.Object, Is.SameAs(playerObject));
            Assert.That(container.Object, Is.SameAs(playerObject));
            Assert.That(interactable.Object, Is.SameAs(playerObject));
            Assert.That(interactable.CanInteract(new InteractionRequest(
                new EntityId(int.MaxValue),
                player.Id,
                _runner.Tick)), Is.True);
            Assert.That(body.gameObject.activeSelf, Is.True);
            for (int index = 0; index < visibleBodyRenderers.Length; index++)
            {
                Assert.That(visibleBodyRenderers[index].enabled, Is.True, visibleBodyRenderers[index].name);
            }
        }

        [UnityTest]
        public IEnumerator ClearFailure_RollsBackTheUnavailableContainerAndPreservesInventory()
        {
            yield return StartRunnerAndLoadPlayer();
            NetworkObject playerObject = _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, playerObject);
            PlayerCharacter player = playerObject.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = playerObject.GetComponent<PlayerLootReceiver>();
            NetworkLootContainer container = playerObject.GetComponent<NetworkLootContainer>();
            PlayerCorpseGenerationController controller = playerObject.GetComponent<PlayerCorpseGenerationController>();
            var entries = new[] { new LootEntry(new LootId("RES_WITHERED_BONE"), 4) };

            controller.TestShouldClearPlayerInventory = () => false;
            _driver.Target = player;
            _driver.Receiver = receiver;
            _driver.SetEntries(entries);
            _driver.IsRequested = true;
            LogAssert.ignoreFailingMessages = true;
            yield return WaitForDefeat(player);
            yield return null;
            LogAssert.ignoreFailingMessages = false;

            Assert.That((bool)container.IsAvailable, Is.False);
            Assert.That(container.IsEmpty, Is.True);
            Assert.That(receiver.TryGetLootContent(out IReadOnlyList<LootEntry> inventory), Is.True);
            Assert.That(inventory, Is.EquivalentTo(entries));
        }

        [UnityTest]
        public IEnumerator PostClearFailure_PreservesCorpseLootAndEnablesContainer()
        {
            yield return StartRunnerAndLoadPlayer();
            NetworkObject playerObject = _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, playerObject);
            PlayerCharacter player = playerObject.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = playerObject.GetComponent<PlayerLootReceiver>();
            NetworkLootContainer container = playerObject.GetComponent<NetworkLootContainer>();
            PlayerCorpseGenerationController controller = playerObject.GetComponent<PlayerCorpseGenerationController>();
            var entries = new[] { new LootEntry(new LootId("RES_WITHERED_BONE"), 4) };

            controller.TestShouldFailPostClearVerification = () => true;
            _driver.Target = player;
            _driver.Receiver = receiver;
            _driver.SetEntries(entries);
            _driver.IsRequested = true;
            LogAssert.ignoreFailingMessages = true;
            yield return WaitForDefeat(player);
            yield return null;
            LogAssert.ignoreFailingMessages = false;

            Assert.That((bool)container.IsAvailable, Is.True);
            Assert.That(container.TryGetLootContent(out IReadOnlyList<LootEntry> corpseContent), Is.True);
            Assert.That(corpseContent, Is.EquivalentTo(entries));
            Assert.That(receiver.TryGetLootContent(out IReadOnlyList<LootEntry> inventory), Is.True);
            Assert.That(inventory, Is.Empty);
        }

        [UnityTest]
        public IEnumerator PostClearCooldownTransferException_PreservesCorpseLootAndEnablesContainer()
        {
            yield return StartRunnerAndLoadPlayer();
            NetworkObject playerObject = _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, playerObject);
            PlayerCharacter player = playerObject.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = playerObject.GetComponent<PlayerLootReceiver>();
            NetworkLootContainer container = playerObject.GetComponent<NetworkLootContainer>();
            PlayerCorpseGenerationController controller = playerObject.GetComponent<PlayerCorpseGenerationController>();
            var entries = new[] { new LootEntry(new LootId("RES_WITHERED_BONE"), 4) };

            controller.TestThrowDuringPostClearCooldownTransfer = () => throw new InvalidOperationException("Simulated cooldown transfer failure");
            _driver.Target = player;
            _driver.Receiver = receiver;
            _driver.SetEntries(entries);
            _driver.IsRequested = true;
            LogAssert.ignoreFailingMessages = true;
            yield return WaitForDefeat(player);
            yield return null;
            LogAssert.ignoreFailingMessages = false;

            Assert.That((bool)container.IsAvailable, Is.True);
            Assert.That(container.TryGetLootContent(out IReadOnlyList<LootEntry> corpseContent), Is.True);
            Assert.That(corpseContent, Is.EquivalentTo(entries));
            Assert.That(receiver.TryGetLootContent(out IReadOnlyList<LootEntry> inventory), Is.True);
            Assert.That(inventory, Is.Empty);
        }

        private IEnumerator StartRunnerAndLoadPlayer()
        {
            var runnerObject = new GameObject("PlayerCorpseLootTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerCorpseGenerationSimulationDriver>();
            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task36-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!startTask.IsCompleted)
            {
                yield return null;
            }

            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ShutdownReason.ToString());
            NetworkPrefabId playerId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PlayerPrefabGuid));
            _playerPrefab = _runner.Config.PrefabTable.Load(playerId, true);
        }

        private static IEnumerator WaitForDefeat(PlayerCharacter player)
        {
            int framesRemaining = 120;
            while (player.IsAlive && framesRemaining-- > 0)
            {
                yield return null;
            }

            Assert.That(player.IsAlive, Is.False);
        }

        private void AssertAliveContainerState(
            NetworkObject playerObject,
            PlayerCharacter player,
            PlayerLootReceiver receiver,
            NetworkLootContainer container,
            NetworkLootContainerInteractable interactable)
        {
            Assert.That(playerObject, Is.Not.Null);
            Assert.That(player, Is.Not.Null);
            Assert.That(receiver, Is.Not.Null);
            Assert.That(container, Is.Not.Null);
            Assert.That(interactable, Is.Not.Null);
            Assert.That((bool)container.IsInitialized, Is.True);
            Assert.That((bool)container.IsAvailable, Is.False);
            Assert.That(container.IsEmpty, Is.True);
            Assert.That(interactable.CanInteract(new InteractionRequest(
                new EntityId(int.MaxValue),
                player.Id,
                _runner.Tick)), Is.False);
        }

        private static IEnumerator ShutdownRunner(NetworkRunner runner)
        {
            if (runner != null && runner.IsRunning)
            {
                runner.Shutdown();
                while (runner.IsRunning)
                {
                    yield return null;
                }
            }

            if (runner != null)
            {
                UnityEngine.Object.DestroyImmediate(runner.gameObject);
            }
        }

    }
}
#endif
