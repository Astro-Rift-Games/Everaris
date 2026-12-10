#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using static Tests.EditMode.Presentation.TownGemFusionSessionTests;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-347 T3 (S5, S6, S7): the Arcanist extraction and the Blacksmith gem removal select one piece (equipped, Inventory or
    /// Stash), preview the exact consequence with an explicit warning, freeze one transaction id per preview, send it once and
    /// resend it unchanged after an unconfirmed outcome. Cancelling changes nothing.
    /// </summary>
    public sealed class TownGemPieceOperationSessionTests
    {
        private const string Swiftness = "GEM_SWIFTNESS_PERFECT";
        private const string Fortitude = "GEM_FORTITUDE_PERFECT";
        private const int RapierSlot = 4, WandSlot = 5, ShieldSlot = 20, BareRapierSlot = 21;
        private static readonly ProfileId Profile = new("49494949494949494949494949494949");

        private LootDefinitionCatalog _catalog;
        private InMemoryLocalProfileRepository _repository;
        private LocalProfileStore _store;
        private GameObject _services;
        private GemOperationRemote _remote;
        private FakeReconcile _reconcile;
        private StashTransferCoordinator _coordinator;
        private TownGemPieceOperationSession _session;
        private int _commits;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Build(TownMerchantType.Arcanist);
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
            if (_services != null) UnityEngine.Object.DestroyImmediate(_services);
        }

        // --- Targets and previews (S5, S6) -----------------------------------------------------------------------------

        [Test]
        public void Targets_Arcanist_ListsEquippedThenInventoryThenStash_WithTheirInstalledGems()
        {
            var targets = _session.Targets();

            Assert.That(_session.Operation, Is.EqualTo(MerchantGemOperation.Extraction));
            Assert.That(targets.Select(t => (t.LootId.Value, t.Location, t.GemCount)), Is.EqualTo(new[]
            {
                ("heavy_armor_breastplate", GemPieceOperationRules.PieceLocation.Equipped, 2),
                ("rapier", GemPieceOperationRules.PieceLocation.Inventory, 2),
                ("magic_wand", GemPieceOperationRules.PieceLocation.Inventory, 1),
                ("shield", GemPieceOperationRules.PieceLocation.Stash, 1),
                ("rapier", GemPieceOperationRules.PieceLocation.Stash, 0)
            }));
            Assert.That(targets[0].EquipmentSlot, Is.EqualTo(EquipmentSlot.Armor));
            Assert.That(targets.Skip(1).Select(t => t.Slot), Is.EqualTo(new[] { RapierSlot, WandSlot, ShieldSlot, BareRapierSlot }));
            AssertUnchanged();
        }

        [Test]
        public void Targets_Blacksmith_ListsMagicWeaponsLikeAnyOtherPiece()
        {
            // TASK-366 (Doc 23 section 9, Doc 25 section 11): the Blacksmith destroys the gems of any compatible piece, physical or magic.
            Build(TownMerchantType.Blacksmith);

            Assert.That(_session.Operation, Is.EqualTo(MerchantGemOperation.Removal));
            Assert.That(_session.Targets().Select(t => t.LootId.Value), Has.Exactly(1).EqualTo("magic_wand"));
            Assert.That(_session.Targets().Count, Is.EqualTo(5));
        }

        [Test]
        public void General_MerchantHasNoGemOperation() =>
            Assert.Throws<ArgumentOutOfRangeException>(() => new TownGemPieceOperationSession(_store, _coordinator, _catalog, TownMerchantType.General));

        [Test]
        public void Extraction_Preview_NoGems_IsRejected_AndAGemmedPieceIsAccepted()
        {
            Assert.That(_session.Preview(Target("rapier", BareRapierSlot)).Reason, Is.EqualTo(GemPieceOperationRules.Reason.NoGemsInstalled));

            var preview = _session.Preview(Target("rapier", RapierSlot));
            Assert.That(preview.CanConfirm, Is.True);
            Assert.That(preview.GemCount, Is.EqualTo(2));
            AssertUnchanged();
        }

        [Test]
        public void Extraction_Preview_FullInventory_RejectsAStashAndAnEquippedPiece_ButNotAnInventoryPiece()
        {
            FillInventory();

            Assert.That(_session.Preview(Target("shield", ShieldSlot)).Reason, Is.EqualTo(GemPieceOperationRules.Reason.InventoryFull),
                "a Stash piece frees no Inventory slot");
            Assert.That(_session.Preview(Target("heavy_armor_breastplate", -1)).Reason, Is.EqualTo(GemPieceOperationRules.Reason.InventoryFull),
                "an equipped piece frees no Inventory slot");
            Assert.That(_session.Preview(Target("magic_wand", WandSlot)).CanConfirm, Is.True, "the destroyed Inventory piece frees its own slot for its one gem");
            Assert.That(_session.Preview(Target("rapier", RapierSlot)).Reason, Is.EqualTo(GemPieceOperationRules.Reason.InventoryFull),
                "two gems need two slots and only the piece's own is free");
        }

        [Test]
        public void Removal_Preview_AcceptsMagicWeaponsAndOtherPieces_AndRejectsNoGems()
        {
            Build(TownMerchantType.Blacksmith);

            Assert.That(_session.Preview(Target("magic_wand", WandSlot)).CanConfirm, Is.True, "the Blacksmith serves magic weapons too (TASK-366)");
            Assert.That(_session.Preview(Target("magic_wand", WandSlot)).GemCount, Is.EqualTo(1));
            Assert.That(_session.Preview(Target("rapier", BareRapierSlot)).Reason, Is.EqualTo(GemPieceOperationRules.Reason.NoGemsInstalled));
            Assert.That(_session.Preview(Target("shield", ShieldSlot)).CanConfirm, Is.True);
            Assert.That(_session.Preview(Target("heavy_armor_breastplate", -1)).GemCount, Is.EqualTo(2));
            FillInventory();
            Assert.That(_session.Preview(Target("shield", ShieldSlot)).CanConfirm, Is.True, "removal creates no object, so a full Inventory never blocks it");
        }

        [Test]
        public void Select_APieceThatIsNotListed_IsRejected_AndSelectingChangesNothing()
        {
            Build(TownMerchantType.Blacksmith);
            var stranger = new TownGemPieceOperationSession.Target(new LootId("magic_wand"), Weapon("magic_wand", 0x1FF, 1, Swiftness),
                GemPieceOperationRules.PieceLocation.Inventory, WandSlot, default, GemSocketPieceKind.Weapon);

            Assert.That(_session.Select(stranger), Is.False, "a piece that is not in the profile is never listed");
            Assert.That(_session.HasSelection, Is.False);
            Assert.That(_session.Select(Target("shield", ShieldSlot)), Is.True);
            Assert.That(_session.HasSelection, Is.True);
            AssertUnchanged();
        }

        // --- Begin, cancel, confirm (S7) -------------------------------------------------------------------------------

        [Test]
        public void Begin_WithoutASelection_AsksForAPiece_AndSendsNothing()
        {
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo(MerchantGemOperationText.SelectPieceHint));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Info));
            AssertUnchanged();
        }

        [TestCase("rapier", RapierSlot, InventoryList.Loadout, false)]
        [TestCase("shield", ShieldSlot, InventoryList.Stash, false)]
        [TestCase("heavy_armor_breastplate", -1, InventoryList.Loadout, true)]
        public void Begin_Extraction_FreezesTheExactRequest_ForEveryPieceLocation(string loot, int slot, InventoryList list, bool equipped)
        {
            var target = Target(loot, slot);
            _session.Select(target);

            Assert.That(_session.Begin(), Is.True, _session.Message);

            var request = _session.Request;
            Assert.That(request.transactionId, Does.Match("^[0-9]+_[0-9a-f]{32}$"));
            Assert.That(request.expectedRevision, Is.EqualTo(7));
            Assert.That(request.instanceId, Is.EqualTo(target.Instance.InstanceId));
            Assert.That(request.equipped, Is.EqualTo(equipped));
            if (equipped) Assert.That(request.equipmentSlot, Is.EqualTo(EquipmentSlot.Armor));
            else Assert.That((request.pieceList, request.pieceSlot), Is.EqualTo((list, slot)));
            Assert.That(_session.IsConfirming, Is.True);
            Assert.That(_remote.ExtractCalls, Is.Zero, "the preview sends nothing");
            AssertUnchanged();
        }

        [Test]
        public void Begin_BlockedPiece_ShowsTheReasonWithoutARequest()
        {
            _session.Select(Target("rapier", BareRapierSlot));
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Esta pieza no tiene gemas instaladas"));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(_session.IsConfirming, Is.False);

            _session.Cancel();
            FillInventory();
            _session.Select(Target("shield", ShieldSlot));
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Inventario lleno: libera espacio en el Inventario para recuperar las gemas (necesitas 1 espacio, hay 0 libres)."));
            AssertUnchanged();
        }

        [Test]
        public void Begin_ANonWeaponPieceNeedsSchemaFive()
        {
            var next = _repository.Snapshot.Clone();
            next.InventorySchemaVersion = 4;
            Assert.That(_repository.TrySave(next, out _), Is.True);
            _session.Select(Target("shield", ShieldSlot));

            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo(MerchantGemOperationText.FailureMessage("INVENTORY_MIGRATION_REQUIRED")));
        }

        [Test]
        public void Cancel_AfterBegin_LeavesNoStateChange_AndAnotherCancelClearsTheSelection()
        {
            _session.Select(Target("rapier", RapierSlot));
            _session.Begin();
            string first = _session.Request.transactionId;

            _session.Cancel();

            Assert.That(_session.IsConfirming, Is.False);
            Assert.That(_session.HasSelection, Is.True, "back to the preview");
            Assert.That(_session.Request.transactionId, Is.Null);
            AssertUnchanged();
            Assert.That(_session.Begin(), Is.True);
            Assert.That(_session.Request.transactionId, Is.Not.EqualTo(first), "a new preview is a new transaction");

            _session.Cancel();
            _session.Cancel();
            Assert.That(_session.HasSelection, Is.False);
            AssertUnchanged();
        }

        [Test]
        public async Task Extraction_Confirm_Success_RecoversTheGemsWithTheirIdentity_AndDestroysThePiece()
        {
            var rapier = Target("rapier", RapierSlot);
            _session.Select(rapier);
            _session.Begin();
            string transactionId = _session.Request.transactionId;
            var recovered = new[] { Gem(Swiftness, 0, 0x201), Gem(Fortitude, 1, 0x202) };
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Success(new GemOperationResult
            {
                revision = 8, loadout = Data(recovered.Concat(_store.GetLoadout().Where(i => i.Slot != RapierSlot))), stash = Data(_store.GetStash()),
                destroyedInstanceId = rapier.Instance.InstanceId
            }));

            await _session.ConfirmAsync();

            Assert.That(_remote.ExtractCalls, Is.EqualTo(1));
            Assert.That(_remote.PieceRequests[0].transactionId, Is.EqualTo(transactionId));
            Assert.That(_store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_store.GetLoadout().Any(i => i.Instance?.InstanceId == rapier.Instance.InstanceId), Is.False, "the piece is destroyed");
            Assert.That(_store.GetLoadout().Where(i => i.GemInstance.IsPresent).Select(i => i.GemInstance.InstanceId),
                Is.EquivalentTo(new[] { Hex(0x201), Hex(0x202) }));
            Assert.That(_session.Message, Is.EqualTo("Gemas recuperadas en el Inventario; el equipo se destruyó."));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(_session.HasSelection || _session.IsConfirming || _session.CanRetry, Is.False);
        }

        [Test]
        public async Task Extraction_OfAnEquippedPiece_TakesThePreparedEquipmentFromTheResult()
        {
            var armor = Target("heavy_armor_breastplate", -1);
            _session.Select(armor);
            _session.Begin();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Success(new GemOperationResult
            {
                revision = 8, loadout = Data(new[] { Gem(Swiftness, 0, 0x201), Gem(Fortitude, 1, 0x202) }.Concat(_store.GetLoadout())),
                stash = Data(_store.GetStash()), preparedEquipment = PreparedEquipmentData.FromLoadout(default)
            }));

            await _session.ConfirmAsync();

            Assert.That(_store.GetPreparedEquipment().GetInstance(EquipmentSlot.Armor), Is.Null, "an equipped extraction empties the slot");
            Assert.That(_store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Success));
        }

        [Test]
        public async Task Removal_Confirm_Success_KeepsThePieceWhereItIs_AndDestroysTheGems()
        {
            Build(TownMerchantType.Blacksmith);
            var shield = Target("shield", ShieldSlot);
            _session.Select(shield);
            Assert.That(_session.Begin(), Is.True);
            var cleaned = new StashItem(new LootId("shield"), 1, ShieldSlot, Shield(0x105, 2));
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Success(new GemOperationResult
            {
                revision = 8, loadout = Data(_store.GetLoadout()), stash = Data(_store.GetStash().Where(i => i.Slot != ShieldSlot).Append(cleaned)),
                destroyedGemCount = 1
            }));

            await _session.ConfirmAsync();

            Assert.That(_remote.RemoveCalls, Is.EqualTo(1));
            Assert.That(_remote.ExtractCalls, Is.Zero);
            var kept = _store.GetStash().Single(i => i.Slot == ShieldSlot);
            Assert.That(kept.Instance.InstanceId, Is.EqualTo(shield.Instance.InstanceId), "the piece keeps its identity and location");
            Assert.That(GemInstallSocketCounter.CountOccupied(kept.Instance), Is.Zero);
            Assert.That(kept.Instance.GemSocketCount, Is.EqualTo(2), "the unlocked sockets are kept");
            Assert.That(_session.Message, Is.EqualTo("Gemas destruidas; el equipo se conserva."));
        }

        [Test]
        public async Task Confirm_WhileInFlight_IsIgnored_AndTheRequestIsSentOnce()
        {
            _session.Select(Target("rapier", RapierSlot));
            _session.Begin();
            _remote.Gate = new TaskCompletionSource<bool>();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure("INSTANCE_MISMATCH"));

            var first = _session.ConfirmAsync();
            Assert.That(_session.IsPending, Is.True);
            Assert.That(_session.Message, Is.EqualTo("Extrayendo gemas…"));
            await _session.ConfirmAsync();
            Assert.That(_session.Select(Target("shield", ShieldSlot)), Is.False, "the selection is locked while the request is in flight");
            _session.Cancel();
            Assert.That(_session.HasSelection, Is.True, "cancel is ignored while in flight");
            Assert.That(_remote.ExtractCalls, Is.EqualTo(1));

            _remote.Gate.SetResult(true);
            await first;
            Assert.That(_remote.ExtractCalls, Is.EqualTo(1));
        }

        [TestCase("NO_GEMS_INSTALLED", "Esta pieza no tiene gemas instaladas")]
        [TestCase("GEM_REMOVE_WRONG_MERCHANT", "El Herrero no pudo quitar las gemas de esta pieza")]
        [TestCase("INVENTORY_FULL", "Inventario lleno: libera espacio en el Inventario para recibir las gemas.")]
        [TestCase("INSTANCE_MISMATCH", "El objeto ya no está disponible")]
        [TestCase("REVISION_CONFLICT", "El inventario cambió. Prepara la operación de nuevo.")]
        [TestCase("SOMETHING_ELSE", "No se pudo completar la operación. Vuelve a iniciar sesión o contacta con soporte.")]
        public async Task Confirm_DefinitiveRejection_ShowsTheMappedMessage_ChangesNothing_AndIsNotRetried(string code, string message)
        {
            _session.Select(Target("rapier", RapierSlot));
            _session.Begin();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure(code));

            await _session.ConfirmAsync();

            Assert.That(_session.Message, Is.EqualTo(message));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(_session.CanRetry, Is.False);
            Assert.That(_store.RemoteRevision, Is.EqualTo(7));
            Assert.That(_commits, Is.Zero);
        }

        [TestCase(TownMerchantType.Arcanist, "No se pudo extraer")]
        [TestCase(TownMerchantType.Blacksmith, "No se pudieron destruir las gemas")]
        public async Task ConfirmedRejection_ARejectionOfTheSentRequestNamesTheOperation_AndRepeatsTheInlineMessage(TownMerchantType merchant, string title)
        {
            Build(merchant);
            var raised = new List<MerchantRejectionNotice>();
            _session.ConfirmedRejection += raised.Add;
            _session.Select(Target("rapier", RapierSlot));
            _session.Begin();
            Assert.That(raised, Is.Empty, "freezing the request sends nothing");
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure("INSTANCE_MISMATCH"));

            await _session.ConfirmAsync();

            Assert.That(raised, Has.Count.EqualTo(1));
            Assert.That(raised[0].Title, Is.EqualTo(title));
            Assert.That(raised[0].Body, Is.EqualTo("El objeto ya no está disponible"));
            Assert.That(raised[0].Body, Is.EqualTo(_session.Message));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task Retry_AfterATransportFailure_ResendsTheSameRequestAndTransactionId(bool reconcileSucceeds)
        {
            _reconcile.Succeeds = reconcileSucceeds;
            var rapier = Target("rapier", RapierSlot);
            _session.Select(rapier);
            _session.Begin();
            var frozen = _session.Request;
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Crash());

            await _session.ConfirmAsync();

            Assert.That(_session.CanRetry, Is.True, _session.Message);
            Assert.That(_session.Message, Is.EqualTo(reconcileSucceeds ? MerchantGemOperationText.UnconfirmedMessage : MerchantGemOperationText.UnsyncedMessage));

            _remote.Replies.Enqueue(GemOperationRemote.Reply.Success(new GemOperationResult
            {
                alreadySecured = true, revision = 8, loadout = Data(_store.GetLoadout().Where(i => i.Slot != RapierSlot)), stash = Data(_store.GetStash())
            }));
            await _session.RetryAsync();

            Assert.That(_remote.ExtractCalls, Is.EqualTo(2));
            Assert.That(_remote.PieceRequests[1].transactionId, Is.EqualTo(frozen.transactionId), "a retry resends the same transaction");
            Assert.That(_remote.PieceRequests[1].instanceId, Is.EqualTo(frozen.instanceId));
            Assert.That(_remote.PieceRequests[1].expectedRevision, Is.EqualTo(frozen.expectedRevision));
            Assert.That(_store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_session.CanRetry, Is.False);
        }

        [Test]
        public async Task AnotherGemOperationInFlight_BlocksBegin_UntilItEnds()
        {
            _session.Select(Target("rapier", RapierSlot));
            _remote.InstallGate = new TaskCompletionSource<bool>();

            var install = _coordinator.InstallGemAsync(new InstallGemRequest { expectedRevision = 7 }, _store);

            Assert.That(_session.IsPending, Is.True);
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo(MerchantGemOperationText.BusyMessage));

            _remote.InstallGate.SetResult(true);
            await install;
            Assert.That(_session.IsPending, Is.False);
            Assert.That(_session.Begin(), Is.True);
        }

        [Test]
        public void ProfileCommit_RemovesADestroyedPieceFromTheSelection()
        {
            _session.Select(Target("rapier", RapierSlot));
            Assert.That(_session.HasSelection, Is.True);

            var applied = _store.ApplyConfirmedUpgrade(new UpgradeItemResult
            {
                revision = 9, currency = 500, loadout = Data(_store.GetLoadout().Where(i => i.Slot != RapierSlot)), stash = Data(_store.GetStash()),
                preparedEquipment = PreparedEquipmentData.FromLoadout(_store.GetPreparedEquipment())
            }, _store.RemoteRevision);

            Assert.That(applied, Is.EqualTo(StashOperationResult.Success));
            Assert.That(_session.HasSelection, Is.False);
        }

        // --- Fixture --------------------------------------------------------------------------------------------------

        private void Build(TownMerchantType merchant)
        {
            _session?.Dispose();
            if (_services != null) UnityEngine.Object.DestroyImmediate(_services);
            _repository = new InMemoryLocalProfileRepository();
            Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
            var next = _repository.Snapshot.Clone();
            next.InventorySchemaVersion = 5;
            next.RemoteRevision = 7;
            next.Currency = 500;
            next.Loadout.Add(new StashItem(new LootId("rapier"), 1, RapierSlot, Weapon("rapier", 0x101, 2, Swiftness, Fortitude)));
            next.Loadout.Add(new StashItem(new LootId("magic_wand"), 1, WandSlot, Weapon("magic_wand", 0x102, 1, Swiftness)));
            next.Stash.Add(new StashItem(new LootId("shield"), 1, ShieldSlot, Shield(0x105, 2, Fortitude)));
            next.Stash.Add(new StashItem(new LootId("rapier"), 1, BareRapierSlot, Weapon("rapier", 0x106, 2)));
            next.PreparedEquipment = default(PreparedEquipmentLoadout).With(EquipmentSlot.Armor, new LootId("heavy_armor_breastplate"),
                Armor(0x107, 2, Swiftness, Fortitude));
            Assert.That(_repository.TrySave(next, out string error), Is.True, error);
            _store = new LocalProfileStore(_repository, Profile, _catalog);
            _services = new GameObject("Gem piece test services");
            var stash = _services.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
            var loadout = _services.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
            _remote = new GemOperationRemote();
            _reconcile = new FakeReconcile();
            _coordinator = new StashTransferCoordinator(Profile, stash, loadout, _remote, _reconcile);
            _session = new TownGemPieceOperationSession(_store, _coordinator, _catalog, merchant);
            _commits = 0;
            _store.ProfileCommitted += _ => _commits++;
        }

        /// <summary>Fills the Inventory (loadout list) to its capacity, keeping the pieces where they are.</summary>
        private void FillInventory()
        {
            var next = _repository.Snapshot.Clone();
            for (int slot = 0; slot < LocalProfileSnapshot.MaxLoadoutSlots; slot++)
                if (next.Loadout.All(i => i.Slot != slot)) next.Loadout.Add(new StashItem(new LootId("RES_BLACK_IRON"), 1, slot));
            Assert.That(_repository.TrySave(next, out string error), Is.True, error);
            _commits = 0;
        }

        private TownGemPieceOperationSession.Target Target(string loot, int slot) =>
            _session.Targets().Single(t => t.LootId.Value == loot && (slot < 0 ? t.IsEquipped : !t.IsEquipped && t.Slot == slot));

        private void AssertUnchanged()
        {
            Assert.That(_store.RemoteRevision, Is.EqualTo(7));
            Assert.That(_store.GetCurrency(), Is.EqualTo(500));
            Assert.That(_commits, Is.Zero);
            Assert.That(_remote.ExtractCalls + _remote.RemoveCalls, Is.Zero, "nothing is sent before the explicit confirmation");
        }

        private EquipmentInstance Weapon(string lootId, int n, int sockets, params string[] gems)
        {
            Assert.That(_catalog.TryGet(lootId, out var definition), Is.True);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, sockets, out var set, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, definition.WeaponDefinition.NaturalScalingAttribute, set, out var modifiers, out error),
                Is.True, error);
            return Install(new EquipmentInstance(Hex(n), modifiers), n, gems);
        }

        private EquipmentInstance Shield(int n, int sockets, params string[] gems)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Shield, sockets, out var set, out string error), Is.True, error);
            return Install(new EquipmentInstance(Hex(n), null, 0, set), n, gems);
        }

        private EquipmentInstance Armor(int n, int sockets, params string[] gems)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, sockets, out var set, out string error), Is.True, error);
            return Install(new EquipmentInstance(Hex(n), null, 0, set), n, gems);
        }

        private EquipmentInstance Install(EquipmentInstance piece, int n, string[] gems)
        {
            for (int i = 0; i < gems.Length; i++)
            {
                Assert.That(_catalog.TryGet(gems[i], out var gem), Is.True);
                Assert.That(GemInstance.TryCreate(Hex(0x300 + n * 4 + i), GemOrigin.Town, GemType.None, out var identity, out string error), Is.True, error);
                Assert.That(piece.TryInstallGem(gem, identity, out piece, out var failure), Is.True, failure.ToString());
            }
            return piece;
        }
    }
}
#endif
