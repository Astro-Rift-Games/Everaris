#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-349 T4 (S3, S4, S5, S7): the local Altar panel flow, through fakes of the three ports (backpack, equipment, Altar). The
    /// session lists the pieces that can gain a socket, previews the cost and the two payments with the verdict of
    /// <see cref="SocketAltarRules.Evaluate"/>, sends the request State Authority validates, follows the replicated reservation and
    /// timer, and closing it cancels a running ritual. It never advances authoritative state.
    /// </summary>
    public sealed class SocketAltarSessionTests
    {
        private const int ChestSlot = 9;
        private const int SwordSlot = 11;
        private const int BootsSlot = 14;
        private const int FragmentSlot = 3;
        private const int GemSlot = 4;

        private readonly List<Object> _created = new();
        private LootDefinitionCatalog _catalog;
        private FakeBackpack _backpack;
        private FakeEquipment _equipment;
        private FakeAltar _altar;
        private SocketAltarSession _session;
        private int _changed;
        private readonly List<string> _notices = new();
        private readonly List<bool> _noticeIsRejection = new();

        [SetUp]
        public void SetUp()
        {
            _catalog = CreateCatalog();
            _backpack = new FakeBackpack(_catalog);
            _equipment = new FakeEquipment { Catalog = _catalog };
            _altar = new FakeAltar();
            _session = new SocketAltarSession(_backpack, _equipment);
            _changed = 0;
            _notices.Clear();
            _noticeIsRejection.Clear();
            _session.Changed += () => _changed++;
            _session.Notice += (text, isRejection) => { _notices.Add(text); _noticeIsRejection.Add(isRejection); };
        }

        [TearDown]
        public void TearDown()
        {
            _session.Dispose();
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
        }

        // ---- the candidate list (S7) --------------------------------------------------------------------------------------

        [Test]
        public void Targets_ListEquippedPiecesFirstThenBackpackPieces_AndNeverNonEquipment()
        {
            _equipment.Equip(EquipmentSlot.Armor, "TEST_CHEST", Piece("TEST_CHEST", 1));
            _equipment.Equip(EquipmentSlot.Boots, "TEST_BOOTS", Piece("TEST_BOOTS", 0));
            _backpack.Put(SwordSlot, "TEST_SWORD", Piece("TEST_SWORD", 2));
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0));
            _backpack.Put(FragmentSlot, SocketAltarRules.FragmentLootId, quantity: 4);
            _backpack.Put(7, "TEST_BONE");

            _session.Open(_altar);

            Assert.That(_session.Targets.Select(t => (t.IsEquipped, t.Name)), Is.EqualTo(new[]
            {
                (true, "Pechera de prueba"),
                (true, "Botas de prueba"),
                (false, "Pechera de prueba"),
                (false, "Espada de prueba")
            }), "equipped pieces first (in equipment order), then the backpack in slot order; materials and bones are never targets");
            Assert.That(_session.Targets[0].EquippedSlot, Is.EqualTo(EquipmentSlot.Armor));
            Assert.That(_session.Targets[0].BackpackSlot, Is.EqualTo(-1));
            Assert.That(_session.Targets[2].BackpackSlot, Is.EqualTo(ChestSlot));
            Assert.That(_session.Targets[2].EquippedSlot, Is.EqualTo(EquipmentSlot.None));
        }

        // US-95: the necklace is equipment, so an equipped one is a candidate for its single Altar socket like any other piece.
        [Test]
        public void Targets_AnEquippedNecklaceIsListedAfterTheArmor_WithItsOwnSocketMaximum()
        {
            _equipment.Equip(EquipmentSlot.Boots, "TEST_BOOTS", Piece("TEST_BOOTS", 0));
            _equipment.Equip(EquipmentSlot.Necklace, "TEST_NECKLACE", Piece("TEST_NECKLACE", 0));

            _session.Open(_altar);

            Assert.That(_session.Targets.Select(t => (t.IsEquipped, t.Name)), Is.EqualTo(new[]
            {
                (true, "Botas de prueba"),
                (true, "Collar de prueba")
            }));
            Assert.That(_session.Targets[1].EquippedSlot, Is.EqualTo(EquipmentSlot.Necklace));
            Assert.That(_session.Targets[1].SocketCount, Is.Zero);
            Assert.That(_session.Targets[1].MaximumSockets, Is.EqualTo(1));
        }

        [TestCase("TEST_SWORD", 4)]
        [TestCase("TEST_SHIELD", 4)]
        [TestCase("TEST_CHEST", 5)]
        [TestCase("TEST_GLOVES", 2)]
        [TestCase("TEST_HELMET", 1)]
        [TestCase("TEST_BOOTS", 2)]
        public void Targets_ShowTheCurrentAndMaximumSockets(string pieceId, int maximum)
        {
            _backpack.Put(ChestSlot, pieceId, Piece(pieceId, 1));

            _session.Open(_altar);

            Assert.That(_session.Targets.Count, Is.EqualTo(1));
            Assert.That(_session.Targets[0].SocketCount, Is.EqualTo(1));
            Assert.That(_session.Targets[0].MaximumSockets, Is.EqualTo(maximum));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        public void Targets_TheNextCostIsTheRowOfTheNextOrdinal(int sockets)
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", sockets));

            _session.Open(_altar);

            Assert.That(SocketAltarRules.TryGetCost(sockets + 1, out SocketAltarCost expected), Is.True);
            SocketAltarCost shown = _session.Targets[0].NextCost;
            Assert.That(shown.Ordinal, Is.EqualTo(expected.Ordinal));
            Assert.That(shown.FragmentQuantity, Is.EqualTo(expected.FragmentQuantity));
            Assert.That(shown.AttunementGemQuantity, Is.EqualTo(expected.AttunementGemQuantity));
            Assert.That(shown.MinimumSacrificeValue, Is.EqualTo(expected.MinimumSacrificeValue));
            Assert.That(_session.Targets[0].IsSelectable, Is.True);
            Assert.That(_session.Targets[0].UnavailableReason, Is.Null);
        }

        [Test]
        public void Targets_APieceAtItsMaximum_IsListedButNotSelectable_WithTheReason()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 5));
            _backpack.Put(SwordSlot, "TEST_SWORD", Piece("TEST_SWORD", 1));

            _session.Open(_altar);

            Assert.That(_session.Targets.Count, Is.EqualTo(2));
            SocketAltarTarget maxed = _session.Targets[0];
            Assert.That(maxed.IsSelectable, Is.False);
            Assert.That(maxed.UnavailableReason, Is.EqualTo("Esta pieza ya tiene el máximo de ranuras."));
            Assert.That(maxed.NextCost.IsResolved, Is.False);
            _session.SelectTarget(0);
            Assert.That(_session.SelectedTargetIndex, Is.EqualTo(-1), "a piece at its maximum can never be chosen");
            _session.SelectTarget(1);
            Assert.That(_session.SelectedTargetIndex, Is.EqualTo(1));
        }

        [Test]
        public void Open_ReservesNothingAndSendsNothing()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0));

            _session.Open(_altar);

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
            Assert.That(_altar.Requests, Is.Empty);
            Assert.That(_altar.CancelCount, Is.Zero);
        }

        // ---- the materials payment (S4) -------------------------------------------------------------------------------------

        [Test]
        public void Materials_ShowTheRequiredAndOwnedQuantities_SummedAcrossStacks()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 3));
            _backpack.Put(FragmentSlot, SocketAltarRules.FragmentLootId, quantity: 6);
            _backpack.Put(5, SocketAltarRules.FragmentLootId, quantity: 7);
            _backpack.Put(GemSlot, SocketAltarRules.AttunementGemLootId, quantity: 1);
            _session.Open(_altar);

            _session.SelectTarget(0);

            Assert.That(SocketAltarRules.TryGetCost(4, out SocketAltarCost cost), Is.True);
            Assert.That(_session.Materials.FragmentsRequired, Is.EqualTo(cost.FragmentQuantity));
            Assert.That(_session.Materials.AttunementGemsRequired, Is.EqualTo(cost.AttunementGemQuantity));
            Assert.That(_session.Materials.FragmentsOwned, Is.EqualTo(13));
            Assert.That(_session.Materials.AttunementGemsOwned, Is.EqualTo(1));
        }

        [Test]
        public void Confirm_WithoutTheMaterials_IsDisabled_AndTheVerdictIsTheRulesOwn()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0));
            _backpack.Put(FragmentSlot, SocketAltarRules.FragmentLootId, quantity: 1);
            _backpack.Put(GemSlot, SocketAltarRules.AttunementGemLootId, quantity: 1);
            _session.Open(_altar);
            _session.SelectTarget(0);

            Assert.That(_session.CanConfirm, Is.False);
            Assert.That(_session.VerdictFailure, Is.EqualTo(SocketAltarFailure.InsufficientMaterials));
            Assert.That(_session.Verdict, Is.EqualTo(SocketAltarText.Failure(SocketAltarFailure.InsufficientMaterials)));
            Assert.That(_session.VerdictFailure, Is.EqualTo(RulesVerdict(SocketAltarRequest.ForBackpackTarget(ChestSlot,
                SocketAltarPaymentKind.Materials)).Failure));
            _session.Confirm();
            Assert.That(_altar.Requests, Is.Empty, "a verdict with a failure never sends");
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
        }

        [Test]
        public void Confirm_WithTheMaterials_SendsExactlyTheRequestOfABackpackTarget()
        {
            ChestWithMaterials(sockets: 2);
            _session.Open(_altar);
            _session.SelectTarget(0);

            Assert.That(_session.CanConfirm, Is.True);
            Assert.That(_session.Verdict, Is.EqualTo(SocketAltarText.ReadyToStart));
            _session.Confirm();

            Assert.That(_altar.Requests.Count, Is.EqualTo(1));
            SocketAltarRitualRequest request = _altar.Requests[0];
            Assert.That(request.TargetIsEquipped, Is.False);
            Assert.That(request.TargetSlot, Is.EqualTo(ChestSlot));
            Assert.That(request.Payment, Is.EqualTo(SocketAltarPaymentKind.Materials));
            Assert.That(request.SacrificeSlot, Is.EqualTo(-1));
            Assert.That(request.ExpectedInventoryRevision, Is.EqualTo(_backpack.Revision));
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Requesting));
        }

        [Test]
        public void Confirm_ForAnEquippedTarget_NamesTheEquipmentSlotNeverARecord()
        {
            _equipment.Equip(EquipmentSlot.Armor, "TEST_CHEST", Piece("TEST_CHEST", 1));
            _backpack.Put(FragmentSlot, SocketAltarRules.FragmentLootId, quantity: 20);
            _backpack.Put(GemSlot, SocketAltarRules.AttunementGemLootId, quantity: 5);
            _session.Open(_altar);
            _session.SelectTarget(0);

            _session.Confirm();

            SocketAltarRitualRequest request = _altar.Requests.Single();
            Assert.That(request.TargetIsEquipped, Is.True);
            Assert.That(request.EquippedSlot, Is.EqualTo(EquipmentSlot.Armor));
            Assert.That(request.Payment, Is.EqualTo(SocketAltarPaymentKind.Materials));
        }

        [Test]
        public void Confirm_WhenTheRequestNeverLeavesThisPeer_StaysSelectingWithAMessage()
        {
            ChestWithMaterials(sockets: 0);
            _altar.AcceptRequests = false;
            _session.Open(_altar);
            _session.SelectTarget(0);

            _session.Confirm();

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
            Assert.That(_session.Message, Is.EqualTo(SocketAltarText.RequestNotSent));
        }

        [Test]
        public void Confirm_WithoutATarget_SendsNothing_AndAsksForOne()
        {
            ChestWithMaterials(sockets: 0);
            _session.Open(_altar);

            Assert.That(_session.CanConfirm, Is.False);
            Assert.That(_session.Verdict, Is.EqualTo(SocketAltarText.SelectPiece));
            _session.Confirm();
            Assert.That(_altar.Requests, Is.Empty);
        }

        // ---- the sacrifice payment (S4) -------------------------------------------------------------------------------------

        [Test]
        public void Sacrifice_ListsTheBackpackPiecesExceptTheTarget_WithTheirInstanceValue()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0));
            _backpack.Put(BootsSlot, "TEST_BOOTS", Piece("TEST_BOOTS", 0, armorLevel: 3));
            _backpack.Put(SwordSlot, "TEST_SWORD", Piece("TEST_SWORD", 0));
            _backpack.Put(FragmentSlot, SocketAltarRules.FragmentLootId, quantity: 3);
            _session.Open(_altar);
            _session.SelectTarget(IndexOfBackpackTarget(ChestSlot));

            _session.SelectPayment(SocketAltarPaymentKind.Sacrifice);

            Assert.That(_session.Sacrifices.Select(o => o.Slot), Is.EqualTo(new[] { SwordSlot, BootsSlot }),
                "the other backpack equipment pieces in slot order: not the target, not the materials");
            foreach (SocketAltarSacrificeOption option in _session.Sacrifices)
            {
                _backpack.TryGetSlot(option.Slot, out LootInventorySlot slot, out EquipmentUnitNetworkData record);
                Assert.That(_catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition), Is.True);
                Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(definition, record, _catalog, out int expected), Is.True);
                Assert.That(option.Value, Is.EqualTo(expected), $"slot {option.Slot} shows the instance value the game already uses");
            }
        }

        [Test]
        public void Sacrifice_IsSelectableOnlyWhenTheRuleAcceptsItsValue_ForTheOrdinalOfTheTarget()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0));
            _backpack.Put(BootsSlot, "TEST_BOOTS", Piece("TEST_BOOTS", 0, armorLevel: 3));
            _backpack.Put(SwordSlot, "TEST_GLOVES", Piece("TEST_GLOVES", 0));
            _session.Open(_altar);
            _session.SelectTarget(0);
            _session.SelectPayment(SocketAltarPaymentKind.Sacrifice);

            SocketAltarSacrificeOption cheap = _session.Sacrifices.Single(o => o.Slot == SwordSlot);
            SocketAltarSacrificeOption valuable = _session.Sacrifices.Single(o => o.Slot == BootsSlot);
            Assert.That(SocketAltarRules.TryGetCost(1, out SocketAltarCost cost), Is.True);
            Assert.That(cheap.Value, Is.LessThan(cost.MinimumSacrificeValue));
            Assert.That(valuable.Value, Is.GreaterThanOrEqualTo(cost.MinimumSacrificeValue));
            Assert.That(cheap.IsSelectable, Is.False);
            Assert.That(cheap.UnavailableReason, Is.EqualTo(SocketAltarText.InsufficientValueReason));
            Assert.That(valuable.IsSelectable, Is.True);
            Assert.That(valuable.UnavailableReason, Is.Null);

            _session.SelectSacrifice(_session.Sacrifices.ToList().IndexOf(cheap));
            Assert.That(_session.SelectedSacrificeIndex, Is.EqualTo(-1), "an insufficient piece cannot be chosen");
        }

        [Test]
        public void Sacrifice_ForAnEquippedTarget_OffersEveryBackpackPiece()
        {
            _equipment.Equip(EquipmentSlot.Armor, "TEST_CHEST", Piece("TEST_CHEST", 0));
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0, armorLevel: 3));
            _backpack.Put(BootsSlot, "TEST_BOOTS", Piece("TEST_BOOTS", 0, armorLevel: 3));
            _session.Open(_altar);
            _session.SelectTarget(0);

            _session.SelectPayment(SocketAltarPaymentKind.Sacrifice);

            Assert.That(_session.Sacrifices.Select(o => o.Slot), Is.EqualTo(new[] { ChestSlot, BootsSlot }));
        }

        [Test]
        public void Sacrifice_WithoutAChosenPiece_CannotConfirm_AndAsksForOne()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0));
            _backpack.Put(BootsSlot, "TEST_BOOTS", Piece("TEST_BOOTS", 0, armorLevel: 3));
            _session.Open(_altar);
            _session.SelectTarget(0);

            _session.SelectPayment(SocketAltarPaymentKind.Sacrifice);

            Assert.That(_session.CanConfirm, Is.False);
            Assert.That(_session.Verdict, Is.EqualTo(SocketAltarText.SelectSacrifice));
        }

        [Test]
        public void SacrificeRows_CarryTheMinimumValueOfTheNextSocket_FromTheRuleRow()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0));
            _backpack.Put(BootsSlot, "TEST_BOOTS", Piece("TEST_BOOTS", 0, armorLevel: 3));
            _session.Open(_altar);
            _session.SelectTarget(0);
            _session.SelectPayment(SocketAltarPaymentKind.Sacrifice);

            Assert.That(SocketAltarRules.TryGetCost(1, out SocketAltarCost firstSocket), Is.True);
            Assert.That(_session.Sacrifices, Is.Not.Empty);
            Assert.That(_session.Sacrifices.All(option => option.MinimumValue == firstSocket.MinimumSacrificeValue), Is.True);
            Assert.That(firstSocket.MinimumSacrificeValue, Is.GreaterThan(0));
        }

            [Test]
        public void Confirm_WithASacrifice_SendsExactlyThatRequest_AndWarnsAboutTheDestruction()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0));
            _backpack.Put(BootsSlot, "TEST_BOOTS", Piece("TEST_BOOTS", 0, armorLevel: 3));
            _session.Open(_altar);
            _session.SelectTarget(0);
            Assert.That(_session.ShowsSacrificeWarning, Is.False, "materials destroy nothing");

            _session.SelectPayment(SocketAltarPaymentKind.Sacrifice);
            _session.SelectSacrifice(0);

            Assert.That(_session.ShowsSacrificeWarning, Is.True);
            Assert.That(SocketAltarText.SacrificeWarning,
                Is.EqualTo("Advertencia: el sacrificio destruye la pieza con todas sus gemas, ranuras, escalados e imbución, y no se puede deshacer. Solo se pueden sacrificar piezas de la mochila, no las equipadas."));
            Assert.That(_session.CanConfirm, Is.True);
            Assert.That(_session.VerdictFailure, Is.EqualTo(RulesVerdict(SocketAltarRequest.ForBackpackTarget(ChestSlot,
                SocketAltarPaymentKind.Sacrifice, BootsSlot)).Failure));
            _session.Confirm();

            SocketAltarRitualRequest request = _altar.Requests.Single();
            Assert.That(request.TargetIsEquipped, Is.False);
            Assert.That(request.TargetSlot, Is.EqualTo(ChestSlot));
            Assert.That(request.Payment, Is.EqualTo(SocketAltarPaymentKind.Sacrifice));
            Assert.That(request.SacrificeSlot, Is.EqualTo(BootsSlot));
        }

        [Test]
        public void SelectingATargetAgain_ClearsTheChosenSacrifice()
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 0));
            _backpack.Put(SwordSlot, "TEST_SWORD", Piece("TEST_SWORD", 0));
            _backpack.Put(BootsSlot, "TEST_BOOTS", Piece("TEST_BOOTS", 0, armorLevel: 3));
            _session.Open(_altar);
            _session.SelectTarget(IndexOfBackpackTarget(ChestSlot));
            _session.SelectPayment(SocketAltarPaymentKind.Sacrifice);
            _session.SelectSacrifice(_session.Sacrifices.ToList().FindIndex(o => o.Slot == BootsSlot));
            Assert.That(_session.SelectedSacrificeIndex, Is.GreaterThanOrEqualTo(0));

            _session.SelectTarget(IndexOfBackpackTarget(SwordSlot));

            Assert.That(_session.SelectedSacrificeIndex, Is.EqualTo(-1));
            Assert.That(_session.CanConfirm, Is.False);
        }

        // ---- the Altar state (S2, S3) --------------------------------------------------------------------------------------

        [Test]
        public void ASpentAltar_DisablesConfirm_AndSaysSo()
        {
            ChestWithMaterials(sockets: 0);
            _session.Open(_altar);
            _session.SelectTarget(0);
            Assert.That(_session.CanConfirm, Is.True);
            int before = _changed;

            _altar.IsSpent = true;
            _session.Refresh();

            Assert.That(_session.CanConfirm, Is.False);
            Assert.That(_session.AltarStatus, Is.EqualTo("Altar agotado: solo se puede usar una vez por Raid."));
            Assert.That(_changed, Is.GreaterThan(before), "the panel is told to redraw");
            _session.Confirm();
            Assert.That(_altar.Requests, Is.Empty);
        }

        [Test]
        public void AnAltarReservedByAnotherPlayer_DisablesConfirm_AndSaysItIsInUse()
        {
            ChestWithMaterials(sockets: 0);
            _session.Open(_altar);
            _session.SelectTarget(0);

            _altar.IsReserved = true;
            _session.Refresh();

            Assert.That(_session.CanConfirm, Is.False);
            Assert.That(_session.AltarStatus, Is.EqualTo("Altar en uso: otro jugador está realizando el ritual. Espera a que termine."));
            _altar.IsReserved = false;
            _session.Refresh();
            Assert.That(_session.CanConfirm, Is.True, "the Altar is free again");
            Assert.That(_session.AltarStatus, Is.Empty);
        }

        // ---- the ritual (S3, S7) --------------------------------------------------------------------------------------------

        [Test]
        public void TheRitual_FollowsTheReplicatedReservationAndTimer()
        {
            StartRitual();

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Requesting));
            _altar.IsReserved = true;
            _altar.IsReservedByLocalPlayer = true;
            _altar.RitualProgress = 0.4f;
            _session.Refresh();

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Ritual));
            Assert.That(_session.Progress, Is.EqualTo(0.4f));
            Assert.That(_session.AltarStatus, Is.Empty, "the reservation is the player's own");
            _altar.RitualProgress = 0.9f;
            _session.Refresh();
            Assert.That(_session.Progress, Is.EqualTo(0.9f));
        }

        [Test]
        public void Open_WhenTheLocalPlayerAlreadyHoldsTheAltar_GoesStraightToTheRitual()
        {
            _altar.IsReserved = true;
            _altar.IsReservedByLocalPlayer = true;
            _altar.RitualProgress = 0.5f;

            _session.Open(_altar);

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Ritual));
            Assert.That(_session.Progress, Is.EqualTo(0.5f));
        }

        [Test]
        public void CancelRitual_SendsTheCancel_AndTheOutcomeReturnsToSelectionKeepingThePanelOpen()
        {
            StartRitual();
            MakeLocalOccupant();

            _session.CancelRitual();

            Assert.That(_altar.CancelCount, Is.EqualTo(1));
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Ritual), "the Altar decides when the ritual ends");
            _altar.ReleaseReservation();
            _session.Observe(Outcome(SocketAltarOutcomeKind.Interrupted, SocketAltarOutcomeReason.Cancelled));
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
            Assert.That(_session.Message, Is.EqualTo("Ritual cancelado. No se consumió nada."));
            Assert.That(_session.IsOpen, Is.True);
        }

        [Test]
        public void Close_DuringTheRitual_CancelsIt_AndTheLaterOutcomeReachesTheHud()
        {
            StartRitual();
            MakeLocalOccupant();

            _session.Close();

            Assert.That(_altar.CancelCount, Is.EqualTo(1));
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Closed));
            _altar.ReleaseReservation();
            _session.Observe(Outcome(SocketAltarOutcomeKind.Interrupted, SocketAltarOutcomeReason.Cancelled));
            Assert.That(_notices, Is.EqualTo(new[] { "Ritual cancelado. No se consumió nada." }));
        }

        [Test]
        public void Close_BeforeTheReservationShows_StillSendsTheCancel_SoNoRitualRunsWithThePanelClosed()
        {
            StartRitual();
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Requesting));

            _session.Close();

            Assert.That(_altar.CancelCount, Is.EqualTo(1));
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Closed));
        }

        [Test]
        public void Close_WithNoRitualRunning_CancelsNothing()
        {
            ChestWithMaterials(sockets: 0);
            _session.Open(_altar);
            _session.SelectTarget(0);

            _session.Close();

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Closed));
            Assert.That(_altar.CancelCount, Is.Zero);
            Assert.That(_altar.Requests, Is.Empty);
        }

        [Test]
        public void Dispose_WhileTheRitualRuns_CancelsIt()
        {
            StartRitual();
            MakeLocalOccupant();

            _session.Dispose();

            Assert.That(_altar.CancelCount, Is.EqualTo(1));
        }

        // ---- the outcomes (S7) ----------------------------------------------------------------------------------------------

        [Test]
        public void Completed_ForTheLocalPlayer_ClosesThePanel_WithoutCancelling_AndTellsTheHud()
        {
            StartRitual();
            MakeLocalOccupant();

            _session.Observe(Outcome(SocketAltarOutcomeKind.Completed, SocketAltarOutcomeReason.None));

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Closed));
            Assert.That(_altar.CancelCount, Is.Zero, "a completed ritual is never cancelled");
            Assert.That(_notices, Is.EqualTo(new[] { "Ranura desbloqueada." }));
        }

        [Test]
        public void TheNoticeTone_ACompletedRitualIsNotARejection_ButAnInterruptionAndARejectionAre()
        {
            StartRitual();
            MakeLocalOccupant();
            _altar.ReleaseReservation();

            _session.Observe(Outcome(SocketAltarOutcomeKind.Interrupted, SocketAltarOutcomeReason.Damage));
            _session.Observe(Outcome(SocketAltarOutcomeKind.Rejected, SocketAltarOutcomeReason.Reserved));

            Assert.That(_noticeIsRejection, Is.EqualTo(new[] { true, true }));

            _notices.Clear();
            _noticeIsRejection.Clear();
            _session.Observe(Outcome(SocketAltarOutcomeKind.Completed, SocketAltarOutcomeReason.None));

            Assert.That(_notices, Is.EqualTo(new[] { "Ranura desbloqueada." }));
            Assert.That(_noticeIsRejection, Is.EqualTo(new[] { false }), "a success is never painted as a failure");
        }

        [Test]
        public void AnOutcomeOfAnotherPlayer_ChangesNothing()
        {
            StartRitual();
            MakeLocalOccupant();
            PlayerRef other = PlayerRef.FromIndex(2);

            _session.Observe(new SocketAltarOutcomeEvent(1, SocketAltarOutcomeKind.Completed, SocketAltarOutcomeReason.None,
                SocketAltarFailure.None, other, 5));
            _session.Observe(new SocketAltarOutcomeEvent(0, SocketAltarOutcomeKind.Rejected, SocketAltarOutcomeReason.Reserved,
                SocketAltarFailure.None, other, 5));

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Ritual));
            Assert.That(_notices, Is.Empty);
        }

        [Test]
        public void ARejection_WhileRequesting_ReturnsToSelectionWithTheReason()
        {
            StartRitual();

            _session.Observe(Outcome(SocketAltarOutcomeKind.Rejected, SocketAltarOutcomeReason.Reserved));

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
            Assert.That(_session.Message, Is.EqualTo("Altar en uso: otro jugador está realizando el ritual. Espera a que termine."));
        }

        [Test]
        public void ARuleRejection_ShowsTheRuleFailure()
        {
            StartRitual();

            _session.Observe(new SocketAltarOutcomeEvent(0, SocketAltarOutcomeKind.Rejected, SocketAltarOutcomeReason.RuleRejected,
                SocketAltarFailure.InsufficientSacrificeValue, _altar.LocalPlayer, 5));

            Assert.That(_session.Message, Is.EqualTo("Valor de sacrificio insuficiente"));
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
        }

        [TestCase(SocketAltarOutcomeReason.Damage, "El ritual se interrumpió por daño. No se consumió nada.")]
        [TestCase(SocketAltarOutcomeReason.OutOfRange, "El ritual se interrumpió porque te alejaste del Altar. No se consumió nada.")]
        public void Interrupted_ByDamageOrDistance_KeepsThePanelOpenWithTheReason(SocketAltarOutcomeReason reason, string expected)
        {
            StartRitual();
            MakeLocalOccupant();
            _altar.ReleaseReservation();

            _session.Observe(Outcome(SocketAltarOutcomeKind.Interrupted, reason));

            Assert.That(_session.IsOpen, Is.True);
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
            Assert.That(_session.Message, Is.EqualTo(expected));
        }

        [TestCase(SocketAltarOutcomeReason.Damage, "El ritual se interrumpió por daño. No se consumió nada.")]
        [TestCase(SocketAltarOutcomeReason.OutOfRange, "El ritual se interrumpió porque te alejaste del Altar. No se consumió nada.")]
        public void Interrupted_WithThePanelOpen_TellsTheHudToo_SoItIsNotOnlyInsideThePanel(SocketAltarOutcomeReason reason, string expected)
        {
            StartRitual();
            MakeLocalOccupant();
            _altar.ReleaseReservation();

            _session.Observe(Outcome(SocketAltarOutcomeKind.Interrupted, reason));

            Assert.That(_session.IsOpen, Is.True);
            Assert.That(_session.Message, Is.EqualTo(expected), "the panel keeps its inline line");
            Assert.That(_notices, Is.EqualTo(new[] { expected }), "and the HUD gets the same text once");
        }

        [Test]
        public void ARejection_WithThePanelOpen_TellsTheHudToo()
        {
            StartRitual();
            Assert.That(_notices, Is.Empty, "opening, previewing and requesting are not rejections");

            _session.Observe(Outcome(SocketAltarOutcomeKind.Rejected, SocketAltarOutcomeReason.Reserved));

            Assert.That(_session.Message, Is.EqualTo("Altar en uso: otro jugador está realizando el ritual. Espera a que termine."));
            Assert.That(_notices, Is.EqualTo(new[] { "Altar en uso: otro jugador está realizando el ritual. Espera a que termine." }));
        }

        [TestCase(SocketAltarOutcomeReason.Dead)]
        [TestCase(SocketAltarOutcomeReason.Downed)]
        [TestCase(SocketAltarOutcomeReason.Disconnected)]
        public void Interrupted_ByDeathDownedOrDisconnection_ClosesThePanelAndTellsTheHud(SocketAltarOutcomeReason reason)
        {
            StartRitual();
            MakeLocalOccupant();
            _altar.ReleaseReservation();

            _session.Observe(Outcome(SocketAltarOutcomeKind.Interrupted, reason));

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Closed));
            Assert.That(_notices.Count, Is.EqualTo(1));
            Assert.That(_notices[0], Is.EqualTo(SocketAltarText.Outcome(Outcome(SocketAltarOutcomeKind.Interrupted, reason))));
            Assert.That(_altar.CancelCount, Is.Zero, "the ritual already ended");
        }

        [Test]
        public void AnInterruption_AfterThePanelClosed_GoesToTheHud()
        {
            _session.Open(_altar);
            _session.Close();

            _session.Observe(Outcome(SocketAltarOutcomeKind.Interrupted, SocketAltarOutcomeReason.Damage));

            Assert.That(_notices, Is.EqualTo(new[] { "El ritual se interrumpió por daño. No se consumió nada." }));
        }

        // ---- following the replicated state (S7) ---------------------------------------------------------------------------

        [Test]
        public void Refresh_WithoutAnyChange_RaisesNoRedraw()
        {
            ChestWithMaterials(sockets: 0);
            _session.Open(_altar);
            Assert.That(_session.IsOpen, Is.True, "the panel opened");
            Assert.That(_session.Targets.Count, Is.EqualTo(1), "the lists were built");
            _session.SelectTarget(0);
            Assert.That(_session.SelectedTargetIndex, Is.EqualTo(0), "the selection was made");
            Assert.That(_changed, Is.GreaterThan(0), "a first redraw happened");
            int before = _changed;

            for (int frame = 0; frame < 10; frame++) _session.Refresh();

            Assert.That(_changed, Is.EqualTo(before), "the lists are rebuilt on a revision change, never every frame");
        }

        [Test]
        public void ABackpackChange_RebuildsTheLists_AndTheVerdictFollowsIt()
        {
            ChestWithMaterials(sockets: 0);
            _session.Open(_altar);
            _session.SelectTarget(0);
            Assert.That(_session.CanConfirm, Is.True);

            _backpack.Clear(FragmentSlot);
            _session.Refresh();

            Assert.That(_session.CanConfirm, Is.False);
            Assert.That(_session.VerdictFailure, Is.EqualTo(SocketAltarFailure.InsufficientMaterials));
            Assert.That(_session.Materials.FragmentsOwned, Is.Zero);
        }

        [Test]
        public void AnEquipmentChange_RebuildsTheTargets()
        {
            _session.Open(_altar);
            Assert.That(_session.Targets, Is.Empty);

            _equipment.Equip(EquipmentSlot.Helmet, "TEST_HELMET", Piece("TEST_HELMET", 0));
            _session.Refresh();

            Assert.That(_session.Targets.Count, Is.EqualTo(1));
        }

        [Test]
        public void ASelectedPieceThatLeavesTheBackpack_ClearsTheSelection()
        {
            ChestWithMaterials(sockets: 0);
            _session.Open(_altar);
            Assert.That(_session.IsOpen, Is.True, "the panel opened");
            Assert.That(_session.Targets.Count, Is.EqualTo(1), "the lists were built");
            _session.SelectTarget(0);
            Assert.That(_session.SelectedTargetIndex, Is.EqualTo(0), "the selection was really made");

            _backpack.Clear(ChestSlot);
            _session.Refresh();

            Assert.That(_session.SelectedTargetIndex, Is.EqualTo(-1));
            Assert.That(_session.CanConfirm, Is.False);
        }

        [Test]
        public void ASelectedPieceThatReachesItsMaximumElsewhere_IsNoLongerSelected()
        {
            ChestWithMaterials(sockets: 4);
            _session.Open(_altar);
            _session.SelectTarget(0);

            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", 5));
            _session.Refresh();

            Assert.That(_session.SelectedTargetIndex, Is.EqualTo(-1));
            Assert.That(_session.Targets[0].IsSelectable, Is.False);
        }

        [Test]
        public void WhileRequesting_AnAltarThatTurnsSpent_ReturnsToSelection()
        {
            StartRitual();

            _altar.IsSpent = true;
            _session.Refresh();

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
            Assert.That(_session.CanConfirm, Is.False);
        }

        [Test]
        public void WhileRequesting_AnAltarReservedByAnotherPlayer_ReturnsToSelection()
        {
            StartRitual();

            _altar.IsReserved = true;
            _session.Refresh();

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
            Assert.That(_session.AltarStatus, Is.EqualTo("Altar en uso: otro jugador está realizando el ritual. Espera a que termine."));
        }

        [Test]
        public void WhenTheReservationVanishes_TheCompletedOutcomeStillClosesThePanel()
        {
            StartRitual();
            MakeLocalOccupant();
            _altar.ReleaseReservation();
            _altar.IsSpent = true;

            _session.Refresh();
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Selecting));
            _session.Observe(Outcome(SocketAltarOutcomeKind.Completed, SocketAltarOutcomeReason.None));

            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Closed));
            Assert.That(_notices, Is.EqualTo(new[] { "Ranura desbloqueada." }));
        }

        // ---- fixture --------------------------------------------------------------------------------------------------------

        private SocketAltarOutcomeEvent Outcome(SocketAltarOutcomeKind kind, SocketAltarOutcomeReason reason) =>
            new(kind == SocketAltarOutcomeKind.Rejected ? 0 : 1, kind, reason, SocketAltarFailure.None, _altar.LocalPlayer, 5);

        private void ChestWithMaterials(int sockets)
        {
            _backpack.Put(ChestSlot, "TEST_CHEST", Piece("TEST_CHEST", sockets));
            _backpack.Put(FragmentSlot, SocketAltarRules.FragmentLootId, quantity: 99);
            _backpack.Put(GemSlot, SocketAltarRules.AttunementGemLootId, quantity: 99);
        }

        private void StartRitual()
        {
            ChestWithMaterials(sockets: 0);
            _session.Open(_altar);
            _session.SelectTarget(0);
            _session.Confirm();
            Assert.That(_altar.Requests.Count, Is.EqualTo(1), "fixture: the ritual request was sent");
        }

        private void MakeLocalOccupant()
        {
            _altar.IsReserved = true;
            _altar.IsReservedByLocalPlayer = true;
            _session.Refresh();
            Assert.That(_session.Stage, Is.EqualTo(SocketAltarStage.Ritual), "fixture: the ritual runs");
        }

        private int IndexOfBackpackTarget(int slot)
        {
            int index = _session.Targets.ToList().FindIndex(t => !t.IsEquipped && t.BackpackSlot == slot);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), $"fixture: backpack slot {slot} is a target");
            return index;
        }

        /// <summary>The unlock rule on the same copies the session reads: what the panel must agree with.</summary>
        private SocketAltarEvaluation RulesVerdict(in SocketAltarRequest request)
        {
            var slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
            var records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];
            for (int index = 0; index < slots.Length; index++) _backpack.TryGetSlot(index, out slots[index], out records[index]);
            return SocketAltarRules.Evaluate(slots, records, request, _catalog);
        }

        private int IndexOf(string id)
        {
            Assert.That(_catalog.TryGetIndex(new LootId(id), out int index), Is.True, id);
            return index;
        }

        private EquipmentUnitNetworkData Piece(string id, int sockets, int armorLevel = 0)
        {
            Assert.That(_catalog.TryGetByIndex(IndexOf(id), out LootDefinition definition), Is.True);
            Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < sockets; index++) list.Add(default);
            Assert.That(GemSocketSet.TryCreate(kind, list, out GemSocketSet set, out string error), Is.True, error);
            EquipmentUnitNetworkData record;
            if (kind == GemSocketPieceKind.Weapon)
            {
                Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set, default,
                    out WeaponInstanceModifiers modifiers, out error), Is.True, error);
                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, _catalog, out record, out error),
                    Is.True, error);
                return record;
            }

            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, kind == GemSocketPieceKind.Shield ? 0 : armorLevel, default, _catalog,
                out record, out error), Is.True, error);
            return record;
        }

        private sealed class FakeBackpack : ISocketAltarBackpack
        {
            private readonly LootInventorySlot[] _slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
            private readonly EquipmentUnitNetworkData[] _records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];
            public LootDefinitionCatalog Catalog { get; }
            public int Revision { get; private set; }

            public FakeBackpack(LootDefinitionCatalog catalog) => Catalog = catalog;

            public void Put(int slot, string id, EquipmentUnitNetworkData record = default, int quantity = 1)
            {
                Assert.That(Catalog.TryGetIndex(new LootId(id), out int index), Is.True, id);
                Assert.That(LootInventorySlot.TryCreate(index, quantity, RaidLootOrigin.Dungeon, out _slots[slot]), Is.True);
                _records[slot] = record;
                Revision++;
            }

            public void Clear(int slot)
            {
                _slots[slot] = default;
                _records[slot] = default;
                Revision++;
            }

            public bool TryGetSlot(int slot, out LootInventorySlot inventory, out EquipmentUnitNetworkData record)
            {
                inventory = default;
                record = default;
                if (slot < 0 || slot >= _slots.Length) return false;
                inventory = _slots[slot];
                record = _records[slot];
                return true;
            }
        }

        private sealed class FakeEquipment : ISocketAltarEquipment
        {
            private readonly Dictionary<EquipmentSlot, (string Id, EquipmentUnitNetworkData Record)> _equipped = new();
            public LootDefinitionCatalog Catalog { get; set; }
            public int Revision { get; private set; }

            public void Equip(EquipmentSlot slot, string id, EquipmentUnitNetworkData record)
            {
                _equipped[slot] = (id, record);
                Revision++;
            }

            public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition)
            {
                definition = null;
                return _equipped.TryGetValue(slot, out var entry) && Catalog.TryGet(entry.Id, out definition);
            }

            public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record)
            {
                record = _equipped.TryGetValue(slot, out var entry) ? entry.Record : default;
                return EquipmentSlotRules.IsEquipmentSlot(slot);
            }
        }

        private sealed class FakeAltar : ISocketAltarEndpoint
        {
            public PlayerRef LocalPlayer { get; } = PlayerRef.FromIndex(1);
            public bool IsSpent { get; set; }
            public bool IsReserved { get; set; }
            public bool IsReservedByLocalPlayer { get; set; }
            public float RitualProgress { get; set; }
            public bool AcceptRequests { get; set; } = true;
            public readonly List<SocketAltarRitualRequest> Requests = new();
            public int CancelCount { get; private set; }

            public bool TryRequestRitual(in SocketAltarRitualRequest request)
            {
                if (!AcceptRequests) return false;
                Requests.Add(request);
                return true;
            }

            public bool TryCancelRitual()
            {
                CancelCount++;
                return true;
            }

            public void ReleaseReservation()
            {
                IsReserved = false;
                IsReservedByLocalPlayer = false;
                RitualProgress = 0f;
            }
        }

        private LootDefinitionCatalog CreateCatalog()
        {
            var definitions = new List<LootDefinition>
            {
                Define("TEST_SHIELD", "Escudo de prueba", LootCategory.Shield, 80),
                Define("TEST_CHEST", "Pechera de prueba", LootCategory.Armor, 100),
                Define("TEST_HELMET", "Casco de prueba", LootCategory.Helmet, 50),
                Define("TEST_GLOVES", "Guantes de prueba", LootCategory.Gloves, 139),
                Define("TEST_BOOTS", "Botas de prueba", LootCategory.Boots, 140),
                Define("TEST_NECKLACE", "Collar de prueba", LootCategory.Necklace, 60),
                DefineWeapon("TEST_SWORD", "Espada de prueba", 100),
                Define("TEST_BONE", "Hueso", LootCategory.Resource, 0),
                Define(SocketAltarRules.FragmentLootId, "Fragmento Rúnico", LootCategory.Resource, 0),
                Define(SocketAltarRules.AttunementGemLootId, "Gema de Afinación", LootCategory.Resource, 0)
            };
            LootDefinitionCatalog catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(catalog);
            SetField(catalog, "_definitions", definitions);
            return catalog;
        }

        private LootDefinition Define(string id, string displayName, LootCategory category, int objectValue)
        {
            LootDefinition definition = ScriptableObject.CreateInstance<LootDefinition>();
            _created.Add(definition);
            SetField(definition, "_id", id);
            SetField(definition, "_displayName", displayName);
            SetField(definition, "_category", category);
            SetField(definition, "_objectValue", objectValue);
            return definition;
        }

        private LootDefinition DefineWeapon(string id, string displayName, int objectValue)
        {
            WeaponDefinition weapon = ScriptableObject.CreateInstance<WeaponDefinition>();
            _created.Add(weapon);
            SetField(weapon, "_naturalScalingAttribute", CharacterAttribute.Strength);
            LootDefinition definition = Define(id, displayName, LootCategory.Weapon, objectValue);
            SetField(definition, "_weaponDefinition", weapon);
            return definition;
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
