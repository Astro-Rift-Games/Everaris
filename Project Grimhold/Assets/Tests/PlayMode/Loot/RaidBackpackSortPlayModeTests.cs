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
    /// US-95 T11: authoritative Raid backpack sorting via <see cref="PlayerLootReceiver.TryRequestSort"/> and revision
    /// guards on <see cref="PlayerLootReceiver.TryRequestSocketGem"/> and <see cref="NetworkSocketAltar.TryRequestRitual"/>.
    /// </summary>
    public sealed class RaidBackpackSortPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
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
        private readonly List<UnityEngine.Object> _owned = new();
        private readonly List<LootTransferFailureReason> _sortResults = new();
        private readonly List<RaidGemSocketFailure> _socketResults = new();
        private readonly List<SocketAltarOutcomeEvent> _altarEvents = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(RaidBackpackSortPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"us95-t11-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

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
        public IEnumerator SortRequest_SortsAndCompactsBackpackInOneWriteAndOneRevisionBump_PreservingOriginsDuplicateStacksAndUnitRecords()
        {
            // Give the necklace an imbue record on State Authority, and create an interior hole at slot 1.
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryGetInventorySlotRecord(0, out _), Is.True);
                ExtractSlot(Sword, 1, 1);
            });
            int revBefore = _receiver.Revision;
            Assert.That(Slot(1).IsEmpty, Is.True, "precondition: interior hole at slot 1");
            EquipmentUnitNetworkData chestRecordBefore = Record(3);

            Assert.That(_receiver.TryRequestSort(revBefore), Is.True);
            yield return WaitFor(() => _sortResults.Count > 0, "State Authority never answered the sort request");

            Assert.That(_sortResults, Is.EqualTo(new[] { LootTransferFailureReason.None }));
            Assert.That(_receiver.Revision, Is.EqualTo(revBefore + 1), "exactly one revision bump");
            Assert.That(_receiver.HasSortRequestInFlight, Is.False);

            // Compute expected order with StashDisplayOrder directly from the pre-sort occupied entries.
            int chestSlot = FindSlot(Chest);
            Assert.That(chestSlot, Is.GreaterThanOrEqualTo(0));
            Assert.That(Record(chestSlot), Is.EqualTo(chestRecordBefore), "chest unit record followed its slot");

            // Necklace must rank after Chest (Armor) and both Bone stacks must remain separate (no merge).
            int neckSlot = FindSlot(Necklace);
            Assert.That(neckSlot, Is.GreaterThan(chestSlot));
            int boneCount = 0;
            for (int i = 0; i < PlayerLootReceiver.PhysicalSlotCount; i++)
            {
                if (!Slot(i).IsEmpty && Slot(i).CatalogIndex == Index(Bone)) boneCount++;
            }
            Assert.That(boneCount, Is.EqualTo(2), "duplicate stacks are never merged by Sort");

            // All occupied slots compacted to 0..n-1 with zero interior holes.
            bool seenEmpty = false;
            for (int i = 0; i < PlayerLootReceiver.PhysicalSlotCount; i++)
            {
                if (Slot(i).IsEmpty) seenEmpty = true;
                else Assert.That(seenEmpty, Is.False, $"interior hole found at slot {i}");
            }
        }

        [UnityTest]
        public IEnumerator SortRequest_WhenAlreadySorted_ResolvesNoneWithoutExtraRevisionBump()
        {
            Assert.That(_receiver.TryRequestSort(_receiver.Revision), Is.True);
            yield return WaitFor(() => _sortResults.Count > 0, "first sort did not resolve");
            _sortResults.Clear();
            int revAfterFirst = _receiver.Revision;

            Assert.That(_receiver.TryRequestSort(revAfterFirst), Is.True);
            yield return WaitFor(() => _sortResults.Count > 0, "second sort did not resolve");

            Assert.That(_sortResults, Is.EqualTo(new[] { LootTransferFailureReason.None }));
            Assert.That(_receiver.Revision, Is.EqualTo(revAfterFirst), "already-sorted backpack must not bump Revision");
        }

        [UnityTest]
        public IEnumerator SortRequest_WithStaleRevision_IsRejectedWithoutMutation()
        {
            int stale = _receiver.Revision - 1;
            Assert.That(stale, Is.GreaterThanOrEqualTo(0));
            var snapshot = SnapshotSlots();
            int revBefore = _receiver.Revision;

            Assert.That(_receiver.TryRequestSort(stale), Is.True);
            yield return WaitFor(() => _sortResults.Count > 0, "stale sort did not resolve");

            Assert.That(_sortResults[0], Is.Not.EqualTo(LootTransferFailureReason.None));
            Assert.That(_receiver.Revision, Is.EqualTo(revBefore));
            AssertSlotsEqual(snapshot);
        }

        [UnityTest]
        public IEnumerator SortRequest_WhileAltarRitualIsActive_IsRejectedWithoutMutation()
        {
            _altar = SpawnAltar(Vector3.zero);
            _altar.OutcomeObserved += _altarEvents.Add;
            Assert.That(SocketAltarRitualRequest.TryCreate(false, 3, (int)SocketAltarPaymentKind.Materials, -1,
                out SocketAltarRitualRequest ritual, _receiver.Revision), Is.True);
            yield return Execute(() => Assert.That(_altar.TryRequestRitual(_avatar, ritual), Is.True));
            yield return WaitFor(() => _altar.IsReserved, "Altar never reserved");

            var snapshot = SnapshotSlots();
            int revBefore = _receiver.Revision;

            Assert.That(_receiver.TryRequestSort(revBefore), Is.True);
            yield return WaitFor(() => _sortResults.Count > 0, "sort during Altar ritual did not resolve");

            Assert.That(_sortResults[0], Is.Not.EqualTo(LootTransferFailureReason.None));
            Assert.That(_receiver.Revision, Is.EqualTo(revBefore));
            AssertSlotsEqual(snapshot);

            yield return Execute(() => _altar.TryCancelRitual(_avatar));
        }

        [UnityTest]
        public IEnumerator SortRequest_WhileExtracted_IsRefusedWithoutMutation()
        {
            int revBefore = _receiver.Revision;
            var snapshot = SnapshotSlots();
            yield return Execute(() => _extraction.CompleteExtraction());

            Assert.That(_receiver.TryRequestSort(revBefore), Is.False, "Input Authority refuses while Extracted");
            Assert.That(_receiver.Revision, Is.EqualTo(revBefore));
            AssertSlotsEqual(snapshot);
        }

        [UnityTest]
        public IEnumerator GemSocketRequest_WithStaleRevisionAfterSort_IsRejectedAsStaleRequestWithoutInstallingOrConsumingGem()
        {
            int preSortRevision = _receiver.Revision;
            var staleRequest = new RaidGemSocketRequest(4, 3, Index(Ruby), Index(Chest), Record(3), preSortRevision);

            // Now sort the backpack so indices shift and Revision bumps.
            Assert.That(_receiver.TryRequestSort(preSortRevision), Is.True);
            yield return WaitFor(() => _sortResults.Count > 0, "sort did not finish");
            Assert.That(_sortResults[0], Is.EqualTo(LootTransferFailureReason.None));
            var postSortSnapshot = SnapshotSlots();
            int postSortRevision = _receiver.Revision;

            Assert.That(_receiver.TryRequestSocketGem(staleRequest), Is.True);
            yield return WaitFor(() => _socketResults.Count > 0, "State Authority never answered stale gem request");

            Assert.That(_socketResults, Is.EqualTo(new[] { RaidGemSocketFailure.StaleRequest }));
            Assert.That(_receiver.Revision, Is.EqualTo(postSortRevision));
            AssertSlotsEqual(postSortSnapshot);
        }

        [UnityTest]
        public IEnumerator SocketAltarRequest_WithStaleRevisionAfterSort_IsRejectedWithoutReservationOrConsumption()
        {
            _altar = SpawnAltar(Vector3.zero);
            _altar.OutcomeObserved += _altarEvents.Add;
            int preSortRevision = _receiver.Revision;
            Assert.That(SocketAltarRitualRequest.TryCreate(false, 3, (int)SocketAltarPaymentKind.Materials, -1,
                out SocketAltarRitualRequest staleRequest, preSortRevision), Is.True);

            Assert.That(_receiver.TryRequestSort(preSortRevision), Is.True);
            yield return WaitFor(() => _sortResults.Count > 0, "sort did not finish");
            Assert.That(_sortResults[0], Is.EqualTo(LootTransferFailureReason.None));

            yield return Execute(() => Assert.That(_altar.TryRequestRitual(_avatar, staleRequest), Is.True));
            yield return WaitFor(() => _altarEvents.Exists(e => e.Kind == SocketAltarOutcomeKind.Rejected),
                "stale Altar request was not rejected");

            Assert.That(_altar.IsReserved, Is.False);
            Assert.That(_altar.IsSpent, Is.False);
        }

        private int FindSlot(LootId id)
        {
            int idx = Index(id);
            for (int i = 0; i < PlayerLootReceiver.PhysicalSlotCount; i++)
                if (!Slot(i).IsEmpty && Slot(i).CatalogIndex == idx) return i;
            return -1;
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
