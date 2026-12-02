#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    /// <summary>TASK-343 T6c (S3): the Town installs one exact gem unit of a v4 profile and its socket keeps that identity.</summary>
    public sealed class TownGemInstallInstanceTests
    {
        private const string WeaponId = "0123456789abcdef01234567";
        private const string GemA = "1123456789abcdef01234567";
        private const string GemB = "2123456789abcdef01234567";
        // TASK-344 T5 (deliberate): a Fortitude gem is Defensive and no longer fits a weapon (Doc 25 section 6); Swiftness is Offensive.
        private const string Perfect = "GEM_SWIFTNESS_PERFECT";
        private static readonly ProfileId Profile = new("49494949494949494949494949494949");

        private LootDefinitionCatalog _catalog;
        private InMemoryLocalProfileRepository _repository;
        private LocalProfileStore _store;
        private TownGemInstallSession _session;
        private StashTransferCoordinator _coordinator;
        private RecordingRemote _remote;
        private GameObject _services;

        /// <summary>Stash: two same-lootId Perfect gems (A town, slot 19; B dungeon with secondary, slot 20). Loadout: a rapier with one socket.</summary>
        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            _repository = new InMemoryLocalProfileRepository();
            Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
            var snapshot = _repository.Snapshot.Clone();
            snapshot.RequiresEquipmentHydration = true;
            var data = new InventoryData
            {
                inventorySchemaVersion = 4, revision = 9, currency = 100,
                stash = Items(Gem(19, GemA, "town", ""), Gem(20, GemB, "dungeon", ",\"secondaryEffect\":\"MANA\"")),
                loadout = Items(Weapon(4, "null"))
            };
            Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, _catalog, null), Is.True);
            Assert.That(_repository.TrySave(snapshot, out string error), Is.True, error);
            _store = new LocalProfileStore(_repository, Profile, _catalog);
            _services = new GameObject("Gem instance install test services");
            var stash = _services.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
            var loadout = _services.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
            _remote = new RecordingRemote();
            _coordinator = new StashTransferCoordinator(Profile, stash, loadout, _remote, null);
            _session = new TownGemInstallSession(_store, _coordinator, _catalog);
        }

        [TearDown]
        public void TearDown() { _session?.Dispose(); UnityEngine.Object.DestroyImmediate(_services); }

        [Test]
        public void V4_SelectsTheExactGemUnit_AndCapturesItsInstanceInTheRequest()
        {
            Assert.That(_session.Drop(InventoryList.Stash, 20, InventoryList.Loadout, 4), Is.True);

            Assert.That(_session.IsConfirming, Is.True, _session.Message);
            var request = _session.Request;
            Assert.That(request.gemList, Is.EqualTo(InventoryList.Stash));
            Assert.That(request.gemSlot, Is.EqualTo(20));
            Assert.That(request.gemLootId, Is.EqualTo(Perfect));
            Assert.That(request.gemInstanceId, Is.EqualTo(GemB));
            Assert.That(request.instanceId, Is.EqualTo(WeaponId));
            Assert.That(request.expectedRevision, Is.EqualTo(9));
        }

        [Test]
        public async Task V4_ConfirmedInstall_ShowsTheSocketWithTheSameInstance_AndLeavesTheOtherGemLoose()
        {
            _session.Drop(InventoryList.Stash, 20, InventoryList.Loadout, 4);
            _remote.Result = new MoveItemResult
            {
                revision = 10,
                stash = Items(Gem(19, GemA, "town", "")),
                loadout = Items(Weapon(4, Socket(GemB, "dungeon", ",\"secondaryEffect\":\"MANA\"")))
            };

            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(true);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(_remote.Request.gemInstanceId, Is.EqualTo(GemB), "The wire intent names the exact unit.");
            Assert.That(_session.Message, Is.EqualTo("Gema incrustada"));
            Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
            Assert.That(_store.RemoteRevision, Is.EqualTo(10));
            var loose = _store.GetStash().Single();
            Assert.That((loose.Slot, loose.GemInstance.InstanceId, loose.GemInstance.Origin), Is.EqualTo((19, GemA, GemOrigin.Town)));
            _store.GetLoadout().Single().Instance.Modifiers.Value.TryGetGemSocket(0, out var socket);
            Assert.That(socket.GemLootId, Is.EqualTo(new LootId(Perfect)));
            Assert.That(socket.Instance.InstanceId, Is.EqualTo(GemB));
            Assert.That(socket.Instance.Origin, Is.EqualTo(GemOrigin.Dungeon));
            Assert.That(socket.Instance.SecondaryEffect, Is.EqualTo(GemType.Mana));
        }

        [Test]
        public async Task V4_RejectedInstall_ByGemNotSocketable_ShowsTheMessageAndChangesNothing()
        {
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            _remote.Error = new BackendError { error = "GEM_NOT_SOCKETABLE" };
            var stashBefore = _store.GetStash().ToArray();
            var loadoutBefore = _store.GetLoadout().ToArray();

            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;

            Assert.That(_session.Message, Is.EqualTo("Esta gema no se puede incrustar"));
            Assert.That(_session.LocksMutations, Is.False);
            Assert.That(_store.GetStash(), Is.EqualTo(stashBefore));
            Assert.That(_store.GetLoadout(), Is.EqualTo(loadoutBefore));
            Assert.That(_store.RemoteRevision, Is.EqualTo(9));
        }

        private static string Gem(int slot, string id, string origin, string extra) =>
            "{\"slot\":" + slot + ",\"lootId\":\"" + Perfect + "\",\"amount\":1,\"instance\":{\"instanceId\":\"" + id +
            "\",\"origin\":\"" + origin + "\"" + extra + "}}";

        private static string Socket(string id, string origin, string extra) =>
            "{\"instanceId\":\"" + id + "\",\"lootId\":\"" + Perfect + "\",\"origin\":\"" + origin + "\"" + extra + "}";

        private static string Weapon(int slot, string gem) =>
            "{\"slot\":" + slot + ",\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId +
            "\",\"modifiers\":{\"gemSocketCount\":1,\"gems\":[" + gem + "]}}}";

        private static InventoryItemData[] Items(params string[] entries) =>
            JsonConvert.DeserializeObject<InventoryItemData[]>("[" + string.Join(",", entries) + "]");

        private sealed class RecordingRemote : IRemoteInventoryService, IRemoteGemInstallService
        {
            public int Calls;
            public InstallGemRequest Request;
            public MoveItemResult Result;
            public BackendError Error;
            public readonly TaskCompletionSource<bool> Gate = new();
            public async Task<(bool success, MoveItemResult data, BackendError error)> InstallGemAsync(InstallGemRequest request)
            { Calls++; Request = request; return (await Gate.Task, Result, Error); }
            public Task<(bool success, BackendError error)> OrderAsync(InventoryList list, IReadOnlyList<LootId> ids) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToStashAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment) => throw new NotSupportedException();
        }
    }
}
#endif
