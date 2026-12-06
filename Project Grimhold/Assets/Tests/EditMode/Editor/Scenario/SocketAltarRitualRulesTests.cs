#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using Fusion;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Scenario
{
    /// <summary>
    /// TASK-349 T2 (S2, S3): the pure decisions of the Dungeon socket Altar ritual. The NetworkBehaviour only gathers a snapshot of
    /// the Altar and of the occupant and applies the verdict, so every rule the spec names is pinned here without Fusion:
    /// "Un segundo jugador no puede usar un Altar reservado", "ritual de 5 s interrumpible por daño, alejamiento, cancelación,
    /// muerte o desconexión" and "Una interrupción libera la reserva y no consume materiales ni equipo".
    /// </summary>
    public sealed class SocketAltarRitualRulesTests
    {
        private static readonly SocketAltarActorSnapshot Healthy = new(true, true, false, true, false);

        private static SocketAltarActorSnapshot With(bool connected = true, bool alive = true, bool downed = false,
            bool inRange = true, bool damaged = false) => new(connected, alive, downed, inRange, damaged);

        // ---- accepting a request ----------------------------------------------------------------------------------------

        [Test]
        public void EvaluateRequest_OnAFreeAltarWithAHealthyNearbyActor_Accepts()
        {
            Assert.That(SocketAltarRitualRules.EvaluateRequest(false, false, Healthy), Is.EqualTo(SocketAltarOutcomeReason.None));
        }

        [Test]
        public void EvaluateRequest_OnASpentAltar_RejectsAsSpent()
        {
            Assert.That(SocketAltarRitualRules.EvaluateRequest(true, false, Healthy), Is.EqualTo(SocketAltarOutcomeReason.Spent));
        }

        [Test]
        public void EvaluateRequest_WhenSpentAndReserved_ReportsSpentBecauseNobodyCanUseItAgain()
        {
            Assert.That(SocketAltarRitualRules.EvaluateRequest(true, true, Healthy), Is.EqualTo(SocketAltarOutcomeReason.Spent));
        }

        [Test]
        public void EvaluateRequest_OnAnAltarReservedByAnotherPlayer_RejectsAsReserved()
        {
            Assert.That(SocketAltarRitualRules.EvaluateRequest(false, true, Healthy), Is.EqualTo(SocketAltarOutcomeReason.Reserved));
        }

        [TestCase(false, true, false, true, SocketAltarOutcomeReason.Disconnected)]
        [TestCase(true, false, false, true, SocketAltarOutcomeReason.Dead)]
        [TestCase(true, true, true, true, SocketAltarOutcomeReason.Downed)]
        [TestCase(true, true, false, false, SocketAltarOutcomeReason.OutOfRange)]
        public void EvaluateRequest_WhenTheActorCannotUseTheAltar_RejectsWithTheReason(bool connected, bool alive, bool downed,
            bool inRange, SocketAltarOutcomeReason expected)
        {
            Assert.That(SocketAltarRitualRules.EvaluateRequest(false, false, With(connected, alive, downed, inRange)), Is.EqualTo(expected));
        }

        // ---- every tick while reserved ----------------------------------------------------------------------------------

        [Test]
        public void EvaluateTick_WhileTheTimerRunsAndNothingHappens_Continues()
        {
            SocketAltarTickVerdict verdict = SocketAltarRitualRules.EvaluateTick(false, Healthy);

            Assert.That(verdict.Action, Is.EqualTo(SocketAltarTickAction.Continue));
            Assert.That(verdict.Reason, Is.EqualTo(SocketAltarOutcomeReason.None));
        }

        [Test]
        public void EvaluateTick_WhenTheTimerExpiresAndNothingInterrupted_Completes()
        {
            SocketAltarTickVerdict verdict = SocketAltarRitualRules.EvaluateTick(true, Healthy);

            Assert.That(verdict.Action, Is.EqualTo(SocketAltarTickAction.Complete));
            Assert.That(verdict.Reason, Is.EqualTo(SocketAltarOutcomeReason.None));
        }

        [TestCase(false, true, false, true, false, SocketAltarOutcomeReason.Disconnected)]
        [TestCase(true, false, false, true, false, SocketAltarOutcomeReason.Dead)]
        [TestCase(true, true, true, true, false, SocketAltarOutcomeReason.Downed)]
        [TestCase(true, true, false, true, true, SocketAltarOutcomeReason.Damage)]
        [TestCase(true, true, false, false, false, SocketAltarOutcomeReason.OutOfRange)]
        public void EvaluateTick_WhenTheOccupantIsInterrupted_InterruptsWithTheReason(bool connected, bool alive, bool downed,
            bool inRange, bool damaged, SocketAltarOutcomeReason expected)
        {
            SocketAltarTickVerdict verdict = SocketAltarRitualRules.EvaluateTick(false, With(connected, alive, downed, inRange, damaged));

            Assert.That(verdict.Action, Is.EqualTo(SocketAltarTickAction.Interrupt));
            Assert.That(verdict.Reason, Is.EqualTo(expected));
        }

        [Test]
        public void EvaluateTick_WhenAnInterruptionAndTheDeadlineShareATick_TheInterruptionWins()
        {
            SocketAltarTickVerdict verdict = SocketAltarRitualRules.EvaluateTick(true, With(damaged: true));

            Assert.That(verdict.Action, Is.EqualTo(SocketAltarTickAction.Interrupt));
            Assert.That(verdict.Reason, Is.EqualTo(SocketAltarOutcomeReason.Damage));
        }

        [Test]
        public void EvaluateTick_WhenSeveralInterruptionsHold_ReportsTheMostSevereFirst()
        {
            Assert.That(SocketAltarRitualRules.EvaluateTick(false, With(connected: false, alive: false, inRange: false, damaged: true)).Reason,
                Is.EqualTo(SocketAltarOutcomeReason.Disconnected));
            Assert.That(SocketAltarRitualRules.EvaluateTick(false, With(alive: false, inRange: false, damaged: true)).Reason,
                Is.EqualTo(SocketAltarOutcomeReason.Dead));
            Assert.That(SocketAltarRitualRules.EvaluateTick(false, With(downed: true, inRange: false, damaged: true)).Reason,
                Is.EqualTo(SocketAltarOutcomeReason.Downed));
            Assert.That(SocketAltarRitualRules.EvaluateTick(false, With(inRange: false, damaged: true)).Reason,
                Is.EqualTo(SocketAltarOutcomeReason.Damage));
        }

        // ---- cancel ----------------------------------------------------------------------------------------------------

        [Test]
        public void AcceptsCancel_FromTheOccupant_IsAccepted()
        {
            Assert.That(SocketAltarRitualRules.AcceptsCancel(true, 42u, 42u), Is.True);
        }

        [Test]
        public void AcceptsCancel_FromAnotherPlayer_IsIgnored()
        {
            Assert.That(SocketAltarRitualRules.AcceptsCancel(true, 42u, 43u), Is.False);
        }

        [Test]
        public void AcceptsCancel_WhenNobodyHoldsTheAltar_IsIgnored()
        {
            Assert.That(SocketAltarRitualRules.AcceptsCancel(false, 0u, 0u), Is.False);
            Assert.That(SocketAltarRitualRules.AcceptsCancel(false, 42u, 42u), Is.False);
        }

        [Test]
        public void AcceptsCancel_WithNoRequesterAvatar_IsIgnored()
        {
            Assert.That(SocketAltarRitualRules.AcceptsCancel(true, 0u, 0u), Is.False);
        }

        // ---- who sent the request ---------------------------------------------------------------------------------------

        [Test]
        public void IsAvatarOfSender_WhenTheSenderHoldsInputAuthorityOverTheAvatar_IsTrue()
        {
            Assert.That(SocketAltarRitualRules.IsAvatarOfSender(PlayerRef.FromIndex(3), PlayerRef.FromIndex(3)), Is.True);
        }

        [Test]
        public void IsAvatarOfSender_WhenTheAvatarBelongsToAnotherPlayer_IsFalse()
        {
            Assert.That(SocketAltarRitualRules.IsAvatarOfSender(PlayerRef.FromIndex(4), PlayerRef.FromIndex(3)), Is.False);
        }

        [Test]
        public void IsAvatarOfSender_WithoutAPlayerOnEitherSide_IsFalse()
        {
            Assert.That(SocketAltarRitualRules.IsAvatarOfSender(PlayerRef.None, PlayerRef.None), Is.False);
            Assert.That(SocketAltarRitualRules.IsAvatarOfSender(PlayerRef.None, PlayerRef.FromIndex(3)), Is.False);
            Assert.That(SocketAltarRitualRules.IsAvatarOfSender(PlayerRef.FromIndex(3), PlayerRef.None), Is.False);
        }

        // ---- damage since the ritual started ----------------------------------------------------------------------------

        [Test]
        public void WasDamagedSince_WhenTheLastDamageTickDidNotChange_IsFalse()
        {
            Assert.That(SocketAltarRitualRules.WasDamagedSince(0, 0), Is.False);
            Assert.That(SocketAltarRitualRules.WasDamagedSince(120, 120), Is.False);
        }

        [Test]
        public void WasDamagedSince_WhenAHitLandedAfterTheStart_IsTrue()
        {
            Assert.That(SocketAltarRitualRules.WasDamagedSince(0, 305), Is.True);
            Assert.That(SocketAltarRitualRules.WasDamagedSince(120, 305), Is.True);
        }

        // ---- restore (S6, A4) -------------------------------------------------------------------------------------------

        [Test]
        public void ShouldDiscardInheritedRitual_WhenARitualIsActiveButThisInstanceNeverStartedIt_IsTrue()
        {
            Assert.That(SocketAltarRitualRules.ShouldDiscardInheritedRitual(true, false), Is.True);
        }

        [Test]
        public void ShouldDiscardInheritedRitual_WhenThisInstanceStartedTheRitual_IsFalse()
        {
            Assert.That(SocketAltarRitualRules.ShouldDiscardInheritedRitual(true, true), Is.False);
        }

        [Test]
        public void ShouldDiscardInheritedRitual_WhenNoRitualIsActive_IsFalse()
        {
            Assert.That(SocketAltarRitualRules.ShouldDiscardInheritedRitual(false, false), Is.False);
            Assert.That(SocketAltarRitualRules.ShouldDiscardInheritedRitual(false, true), Is.False);
        }

        // ---- the interaction pipeline ------------------------------------------------------------------------------------

        [Test]
        public void IsUsable_OnAFreeAltar_IsTrueForAnyone()
        {
            Assert.That(SocketAltarRitualRules.IsUsable(false, false, false), Is.True);
        }

        [Test]
        public void IsUsable_OnASpentAltar_IsFalseForEveryone()
        {
            Assert.That(SocketAltarRitualRules.IsUsable(true, false, false), Is.False);
            Assert.That(SocketAltarRitualRules.IsUsable(true, true, true), Is.False);
        }

        [Test]
        public void IsUsable_OnAnAltarReserved_IsTrueOnlyForTheOccupant()
        {
            Assert.That(SocketAltarRitualRules.IsUsable(false, true, true), Is.True);
            Assert.That(SocketAltarRitualRules.IsUsable(false, true, false), Is.False);
        }

        // ---- who hears a rejection --------------------------------------------------------------------------------------

        [Test]
        public void DeliversRejectionLocally_WhenTheRequesterIsTheLocalPlayer_IsTrue()
        {
            Assert.That(SocketAltarRitualRules.DeliversRejectionLocally(PlayerRef.FromIndex(1), PlayerRef.FromIndex(1)), Is.True);
        }

        [Test]
        public void DeliversRejectionLocally_WhenTheRequesterIsAnotherPlayer_IsFalse()
        {
            Assert.That(SocketAltarRitualRules.DeliversRejectionLocally(PlayerRef.FromIndex(2), PlayerRef.FromIndex(1)), Is.False);
        }

        [Test]
        public void DeliversRejectionLocally_WhenTheRequestCameFromTheServerItself_IsTrue()
        {
            Assert.That(SocketAltarRitualRules.DeliversRejectionLocally(PlayerRef.None, PlayerRef.FromIndex(1)), Is.True);
        }

        // ---- the request that crosses the wire --------------------------------------------------------------------------

        [Test]
        public void TryCreateRequest_ForABackpackTargetPaidWithMaterials_KeepsTheSlotAndDropsTheSacrificeSlot()
        {
            Assert.That(SocketAltarRitualRequest.TryCreate(false, 7, (int)SocketAltarPaymentKind.Materials, 12, out SocketAltarRitualRequest request),
                Is.True);

            Assert.That(request.TargetIsEquipped, Is.False);
            Assert.That(request.TargetSlot, Is.EqualTo(7));
            Assert.That(request.Payment, Is.EqualTo(SocketAltarPaymentKind.Materials));
            Assert.That(request.SacrificeSlot, Is.EqualTo(-1), "a materials payment never carries a sacrifice");
        }

        [Test]
        public void TryCreateRequest_ForAnEquippedTargetPaidWithASacrifice_KeepsTheEquipmentSlotAndTheSacrificeSlot()
        {
            Assert.That(SocketAltarRitualRequest.TryCreate(true, (int)EquipmentSlot.Armor, (int)SocketAltarPaymentKind.Sacrifice, 12,
                out SocketAltarRitualRequest request), Is.True);

            Assert.That(request.TargetIsEquipped, Is.True);
            Assert.That(request.EquippedSlot, Is.EqualTo(EquipmentSlot.Armor));
            Assert.That(request.Payment, Is.EqualTo(SocketAltarPaymentKind.Sacrifice));
            Assert.That(request.SacrificeSlot, Is.EqualTo(12));
        }

        [TestCase(false, -1, 0, -1)]
        [TestCase(false, LootInventoryRules.PhysicalSlotCount, 0, -1)]
        [TestCase(true, (int)EquipmentSlot.None, 0, -1)]
        [TestCase(true, 99, 0, -1)]
        [TestCase(false, 3, 2, -1)]
        [TestCase(false, 3, -1, -1)]
        [TestCase(false, 3, 1, -1)]
        [TestCase(false, 3, 1, LootInventoryRules.PhysicalSlotCount)]
        public void TryCreateRequest_WithAnOutOfRangeSlotOrAnUnknownPayment_IsRejected(bool equipped, int targetSlot, int payment,
            int sacrificeSlot)
        {
            Assert.That(SocketAltarRitualRequest.TryCreate(equipped, targetSlot, payment, sacrificeSlot, out _), Is.False);
        }

        [Test]
        public void NetworkRequest_RoundTripsTheRequestAndItsPins()
        {
            SocketAltarRitualRequest.TryCreate(true, (int)EquipmentSlot.Helmet, (int)SocketAltarPaymentKind.Sacrifice, 9, out SocketAltarRitualRequest request);
            EquipmentUnitNetworkData targetRecord = EquipmentUnitNetworkData.FromWords(0x1000, 0);
            EquipmentUnitNetworkData sacrificeRecord = EquipmentUnitNetworkData.FromWords(0x2000, 1);

            SocketAltarNetworkRequest stored = SocketAltarNetworkRequest.Create(request, 5, targetRecord, 8, sacrificeRecord);

            Assert.That(stored.TryRead(out SocketAltarRitualRequest read), Is.True);
            Assert.That(read.TargetIsEquipped, Is.True);
            Assert.That(read.EquippedSlot, Is.EqualTo(EquipmentSlot.Helmet));
            Assert.That(read.Payment, Is.EqualTo(SocketAltarPaymentKind.Sacrifice));
            Assert.That(read.SacrificeSlot, Is.EqualTo(9));
            Assert.That(stored.PinsMatch(5, targetRecord, 8, sacrificeRecord), Is.True);
        }

        [Test]
        public void NetworkRequest_PinsRejectATargetThatChangedDuringTheRitual()
        {
            SocketAltarRitualRequest.TryCreate(false, 4, (int)SocketAltarPaymentKind.Materials, -1, out SocketAltarRitualRequest request);
            EquipmentUnitNetworkData record = EquipmentUnitNetworkData.FromWords(0x1000, 0);
            SocketAltarNetworkRequest stored = SocketAltarNetworkRequest.Create(request, 5, record, 0, default);

            Assert.That(stored.PinsMatch(6, record, 0, default), Is.False, "another piece now sits in the slot");
            Assert.That(stored.PinsMatch(5, EquipmentUnitNetworkData.FromWords(0x2000, 0), 0, default), Is.False, "the piece changed");
        }

        [Test]
        public void NetworkRequest_PinsRejectASacrificeThatChangedDuringTheRitual()
        {
            SocketAltarRitualRequest.TryCreate(false, 4, (int)SocketAltarPaymentKind.Sacrifice, 9, out SocketAltarRitualRequest request);
            EquipmentUnitNetworkData target = EquipmentUnitNetworkData.FromWords(0x1000, 0);
            EquipmentUnitNetworkData sacrifice = EquipmentUnitNetworkData.FromWords(0x2000, 0);
            SocketAltarNetworkRequest stored = SocketAltarNetworkRequest.Create(request, 5, target, 8, sacrifice);

            Assert.That(stored.PinsMatch(5, target, 7, sacrifice), Is.False, "another piece now sits in the sacrifice slot");
            Assert.That(stored.PinsMatch(5, target, 8, EquipmentUnitNetworkData.FromWords(0x3000, 0)), Is.False,
                "the sacrificed piece changed");
        }

        [Test]
        public void NetworkRequest_Default_ReadsAsNoRequest()
        {
            Assert.That(default(SocketAltarNetworkRequest).TryRead(out _), Is.False);
        }
    }
}
#endif
