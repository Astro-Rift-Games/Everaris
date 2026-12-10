#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-347 T3 (S1, S2, S7): the Arcanist fusion intention selects exactly three gems, previews the output, the Gold and the
    /// capacity without mutating anything, freezes one transaction id per preview, sends it once and resends it unchanged after
    /// an unconfirmed outcome.
    /// </summary>
    public sealed class TownGemFusionSessionTests
    {
        private const string Fragment = "GEM_SWIFTNESS_FRAGMENT";
        private const string Shard = "GEM_SWIFTNESS_SHARD";
        private const string Tier3 = "GEM_SWIFTNESS_GEM";
        private const string Perfect = "GEM_SWIFTNESS_PERFECT";
        private const string Special = "GEM_STABILITY_GEM";
        private const string FireGem = "GEM_FIRE_GEM";
        private const int LegacyStackSlot = 24;
        private static readonly ProfileId Profile = new("49494949494949494949494949494949");

        private LootDefinitionCatalog _catalog;
        private InMemoryLocalProfileRepository _repository;
        private LocalProfileStore _store;
        private GameObject _services;
        private GemOperationRemote _remote;
        private FakeReconcile _reconcile;
        private StashTransferCoordinator _coordinator;
        private TownGemFusionSession _session;
        private int _commits;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Build(snapshot =>
            {
                snapshot.Loadout.Add(Gem(Fragment, 0, 0x10));
                snapshot.Loadout.Add(Gem(Fragment, 1, 0x11));
                snapshot.Stash.Add(Gem(Fragment, 10, 0x12));   // third matching fragment
                snapshot.Stash.Add(Gem(Shard, 11, 0x13));      // different size
                snapshot.Stash.Add(Gem(Perfect, 12, 0x14));
                snapshot.Stash.Add(Gem(Perfect, 13, 0x15));
                snapshot.Stash.Add(Gem(Perfect, 14, 0x16));
                snapshot.Stash.Add(Gem(Special, 15, 0x17));
                snapshot.Stash.Add(Gem(Special, 16, 0x18));
                snapshot.Stash.Add(Gem(Special, 17, 0x19));
                snapshot.Stash.Add(Gem(Tier3, 18, 0x1A));
                snapshot.Stash.Add(Gem(Tier3, 19, 0x1B));
                snapshot.Stash.Add(Gem(Tier3, 20, 0x1C));
                snapshot.Stash.Add(Gem(FireGem, 21, 0x1D));
                snapshot.Stash.Add(Gem(FireGem, 22, 0x1E));
                snapshot.Stash.Add(Gem(FireGem, 23, 0x1F));
                snapshot.Stash.Add(new StashItem(new LootId(Fragment), 4, LegacyStackSlot)); // legacy stack: no identity, never fusable
            });
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
            if (_services != null) UnityEngine.Object.DestroyImmediate(_services);
        }

        // --- Selection and preview (S1, S2) ----------------------------------------------------------------------------

        [Test]
        public void Candidates_ListInventoryFirst_OnlyGemsWithIdentity_AndNeverLegacyStacks()
        {
            var candidates = _session.Candidates();

            Assert.That(candidates.Select(c => (c.List, c.Slot)).Take(2), Is.EqualTo(new[] { (InventoryList.Loadout, 0), (InventoryList.Loadout, 1) }));
            Assert.That(candidates.Count, Is.EqualTo(10), "every identified conventional gem (no elemental or special), not the 4-unit legacy stack");
            Assert.That(candidates.Any(c => c.List == InventoryList.Stash && c.Slot == 24), Is.False);
            Assert.That(candidates.All(c => !c.IsSelected), Is.True);
            AssertUnchanged();
        }

        [Test]
        public void Toggle_SelectsAndDeselects_AndNeverTakesAFourthGem()
        {
            Assert.That(Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10)), Is.True);
            Assert.That(_session.SelectedCount, Is.EqualTo(3));
            Assert.That(_session.Toggle(InventoryList.Stash, 11), Is.False, "a fourth gem is ignored");
            Assert.That(_session.SelectedCount, Is.EqualTo(3));

            Assert.That(_session.Toggle(InventoryList.Loadout, 1), Is.True, "toggling a selected gem deselects it");
            Assert.That(_session.SelectedCount, Is.EqualTo(2));
            Assert.That(_session.Candidates().Count(c => c.IsSelected), Is.EqualTo(2));
            Assert.That(_session.Toggle(InventoryList.Stash, 24), Is.False, "a legacy stack has no identity");
            Assert.That(_session.Toggle(InventoryList.Stash, 99), Is.False, "an empty slot is not a gem");
            AssertUnchanged();
        }

        [TestCase(0)]
        [TestCase(2)]
        public void Preview_WithFewerThanThreeGems_AsksForMore_AndCannotBegin(int selected)
        {
            var picks = new[] { (InventoryList.Loadout, 0), (InventoryList.Loadout, 1) }.Take(selected).ToArray();
            Toggle(picks);

            var preview = _session.Preview();

            Assert.That(preview.Block, Is.EqualTo(TownGemFusionSession.Block.NeedMoreGems));
            Assert.That(preview.CanConfirm, Is.False);
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.IsConfirming, Is.False);
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Info));
            AssertUnchanged();
        }

        [Test]
        public void Preview_ThreeFragments_ShowsTheShardTheGoldAndNoSecondary()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));

            var preview = _session.Preview();

            Assert.That(preview.CanConfirm, Is.True);
            Assert.That(preview.OutputLootId, Is.EqualTo(Shard));
            Assert.That(preview.GoldCost, Is.EqualTo(50));
            Assert.That(preview.SecondaryPercent, Is.Zero, "only a conventional Perfect rolls a spontaneous secondary");
            AssertUnchanged();
        }

        [Test]
        public void Preview_ThreeConventionalGems_ShowsThePerfectAnd15PercentSecondary()
        {
            Toggle((InventoryList.Stash, 18), (InventoryList.Stash, 19), (InventoryList.Stash, 20));

            var preview = _session.Preview();

            Assert.That(preview.CanConfirm, Is.True);
            Assert.That(preview.OutputLootId, Is.EqualTo(Perfect));
            Assert.That(preview.GoldCost, Is.EqualTo(350));
            Assert.That(preview.SecondaryPercent, Is.EqualTo(15));
            Assert.That(MerchantGemOperationText.FusionPreviewLines("Perfecta", preview.GoldCost, preview.SecondaryPercent),
                Does.Contain("15% de probabilidad de obtener un efecto secundario"));
        }

        // TASK-362 S2 + gem UI P2 S6: elemental and special gems are not offered, so they cannot even be selected; nothing is sent.
        [TestCase(15, 16, 17)]   // special gems never fuse
        [TestCase(21, 22, 23)]   // elemental gems have a single size and never fuse
        public void ElementalAndSpecialGems_AreNotCandidates_CannotBeSelected_AndNothingIsSent(int a, int b, int c)
        {
            var offered = _session.Candidates().Select(x => (x.List, x.Slot)).ToList();
            foreach (int slot in new[] { a, b, c }) Assert.That(offered.Contains((InventoryList.Stash, slot)), Is.False);

            Assert.That(_session.Toggle(InventoryList.Stash, a), Is.False);
            Assert.That(_session.Toggle(InventoryList.Stash, b), Is.False);
            Assert.That(_session.Toggle(InventoryList.Stash, c), Is.False);

            Assert.That(_session.SelectedCount, Is.Zero);
            Assert.That(_session.Preview().Block, Is.EqualTo(TownGemFusionSession.Block.NeedMoreGems));
            Assert.That(_session.Begin(), Is.False);
            AssertUnchanged();
        }

        [Test]
        public void Preview_DifferentSizes_IsMismatch_AndBeginShowsTheReasonWithoutSending()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 11));

            Assert.That(_session.Preview().Block, Is.EqualTo(TownGemFusionSession.Block.Mismatch));
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Las 3 gemas deben ser del mismo tipo y tamaño"));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            AssertUnchanged();
        }

        [Test]
        public void Preview_PerfectGems_IsMaxSize()
        {
            Toggle((InventoryList.Stash, 12), (InventoryList.Stash, 13), (InventoryList.Stash, 14));

            Assert.That(_session.Preview().Block, Is.EqualTo(TownGemFusionSession.Block.MaxSize));
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Las gemas Perfectas, elementales y especiales no se pueden fusionar"));
            AssertUnchanged();
        }

        [Test]
        public void Preview_FullInventoryWithAllInputsInTheStash_IsInventoryFull_ButAnInventoryInputFreesTheSlot()
        {
            int last = LocalProfileSnapshot.MaxLoadoutSlots - 1;
            Build(snapshot =>
            {
                for (int slot = 0; slot < last; slot++) snapshot.Loadout.Add(new StashItem(new LootId("RES_BLACK_IRON"), 1, slot));
                snapshot.Loadout.Add(Gem(Fragment, last, 0x10));
                snapshot.Stash.Add(Gem(Fragment, 10, 0x11));
                snapshot.Stash.Add(Gem(Fragment, 11, 0x12));
                snapshot.Stash.Add(Gem(Fragment, 12, 0x13));
            });

            Toggle((InventoryList.Stash, 10), (InventoryList.Stash, 11), (InventoryList.Stash, 12));
            Assert.That(_session.Preview().Block, Is.EqualTo(TownGemFusionSession.Block.InventoryFull));
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Inventario lleno: libera 1 espacio en el Inventario para recibir la gema fusionada."));

            _session.Cancel();
            Toggle((InventoryList.Loadout, last), (InventoryList.Stash, 10), (InventoryList.Stash, 11));
            Assert.That(_session.Preview().CanConfirm, Is.True, "the consumed Inventory gem frees its own slot");
        }

        [Test]
        public void Preview_WithoutEnoughGold_IsInsufficientGold_AndNamesTheShortfall()
        {
            Build(snapshot =>
            {
                snapshot.Currency = 40;
                snapshot.Loadout.Add(Gem(Fragment, 0, 0x10));
                snapshot.Loadout.Add(Gem(Fragment, 1, 0x11));
                snapshot.Loadout.Add(Gem(Fragment, 2, 0x12));
            });
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Loadout, 2));

            var preview = _session.Preview();

            Assert.That(preview.Block, Is.EqualTo(TownGemFusionSession.Block.InsufficientGold));
            Assert.That(preview.MissingGold, Is.EqualTo(10));
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Oro insuficiente: te faltan 10 Oro"));
            Assert.That(_remote.FuseCalls, Is.Zero);
        }

        [Test]
        public void Begin_WhileTheEquipmentIsStillLoading_SaysToWait_NotThatTheInventoryIsOld()
        {
            Build(snapshot =>
            {
                snapshot.RequiresEquipmentHydration = true;
                snapshot.Loadout.Add(Gem(Fragment, 0, 0x10));
                snapshot.Loadout.Add(Gem(Fragment, 1, 0x11));
                snapshot.Loadout.Add(Gem(Fragment, 2, 0x12));
            });
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Loadout, 2));

            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Tu inventario aún se está cargando. Espera un momento y vuelve a intentarlo."));
            Assert.That(_remote.FuseCalls, Is.Zero);
        }

        // --- Begin, cancel and confirm (S7) ----------------------------------------------------------------------------

        [Test]
        public void Begin_FreezesTheExactRequest_WithATimestampedTransactionId_AndSendsNothing()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));

            Assert.That(_session.Begin(), Is.True, _session.Message);

            Assert.That(_session.IsConfirming, Is.True);
            var request = _session.Request;
            Assert.That(request.transactionId, Does.Match("^[0-9]+_[0-9a-f]{32}$"));
            Assert.That(request.expectedRevision, Is.EqualTo(7));
            Assert.That(request.gems.Select(g => (g.list, g.slot, g.lootId, g.instanceId)), Is.EqualTo(new[]
            {
                (InventoryList.Loadout, 0, Fragment, Hex(0x10)),
                (InventoryList.Loadout, 1, Fragment, Hex(0x11)),
                (InventoryList.Stash, 10, Fragment, Hex(0x12))
            }));
            AssertUnchanged();
        }

        [Test]
        public void Begin_AfterACancel_GeneratesAnotherTransactionId()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            string first = _session.Request.transactionId;
            _session.Cancel();
            Assert.That(_session.Begin(), Is.True);

            Assert.That(_session.Request.transactionId, Is.Not.EqualTo(first), "a new preview is a new transaction");
        }

        [Test]
        public void Cancel_AfterBegin_LeavesNoStateChange_AndAnotherCancelClearsTheSelection()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();

            _session.Cancel();

            Assert.That(_session.IsConfirming, Is.False);
            Assert.That(_session.Request.transactionId, Is.Null);
            Assert.That(_session.SelectedCount, Is.EqualTo(3), "back to the preview");
            AssertUnchanged();

            _session.Cancel();
            Assert.That(_session.SelectedCount, Is.Zero);
            AssertUnchanged();
        }

        [Test]
        public async Task Confirm_Success_AppliesTheAuthoritativeResult_AndSendsExactlyOnce()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            string transactionId = _session.Request.transactionId;
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Success(new GemOperationResult
            {
                revision = 8, currency = 450,
                loadout = Data(new[] { Gem(Shard, 0, 0x90) }),
                stash = Data(AuthoritativeStash().Where(i => i.Slot != 10)),
                fusedGem = new GemOperationResult.FusedGem { list = "loadout", slot = 0, lootId = Shard, instanceId = Hex(0x90), origin = "town" },
                goldSpent = 50
            }));

            await _session.ConfirmAsync();

            Assert.That(_remote.FuseCalls, Is.EqualTo(1));
            Assert.That(_remote.FuseRequests[0].transactionId, Is.EqualTo(transactionId));
            Assert.That(_store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_store.GetCurrency(), Is.EqualTo(450));
            Assert.That(_store.GetLoadout().Select(i => (i.LootId.Value, i.GemInstance.InstanceId)), Is.EqualTo(new[] { (Shard, Hex(0x90)) }));
            Assert.That(_store.GetStash().Any(i => i.Slot == 10), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Fusión completada: la gema nueva está en tu Inventario."));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(_session.SelectedCount, Is.Zero);
            Assert.That(_session.IsConfirming || _session.CanRetry || _session.IsPending, Is.False);
        }

        [Test]
        public async Task Confirm_WhileInFlight_IsIgnored_AndTheRequestIsSentOnce()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            _remote.Gate = new TaskCompletionSource<bool>();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure("GEM_FUSION_MISMATCH"));

            var first = _session.ConfirmAsync();
            Assert.That(_session.IsPending, Is.True);
            Assert.That(_session.Message, Is.EqualTo("Fusionando gemas…"));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Progress));
            await _session.ConfirmAsync();
            Assert.That(_session.Toggle(InventoryList.Stash, 11), Is.False, "the selection is locked while the request is in flight");
            Assert.That(_remote.FuseCalls, Is.EqualTo(1));

            _remote.Gate.SetResult(true);
            await first;
            Assert.That(_remote.FuseCalls, Is.EqualTo(1));
            Assert.That(_session.IsPending, Is.False);
        }

        [Test]
        public async Task Confirm_WithoutBegin_SendsNothing()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));

            await _session.ConfirmAsync();

            AssertUnchanged();
        }

        [TestCase("INSUFFICIENT_FUNDS", "Oro insuficiente para esta operación")]
        [TestCase("INVENTORY_FULL", "Inventario lleno: libera espacio en el Inventario para recibir las gemas.")]
        [TestCase("GEM_FUSION_INVALID_INPUT", "Selecciona exactamente 3 gemas válidas")]
        [TestCase("GEM_FUSION_MISMATCH", "Las 3 gemas deben ser del mismo tipo y tamaño")]
        [TestCase("GEM_FUSION_MAX_SIZE", "Las gemas Perfectas, elementales y especiales no se pueden fusionar")]
        [TestCase("INSTANCE_MISMATCH", "El objeto ya no está disponible")]
        [TestCase("RESERVATION_PENDING", "Tu inventario está reservado para una Raid y no se puede modificar. Espera a que termine la Raid.")]
        [TestCase("SOMETHING_ELSE", "No se pudo completar la operación. Vuelve a iniciar sesión o contacta con soporte.")]
        public async Task Confirm_DefinitiveRejection_ShowsTheMappedMessage_ChangesNothing_AndIsNotRetried(string code, string message)
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure(code));

            await _session.ConfirmAsync();

            Assert.That(_session.Message, Is.EqualTo(message));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(_session.CanRetry, Is.False, "a definitive rejection is previewed again with a new transaction id");
            Assert.That(_session.IsConfirming, Is.False);
            Assert.That(_remote.FuseCalls, Is.EqualTo(1));
            Assert.That(_store.RemoteRevision, Is.EqualTo(7));
            Assert.That(_store.GetCurrency(), Is.EqualTo(500));
            Assert.That(_commits, Is.Zero);
        }

        [TestCase(true)]    // a working reread: the unknown outcome is reported as a sync
        [TestCase(false)]   // a failed reread: the player is told it could not sync
        public async Task Retry_AfterATransportFailure_ResendsTheSameRequestAndTransactionId(bool reconcileSucceeds)
        {
            _reconcile.Succeeds = reconcileSucceeds;
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            var frozen = _session.Request;
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Crash());

            await _session.ConfirmAsync();

            Assert.That(_session.CanRetry, Is.True, _session.Message);
            Assert.That(_session.IsConfirming, Is.False);
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(_session.Message, Is.EqualTo(reconcileSucceeds ? MerchantGemOperationText.UnconfirmedMessage : MerchantGemOperationText.UnsyncedMessage));
            Assert.That(_session.Request.transactionId, Is.EqualTo(frozen.transactionId));

            _remote.Replies.Enqueue(GemOperationRemote.Reply.Success(new GemOperationResult
            {
                alreadySecured = true, revision = 8, currency = 450, loadout = Data(new[] { Gem(Shard, 0, 0x90) }),
                stash = Data(AuthoritativeStash().Where(i => i.Slot != 10))
            }));
            await _session.RetryAsync();

            Assert.That(_remote.FuseCalls, Is.EqualTo(2));
            Assert.That(_remote.FuseRequests[1].transactionId, Is.EqualTo(_remote.FuseRequests[0].transactionId), "a retry resends the same transaction");
            Assert.That(_remote.FuseRequests[1].expectedRevision, Is.EqualTo(_remote.FuseRequests[0].expectedRevision));
            Assert.That(_remote.FuseRequests[1].gems.Select(g => g.instanceId), Is.EqualTo(_remote.FuseRequests[0].gems.Select(g => g.instanceId)));
            Assert.That(_store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_session.CanRetry, Is.False);
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Success));
        }

        [Test]
        public async Task Cancel_AfterAnUnconfirmedOutcome_DropsTheRetry_AndANewBeginUsesANewTransaction()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            string first = _session.Request.transactionId;
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Crash());
            await _session.ConfirmAsync();
            Assert.That(_session.CanRetry, Is.True);

            _session.Cancel();
            Assert.That(_session.CanRetry, Is.False);
            await _session.RetryAsync();
            Assert.That(_remote.FuseCalls, Is.EqualTo(1), "a dropped retry sends nothing");

            Assert.That(_session.Begin(), Is.True);
            Assert.That(_session.Request.transactionId, Is.Not.EqualTo(first));
        }

        // --- Confirmed rejection notice (Town rejection popup, audit C6) ----------------------------------------------

        [Test]
        public void ConfirmedRejection_IsNotRaisedByTheChecksThatRunBeforeAnythingIsSent()
        {
            var raised = new List<MerchantRejectionNotice>();
            bool canMutate = true;
            _session.Dispose();
            _session = new TownGemFusionSession(_store, _coordinator, () => canMutate);
            _session.ConfirmedRejection += raised.Add;

            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1));
            Assert.That(_session.Begin(), Is.False, "fewer than three gems: a hint");
            Toggle((InventoryList.Stash, 10));
            canMutate = false;
            Assert.That(_session.Begin(), Is.False, "the Ready lock closes the gate");
            Assert.That(_session.Message, Is.EqualTo(MerchantGemOperationText.BuildLockedMessage));
            canMutate = true;
            Assert.That(_session.Begin(), Is.True);
            Assert.That(_session.IsConfirming, Is.True);

            Assert.That(raised, Is.Empty, "nothing was sent, so nothing was rejected by the backend");
            AssertUnchanged();
        }

        [Test]
        public async Task ConfirmedRejection_ABackendRejectionRaisesOneNoticeWithTheInlineMessage()
        {
            var raised = new List<MerchantRejectionNotice>();
            _session.ConfirmedRejection += raised.Add;
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure("GEM_FUSION_MISMATCH"));

            await _session.ConfirmAsync();

            Assert.That(raised, Has.Count.EqualTo(1));
            Assert.That(raised[0].Title, Is.EqualTo("No se pudo fusionar"));
            Assert.That(raised[0].Body, Is.EqualTo("Las 3 gemas deben ser del mismo tipo y tamaño"));
            Assert.That(raised[0].Body, Is.EqualTo(_session.Message), "the popup repeats the persistent inline line");
        }

        [Test]
        public async Task ConfirmedRejection_AnUnconfirmedTransportFailureRaisesTheNoticeToo()
        {
            var raised = new List<MerchantRejectionNotice>();
            _session.ConfirmedRejection += raised.Add;
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Crash());

            await _session.ConfirmAsync();

            Assert.That(raised, Has.Count.EqualTo(1));
            Assert.That(raised[0].Body, Is.EqualTo(MerchantGemOperationText.UnconfirmedMessage));
        }

        [Test]
        public async Task ConfirmedRejection_ASuccessRaisesNothing()
        {
            var raised = new List<MerchantRejectionNotice>();
            _session.ConfirmedRejection += raised.Add;
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Success(new GemOperationResult
            {
                revision = 8, currency = 450, loadout = Data(new[] { Gem(Shard, 0, 0x90) }),
                stash = Data(AuthoritativeStash().Where(i => i.Slot != 10)),
                fusedGem = new GemOperationResult.FusedGem { list = "loadout", slot = 0, lootId = Shard, instanceId = Hex(0x90), origin = "town" },
                goldSpent = 50
            }));

            await _session.ConfirmAsync();

            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(raised, Is.Empty);
        }

        [Test]
        public void ConfirmedRejection_ARevisionConflictWhileConfirmingIsABeforeSendRejection()
        {
            var raised = new List<MerchantRejectionNotice>();
            _session.ConfirmedRejection += raised.Add;
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();

            _store.ApplyConfirmedUpgrade(new UpgradeItemResult
            {
                revision = 9, currency = 500, loadout = Data(_store.GetLoadout().Where(i => i.Slot != 1)), stash = Data(AuthoritativeStash()),
                preparedEquipment = PreparedEquipmentData.FromLoadout(_store.GetPreparedEquipment())
            }, _store.RemoteRevision);

            Assert.That(_session.Message, Is.EqualTo("El inventario cambió. Prepara la operación de nuevo."), "the inline rejection shows");
            Assert.That(raised, Is.Empty, "but nothing was sent, so no popup");
        }

        [Test]
        public async Task ConfirmedRejection_ARevisionConflictAfterConfirmingRaisesTheNotice()
        {
            // Once the player confirmed, a conflict is a failure of the confirmed operation, not a gate: the coordinator returns the same
            // RemoteFailed(REVISION_CONFLICT) outcome whether it refuses inside its queue or the backend answers it.
            var raised = new List<MerchantRejectionNotice>();
            _session.ConfirmedRejection += raised.Add;
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure("REVISION_CONFLICT"));

            await _session.ConfirmAsync();

            Assert.That(raised, Has.Count.EqualTo(1));
            Assert.That(raised[0].Title, Is.EqualTo("No se pudo fusionar"));
            Assert.That(raised[0].Body, Is.EqualTo(_session.Message), "the popup repeats the persistent inline line");
        }

        // --- Gates ----------------------------------------------------------------------------------------------------

        [Test]
        public async Task AnotherGemOperationInFlight_BlocksBegin_AndRaisesChanged()
        {
            using var other = new TownGemFusionSession(_store, _coordinator);
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            other.Toggle(InventoryList.Loadout, 0);
            other.Toggle(InventoryList.Loadout, 1);
            other.Toggle(InventoryList.Stash, 10);
            Assert.That(other.Begin(), Is.True);
            int changes = 0;
            _session.Changed += () => changes++;
            _remote.Gate = new TaskCompletionSource<bool>();
            _remote.Replies.Enqueue(GemOperationRemote.Reply.Failure("INSTANCE_MISMATCH"));

            var inFlight = other.ConfirmAsync();

            Assert.That(_coordinator.HasGemOperationPending, Is.True);
            Assert.That(changes, Is.GreaterThan(0), "the pending gate is observable");
            Assert.That(_session.IsPending, Is.True);
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo(MerchantGemOperationText.BusyMessage));

            _remote.Gate.SetResult(true);
            await inFlight;
            Assert.That(_session.IsPending, Is.False);
        }

        [Test]
        public async Task AGemInstallInFlight_BlocksBegin()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _remote.InstallGate = new TaskCompletionSource<bool>();

            var install = _coordinator.InstallGemAsync(new InstallGemRequest { expectedRevision = 7 }, _store);

            Assert.That(_coordinator.HasGemInstallPending, Is.True);
            Assert.That(_session.IsPending, Is.True);
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo(MerchantGemOperationText.BusyMessage));
            Assert.That(_remote.FuseCalls, Is.Zero);

            _remote.InstallGate.SetResult(true);
            await install;
            Assert.That(_session.IsPending, Is.False);
        }

        [Test]
        public void Begin_WhileReadyLockedOrATradeIsInFlight_IsRejectedWithItsReason()
        {
            bool canMutate = false;
            bool trade = false;
            _session.Dispose();
            _session = new TownGemFusionSession(_store, _coordinator, () => canMutate, () => trade);
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));

            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo(MerchantGemOperationText.BuildLockedMessage));

            canMutate = true;
            trade = true;
            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo(MerchantGemOperationText.TradeInFlightMessage));

            trade = false;
            Assert.That(_session.Begin(), Is.True);
        }

        [Test]
        public void Begin_WithAPendingRaidReservation_IsRejected()
        {
            Build(snapshot =>
            {
                snapshot.Loadout.Add(Gem(Fragment, 0, 0x10));
                snapshot.Loadout.Add(Gem(Fragment, 1, 0x11));
                snapshot.Loadout.Add(Gem(Fragment, 2, 0x12));
                snapshot.PendingReservation = new PendingLoadoutReservation("reservation", new List<StashItem>());
            });
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Loadout, 2));

            Assert.That(_session.Begin(), Is.False);
            Assert.That(_session.Message, Is.EqualTo(MerchantGemOperationText.FailureMessage("RESERVATION_PENDING")));
        }

        [Test]
        public void ProfileCommit_WhileConfirming_RejectsTheStaleRequest_AndAGoneGemLeavesTheSelection()
        {
            Toggle((InventoryList.Loadout, 0), (InventoryList.Loadout, 1), (InventoryList.Stash, 10));
            _session.Begin();

            // A confirmed commit of the same profile while the preview is open makes the frozen revision stale.
            var applied = _store.ApplyConfirmedUpgrade(new UpgradeItemResult
            {
                revision = 9, currency = 500, loadout = Data(_store.GetLoadout().Where(i => i.Slot != 1)), stash = Data(AuthoritativeStash()),
                preparedEquipment = PreparedEquipmentData.FromLoadout(_store.GetPreparedEquipment())
            }, _store.RemoteRevision);

            Assert.That(applied, Is.EqualTo(StashOperationResult.Success));
            Assert.That(_session.IsConfirming, Is.False);
            Assert.That(_session.Message, Is.EqualTo("El inventario cambió. Prepara la operación de nuevo."));
            Assert.That(_session.SelectedCount, Is.EqualTo(2), "the gem that left the profile is no longer selected");
        }

        // --- Fixture --------------------------------------------------------------------------------------------------

        private void Build(Action<LocalProfileSnapshot> fill)
        {
            _session?.Dispose();
            if (_services != null) UnityEngine.Object.DestroyImmediate(_services);
            _repository = new InMemoryLocalProfileRepository();
            Assert.That(_repository.Initialize(Profile, _catalog), Is.True);
            var next = _repository.Snapshot.Clone();
            next.InventorySchemaVersion = 5;
            next.RemoteRevision = 7;
            next.Currency = 500;
            fill(next);
            Assert.That(_repository.TrySave(next, out string error), Is.True, error);
            _store = new LocalProfileStore(_repository, Profile, _catalog);
            _services = new GameObject("Gem fusion test services");
            var stash = _services.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
            var loadout = _services.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
            _remote = new GemOperationRemote();
            _reconcile = new FakeReconcile();
            _coordinator = new StashTransferCoordinator(Profile, stash, loadout, _remote, _reconcile);
            _session = new TownGemFusionSession(_store, _coordinator);
            _commits = 0;
            _store.ProfileCommitted += _ => _commits++;
        }

        private bool Toggle(params (InventoryList list, int slot)[] gems)
        {
            bool all = true;
            foreach (var gem in gems) all &= _session.Toggle(gem.list, gem.slot);
            return all;
        }

        private void AssertUnchanged()
        {
            Assert.That(_store.RemoteRevision, Is.EqualTo(7));
            Assert.That(_store.GetCurrency(), Is.EqualTo(500));
            Assert.That(_commits, Is.Zero);
            Assert.That(_remote.FuseCalls, Is.Zero, "nothing is sent before the explicit confirmation");
        }

        // A schema 5 backend never holds an identity-less gem, and hydration rejects one: the authoritative stash echoed in a
        // reply therefore leaves out the SetUp legacy stack (it only exists in the local fixture).
        private IEnumerable<StashItem> AuthoritativeStash() => _store.GetStash().Where(i => i.Slot != LegacyStackSlot);

        internal static string Hex(int n) => n.ToString("x").PadLeft(24, 'a');

        internal static StashItem Gem(string lootId, int slot, int n)
        {
            Assert.That(GemInstance.TryCreate(Hex(n), GemOrigin.Town, GemType.None, out var instance, out string error), Is.True, error);
            return new StashItem(new LootId(lootId), 1, slot, null, null, null, instance);
        }

        internal static InventoryItemData[] Data(IEnumerable<StashItem> items) => items.Select(item => new InventoryItemData
        {
            slot = item.Slot, lootId = item.LootId.Value, amount = item.Amount, instance = EquipmentInstanceData.FromItem(item)
        }).ToArray();

        internal sealed class FakeReconcile : IProfileReconciliation
        {
            public bool Succeeds = true;
            public Task<bool> ReconcileAsync() => Task.FromResult(Succeeds);
        }

        /// <summary>Scripted backend: one queued reply per call, optionally held until <see cref="Gate"/> is released.</summary>
        internal sealed class GemOperationRemote : IRemoteInventoryService, IRemoteGemOperationService, IRemoteGemInstallService
        {
            internal readonly struct Reply
            {
                public bool Ok { get; }
                public GemOperationResult Data { get; }
                public BackendError Error { get; }
                public bool Crashes { get; }
                private Reply(bool ok, GemOperationResult data, BackendError error, bool crashes) { Ok = ok; Data = data; Error = error; Crashes = crashes; }
                public static Reply Success(GemOperationResult data) => new(true, data, default, false);
                public static Reply Failure(string code) => new(false, default, new BackendError { error = code }, false);
                public static Reply Crash() => new(false, default, default, true);
            }

            public int FuseCalls, ExtractCalls, RemoveCalls;
            public readonly List<FuseGemsRequest> FuseRequests = new();
            public readonly List<GemPieceOperationRequest> PieceRequests = new();
            public readonly Queue<Reply> Replies = new();
            public TaskCompletionSource<bool> Gate;
            public TaskCompletionSource<bool> InstallGate;

            public Task<(bool success, GemOperationResult data, BackendError error)> FuseGemsAsync(FuseGemsRequest request)
            { FuseCalls++; FuseRequests.Add(request); return Next(); }

            public Task<(bool success, GemOperationResult data, BackendError error)> ExtractGemsAsync(GemPieceOperationRequest request)
            { ExtractCalls++; PieceRequests.Add(request); return Next(); }

            public Task<(bool success, GemOperationResult data, BackendError error)> RemoveGemsAsync(GemPieceOperationRequest request)
            { RemoveCalls++; PieceRequests.Add(request); return Next(); }

            public Task<(bool success, GemOperationResult data, BackendError error)> ImbueGemAsync(ImbueGemRequest request) =>
                throw new NotSupportedException("The fusion session never imbues.");

            public async Task<(bool success, MoveItemResult data, BackendError error)> InstallGemAsync(InstallGemRequest request)
            {
                if (InstallGate != null) await InstallGate.Task;
                return (false, default, new BackendError { error = "GEM_NOT_AVAILABLE" });
            }

            private async Task<(bool success, GemOperationResult data, BackendError error)> Next()
            {
                if (Gate != null) await Gate.Task;
                Reply reply = Replies.Dequeue();
                if (reply.Crashes) throw new InvalidOperationException("transport failure");
                return (reply.Ok, reply.Data, reply.Error);
            }

            public Task<(bool success, BackendError error)> OrderAsync(InventoryList list, IReadOnlyList<LootId> ids) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToStashAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment) => throw new NotSupportedException();
        }
    }
}
#endif
