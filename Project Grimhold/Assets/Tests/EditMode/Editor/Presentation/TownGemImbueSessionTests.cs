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
    /// TASK-348 T5 (S1, S2, S5, S8): the Blacksmith imbuing selects one eligible piece (equipped, Inventory or Stash) and one
    /// elemental gem, previews the exact consequence with the replacement warning, freezes one transaction id per preview, sends it
    /// once after an explicit confirmation and resends it unchanged after an unconfirmed outcome. Cancelling changes nothing.
    /// </summary>
    public sealed class TownGemImbueSessionTests
    {
        private ImbueFixture _fx;

        [SetUp]
        public void SetUp() => _fx = new ImbueFixture();

        [TearDown]
        public void TearDown() => _fx.Dispose();

        // --- Targets and candidates (S2) ---------------------------------------------------------------------------------

        [Test]
        public void Targets_ListEquippedThenInventoryThenStash_WeaponsShieldsAndArmor_NeverATrainingWeapon()
        {
            var targets = _fx.Session.Targets();

            Assert.That(targets.Select(t => (t.LootId.Value, t.Location)), Is.EqualTo(new[]
            {
                ("heavy_armor_breastplate", GemPieceOperationRules.PieceLocation.Equipped),
                ("rapier", GemPieceOperationRules.PieceLocation.Inventory),
                ("shield", GemPieceOperationRules.PieceLocation.Stash),
                ("rapier", GemPieceOperationRules.PieceLocation.Stash)
            }));
            Assert.That(targets.Select(t => t.LootId.Value), Has.None.EqualTo("training_dagger"), "training weapons are never imbued");
            Assert.That(targets[0].EquipmentSlot, Is.EqualTo(EquipmentSlot.Armor));
            Assert.That(targets.Skip(1).Select(t => t.Slot), Is.EqualTo(new[] { ImbueFixture.RapierSlot, ImbueFixture.ShieldSlot, ImbueFixture.ImbuedRapierSlot }));
            _fx.AssertUnchanged();
        }

        [Test]
        public void Targets_IncludeAMagicWeapon_S6()
        {
            _fx.AddMagicWand();

            var targets = _fx.Session.Targets();

            Assert.That(targets.Select(t => (t.LootId.Value, t.Location)), Is.EqualTo(new[]
            {
                ("heavy_armor_breastplate", GemPieceOperationRules.PieceLocation.Equipped),
                ("rapier", GemPieceOperationRules.PieceLocation.Inventory),
                ("magic_wand", GemPieceOperationRules.PieceLocation.Inventory),
                ("shield", GemPieceOperationRules.PieceLocation.Stash),
                ("rapier", GemPieceOperationRules.PieceLocation.Stash)
            }));
            Assert.That(targets.Select(t => t.LootId.Value), Has.None.EqualTo("training_dagger"), "training weapons are never imbued");
        }

        [Test]
        public void Preview_AMagicWeapon_CanBeImbued_S6()
        {
            _fx.AddMagicWand();
            _fx.Session.SelectPiece(_fx.Piece("magic_wand", ImbueFixture.WandSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));

            var preview = _fx.Session.Preview();

            Assert.That(preview.Reason, Is.EqualTo(GemImbuingRules.Reason.None));
            Assert.That(preview.CanConfirm, Is.True);
            Assert.That(preview.Result, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
            Assert.That(preview.GoldCost, Is.EqualTo(350));
        }

        [Test]
        public void Candidates_AreTheElementalGemsWithIdentity_InventoryFirst_ThenStash()
        {
            var candidates = _fx.Session.Candidates();

            Assert.That(candidates.Select(c => (c.List, c.Slot, c.LootId.Value)), Is.EqualTo(new[]
            {
                (InventoryList.Loadout, ImbueFixture.FireGemSlot, ImbueFixture.FireGem),
                (InventoryList.Loadout, ImbueFixture.IceGemSlot, ImbueFixture.IceGem),
                (InventoryList.Stash, ImbueFixture.StashToxicGemSlot, ImbueFixture.ToxicGem)
            }), "a non-elemental gem is never offered to the imbuing");
            _fx.AssertUnchanged();
        }

        // --- Preview per reason (S1, S2, S5) -----------------------------------------------------------------------------

        [Test]
        public void Preview_WithoutBothSelections_IsIncomplete_AndNeverConfirmable()
        {
            Assert.That(_fx.Session.Preview().IsComplete, Is.False);
            Assert.That(_fx.Session.Preview().CanConfirm, Is.False);

            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            Assert.That(_fx.Session.Preview().HasPiece, Is.True);
            Assert.That(_fx.Session.Preview().HasGem, Is.False);
            Assert.That(_fx.Session.Preview().CanConfirm, Is.False);

            _fx.Session.Cancel();
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            Assert.That(_fx.Session.Preview().HasGem, Is.True);
            Assert.That(_fx.Session.Preview().HasPiece, Is.False);
            Assert.That(_fx.Session.Preview().CanConfirm, Is.False);
            _fx.AssertUnchanged();
        }

        [Test]
        public void Preview_AWeaponAndAnElementalGem_ShowsTheElement_TheFixedGold_AndTheConsumedGem()
        {
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));

            var preview = _fx.Session.Preview();

            Assert.That(preview.CanConfirm, Is.True);
            Assert.That(preview.Reason, Is.EqualTo(GemImbuingRules.Reason.None));
            Assert.That(preview.Result, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
            Assert.That(preview.Rules.ObjectValue, Is.EqualTo(180));
            Assert.That(preview.GoldCost, Is.EqualTo(350));
            Assert.That(preview.Gold, Is.EqualTo(500));
            Assert.That(preview.IsWeapon, Is.True);
            Assert.That(preview.ReplacesExisting, Is.False);
            _fx.AssertUnchanged();
        }

        [Test]
        public void Preview_AShieldAndAnArmorPiece_AreNotWeapons()
        {
            Assert.That(_fx.Session.Preview(_fx.Piece("shield", ImbueFixture.ShieldSlot), _fx.Gem(ImbueFixture.FireGem)).IsWeapon, Is.False);
            Assert.That(_fx.Session.Preview(_fx.EquippedArmor(), _fx.Gem(ImbueFixture.IceGem)).IsWeapon, Is.False);
            Assert.That(_fx.Session.Preview(_fx.EquippedArmor(), _fx.Gem(ImbueFixture.IceGem)).CanConfirm, Is.True);
        }

        [Test]
        public void Preview_AnAlreadyImbuedPiece_ReportsTheReplacedImbuing()
        {
            var preview = _fx.Session.Preview(_fx.Piece("rapier", ImbueFixture.ImbuedRapierSlot), _fx.Gem(ImbueFixture.IceGem));

            Assert.That(preview.CanConfirm, Is.True, "replacing is always allowed");
            Assert.That(preview.ReplacesExisting, Is.True);
            Assert.That(preview.Replaced, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
            Assert.That(preview.Result, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice)));

            var shield = _fx.Session.Preview(_fx.Piece("shield", ImbueFixture.ShieldSlot), _fx.Gem(ImbueFixture.FireGem));
            Assert.That(shield.Replaced, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice)));
            Assert.That(shield.Result, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
        }

        [Test]
        public void Preview_NotEnoughGold_IsBlocked_AndKeepsTheCostAndTheMissingGold()
        {
            _fx.SetCurrency(100);

            var preview = _fx.Session.Preview(_fx.Piece("rapier", ImbueFixture.RapierSlot), _fx.Gem(ImbueFixture.ToxicGem));

            Assert.That(preview.CanConfirm, Is.False);
            Assert.That(preview.Reason, Is.EqualTo(GemImbuingRules.Reason.InsufficientGold));
            Assert.That(preview.GoldCost, Is.EqualTo(350));
            Assert.That(preview.MissingGold, Is.EqualTo(250));
            Assert.That(preview.Result, Is.EqualTo(new EquipmentImbue(ImbueElement.Toxic)), "the cost and the result stay visible");
        }

        [Test]
        public void Preview_ANonElementalGem_IsRejected_EvenThoughTheListNeverOffersIt()
        {
            var swiftness = new TownGemImbueSession.GemCandidate(InventoryList.Loadout, ImbueFixture.SwiftnessSlot,
                new LootId(ImbueFixture.Swiftness), ImbueFixture.Hex(0x12));

            var preview = _fx.Session.Preview(_fx.Piece("rapier", ImbueFixture.RapierSlot), swiftness);

            Assert.That(preview.Reason, Is.EqualTo(GemImbuingRules.Reason.NotElementalGem));
            Assert.That(preview.CanConfirm, Is.False);
        }

        [TestCase("training_dagger")]
        public void Preview_ATrainingWeapon_IsNotEligible_EvenThoughTheListNeverOffersIt(string loot)
        {
            var target = _fx.UnlistedWeapon(loot);

            var preview = _fx.Session.Preview(target, _fx.Gem(ImbueFixture.FireGem));

            Assert.That(preview.Reason, Is.EqualTo(GemImbuingRules.Reason.PieceNotEligible));
            Assert.That(preview.CanConfirm, Is.False);
        }

        [Test]
        public void Preview_OnAnOlderInventorySchema_RequiresMigration()
        {
            _fx.SetSchema(5);

            var preview = _fx.Session.Preview(_fx.Piece("rapier", ImbueFixture.RapierSlot), _fx.Gem(ImbueFixture.FireGem));

            Assert.That(preview.Reason, Is.EqualTo(GemImbuingRules.Reason.MigrationRequired));
            Assert.That(preview.CanConfirm, Is.False);
        }

        // --- Selection ---------------------------------------------------------------------------------------------------

        [Test]
        public void Select_AnUnlistedPieceOrGem_IsRejected_AndSelectingChangesNothing()
        {
            var wand = _fx.UnlistedWeapon("training_dagger");
            var swiftness = new TownGemImbueSession.GemCandidate(InventoryList.Loadout, ImbueFixture.SwiftnessSlot,
                new LootId(ImbueFixture.Swiftness), ImbueFixture.Hex(0x12));

            Assert.That(_fx.Session.SelectPiece(wand), Is.False);
            Assert.That(_fx.Session.SelectGem(swiftness), Is.False);
            Assert.That(_fx.Session.HasPiece || _fx.Session.HasGem, Is.False);
            Assert.That(_fx.Session.SelectPiece(_fx.Piece("shield", ImbueFixture.ShieldSlot)), Is.True);
            Assert.That(_fx.Session.SelectGem(_fx.Gem(ImbueFixture.IceGem)), Is.True);
            Assert.That(_fx.Session.HasPiece && _fx.Session.HasGem, Is.True);
            _fx.AssertUnchanged();
        }

        [Test]
        public void Select_AgainReplacesTheSelection()
        {
            _fx.Session.SelectPiece(_fx.Piece("shield", ImbueFixture.ShieldSlot));
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.IceGem));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));

            Assert.That(_fx.Session.TryGetSelectedPiece(out var piece), Is.True);
            Assert.That(_fx.Session.TryGetSelectedGem(out var gem), Is.True);
            Assert.That(piece.LootId.Value, Is.EqualTo("rapier"));
            Assert.That(gem.LootId.Value, Is.EqualTo(ImbueFixture.FireGem));
        }

        // --- Begin (S5 preview and explicit confirmation) -----------------------------------------------------------------

        [Test]
        public void Begin_AsksForWhatIsMissing_AndSendsNothing()
        {
            Assert.That(_fx.Session.Begin(), Is.False);
            Assert.That(_fx.Session.Message, Is.EqualTo(MerchantGemOperationText.SelectImbueHint));
            Assert.That(_fx.Session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Info));

            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            Assert.That(_fx.Session.Begin(), Is.False);
            Assert.That(_fx.Session.Message, Is.EqualTo(MerchantGemOperationText.SelectImbueGemHint));

            _fx.Session.Cancel();
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            Assert.That(_fx.Session.Begin(), Is.False);
            Assert.That(_fx.Session.Message, Is.EqualTo(MerchantGemOperationText.SelectImbuePieceHint));
            Assert.That(_fx.Session.IsConfirming, Is.False);
            _fx.AssertUnchanged();
        }

        [TestCase("rapier", ImbueFixture.RapierSlot, InventoryList.Loadout, false)]
        [TestCase("shield", ImbueFixture.ShieldSlot, InventoryList.Stash, false)]
        [TestCase("heavy_armor_breastplate", -1, InventoryList.Loadout, true)]
        public void Begin_FreezesTheExactRequest_ForEveryPieceLocation(string loot, int slot, InventoryList list, bool equipped)
        {
            var piece = _fx.Piece(loot, slot);
            var gem = _fx.Gem(ImbueFixture.FireGem);
            _fx.Session.SelectPiece(piece);
            _fx.Session.SelectGem(gem);

            Assert.That(_fx.Session.Begin(), Is.True, _fx.Session.Message);

            var request = _fx.Session.Request;
            Assert.That(request.transactionId, Does.Match("^[0-9]+_[0-9a-f]{32}$"));
            Assert.That(request.expectedRevision, Is.EqualTo(7));
            Assert.That(request.instanceId, Is.EqualTo(piece.Instance.InstanceId));
            Assert.That(request.equipped, Is.EqualTo(equipped));
            if (equipped) Assert.That(request.equipmentSlot, Is.EqualTo(EquipmentSlot.Armor));
            else Assert.That((request.pieceList, request.pieceSlot), Is.EqualTo((list, slot)));
            Assert.That((request.gem.list, request.gem.slot, request.gem.lootId, request.gem.instanceId),
                Is.EqualTo((InventoryList.Loadout, ImbueFixture.FireGemSlot, ImbueFixture.FireGem, gem.InstanceId)));
            Assert.That(_fx.Session.IsConfirming, Is.True);
            Assert.That(_fx.Remote.ImbueCalls, Is.Zero, "the preview sends nothing");
            _fx.AssertUnchanged();
        }

        [Test]
        public void Begin_AGemOfTheStash_IsAddressedInTheStashList()
        {
            _fx.SetCurrency(1000);
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.ToxicGem));

            Assert.That(_fx.Session.Begin(), Is.True, _fx.Session.Message);

            Assert.That((_fx.Session.Request.gem.list, _fx.Session.Request.gem.slot), Is.EqualTo((InventoryList.Stash, ImbueFixture.StashToxicGemSlot)));
        }

        [Test]
        public void Begin_BlockedByTheRules_ShowsTheReasonWithoutARequest()
        {
            _fx.SetCurrency(100);
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.ToxicGem));

            Assert.That(_fx.Session.Begin(), Is.False);

            Assert.That(_fx.Session.Message, Is.EqualTo("Oro insuficiente: te faltan 250 Oro"));
            Assert.That(_fx.Session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(_fx.Session.IsConfirming, Is.False);
            Assert.That(_fx.Session.Request.transactionId, Is.Null);
            Assert.That(_fx.Commits, Is.Zero);
            Assert.That(_fx.Remote.ImbueCalls, Is.Zero, "nothing is sent when the rules block the operation");
        }

        [Test]
        public void Begin_OnSchemaFive_ShowsTheMigrationMessage()
        {
            _fx.SetSchema(5);
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));

            Assert.That(_fx.Session.Begin(), Is.False);

            Assert.That(_fx.Session.Message, Is.EqualTo(MerchantGemOperationText.FailureMessage("INVENTORY_MIGRATION_REQUIRED")));
            Assert.That(_fx.Session.IsConfirming, Is.False);
        }

        [Test]
        public void Begin_WhileTheReadyLockOrATradeIsActive_IsRefused()
        {
            var blocked = _fx.NewSession(canMutateBuild: () => false);
            blocked.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            blocked.SelectGem(_fx.Gem(ImbueFixture.FireGem));

            Assert.That(blocked.Begin(), Is.False);
            Assert.That(blocked.Message, Is.EqualTo(MerchantGemOperationText.BuildLockedMessage));

            var tradeBusy = _fx.NewSession(isTradeInFlight: () => true);
            tradeBusy.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            tradeBusy.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            Assert.That(tradeBusy.Begin(), Is.False);
            Assert.That(tradeBusy.Message, Is.EqualTo(MerchantGemOperationText.TradeInFlightMessage));
        }

        [Test]
        public void Select_WhileConfirming_IsRejected()
        {
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            _fx.Session.Begin();

            Assert.That(_fx.Session.SelectPiece(_fx.Piece("shield", ImbueFixture.ShieldSlot)), Is.False);
            Assert.That(_fx.Session.SelectGem(_fx.Gem(ImbueFixture.IceGem)), Is.False);
            Assert.That(_fx.Session.Request.instanceId, Is.EqualTo(_fx.Piece("rapier", ImbueFixture.RapierSlot).Instance.InstanceId));
        }

        // --- Cancel ------------------------------------------------------------------------------------------------------

        [Test]
        public void Cancel_AfterBegin_LeavesNoStateChange_AndAnotherCancelClearsBothSelections()
        {
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            _fx.Session.Begin();
            string first = _fx.Session.Request.transactionId;

            _fx.Session.Cancel();

            Assert.That(_fx.Session.IsConfirming, Is.False);
            Assert.That(_fx.Session.HasPiece && _fx.Session.HasGem, Is.True, "back to the preview");
            Assert.That(_fx.Session.Request.transactionId, Is.Null);
            _fx.AssertUnchanged();
            Assert.That(_fx.Session.Begin(), Is.True);
            Assert.That(_fx.Session.Request.transactionId, Is.Not.EqualTo(first), "a new preview is a new transaction");

            _fx.Session.Cancel();
            _fx.Session.Cancel();
            Assert.That(_fx.Session.HasPiece || _fx.Session.HasGem, Is.False);
            _fx.AssertUnchanged();
        }

        // --- Confirm (S1, S5) --------------------------------------------------------------------------------------------

        [Test]
        public async Task Confirm_Success_AppliesTheAuthoritativeResult_ConsumesTheGem_AndChargesTheGold()
        {
            var piece = _fx.Piece("rapier", ImbueFixture.RapierSlot);
            _fx.Session.SelectPiece(piece);
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            _fx.Session.Begin();
            string transactionId = _fx.Session.Request.transactionId;
            var imbued = new StashItem(piece.LootId, 1, ImbueFixture.RapierSlot, piece.Instance.WithImbue(new EquipmentImbue(ImbueElement.Fire)));
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Success(_fx.Result(
                loadout: _fx.Store.GetLoadout().Where(i => i.Slot != ImbueFixture.FireGemSlot && i.Slot != ImbueFixture.RapierSlot).Append(imbued),
                stash: _fx.Store.GetStash(), revision: 8, currency: 350)));

            await _fx.Session.ConfirmAsync();

            Assert.That(_fx.Remote.ImbueCalls, Is.EqualTo(1));
            Assert.That(_fx.Remote.Requests[0].transactionId, Is.EqualTo(transactionId));
            Assert.That(_fx.Store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_fx.Store.GetCurrency(), Is.EqualTo(350));
            Assert.That(_fx.Store.GetLoadout().Any(i => i.Slot == ImbueFixture.FireGemSlot), Is.False, "the elemental gem is consumed");
            Assert.That(_fx.Store.GetLoadout().Single(i => i.Slot == ImbueFixture.RapierSlot).Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
            Assert.That(_fx.Store.GetLoadout().Single(i => i.Slot == ImbueFixture.RapierSlot).Instance.InstanceId, Is.EqualTo(piece.Instance.InstanceId),
                "the piece keeps its identity");
            Assert.That(_fx.Session.Message, Is.EqualTo("Imbución aplicada; la gema se consumió."));
            Assert.That(_fx.Session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(_fx.Session.HasPiece || _fx.Session.HasGem || _fx.Session.IsConfirming || _fx.Session.CanRetry, Is.False);
        }

        [Test]
        public async Task Confirm_OnAnEquippedPiece_TakesTheImbuedInstanceFromThePreparedEquipment()
        {
            var armor = _fx.EquippedArmor();
            _fx.Session.SelectPiece(armor);
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.IceGem));
            _fx.Session.Begin();
            var imbuedArmor = armor.Instance.WithImbue(new EquipmentImbue(ImbueElement.Ice), GemSocketPieceKind.Chest);
            var prepared = default(PreparedEquipmentLoadout).With(EquipmentSlot.Armor, armor.LootId, imbuedArmor);
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Success(_fx.Result(
                loadout: _fx.Store.GetLoadout().Where(i => i.Slot != ImbueFixture.IceGemSlot), stash: _fx.Store.GetStash(),
                revision: 8, currency: 450, prepared: PreparedEquipmentData.FromLoadout(prepared))));

            await _fx.Session.ConfirmAsync();

            Assert.That(_fx.Store.GetPreparedEquipment().GetInstance(EquipmentSlot.Armor).Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice)));
            Assert.That(_fx.Store.GetCurrency(), Is.EqualTo(450));
            Assert.That(_fx.Store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_fx.Session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Success));
        }

        [Test]
        public async Task Confirm_WithoutBegin_SendsNothing()
        {
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));

            await _fx.Session.ConfirmAsync();

            Assert.That(_fx.Remote.ImbueCalls, Is.Zero);
            _fx.AssertUnchanged();
        }

        [Test]
        public async Task ConfirmedRejection_OnlyARejectionOfTheSentRequestRaisesTheImbueNotice()
        {
            var raised = new List<MerchantRejectionNotice>();
            _fx.Session.ConfirmedRejection += raised.Add;
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            Assert.That(_fx.Session.Begin(), Is.True);
            Assert.That(raised, Is.Empty, "freezing the request sends nothing");
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Failure("INSTANCE_MISMATCH"));

            await _fx.Session.ConfirmAsync();

            Assert.That(raised, Has.Count.EqualTo(1));
            Assert.That(raised[0].Title, Is.EqualTo("No se pudo imbuir"));
            Assert.That(raised[0].Body, Is.EqualTo("El objeto ya no está disponible"));
            Assert.That(raised[0].Body, Is.EqualTo(_fx.Session.Message));
        }

        [Test]
        public async Task Confirm_WhileInFlight_IsIgnored_AndTheRequestIsSentOnce()
        {
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            _fx.Session.Begin();
            _fx.Remote.Gate = new TaskCompletionSource<bool>();
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Failure("INSTANCE_MISMATCH"));

            var first = _fx.Session.ConfirmAsync();
            Assert.That(_fx.Session.IsPending, Is.True);
            Assert.That(_fx.Session.Message, Is.EqualTo("Imbuyendo equipo…"));
            await _fx.Session.ConfirmAsync();
            Assert.That(_fx.Session.SelectPiece(_fx.Piece("shield", ImbueFixture.ShieldSlot)), Is.False, "the selection is locked while in flight");
            Assert.That(_fx.Session.SelectGem(_fx.Gem(ImbueFixture.IceGem)), Is.False);
            _fx.Session.Cancel();
            Assert.That(_fx.Session.HasPiece, Is.True, "cancel is ignored while in flight");
            Assert.That(_fx.Remote.ImbueCalls, Is.EqualTo(1));

            _fx.Remote.Gate.SetResult(true);
            await first;
            Assert.That(_fx.Remote.ImbueCalls, Is.EqualTo(1));
        }

        [TestCase("GEM_NOT_ELEMENTAL", "La gema debe ser elemental: Fuego, Hielo, Electricidad o Tóxico")]
        [TestCase("IMBUE_PIECE_NOT_ELIGIBLE", "Esta pieza no se puede imbuir: solo armas, escudos, armaduras y collares, salvo las armas de entrenamiento")]
        [TestCase("INSUFFICIENT_FUNDS", "Oro insuficiente para esta operación")]
        [TestCase("INSTANCE_MISMATCH", "El objeto ya no está disponible")]
        [TestCase("GEM_NOT_AVAILABLE", "El objeto ya no está disponible")]
        [TestCase("REVISION_CONFLICT", "El inventario cambió. Prepara la operación de nuevo.")]
        [TestCase("RESERVATION_PENDING", "Tu inventario está reservado para una Raid y no se puede modificar. Espera a que termine la Raid.")]
        [TestCase("INVENTORY_MIGRATION_REQUIRED", "Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo.")]
        [TestCase("SOMETHING_ELSE", "No se pudo completar la operación. Vuelve a iniciar sesión o contacta con soporte.")]
        public async Task Confirm_DefinitiveRejection_ShowsTheMappedMessage_ChangesNothing_AndIsNotRetried(string code, string message)
        {
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            _fx.Session.Begin();
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Failure(code));

            await _fx.Session.ConfirmAsync();

            Assert.That(_fx.Session.Message, Is.EqualTo(message));
            Assert.That(_fx.Session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(_fx.Session.CanRetry, Is.False);
            Assert.That(_fx.Remote.ImbueCalls, Is.EqualTo(1), "the confirmed request is sent exactly once and a definitive rejection is not retried");
            _fx.AssertNothingApplied();
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task Retry_AfterATransportFailure_ResendsTheSameRequestAndTransactionId(bool reconcileSucceeds)
        {
            _fx.Reconcile.Succeeds = reconcileSucceeds;
            var piece = _fx.Piece("rapier", ImbueFixture.RapierSlot);
            _fx.Session.SelectPiece(piece);
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            _fx.Session.Begin();
            var frozen = _fx.Session.Request;
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Crash());

            await _fx.Session.ConfirmAsync();

            Assert.That(_fx.Session.CanRetry, Is.True, _fx.Session.Message);
            Assert.That(_fx.Session.Message, Is.EqualTo(reconcileSucceeds ? MerchantGemOperationText.UnconfirmedMessage : MerchantGemOperationText.UnsyncedMessage));

            var imbued = new StashItem(piece.LootId, 1, ImbueFixture.RapierSlot, piece.Instance.WithImbue(new EquipmentImbue(ImbueElement.Fire)));
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Success(_fx.Result(
                loadout: _fx.Store.GetLoadout().Where(i => i.Slot != ImbueFixture.FireGemSlot && i.Slot != ImbueFixture.RapierSlot).Append(imbued),
                stash: _fx.Store.GetStash(), revision: 8, currency: 350, alreadySecured: true)));
            await _fx.Session.RetryAsync();

            Assert.That(_fx.Remote.ImbueCalls, Is.EqualTo(2));
            Assert.That(_fx.Remote.Requests[1].transactionId, Is.EqualTo(frozen.transactionId), "a retry resends the same transaction");
            Assert.That(_fx.Remote.Requests[1].instanceId, Is.EqualTo(frozen.instanceId));
            Assert.That(_fx.Remote.Requests[1].expectedRevision, Is.EqualTo(frozen.expectedRevision));
            Assert.That(_fx.Remote.Requests[1].gem.instanceId, Is.EqualTo(frozen.gem.instanceId));
            Assert.That(_fx.Store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_fx.Store.GetCurrency(), Is.EqualTo(350), "an already secured replay applies the same single charge");
            Assert.That(_fx.Session.CanRetry, Is.False);
        }

        [Test]
        public async Task Cancel_AfterAnUnconfirmedOutcome_DropsTheRetry_AndANewBeginUsesANewTransaction()
        {
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            _fx.Session.Begin();
            string first = _fx.Session.Request.transactionId;
            _fx.Remote.Replies.Enqueue(ImbueRemote.Reply.Crash());
            await _fx.Session.ConfirmAsync();
            Assert.That(_fx.Session.CanRetry, Is.True);

            _fx.Session.Cancel();

            Assert.That(_fx.Session.CanRetry, Is.False);
            Assert.That(_fx.Session.Begin(), Is.True);
            Assert.That(_fx.Session.Request.transactionId, Is.Not.EqualTo(first));
        }

        // --- Shared pending gate (S5) ------------------------------------------------------------------------------------

        [Test]
        public async Task AnotherGemOperationInFlight_BlocksBegin_UntilItEnds()
        {
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));
            _fx.Remote.InstallGate = new TaskCompletionSource<bool>();

            var install = _fx.Coordinator.InstallGemAsync(new InstallGemRequest { expectedRevision = 7 }, _fx.Store);

            Assert.That(_fx.Session.IsPending, Is.True);
            Assert.That(_fx.Session.Begin(), Is.False);
            Assert.That(_fx.Session.Message, Is.EqualTo(MerchantGemOperationText.BusyMessage));

            _fx.Remote.InstallGate.SetResult(true);
            await install;
            Assert.That(_fx.Session.IsPending, Is.False);
            Assert.That(_fx.Session.Begin(), Is.True);
        }

        [Test]
        public void ProfileCommit_DropsAConsumedGemAndADestroyedPiece_FromTheSelection()
        {
            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));

            Assert.That(_fx.CommitWithout(slotInLoadout: ImbueFixture.FireGemSlot), Is.EqualTo(StashOperationResult.Success));
            Assert.That(_fx.Session.HasGem, Is.False, "a consumed gem never stays selected");
            Assert.That(_fx.Session.HasPiece, Is.True);

            Assert.That(_fx.CommitWithout(slotInLoadout: ImbueFixture.RapierSlot), Is.EqualTo(StashOperationResult.Success));
            Assert.That(_fx.Session.HasPiece, Is.False, "a destroyed piece never stays selected");
        }

        [Test]
        public void Changed_IsRaisedWhenTheSelectionChanges()
        {
            int raised = 0;
            _fx.Session.Changed += () => raised++;

            _fx.Session.SelectPiece(_fx.Piece("rapier", ImbueFixture.RapierSlot));
            _fx.Session.SelectGem(_fx.Gem(ImbueFixture.FireGem));

            Assert.That(raised, Is.EqualTo(2));
        }
    }

    /// <summary>
    /// Shared fixture of the imbuing tests: a schema 6 profile with 500 Gold at revision 7, an equipped armor piece, physical, magic
    /// and training weapons, a shield (imbued Ice), an imbued Stash rapier (imbued Fire), two elemental gems (Fire, Ice) in the Inventory, a
    /// non-elemental one and a Toxic gem in the Stash (elementals have a single size, TASK-362).
    /// </summary>
    internal sealed class ImbueFixture : IDisposable
    {
        public const string FireGem = "GEM_FIRE_GEM";
        public const string IceGem = "GEM_ICE_GEM";
        public const string Swiftness = "GEM_SWIFTNESS_PERFECT";
        public const string ToxicGem = "GEM_TOXIC_GEM";
        public const int FireGemSlot = 0, IceGemSlot = 1, SwiftnessSlot = 2, RapierSlot = 4, WandSlot = 5, TrainingSlot = 6;
        public const int StashToxicGemSlot = 10, ShieldSlot = 20, ImbuedRapierSlot = 21;
        public static readonly ProfileId Profile = new("49494949494949494949494949494949");

        private readonly GameObject _services;
        private readonly List<TownGemImbueSession> _extraSessions = new();
        public readonly LootDefinitionCatalog Catalog;
        public InMemoryLocalProfileRepository Repository { get; }
        public LocalProfileStore Store { get; }
        public ImbueRemote Remote { get; } = new();
        public ImbueFakeReconcile Reconcile { get; } = new();
        public StashTransferCoordinator Coordinator { get; }
        public TownGemImbueSession Session { get; private set; }
        public int Commits { get; private set; }

        public ImbueFixture(int schema = 6)
        {
            Catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Repository = new InMemoryLocalProfileRepository();
            Assert.That(Repository.Initialize(Profile, Catalog), Is.True);
            var next = Repository.Snapshot.Clone();
            next.InventorySchemaVersion = schema;
            next.RemoteRevision = 7;
            next.Currency = 500;
            next.Loadout.Add(GemItem(FireGem, FireGemSlot, 0x10));
            next.Loadout.Add(GemItem(IceGem, IceGemSlot, 0x11));
            next.Loadout.Add(GemItem(Swiftness, SwiftnessSlot, 0x12));
            next.Loadout.Add(new StashItem(new LootId("rapier"), 1, RapierSlot, Weapon("rapier", 0x101)));
            next.Loadout.Add(new StashItem(new LootId("training_dagger"), 1, TrainingSlot, Weapon("training_dagger", 0x103)));
            next.Stash.Add(GemItem(ToxicGem, StashToxicGemSlot, 0x13));
            next.Stash.Add(new StashItem(new LootId("shield"), 1, ShieldSlot, Shield(0x105, new EquipmentImbue(ImbueElement.Ice))));
            next.Stash.Add(new StashItem(new LootId("rapier"), 1, ImbuedRapierSlot, Weapon("rapier", 0x106, new EquipmentImbue(ImbueElement.Fire))));
            next.PreparedEquipment = default(PreparedEquipmentLoadout).With(EquipmentSlot.Armor, new LootId("heavy_armor_breastplate"), Armor(0x107));
            Assert.That(Repository.TrySave(next, out string error), Is.True, error);
            Store = new LocalProfileStore(Repository, Profile, Catalog);
            _services = new GameObject("Imbue test services");
            var stash = _services.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(Store);
            var loadout = _services.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(Store);
            Coordinator = new StashTransferCoordinator(Profile, stash, loadout, Remote, Reconcile);
            Session = NewSession();
            Store.ProfileCommitted += _ => Commits++;
        }

        public TownGemImbueSession NewSession(Func<bool> canMutateBuild = null, Func<bool> isTradeInFlight = null)
        {
            var session = new TownGemImbueSession(Store, Coordinator, Catalog, canMutateBuild, isTradeInFlight);
            _extraSessions.Add(session);
            return session;
        }

        public void Dispose()
        {
            foreach (TownGemImbueSession session in _extraSessions) session.Dispose();
            if (_services != null) UnityEngine.Object.DestroyImmediate(_services);
        }

        public TownGemPieceOperationSession.Target Piece(string loot, int slot) =>
            Session.Targets().Single(t => t.LootId.Value == loot && (slot < 0 ? t.IsEquipped : !t.IsEquipped && t.Slot == slot));

        public TownGemPieceOperationSession.Target EquippedArmor() => Piece("heavy_armor_breastplate", -1);

        public TownGemImbueSession.GemCandidate Gem(string lootId) => Session.Candidates().Single(c => c.LootId.Value == lootId);

        /// <summary>An Inventory weapon that the session does not list (magic or training), addressed like a listed one.</summary>
        public TownGemPieceOperationSession.Target UnlistedWeapon(string loot)
        {
            StashItem item = Store.GetLoadout().Single(i => i.LootId.Value == loot);
            return new TownGemPieceOperationSession.Target(item.LootId, item.Instance, GemPieceOperationRules.PieceLocation.Inventory, item.Slot, default,
                GemSocketPieceKind.Weapon);
        }

        /// <summary>A magic wand in the Inventory: imbuable like any weapon since TASK-363 (S6), so it stays out of the default fixture.</summary>
        public void AddMagicWand() => Mutate(s => s.Loadout.Add(new StashItem(new LootId("magic_wand"), 1, WandSlot, Weapon("magic_wand", 0x102))));

        public void SetSchema(int schema) => Mutate(s => s.InventorySchemaVersion = schema);

        public void SetCurrency(long gold) => Mutate(s => s.Currency = gold);

        public void Mutate(Action<LocalProfileSnapshot> change)
        {
            var next = Repository.Snapshot.Clone();
            change(next);
            Assert.That(Repository.TrySave(next, out string error), Is.True, error);
            Commits = 0;
        }

        public StashOperationResult CommitWithout(int slotInLoadout) => Store.ApplyConfirmedUpgrade(new UpgradeItemResult
        {
            revision = Store.RemoteRevision + 1, currency = Store.GetCurrency(),
            loadout = Data(Store.GetLoadout().Where(i => i.Slot != slotInLoadout)), stash = Data(Store.GetStash()),
            preparedEquipment = PreparedEquipmentData.FromLoadout(Store.GetPreparedEquipment())
        }, Store.RemoteRevision);

        public GemOperationResult Result(IEnumerable<StashItem> loadout, IEnumerable<StashItem> stash, int revision, long currency,
            bool alreadySecured = false, PreparedEquipmentData prepared = default) => new()
        {
            revision = revision, currency = currency, goldSpent = Store.GetCurrency() - currency, alreadySecured = alreadySecured,
            loadout = Data(loadout), stash = Data(stash), preparedEquipment = prepared
        };

        /// <summary>Nothing was applied locally: revision, Gold, commits and the pieces and gems of the inventory are as seeded.</summary>
        public void AssertNothingApplied()
        {
            Assert.That(Store.RemoteRevision, Is.EqualTo(7));
            Assert.That(Store.GetCurrency(), Is.EqualTo(500));
            Assert.That(Commits, Is.Zero);
            Assert.That(Store.GetLoadout().Any(i => i.Slot == FireGemSlot && i.LootId.Value == FireGem), Is.True, "the gem is not consumed");
            StashItem rapier = Store.GetLoadout().Single(i => i.Slot == RapierSlot);
            Assert.That(rapier.LootId.Value, Is.EqualTo("rapier"));
            Assert.That(rapier.Instance.HasImbue, Is.False, "the piece keeps no imbuing");
        }

        /// <summary>Nothing was sent, charged or committed: the preview and the cancel never touch the profile.</summary>
        public void AssertUnchanged()
        {
            AssertNothingApplied();
            Assert.That(Remote.ImbueCalls + Remote.FuseCalls + Remote.ExtractCalls + Remote.RemoveCalls, Is.Zero, "nothing is sent before the explicit confirmation");
        }

        public static string Hex(int n) => n.ToString("x").PadLeft(24, 'a');

        public static InventoryItemData[] Data(IEnumerable<StashItem> items) => items.Select(item => new InventoryItemData
        {
            slot = item.Slot, lootId = item.LootId.Value, amount = item.Amount, instance = EquipmentInstanceData.FromItem(item)
        }).ToArray();

        private static StashItem GemItem(string lootId, int slot, int n)
        {
            Assert.That(GemInstance.TryCreate(Hex(n), GemOrigin.Town, GemType.None, out var instance, out string error), Is.True, error);
            return new StashItem(new LootId(lootId), 1, slot, null, null, null, instance);
        }

        private EquipmentInstance Weapon(string lootId, int n, EquipmentImbue imbue = default)
        {
            Assert.That(Catalog.TryGet(lootId, out var definition), Is.True, lootId);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out var set, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, definition.WeaponDefinition.NaturalScalingAttribute, set, out var modifiers, out error),
                Is.True, error);
            if (imbue.IsPresent)
            {
                Assert.That(modifiers.TryWithImbue(imbue, out var imbued, out error), Is.True, error);
                modifiers = imbued;
            }
            return new EquipmentInstance(Hex(n), modifiers);
        }

        private static EquipmentInstance Shield(int n, EquipmentImbue imbue)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Shield, 2, out var set, out string error), Is.True, error);
            return new EquipmentInstance(Hex(n), null, 0, set, imbue);
        }

        private static EquipmentInstance Armor(int n)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 2, out var set, out string error), Is.True, error);
            return new EquipmentInstance(Hex(n), null, 0, set);
        }
    }

    internal sealed class ImbueFakeReconcile : IProfileReconciliation
    {
        public bool Succeeds = true;
        public Task<bool> ReconcileAsync() => Task.FromResult(Succeeds);
    }

    /// <summary>Scripted backend: one queued reply per call, optionally held until <see cref="Gate"/> is released.</summary>
    internal sealed class ImbueRemote : IRemoteInventoryService, IRemoteGemOperationService, IRemoteGemInstallService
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

        public int ImbueCalls, FuseCalls, ExtractCalls, RemoveCalls;
        public readonly List<ImbueGemRequest> Requests = new();
        public readonly List<GemPieceOperationRequest> PieceRequests = new();
        public readonly Queue<Reply> Replies = new();
        public TaskCompletionSource<bool> Gate;
        public TaskCompletionSource<bool> InstallGate;

        public Task<(bool success, GemOperationResult data, BackendError error)> ImbueGemAsync(ImbueGemRequest request)
        { ImbueCalls++; Requests.Add(request); return Next(); }

        public Task<(bool success, GemOperationResult data, BackendError error)> FuseGemsAsync(FuseGemsRequest request)
        { FuseCalls++; return Next(); }

        public Task<(bool success, GemOperationResult data, BackendError error)> ExtractGemsAsync(GemPieceOperationRequest request)
        { ExtractCalls++; PieceRequests.Add(request); return Next(); }

        public Task<(bool success, GemOperationResult data, BackendError error)> RemoveGemsAsync(GemPieceOperationRequest request)
        { RemoveCalls++; PieceRequests.Add(request); return Next(); }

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
#endif
