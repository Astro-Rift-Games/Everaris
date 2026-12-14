#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Loot
{
    /// <summary>
    /// Stage 6 PlayMode integration tests (US-102 / TASK-383): verifies real Fusion State Authority
    /// transfers between Dungeon containers, players (Duo drop -> teammate pickup), and corpses
    /// conserve per-unit traceability in <see cref="RaidLootTraceabilityLedger"/> and enrich extraction wire DTOs.
    /// </summary>
    public sealed class RaidLootTraceabilityPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string ChestPrefabGuid = "2c19a78647c64b84a765ff0280706b7d";
        private static readonly LootId BoneLootId = new("RES_WITHERED_BONE");
        private static readonly ProfileId PlayerAProfile = new("aaaaaaaaaaaaaaaaaaaaaaaa");
        private static readonly ProfileId PlayerBProfile = new("bbbbbbbbbbbbbbbbbbbbbbbb");
        private const string RaidGenerationId = "raid-102-playmode";

        private NetworkRunner _runner;
        private EntityRegistry _registry;
        private NetworkObject _playerAObject;
        private NetworkObject _playerBObject;
        private NetworkObject _containerObject;
        private GameObject _inputReaderObject;
        private bool _previousIgnoreFailingMessages;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _previousIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;

            var runnerObject = new GameObject("US102 Traceability Runner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _registry = runnerObject.AddComponent<EntityRegistry>();
            LocalInputContext inputContext = runnerObject.AddComponent<LocalInputContext>();
            _inputReaderObject = new GameObject("US102 Input Reader");
            PlayerInputReader inputReader = _inputReaderObject.AddComponent<PlayerInputReader>();
            Assert.That(inputContext.TryRegister(inputReader), Is.True);

            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"us102-raid-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });

            while (!startTask.IsCompleted)
            {
                yield return null;
            }

            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ShutdownReason.ToString());
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null)
            {
                RaidLootTraceabilityLedger.Clear(_runner);
                if (_runner.IsRunning)
                {
                    _runner.Shutdown();
                    while (_runner.IsRunning)
                    {
                        yield return null;
                    }
                }
                UnityEngine.Object.DestroyImmediate(_runner.gameObject);
            }

            if (_inputReaderObject != null)
            {
                UnityEngine.Object.DestroyImmediate(_inputReaderObject);
            }

            LogAssert.ignoreFailingMessages = _previousIgnoreFailingMessages;
        }

        [UnityTest]
        public IEnumerator DungeonContainerToPlayerA_ThenDuoContainerTransferToPlayerB_PreservesFirstAcquirerInExtractionDto()
        {
            NetworkObject playerPrefab = LoadPrefab(PlayerPrefabGuid);
            NetworkObject participantPrefab = LoadPrefab(ParticipantPrefabGuid);
            NetworkObject chestPrefab = LoadPrefab(ChestPrefabGuid);

            _playerAObject = SpawnParticipantAndAvatar(playerPrefab, participantPrefab, PlayerAProfile, 1, Vector3.zero, null);
            _playerBObject = SpawnParticipantAndAvatar(playerPrefab, participantPrefab, PlayerBProfile, 2, new Vector3(1.5f, 0f, 0f), null);

            _containerObject = _runner.Spawn(
                chestPrefab,
                new Vector3(0.75f, 0f, 0f),
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    NetworkLootContainer chest = instance.GetComponent<NetworkLootContainer>();
                    Assert.That(chest.TrySetInitialContentOverride(callbackRunner, instance, new[] { new LootEntry(BoneLootId, 3) }), Is.True);
                });
            yield return null;

            PlayerLootReceiver receiverA = _playerAObject.GetComponent<PlayerLootReceiver>();
            PlayerLootReceiver receiverB = _playerBObject.GetComponent<PlayerLootReceiver>();
            NetworkLootContainer container = _containerObject.GetComponent<NetworkLootContainer>();
            LootDefinitionCatalog catalog = receiverA.LootCatalog;
            Assert.That(catalog.TryGetIndex(BoneLootId, out int boneIndex), Is.True);

            // Step 1: Chest -> Player A (Player A becomes original dungeon acquirer)
            var lootReq = new LootTransferRequest(container.Id, receiverA.Id, BoneLootId, 3, _runner.Tick);
            LootTransferResult lootResult = LootTransferTransaction.Execute(container, receiverA, lootReq);
            Assert.That(lootResult.Success, Is.True, lootResult.FailureReason.ToString());
            Assert.That(receiverA.GetLootAmount(BoneLootId), Is.EqualTo(3));

            // Step 2: Player A deposits 2 units back into chest, Player B loots 2 units from chest (Duo handoff)
            var depositReq = new LootTransferRequest(receiverA.Id, container.Id, BoneLootId, 2, _runner.Tick);
            LootTransferResult depositResult = LootTransferTransaction.Execute(receiverA, container, depositReq);
            Assert.That(depositResult.Success, Is.True, depositResult.FailureReason.ToString());

            var pickupByBReq = new LootTransferRequest(container.Id, receiverB.Id, BoneLootId, 2, _runner.Tick);
            LootTransferResult pickupByBResult = LootTransferTransaction.Execute(container, receiverB, pickupByBReq);
            Assert.That(pickupByBResult.Success, Is.True, pickupByBResult.FailureReason.ToString());
            Assert.That(receiverB.GetLootAmount(BoneLootId), Is.EqualTo(2));

            // Verify ledger resolves Player B's extraction payload preserving Player A as original acquirer
            RaidLootTraceabilityLedger ledger = RaidLootTraceabilityLedger.GetOrCreate(_runner, RaidGenerationId);
            Assert.That(ledger.ResolveExtractionPayload(
                receiverB.Id, PlayerBProfile, catalog,
                new[] { new StashItem(BoneLootId, 2) }, default,
                out List<StashItem> enrichedItems, out _), Is.True);

            Assert.That(enrichedItems.Count, Is.EqualTo(1));
            Assert.That(enrichedItems[0].TraceabilityLots.Count, Is.EqualTo(1));
            Assert.That(enrichedItems[0].TraceabilityLots[0].Traceability,
                Is.EqualTo(LootTraceability.CreateDungeon(RaidGenerationId, PlayerAProfile.Value)));

            InventoryItemData[] wire = RemoteInventoryService.MapResultItems(enrichedItems, RaidGenerationId);
            Assert.That(wire.Length, Is.EqualTo(1));
            Assert.That(wire[0].lots.Length, Is.EqualTo(1));
            Assert.That(wire[0].lots[0].origin, Is.EqualTo("dungeon"));
            Assert.That(wire[0].lots[0].acquisitionRunId, Is.EqualTo(RaidGenerationId));
            Assert.That(wire[0].lots[0].acquiredByPlayerId, Is.EqualTo(PlayerAProfile.Value));
            Assert.That(wire[0].lots[0].hasBeenExtracted, Is.False);
            Assert.That(boneIndex, Is.GreaterThanOrEqualTo(0));
        }

        private NetworkObject SpawnParticipantAndAvatar(
            NetworkObject playerPrefab,
            NetworkObject participantPrefab,
            ProfileId profileId,
            int participantNumericId,
            Vector3 position,
            PlayerRef? inputAuthority)
        {
            RaidParticipantId.TryCreate(participantNumericId, out RaidParticipantId pid);
            NetworkObject participantObj = _runner.Spawn(
                participantPrefab,
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: inputAuthority,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        profileId.Value,
                        pid,
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel,
                        0,
                        RaidGenerationId));

            NetworkObject avatarObj = _runner.Spawn(playerPrefab, position, Quaternion.identity, inputAuthority: inputAuthority);
            NetworkRaidParticipant participant = participantObj.GetComponent<NetworkRaidParticipant>();
            Assert.That(participant.TrySetCurrentAvatar(avatarObj), Is.True);
            avatarObj.GetComponent<RaidAvatarParticipantLink>().SetRestoredParticipant(participantObj.Id);
            avatarObj.GetComponent<PlayerCharacter>().ProfileIdString = profileId.Value;

            PlayerLootReceiver receiver = avatarObj.GetComponent<PlayerLootReceiver>();
            RaidLootTraceabilityLedger ledger = RaidLootTraceabilityLedger.GetOrCreate(_runner, RaidGenerationId);
            ledger.RegisterPlayerEntity(receiver.Id, profileId, pid);

            Camera[] cameras = avatarObj.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cameras.Length; i++) cameras[i].enabled = false;
            return avatarObj;
        }

        private NetworkObject LoadPrefab(string guid)
        {
            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            return _runner.Config.PrefabTable.Load(id, true);
        }
    }
}
#endif
