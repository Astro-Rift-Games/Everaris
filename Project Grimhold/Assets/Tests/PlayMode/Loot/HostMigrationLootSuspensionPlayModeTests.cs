#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Loot
{
    /// <summary>
    /// TASK-403 S1 (AUD-INV-Q10): while the replacement Host has not sealed the recovered roster, no authoritative loot entry point
    /// changes an item, and each one works again once the roster is sealed.
    /// </summary>
    public sealed class HostMigrationLootSuspensionPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ContainerPrefabGuid = "2c19a78647c64b84a765ff0280706b7d";
        private const string PickupPrefabGuid = "5d26f13a358d7894b9419465e4ba1869";
        private static readonly LootId Bone = new("RES_WITHERED_BONE");
        private static readonly LootId Sword = new("arming_sword");
        private static readonly LootId Chest = new("heavy_armor_breastplate");
        private static readonly LootId Necklace = new("vitality_necklace");
        private static readonly LootId Ruby = new("GEM_FORTITUDE_FRAGMENT");
        private static readonly LootId Fragment = new(SocketAltarRules.FragmentLootId);
        private static readonly LootId AttunementGem = new(SocketAltarRules.AttunementGemLootId);

        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private NetworkObject _playerPrefab;
        private LootDefinitionCatalog _catalog;
        private PlayerLootReceiver _receiver;
        private PlayerCharacter _character;
        private PlayerExtractionController _extraction;
        private NetworkObject _avatar;
        private NetworkSocketAltar _altar;
        private NetworkSpawnManager _manager;
        private readonly List<UnityEngine.Object> _owned = new();
        private readonly List<LootTransferFailureReason> _sortResults = new();
        private readonly List<RaidGemSocketFailure> _socketResults = new();
        private readonly List<SocketAltarOutcomeEvent> _altarEvents = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(HostMigrationLootSuspensionPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-403-s1-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            _manager = holder.AddComponent<NetworkSpawnManager>();
            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PlayerPrefabGuid));
            _playerPrefab = _runner.Config.PrefabTable.Load(id, true);
            LootDefinitionCatalog source = _playerPrefab.GetComponent<PlayerLootReceiver>().LootCatalog;
            _catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _owned.Add(_catalog);
            SetField(_catalog, "_definitions", new List<LootDefinition>
            {
                Clone(source, Bone),
                Clone(source, Sword),
                Clone(source, Chest),
                Clone(source, Necklace),
                Clone(source, Ruby),
                Clone(source, Fragment),
                Clone(source, AttunementGem)
            });
            Assert.That(_catalog.TryValidate(out string error), Is.True, error);

            _avatar = _runner.Spawn(_playerPrefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                {
                    SetField(instance.GetComponent<PlayerLootReceiver>(), "_lootCatalog", _catalog);
                    SetField(instance.GetComponent<NetworkLootContainer>(), "_lootCatalog", _catalog);
                    SetField(instance.GetComponent<PlayerWeaponEquipmentNetworkController>(), "_lootCatalog", _catalog);
                });
            _receiver = _avatar.GetComponent<PlayerLootReceiver>();
            _character = _avatar.GetComponent<PlayerCharacter>();
            _extraction = _avatar.GetComponent<PlayerExtractionController>();
            yield return null;

            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 1, out GemSocketSet chestSockets, out error), Is.True, error);
            var loadout = new List<LootEntry>
            {
                new(Necklace, 1),                      // 0
                new(Sword, 1),                         // 1
                new(Bone, 2),                          // 2
                new(Chest, 1, null, true, chestSockets, 0), // 3
                new(Ruby, 1),                          // 4
                new(Fragment, 5),                      // 5
                new(AttunementGem, 3)                  // 6
            };
            yield return Execute(() => Assert.That(_receiver.TryInitializeRaidLoadout(loadout, ParticipantId(1), out string e), Is.True, e));
            // Add a hole and a duplicate Bone stack from another player origin after slot 3, to test hole compaction & no-merge.
            yield return Execute(() =>
            {
                ExtractSlot(Bone, 2, 1);
                GrantLoot(Bone, 3, PlayerOrigin(2));
            });

            _sortResults.Clear();
            _socketResults.Clear();
            _altarEvents.Clear();
            _receiver.SortResolved += _sortResults.Add;
            _receiver.GemSocketResolved += _socketResults.Add;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_altar != null) _altar.OutcomeObserved -= _altarEvents.Add;
            if (_runner != null && _runner.IsRunning)
            {
                _runner.Shutdown();
                while (_runner.IsRunning) yield return null;
            }
            if (_runner != null) UnityEngine.Object.DestroyImmediate(_runner.gameObject);
            foreach (UnityEngine.Object obj in _owned) UnityEngine.Object.DestroyImmediate(obj);
            _owned.Clear();
        }

        [UnityTest]
        public IEnumerator PendingSort_IsAnsweredWithoutMutation()
        {
            LootInventorySlot[] before = SnapshotSlots();
            Assert.That(_receiver.TryRequestSort(_receiver.Revision), Is.True);
            Suspend();
            yield return WaitFor(() => _sortResults.Count > 0, "State Authority never answered the suspended request.");

            Assert.That(_sortResults[0], Is.EqualTo(LootTransferFailureReason.PlayerUnavailable));
            AssertSlotsEqual(before);
        }

        [UnityTest]
        public IEnumerator PendingGemSocket_IsAnsweredWithoutMutation()
        {
            LootInventorySlot[] before = SnapshotSlots();
            Assert.That(_receiver.TryRequestSocketGem(new RaidGemSocketRequest(4, 3, Index(Ruby), Index(Chest), Record(3),
                _receiver.Revision)), Is.True);
            Suspend();
            yield return WaitFor(() => _socketResults.Count > 0, "State Authority never answered the suspended request.");

            Assert.That(_socketResults[0], Is.EqualTo(RaidGemSocketFailure.Unavailable));
            AssertSlotsEqual(before);
        }

        [UnityTest]
        public IEnumerator PendingSplit_IsAnsweredWithoutMutation()
        {
            LootInventorySlot[] before = SnapshotSlots();
            var split = _avatar.GetComponent<PlayerLootSplitNetworkController>();
            var results = new List<LootTransferFailureReason>();
            split.SplitConfirmed += results.Add;
            Assert.That(split.TryRequestSplit(5, 2, 20, _receiver.Revision), Is.True);
            Suspend();
            yield return WaitFor(() => results.Count > 0, "State Authority never answered the suspended request.");

            Assert.That(results[0], Is.EqualTo(LootTransferFailureReason.PlayerUnavailable));
            AssertSlotsEqual(before);
        }

        [UnityTest]
        public IEnumerator PendingEquip_IsAnsweredWithoutMutation()
        {
            LootInventorySlot[] before = SnapshotSlots();
            var equipment = _avatar.GetComponent<PlayerWeaponEquipmentNetworkController>();
            var results = new List<EquipmentOperationResult>();
            equipment.EquipRequestResolved += results.Add;
            Assert.That(equipment.TryRequestEquip(Chest, EquipmentSlot.Armor, 3, _receiver.Revision), Is.True);
            Suspend();
            yield return WaitFor(() => results.Count > 0, "State Authority never answered the suspended request.");

            Assert.That(results[0], Is.EqualTo(EquipmentOperationResult.PlayerUnavailable));
            AssertSlotsEqual(before);
        }

        [UnityTest]
        public IEnumerator ContainerTransfer_WaitsForTheSealAndThenMovesTheItemOnce()
        {
            NetworkLootContainer container = SpawnContainer(new[] { new LootEntry(Bone, 2) });
            yield return null;
            var transfer = _avatar.GetComponent<PlayerLootTransferNetworkController>();
            SetField(transfer, "_lootCatalog", _catalog);
            int bones = _receiver.GetLootAmount(Bone);
            Assert.That(transfer.TryRequestTransfer(container.Id, _receiver.Id, Bone, LootTransferQuantityMode.FullStack), Is.True);
            Suspend();
            yield return WaitTicks(5);

            Assert.That(_receiver.GetLootAmount(Bone), Is.EqualTo(bones), "Nothing moves before the roster is sealed.");
            Assert.That(container.GetLootAmount(Bone), Is.EqualTo(2));

            Seal();
            yield return WaitFor(() => !transfer.HasRequestInFlight, "The transfer stayed blocked after the seal.");
            Assert.That(_receiver.GetLootAmount(Bone), Is.EqualTo(bones + 2));
            Assert.That(container.GetLootAmount(Bone), Is.Zero);
        }

        [UnityTest]
        public IEnumerator TransferRequestedWhileSuspended_IsRejectedAndReleasesTheRequester()
        {
            NetworkLootContainer container = SpawnContainer(new[] { new LootEntry(Bone, 2) });
            yield return null;
            var transfer = _avatar.GetComponent<PlayerLootTransferNetworkController>();
            SetField(transfer, "_lootCatalog", _catalog);
            var rejections = new List<LootTransferTransportRejectionReason>();
            transfer.TransportRejected += rejections.Add;
            Suspend();

            Assert.That(transfer.TryRequestTransfer(container.Id, _receiver.Id, Bone, LootTransferQuantityMode.FullStack), Is.False,
                "The Host does not even send its own request.");
            // A remote Client has no local gate: its request reaches State Authority, which must answer it.
            Assert.That(transfer.DebugStageAcceptedRequestForPresentation(container.Id, _receiver.Id, Index(Bone),
                LootTransferQuantityMode.FullStack, out uint sequence), Is.True);
            Assert.That(transfer.DebugSendRawRequest(container.Id, _receiver.Id, Index(Bone),
                LootTransferQuantityMode.FullStack, sequence), Is.True);

            yield return WaitFor(() => rejections.Count > 0, "State Authority never answered the suspended transfer.");
            Assert.That(rejections, Is.EqualTo(new[] { LootTransferTransportRejectionReason.DependenciesUnavailable }));
            Assert.That(transfer.HasRequestInFlight, Is.False);
            Assert.That(container.GetLootAmount(Bone), Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator Drop_WaitsForTheSealAndThenDropsOnce()
        {
            var drop = _avatar.GetComponent<PlayerLootDropNetworkController>();
            var drops = new List<LootDropFailureReason>();
            drop.DropConfirmed += confirmation => drops.Add(confirmation.Result.FailureReason);
            int fragments = _receiver.GetLootAmount(Fragment);
            Assert.That(drop.TryRequestDrop(Fragment, LootTransferQuantityMode.SingleUnit), Is.True);
            Suspend();
            yield return WaitTicks(5);
            Assert.That(_receiver.GetLootAmount(Fragment), Is.EqualTo(fragments));

            bool goblinDislodged = true;
            yield return Execute(() => goblinDislodged =
                drop.TryAuthoritativeDislodgeByGoblin(new EntityId(900), 2, 0.5f, 1f, 7UL) > 0);
            Assert.That(goblinDislodged, Is.False);
            Assert.That(drop.TryRequestDrop(Fragment, LootTransferQuantityMode.SingleUnit), Is.False);

            Seal();
            yield return WaitFor(() => drops.Count > 0, "The drop stayed blocked after the seal.");
            Assert.That(drops, Is.EqualTo(new[] { LootDropFailureReason.None }));
            Assert.That(_receiver.GetLootAmount(Fragment), Is.EqualTo(fragments - 1));
        }

        [UnityTest]
        public IEnumerator ContainerOpening_IsRejectedUntilTheSeal()
        {
            NetworkLootContainer container = SpawnContainer(new[] { new LootEntry(Bone, 2) });
            yield return null;
            var interactable = container.GetComponent<NetworkLootContainerInteractable>();
            Suspend();
            yield return Execute(() =>
            {
                InteractionResult result = interactable.Interact(new InteractionRequest(_character.Id, interactable.Id, _runner.Tick));
                Assert.That(result.Success, Is.False);
                Assert.That(result.FailureReason, Is.EqualTo(InteractionFailureReason.TargetUnavailable));
                Assert.That((bool)interactable.FirstOpenResolved, Is.False);
            });

            Seal();
            yield return Execute(() => Assert.That(
                interactable.Interact(new InteractionRequest(_character.Id, interactable.Id, _runner.Tick)).Success, Is.True));
        }

        [UnityTest]
        public IEnumerator Pickup_IsNotCollectedByPlayerOrGoblinUntilTheSeal()
        {
            NetworkLootPickup pickup = SpawnPickup(Bone, 2);
            yield return null;
            int bones = _receiver.GetLootAmount(Bone);
            Suspend();
            yield return Execute(() =>
            {
                Assert.That(pickup.Interact(new InteractionRequest(_character.Id, pickup.Id, _runner.Tick)).Success, Is.False);
                Assert.That(pickup.TryCollectByGoblin(new EntityId(900), 2, out _, out _, out _, out _, out _), Is.False);
            });
            Assert.That(_receiver.GetLootAmount(Bone), Is.EqualTo(bones));
            Assert.That(pickup.IsAvailable, Is.True, "A rejected collection must not leave the pickup reserved.");

            Seal();
            yield return Execute(() => Assert.That(
                pickup.Interact(new InteractionRequest(_character.Id, pickup.Id, _runner.Tick)).Success, Is.True));
            Assert.That(_receiver.GetLootAmount(Bone), Is.EqualTo(bones + 2));
        }

        [UnityTest]
        public IEnumerator AltarRitual_NeitherStartsNorCompletesAndCostsNothing()
        {
            _altar = SpawnAltar(Vector3.zero);
            _altar.OutcomeObserved += _altarEvents.Add;
            Assert.That(SocketAltarRitualRequest.TryCreate(false, 3, (int)SocketAltarPaymentKind.Materials, -1,
                out SocketAltarRitualRequest ritual, _receiver.Revision), Is.True);
            LootInventorySlot[] before = SnapshotSlots();

            // Running when the Host starts to hand the room off.
            yield return Execute(() => Assert.That(_altar.TryRequestRitual(_avatar, ritual), Is.True));
            yield return WaitFor(() => _altar.IsReserved, "The ritual never started.");
            Suspend();
            yield return WaitFor(() => !_altar.IsReserved, "The ritual was not released.");
            AssertSlotsEqual(before);

            // Requested while the roster is not sealed.
            yield return Execute(() => _altar.TryRequestRitual(_avatar, ritual));
            yield return WaitTicks(5);
            Assert.That((bool)_altar.IsReserved, Is.False);
            AssertSlotsEqual(before);
        }

        // ---- helpers ------------------------------------------------------------------------------------------------------

        private void Suspend() =>
            _manager.Test_SetHostMigrationRecoveryState(NetworkSpawnManager.HostMigrationRecoveryWindowState.Open);

        private void Seal() =>
            _manager.Test_SetHostMigrationRecoveryState(NetworkSpawnManager.HostMigrationRecoveryWindowState.Closed);

        private IEnumerator WaitTicks(int count)
        {
            int until = _runner.Tick.Raw + count;
            yield return WaitFor(() => _runner.Tick.Raw >= until, "The simulation did not advance.");
        }

        private NetworkLootContainer SpawnContainer(IReadOnlyList<LootEntry> content)
        {
            NetworkObject prefab = _runner.Config.PrefabTable.Load(
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(ContainerPrefabGuid)), true);
            bool initialized = false;
            NetworkObject instance = _runner.Spawn(prefab, Vector3.right, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (runner, spawned) =>
                {
                    var container = spawned.GetComponent<NetworkLootContainer>();
                    SetField(container, "_lootCatalog", _catalog);
                    initialized = container.TrySetInitialContentOverride(runner, spawned, content);
                });
            Assert.That(initialized, Is.True);
            Physics2D.SyncTransforms();
            return instance.GetComponent<NetworkLootContainer>();
        }

        private NetworkLootPickup SpawnPickup(LootId lootId, int amount)
        {
            NetworkObject prefab = _runner.Config.PrefabTable.Load(
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PickupPrefabGuid)), true);
            bool applied = false;
            NetworkObject instance = _runner.Spawn(prefab, Vector3.right, Quaternion.identity,
                onBeforeSpawned: (runner, spawned) =>
                {
                    var pickup = spawned.GetComponent<NetworkLootPickup>();
                    SetField(pickup, "_lootCatalog", _catalog);
                    applied = pickup.TrySetSpawnContentOverride(runner, spawned, new LootEntry(lootId, amount), true, amount,
                        RaidLootOriginTransfer.Dungeon(amount));
                });
            Assert.That(applied, Is.True);
            return instance.GetComponent<NetworkLootPickup>();
        }

        private LootInventorySlot[] SnapshotSlots()
        {
            var copy = new LootInventorySlot[PlayerLootReceiver.PhysicalSlotCount];
            for (int i = 0; i < copy.Length; i++) copy[i] = Slot(i);
            return copy;
        }

        private void AssertSlotsEqual(LootInventorySlot[] expected)
        {
            for (int i = 0; i < expected.Length; i++)
                Assert.That(Slot(i), Is.EqualTo(expected[i]), $"slot {i} mutated unexpectedly");
        }

        private NetworkSocketAltar SpawnAltar(Vector3 pos)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab SocketAltar"))
            {
                var candidate = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (candidate != null && candidate.TryGetComponent(out NetworkSocketAltar _) &&
                    candidate.TryGetComponent(out NetworkObject _))
                {
                    NetworkObject loaded = _runner.Config.PrefabTable.Load(
                        _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);
                    NetworkObject spawned = _runner.Spawn(loaded, pos, Quaternion.identity, inputAuthority: null,
                        onBeforeSpawned: (_, inst) =>
                        {
                            var altar = inst.GetComponent<NetworkSocketAltar>();
                            var cfg = (PlayerInteractionConfig)typeof(PlayerInteractionNetworkController)
                                .GetField("_config", BindingFlags.Instance | BindingFlags.NonPublic)
                                .GetValue(_playerPrefab.GetComponent<PlayerInteractionNetworkController>());
                            SetField(altar, "_interactionConfig", cfg);
                        });
                    Physics2D.SyncTransforms();
                    return spawned.GetComponent<NetworkSocketAltar>();
                }
            }
            Assert.Fail("SocketAltar prefab not found");
            return null;
        }

        private LootInventorySlot Slot(int index)
        {
            Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
            return slot;
        }

        private EquipmentUnitNetworkData Record(int index)
        {
            Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
            return record;
        }

        private int Index(LootId id)
        {
            Assert.That(_catalog.TryGetIndex(id, out int index), Is.True, id.Value);
            return index;
        }

        private LootDefinition Clone(LootDefinitionCatalog source, LootId id)
        {
            Assert.That(source.TryGet(id.Value, out LootDefinition original), Is.True, id.Value);
            LootDefinition clone = UnityEngine.Object.Instantiate(original);
            _owned.Add(clone);
            SetField(clone, "_maxTransportable", 0);
            return clone;
        }

        private void GrantLoot(LootId id, int amount, RaidLootOrigin origin)
        {
            var request = new LootTransferRequest(new EntityId(int.MaxValue), _receiver.Id, id, amount, _runner.Tick);
            Assert.That(_receiver.ValidateReceive(request), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(RaidLootOriginTransfer.TryCreate(origin, amount, out RaidLootOriginTransfer transfer), Is.True);
            Assert.That(_receiver.ValidateRaidLootOriginReceive(request, transfer), Is.EqualTo(LootTransferFailureReason.None));
            _receiver.CommitRaidLootReceive(request, transfer);
        }

        private void ExtractSlot(LootId id, int slotIndex, int amount)
        {
            var request = new LootTransferRequest(_receiver.Id, _receiver.Id, id, amount, _runner.Tick, slotIndex, _receiver.Revision);
            Assert.That(_receiver.ValidateExtraction(request), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(_receiver.TryResolveRaidLootOriginTransfer(request, out RaidLootOriginTransfer transfer), Is.True);
            _receiver.CommitRaidLootExtraction(request, transfer);
        }

        private static RaidParticipantId ParticipantId(int id)
        {
            Assert.That(RaidParticipantId.TryCreate(id, out RaidParticipantId pid), Is.True);
            return pid;
        }

        private static RaidLootOrigin PlayerOrigin(int id)
        {
            Assert.That(RaidLootOrigin.TryCreatePlayer(ParticipantId(id), out RaidLootOrigin origin), Is.True);
            return origin;
        }

        private IEnumerator Execute(Action action)
        {
            _driver.ClearException();
            _driver.PendingAction = _ => action();
            yield return WaitFor(() => _driver.PendingAction == null, "simulation tick did not execute");
            Assert.That(_driver.LastException, Is.Null, _driver.LastException?.ToString());
        }

        private static IEnumerator WaitFor(Func<bool> condition, string failure, float seconds = 8f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(condition(), Is.True, failure);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }
    }
}
#endif
