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
    /// <summary>
    /// TASK-344 T5 (S2, S5, S6): the Town socketing flow targets any equipment piece, rejects an incompatible gem before any
    /// request and keeps the preview, confirm and cancel flow. Stash and loadout only; equipped pieces stay out of scope.
    /// </summary>
    public sealed class TownGemInstallPiecesTests
    {
        private const string Swiftness = "GEM_SWIFTNESS_PERFECT";   // Offensive: weapon, shield, gloves.
        private const string Fortitude = "GEM_FORTITUDE_PERFECT";   // Defensive: shield, chest, gloves, helmet, boots.
        private const string Focus = "GEM_FOCUS_PERFECT";           // Utility: every piece.
        private const int SwiftnessSlot = 10, FortitudeSlot = 11, FocusSlot = 12;
        private const int Rapier = 1, Shield = 2, Chest = 3, Gloves = 4, Helmet = 5, Boots = 6;
        private const int PlainChestSlot = 20, FullHelmetSlot = 21;
        private const string IncompatibleMessage = "Esta gema no es compatible con esta pieza";
        private const string OffensiveMessage = "Una gema Ofensiva solo se engarza en armas, escudos, guantes y collares.";
        private const string DefensiveMessage = "Una gema Defensiva solo se engarza en escudos, armaduras, guantes, cascos, botas y collares.";
        private static readonly ProfileId Profile = new("49494949494949494949494949494949");

        private LootDefinitionCatalog _catalog;
        private InMemoryLocalProfileRepository _repository;
        private LocalProfileStore _store;
        private TownGemInstallSession _session;
        private StashTransferCoordinator _coordinator;
        private RecordingRemote _remote;
        private GameObject _services;
        private int _commits;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
            if (_services != null) UnityEngine.Object.DestroyImmediate(_services);
        }

        // --- Eligible targets (S2) -----------------------------------------------------------------------------------

        [TestCase(SwiftnessSlot, Rapier)] [TestCase(SwiftnessSlot, Shield)] [TestCase(SwiftnessSlot, Gloves)]
        [TestCase(FortitudeSlot, Shield)] [TestCase(FortitudeSlot, Chest)] [TestCase(FortitudeSlot, Gloves)]
        [TestCase(FortitudeSlot, Helmet)] [TestCase(FortitudeSlot, Boots)]
        [TestCase(FocusSlot, Rapier)] [TestCase(FocusSlot, Shield)] [TestCase(FocusSlot, Chest)]
        [TestCase(FocusSlot, Gloves)] [TestCase(FocusSlot, Helmet)] [TestCase(FocusSlot, Boots)]
        public void CompatibleGem_InAnyLoadoutPiece_IsATarget_AndChooseBuildsTheRequestForThatPiece(int gemSlot, int pieceSlot)
        {
            Load(5);
            Assert.That(_session.Begin(InventoryList.Stash, gemSlot), Is.True, _session.Message);

            Assert.That(_session.CanTarget(InventoryList.Loadout, pieceSlot), Is.True);
            Assert.That(_session.Choose(InventoryList.Loadout, pieceSlot), Is.True, _session.Message);

            Assert.That(_session.IsConfirming, Is.True);
            var request = _session.Request;
            Assert.That((request.weaponList, request.weaponSlot), Is.EqualTo((InventoryList.Loadout, pieceSlot)));
            Assert.That(request.instanceId, Is.EqualTo(PieceId(pieceSlot)));
            Assert.That((request.gemList, request.gemSlot), Is.EqualTo((InventoryList.Stash, gemSlot)));
            Assert.That(request.gemLootId, Is.EqualTo(GemLoot(gemSlot)));
            Assert.That(request.gemInstanceId, Is.EqualTo(GemId(gemSlot)));
            Assert.That(request.expectedRevision, Is.EqualTo(9));
            Assert.That(_remote.Calls, Is.Zero, "Choosing is the preview; nothing is sent before the confirmation.");
        }

        [Test]
        public void CompatibleGem_InAStashPiece_IsATarget()
        {
            Load(5, extraStash: new[] { Piece(25, "placeholder_boots", PieceId(25), "{\"upgradeLevel\":0,\"gemSocketCount\":2,\"gems\":[null,null]}") });
            _session.Begin(InventoryList.Stash, FortitudeSlot);

            Assert.That(_session.CanTarget(InventoryList.Stash, 25), Is.True);
            Assert.That(_session.Choose(InventoryList.Stash, 25), Is.True, _session.Message);
            Assert.That(_session.Request.weaponList, Is.EqualTo(InventoryList.Stash));
        }

        [Test]
        public void DroppingACompatibleGemOnANonWeaponPiece_PreviewsTheInstall()
        {
            Load(5);

            Assert.That(_session.Drop(InventoryList.Stash, FortitudeSlot, InventoryList.Loadout, Chest), Is.True);

            Assert.That(_session.IsConfirming, Is.True, _session.Message);
            Assert.That(_session.Request.instanceId, Is.EqualTo(PieceId(Chest)));
            _catalog.TryGet(Fortitude, out var gem); _catalog.TryGet("placeholder_armor", out var chest);
            Assert.That(_session.Confirmation, Is.EqualTo($"¿Engarzar {gem.DisplayName} en {chest.DisplayName}? Es permanente."));
        }

        // --- Incompatible pairs (S2) -----------------------------------------------------------------------------------

        [TestCase(SwiftnessSlot, Chest)] [TestCase(SwiftnessSlot, Helmet)] [TestCase(SwiftnessSlot, Boots)]
        [TestCase(FortitudeSlot, Rapier)]
        public void IncompatibleGem_IsNotATarget_AndChooseRejectsWithoutRequestOrChange(int gemSlot, int pieceSlot)
        {
            Load(5);
            var stash = _store.GetStash().ToArray();
            var loadout = _store.GetLoadout().ToArray();
            _session.Begin(InventoryList.Stash, gemSlot);

            Assert.That(_session.CanTarget(InventoryList.Loadout, pieceSlot), Is.False);
            Assert.That(_session.Choose(InventoryList.Loadout, pieceSlot), Is.False);

            Assert.That(_session.Message, Is.EqualTo(gemSlot == SwiftnessSlot ? OffensiveMessage : DefensiveMessage));
            Assert.That(_session.IsSelecting || _session.IsConfirming || _session.LocksMutations, Is.False);
            Assert.That(_session.Request.transactionId, Is.Null);
            AssertNothingSentOrChanged(stash, loadout);
        }

        [Test]
        public void DroppingAnIncompatibleGem_ConsumesTheGestureWithTheMessageAndSendsNothing()
        {
            Load(5);
            var stash = _store.GetStash().ToArray();
            var loadout = _store.GetLoadout().ToArray();

            Assert.That(_session.Drop(InventoryList.Stash, SwiftnessSlot, InventoryList.Loadout, Helmet), Is.True);

            Assert.That(_session.Message, Is.EqualTo(OffensiveMessage));
            Assert.That(_session.IsConfirming || _session.IsSelecting, Is.False);
            AssertNothingSentOrChanged(stash, loadout);
        }

        // --- Sockets and schema ----------------------------------------------------------------------------------------

        [Test]
        public void PieceWithoutSocketsOrWithAllSocketsFull_IsNotATarget_AndChooseSaysThereIsNoFreeSocket()
        {
            Load(5);
            var stash = _store.GetStash().ToArray();
            var loadout = _store.GetLoadout().ToArray();
            _session.Begin(InventoryList.Stash, FocusSlot);

            Assert.That(_session.CanTarget(InventoryList.Stash, PlainChestSlot), Is.False, "0 sockets");
            Assert.That(_session.CanTarget(InventoryList.Stash, FullHelmetSlot), Is.False, "every socket occupied");
            Assert.That(_session.Choose(InventoryList.Stash, PlainChestSlot), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Esta pieza no tiene ranuras desbloqueadas. El Herrero desbloquea las dos primeras; el Altar de la Dungeon, las demás."));
            _session.Begin(InventoryList.Stash, FocusSlot);
            Assert.That(_session.Choose(InventoryList.Stash, FullHelmetSlot), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Todas las ranuras de esta pieza están ocupadas. Libera una quitando una gema."));
            AssertNothingSentOrChanged(stash, loadout);
        }

        [Test]
        public void V4_NonWeaponTarget_IsRejectedWithTheMigrationMessage_AndTheWeaponStillWorks()
        {
            Load(4);
            var stash = _store.GetStash().ToArray();
            var loadout = _store.GetLoadout().ToArray();
            _session.Begin(InventoryList.Stash, FocusSlot);

            Assert.That(_session.CanTarget(InventoryList.Loadout, Chest), Is.False);
            Assert.That(_session.Choose(InventoryList.Loadout, Chest), Is.False);
            Assert.That(_session.Message, Is.EqualTo(TownGemInstallSession.FailureMessage("INVENTORY_MIGRATION_REQUIRED")));
            Assert.That(_session.IsSelecting || _session.IsConfirming, Is.False);
            AssertNothingSentOrChanged(stash, loadout);

            // S5: the weapon keeps installing below schema 5.
            Assert.That(_session.Begin(InventoryList.Stash, FocusSlot), Is.True);
            Assert.That(_session.CanTarget(InventoryList.Loadout, Rapier), Is.True);
            Assert.That(_session.Choose(InventoryList.Loadout, Rapier), Is.True, _session.Message);
            Assert.That(_session.Request.instanceId, Is.EqualTo(PieceId(Rapier)));
        }

        [Test]
        public void NonSocketPieceCategory_IsNeverATarget()
        {
            Load(5, extraStash: new[] { "{\"slot\":26,\"lootId\":\"RES_ATTUNEMENT_GEM\",\"amount\":1}" });
            _session.Begin(InventoryList.Stash, FocusSlot);

            Assert.That(_session.CanTarget(InventoryList.Stash, 26), Is.False);
            Assert.That(_session.CanTarget(InventoryList.Stash, SwiftnessSlot), Is.False, "a gem is not a target");
        }

        // --- Messages --------------------------------------------------------------------------------------------------

        [Test]
        public void GemIncompatible_MapsToTheCompatibilityMessage()
        {
            Assert.That(TownGemInstallSession.FailureMessage("GEM_INCOMPATIBLE"), Is.EqualTo(IncompatibleMessage));
            Assert.That(TownGemInstallSession.FailureMessage("GEM_INCOMPATIBLE", weapon: false), Is.EqualTo(IncompatibleMessage));
        }

        [Test]
        public void NonWeaponMessages_NameThePiece_AndTheWeaponMessagesKeepTheirText()
        {
            Assert.That(TownGemInstallSession.FailureMessage("INSTANCE_MISMATCH"), Is.EqualTo("El arma ya no está disponible"));
            Assert.That(TownGemInstallSession.FailureMessage("GEM_NO_EMPTY_SOCKET", weapon: false), Is.EqualTo("Todas las ranuras desbloqueadas de esta pieza están ocupadas. Libera una quitando una gema o desbloquea otra."), "no weapon/piece noun in the socket texts");
            Assert.That(TownGemInstallSession.FailureMessage("GEM_NO_SOCKETS", weapon: false), Is.EqualTo("Esta pieza no tiene ranuras desbloqueadas. Se desbloquean en el Herrero o en el Altar de la Dungeon."));
            Assert.That(TownGemInstallSession.FailureMessage("INSTANCE_MISMATCH", weapon: false), Is.EqualTo("La pieza ya no está disponible"));
            Assert.That(TownGemInstallSession.FailureMessage("REVISION_CONFLICT", weapon: false), Is.EqualTo(TownGemInstallSession.FailureMessage("REVISION_CONFLICT")));
        }

        // --- Confirm and cancel (S6) -----------------------------------------------------------------------------------

        [Test]
        public async Task Confirm_OnAChest_SendsOnce_AndAppliesTheBackendShapedResponseWithItsSockets()
        {
            Load(5);
            Assert.That(_session.Drop(InventoryList.Stash, FortitudeSlot, InventoryList.Loadout, Chest), Is.True);
            var captured = _session.Request;
            _remote.Result = new MoveItemResult
            {
                revision = 10,
                stash = Items(Gem(SwiftnessSlot), Gem(FocusSlot), Piece(PlainChestSlot, "placeholder_armor", PieceId(PlainChestSlot), null), FullHelmet()),
                loadout = Items(Piece(Rapier, "rapier", PieceId(Rapier), "{\"gemSocketCount\":1,\"gems\":[null]}"),
                    Piece(Shield, "shield", PieceId(Shield), "{\"gemSocketCount\":2,\"gems\":[null,null]}"),
                    Piece(Chest, "placeholder_armor", PieceId(Chest), "{\"upgradeLevel\":1,\"gemSocketCount\":2,\"gems\":[" + SocketJson(FortitudeSlot) + ",null]}"),
                    Piece(Gloves, "placeholder_gloves", PieceId(Gloves), "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}"),
                    Piece(Helmet, "placeholder_helmet", PieceId(Helmet), "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}"),
                    Piece(Boots, "placeholder_boots", PieceId(Boots), "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}"))
            };

            var pending = _session.ConfirmAsync();
            Assert.That(_session.IsPending && _session.LocksMutations, Is.True);
            _remote.Gate.SetResult(true);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(_remote.Request, Is.EqualTo(captured));
            Assert.That(_remote.Request.instanceId, Is.EqualTo(PieceId(Chest)));
            Assert.That(_session.Message, Is.EqualTo("Gema engarzada."));
            Assert.That(_store.RemoteRevision, Is.EqualTo(10));
            Assert.That(_store.InventorySchemaVersion, Is.EqualTo(5));
            Assert.That(_store.GetStash().Any(item => item.Slot == FortitudeSlot), Is.False, "The consumed gem leaves the stash.");
            var chest = _store.GetLoadout().Single(item => item.Slot == Chest).Instance;
            Assert.That(chest.InstanceId, Is.EqualTo(PieceId(Chest)));
            Assert.That(chest.ArmorUpgradeLevel, Is.EqualTo(1));
            Assert.That(chest.GemSocketCount, Is.EqualTo(2));
            Assert.That(chest.TryGetGemSocket(0, out var first), Is.True);
            Assert.That(first.IsOccupied, Is.True);
            Assert.That(first.GemLootId, Is.EqualTo(new LootId(Fortitude)));
            Assert.That(first.Instance.InstanceId, Is.EqualTo(GemId(FortitudeSlot)));
            Assert.That(chest.TryGetGemSocket(1, out var second), Is.True);
            Assert.That(second.IsOccupied, Is.False);
        }

        [Test]
        public async Task Confirm_RejectedByTheBackendAsIncompatible_ShowsTheMessageAndChangesNothing()
        {
            Load(5);
            _session.Drop(InventoryList.Stash, FortitudeSlot, InventoryList.Loadout, Chest);
            _remote.Error = new BackendError { error = "GEM_INCOMPATIBLE" };
            var stash = _store.GetStash().ToArray();
            var loadout = _store.GetLoadout().ToArray();

            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(_session.Message, Is.EqualTo(IncompatibleMessage));
            Assert.That(_session.LocksMutations, Is.False);
            Assert.That(_store.GetStash(), Is.EqualTo(stash));
            Assert.That(_store.GetLoadout(), Is.EqualTo(loadout));
            Assert.That(_store.RemoteRevision, Is.EqualTo(9));
        }

        [Test]
        public async Task Confirm_RejectedWithNoFreeSocketOnANonWeapon_NamesThePiece()
        {
            Load(5);
            _session.Drop(InventoryList.Stash, FortitudeSlot, InventoryList.Loadout, Chest);
            _remote.Error = new BackendError { error = "GEM_NO_EMPTY_SOCKET" };

            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;

            Assert.That(_session.Message, Is.EqualTo("Todas las ranuras desbloqueadas de esta pieza están ocupadas. Libera una quitando una gema o desbloquea otra."));
        }

        [Test]
        public void Cancel_AfterThePreview_SendsNothingAndKeepsTheInventory()
        {
            Load(5);
            var stash = _store.GetStash().ToArray();
            var loadout = _store.GetLoadout().ToArray();
            _session.Drop(InventoryList.Stash, FortitudeSlot, InventoryList.Loadout, Chest);
            Assert.That(_session.IsConfirming, Is.True);

            _session.Cancel();

            Assert.That(_session.IsConfirming || _session.IsSelecting || _session.LocksMutations, Is.False);
            Assert.That(_session.Request.transactionId, Is.Null);
            AssertNothingSentOrChanged(stash, loadout);
        }

        // --- S5 weapon regression --------------------------------------------------------------------------------------

        [TestCase(4)] [TestCase(5)]
        public async Task Weapon_StillInstallsAtSchema4And5_WithItsOwnConfirmationText(int schema)
        {
            Load(schema);
            Assert.That(_session.Drop(InventoryList.Stash, SwiftnessSlot, InventoryList.Loadout, Rapier), Is.True);
            Assert.That(_session.IsConfirming, Is.True, _session.Message);
            _catalog.TryGet(Swiftness, out var gem); _catalog.TryGet("rapier", out var weapon);
            Assert.That(_session.Confirmation, Is.EqualTo($"¿Engarzar {gem.DisplayName} en {weapon.DisplayName}? Es permanente."));
            _remote.Result = new MoveItemResult
            {
                revision = 10,
                stash = Items(Gem(FortitudeSlot), Gem(FocusSlot)),
                loadout = Items(Piece(Rapier, "rapier", PieceId(Rapier), "{\"gemSocketCount\":1,\"gems\":[" + SocketJson(SwiftnessSlot) + "]}"))
            };

            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(true);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(_session.Message, Is.EqualTo("Gema engarzada."));
            Assert.That(_store.RemoteRevision, Is.EqualTo(10));
            _store.GetLoadout().Single().Instance.Modifiers.Value.TryGetGemSocket(0, out var socket);
            Assert.That(socket.GemLootId, Is.EqualTo(new LootId(Swiftness)));
        }

        // --- Fixture ---------------------------------------------------------------------------------------------------

        /// <summary>
        /// Stash: Swiftness 10, Fortitude 11 and Focus 12 units, a chest without sockets (20) and a helmet whose only socket is
        /// full (21). Loadout (schema 5): rapier 1 socket, shield 2, chest 2 (+1), gloves 1, helmet 1, boots 1. Schema 4 keeps
        /// the rapier and a plain +1 chest, because v4 cannot carry non-weapon sockets.
        /// </summary>
        private void Load(int schema, string[] extraStash = null)
        {
            _repository = new InMemoryLocalProfileRepository();
            Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
            var snapshot = _repository.Snapshot.Clone();
            snapshot.RequiresEquipmentHydration = true;
            var stash = new List<string> { Gem(SwiftnessSlot), Gem(FortitudeSlot), Gem(FocusSlot) };
            var loadout = new List<string> { Piece(Rapier, "rapier", PieceId(Rapier), "{\"gemSocketCount\":1,\"gems\":[null]}") };
            if (schema >= 5)
            {
                stash.Add(Piece(PlainChestSlot, "placeholder_armor", PieceId(PlainChestSlot), null));
                stash.Add(FullHelmet());
                loadout.Add(Piece(Shield, "shield", PieceId(Shield), "{\"gemSocketCount\":2,\"gems\":[null,null]}"));
                loadout.Add(Piece(Chest, "placeholder_armor", PieceId(Chest), "{\"upgradeLevel\":1,\"gemSocketCount\":2,\"gems\":[null,null]}"));
                loadout.Add(Piece(Gloves, "placeholder_gloves", PieceId(Gloves), "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}"));
                loadout.Add(Piece(Helmet, "placeholder_helmet", PieceId(Helmet), "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}"));
                loadout.Add(Piece(Boots, "placeholder_boots", PieceId(Boots), "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}"));
            }
            else
            {
                loadout.Add(Piece(Chest, "placeholder_armor", PieceId(Chest), "{\"upgradeLevel\":1}"));
            }
            if (extraStash != null) stash.AddRange(extraStash);
            var data = new InventoryData { inventorySchemaVersion = schema, revision = 9, currency = 100, stash = Items(stash.ToArray()), loadout = Items(loadout.ToArray()) };
            Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, _catalog, null), Is.True);
            Assert.That(_repository.TrySave(snapshot, out string error), Is.True, error);
            _store = new LocalProfileStore(_repository, Profile, _catalog);
            _services = new GameObject("Gem pieces test services");
            var stashService = _services.AddComponent<InMemoryPlayerStashService>(); stashService.Initialize(_store);
            var loadoutService = _services.AddComponent<InMemoryPlayerLoadoutService>(); loadoutService.Initialize(_store);
            _remote = new RecordingRemote();
            _coordinator = new StashTransferCoordinator(Profile, stashService, loadoutService, _remote, null);
            _session = new TownGemInstallSession(_store, _coordinator, _catalog);
            _store.ProfileCommitted += _ => _commits++;
            _commits = 0;
        }

        private void AssertNothingSentOrChanged(StashItem[] stash, StashItem[] loadout)
        {
            Assert.That(_remote.Calls, Is.Zero);
            Assert.That(_store.GetStash(), Is.EqualTo(stash));
            Assert.That(_store.GetLoadout(), Is.EqualTo(loadout));
            Assert.That(_store.RemoteRevision, Is.EqualTo(9));
            Assert.That(_commits, Is.Zero);
        }

        private static string Hex(int n) => n.ToString("x").PadLeft(24, 'a');
        private static string PieceId(int slot) => Hex(0x100 + slot);
        private static string GemId(int slot) => Hex(0x200 + slot);
        private static string GemLoot(int slot) => slot == SwiftnessSlot ? Swiftness : slot == FortitudeSlot ? Fortitude : Focus;

        private static string Gem(int slot) =>
            "{\"slot\":" + slot + ",\"lootId\":\"" + GemLoot(slot) + "\",\"amount\":1,\"instance\":{\"instanceId\":\"" + GemId(slot) + "\",\"origin\":\"town\"}}";

        private static string SocketJson(int gemSlot) =>
            "{\"instanceId\":\"" + GemId(gemSlot) + "\",\"lootId\":\"" + GemLoot(gemSlot) + "\",\"origin\":\"town\"}";

        private static string FullHelmet() => Piece(FullHelmetSlot, "placeholder_helmet", PieceId(FullHelmetSlot),
            "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[{\"instanceId\":\"" + Hex(0x300) + "\",\"lootId\":\"" + Fortitude + "\",\"origin\":\"town\"}]}");

        private static string Piece(int slot, string lootId, string instanceId, string modifiers) =>
            "{\"slot\":" + slot + ",\"lootId\":\"" + lootId + "\",\"amount\":1,\"instance\":{\"instanceId\":\"" + instanceId + "\"" +
            (modifiers == null ? "" : ",\"modifiers\":" + modifiers) + "}}";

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
