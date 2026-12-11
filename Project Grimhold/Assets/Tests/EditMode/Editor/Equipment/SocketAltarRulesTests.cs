#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-349 T1 (S4, S5): the pure rules of the Dungeon socket Altar (Doc 25 section 7). The cost row is chosen by the ordinal
    /// of the socket being unlocked (current socket count + 1); the piece never exceeds <see cref="GemSocketRules.MaxSockets"/>;
    /// the payment is either materials summed across the backpack stacks or the sacrifice of one backpack equipment piece
    /// measured by its instance value. One atomic rule validates everything and then commits; a rejection leaves every span, and
    /// the equipped output, exactly as they were.
    /// </summary>
    public sealed class SocketAltarRulesTests
    {
        private const int TargetSlot = 9;
        private const int SacrificeSlot = 14;

        private readonly List<Object> _created = new();
        private LootDefinitionCatalog _catalog;

        private int ChestIndex => IndexOf("TEST_CHEST");
        private int BoneIndex => IndexOf("TEST_BONE");

        [SetUp]
        public void SetUp() => _catalog = CreateCatalog();

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
        }

        // ---- the cost table (S4) ----------------------------------------------------------------------------------------

        [TestCase(1, 2, 1, 200)]
        [TestCase(2, 3, 1, 300)]
        [TestCase(3, 5, 1, 500)]
        [TestCase(4, 10, 2, 1000)]
        [TestCase(5, 15, 3, 1500)]
        public void TryGetCost_ReturnsTheDocumentRowOfTheOrdinal(int ordinal, int fragments, int gems, int sacrificeValue)
        {
            Assert.That(SocketAltarRules.TryGetCost(ordinal, out SocketAltarCost cost), Is.True);

            Assert.That(cost.Ordinal, Is.EqualTo(ordinal));
            Assert.That(cost.FragmentQuantity, Is.EqualTo(fragments));
            Assert.That(cost.AttunementGemQuantity, Is.EqualTo(gems));
            Assert.That(cost.MinimumSacrificeValue, Is.EqualTo(sacrificeValue));
            Assert.That(cost.IsResolved, Is.True);
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(6)]
        public void TryGetCost_OutsideTheFiveOrdinals_IsRejectedWithAnUnresolvedCost(int ordinal)
        {
            Assert.That(SocketAltarRules.TryGetCost(ordinal, out SocketAltarCost cost), Is.False);
            Assert.That(cost.IsResolved, Is.False);
        }

        [Test]
        public void TheRitualConstants_AreFiveSecondsAndTheDocumentMaterials()
        {
            Assert.That(SocketAltarRules.RitualDurationSeconds, Is.EqualTo(5));
            Assert.That(SocketAltarRules.FragmentLootId, Is.EqualTo("RES_RUNE_FRAGMENT"));
            Assert.That(SocketAltarRules.AttunementGemLootId, Is.EqualTo("RES_ATTUNEMENT_GEM"));
        }

        [TestCase(0, 1, 2, 1, 200)]
        [TestCase(1, 2, 3, 1, 300)]
        [TestCase(2, 3, 5, 1, 500)]
        [TestCase(3, 4, 10, 2, 1000)]
        [TestCase(4, 5, 15, 3, 1500)]
        public void Evaluate_ResolvesTheOrdinalFromTheCurrentSocketCount(int sockets, int ordinal, int fragments, int gems,
            int sacrificeValue)
        {
            State state = Backpack();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", sockets));
            state.Put(3, IndexOf(SocketAltarRules.FragmentLootId), 99);
            state.Put(4, IndexOf(SocketAltarRules.AttunementGemLootId), 99);
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            SocketAltarEvaluation evaluation = state.Evaluate();

            Assert.That(evaluation.Failure, Is.EqualTo(SocketAltarFailure.None));
            Assert.That(evaluation.Cost.Ordinal, Is.EqualTo(ordinal));
            Assert.That(evaluation.Cost.FragmentQuantity, Is.EqualTo(fragments));
            Assert.That(evaluation.Cost.AttunementGemQuantity, Is.EqualTo(gems));
            Assert.That(evaluation.Cost.MinimumSacrificeValue, Is.EqualTo(sacrificeValue));
        }

        // ---- the maximum per piece (S5) ---------------------------------------------------------------------------------

        [TestCase("TEST_SWORD", 4)]
        [TestCase("TEST_SHIELD", 4)]
        [TestCase("TEST_CHEST", 5)]
        [TestCase("TEST_GLOVES", 2)]
        [TestCase("TEST_HELMET", 1)]
        [TestCase("TEST_BOOTS", 2)]
        [TestCase("TEST_NECKLACE", 1)]
        public void Apply_APieceAtItsMaximum_CannotUnlockAnotherSocket(string pieceId, int maximum)
        {
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, IndexOf(pieceId), Piece(pieceId, maximum));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            SocketAltarFailure failure = state.Apply(out EquipmentUnitNetworkData equipped);

            Assert.That(failure, Is.EqualTo(SocketAltarFailure.MaximumReached));
            Assert.That(equipped, Is.EqualTo(default(EquipmentUnitNetworkData)));
            state.AssertUnchanged();
        }

        [TestCase("TEST_SWORD", 4)]
        [TestCase("TEST_SHIELD", 4)]
        [TestCase("TEST_CHEST", 5)]
        [TestCase("TEST_GLOVES", 2)]
        [TestCase("TEST_HELMET", 1)]
        [TestCase("TEST_BOOTS", 2)]
        [TestCase("TEST_NECKLACE", 1)]
        public void Apply_APieceOneBelowItsMaximum_UnlocksTheLastSocket(string pieceId, int maximum)
        {
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, IndexOf(pieceId), Piece(pieceId, maximum - 1));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            SocketAltarFailure failure = state.Apply(out _);

            Assert.That(failure, Is.EqualTo(SocketAltarFailure.None));
            Assert.That(SocketCountOf(pieceId, state.Records[TargetSlot]), Is.EqualTo(maximum));
        }

        [Test]
        public void Apply_AnUnlockedRecord_StaysValidForItsTemplate()
        {
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", 1, new[] { 0 }, armorLevel: 2));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.None));

            Assert.That(SocketCountOf("TEST_CHEST", state.Records[TargetSlot]), Is.EqualTo(2), "the unlock really happened: 1 socket became 2");
            Assert.That(state.Records[TargetSlot].TryValidateFor(Definition(ChestIndex), _catalog, out string error), Is.True, error);
        }

        // ---- the target ---------------------------------------------------------------------------------------------------

        [Test]
        public void Apply_ABackpackArmor_GainsExactlyOneSocketAndKeepsEveryOtherField()
        {
            // Sockets [gem, empty], armor level 2 and a Toxic 3 imbuing: only the socket count changes (word 0 bits 12-14).
            EquipmentUnitNetworkData before = Piece("TEST_CHEST", 2, new[] { 0 }, armorLevel: 2, imbue: new EquipmentImbue(ImbueElement.Toxic));
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, ChestIndex, before);
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            SocketAltarFailure failure = state.Apply(out EquipmentUnitNetworkData equipped);

            Assert.That(failure, Is.EqualTo(SocketAltarFailure.None));
            EquipmentUnitNetworkData after = state.Records[TargetSlot];
            Assert.That(after.Word0, Is.EqualTo(before.Word0 + (1 << 12)), "only the socket count grows");
            Assert.That(after.Word1, Is.EqualTo(before.Word1), "armor level, imbuing and the gem fields are untouched");
            Assert.That(after.TryResolve(GemSocketPieceKind.Chest, _catalog, out GemSocketSet sockets, out int level,
                out EquipmentImbue imbue, out string error), Is.True, error);
            Assert.That(sockets.Count, Is.EqualTo(3));
            AssertSocket(sockets, 0, FortitudeId);
            AssertSocket(sockets, 1, null);
            AssertSocket(sockets, 2, null);
            Assert.That(level, Is.EqualTo(2));
            Assert.That(imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Toxic)));
            Assert.That(equipped, Is.EqualTo(default(EquipmentUnitNetworkData)), "a backpack target has no equipped output");
        }

        [Test]
        public void Apply_ABackpackTarget_KeepsItsSlotAndTemplate()
        {
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", 0));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.None));

            Assert.That(SocketCountOf("TEST_CHEST", state.Records[TargetSlot]), Is.EqualTo(1), "the unlock really happened: 0 sockets became 1");
            Assert.That(state.Slots[TargetSlot], Is.EqualTo(state.OriginalSlots[TargetSlot]));
        }

        [Test]
        public void Apply_AnEquippedTarget_ReturnsTheGrownRecordAndLeavesTheBackpackRecordsAlone()
        {
            EquipmentUnitNetworkData before = Piece("TEST_CHEST", 2, new[] { 1 }, armorLevel: 3, imbue: new EquipmentImbue(ImbueElement.Fire));
            State state = BackpackWithMaterials();
            state.Request = SocketAltarRequest.ForEquippedTarget(ChestIndex, before, SocketAltarPaymentKind.Materials);

            SocketAltarFailure failure = state.Apply(out EquipmentUnitNetworkData equipped);

            Assert.That(failure, Is.EqualTo(SocketAltarFailure.None));
            Assert.That(equipped.Word0, Is.EqualTo(before.Word0 + (1 << 12)));
            Assert.That(equipped.Word1, Is.EqualTo(before.Word1));
            Assert.That(equipped.TryResolve(GemSocketPieceKind.Chest, _catalog, out GemSocketSet sockets, out int level,
                out EquipmentImbue imbue, out string error), Is.True, error);
            Assert.That(sockets.Count, Is.EqualTo(3));
            AssertSocket(sockets, 0, null);
            AssertSocket(sockets, 1, FortitudeId);
            Assert.That(level, Is.EqualTo(3));
            Assert.That(imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
            for (int index = 0; index < state.Records.Length; index++)
                Assert.That(state.Records[index], Is.EqualTo(state.OriginalRecords[index]), $"record {index}");
        }

        [Test]
        public void Apply_AWeapon_KeepsItsScalingGemsAndImbuingAndGainsOneSocket()
        {
            var imbue = new EquipmentImbue(ImbueElement.Ice);
            EquipmentUnitNetworkData before = Piece("TEST_SWORD", 2, new[] { 0, 1 }, imbue: imbue, grade: WeaponScalingGrade.D);
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, IndexOf("TEST_SWORD"), before);
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.None));

            EquipmentUnitNetworkData after = state.Records[TargetSlot];
            Assert.That(after.Word0, Is.EqualTo(before.Word0 + (1 << 12)), "scaling bits and both gems are untouched");
            Assert.That(after.Word1, Is.EqualTo(before.Word1), "the imbuing is untouched");
            Assert.That(after.TryResolveWeapon(CharacterAttribute.Strength, _catalog, out WeaponInstanceModifiers modifiers, out string error),
                Is.True, error);
            Assert.That(modifiers.GemSocketCount, Is.EqualTo(3));
            Assert.That(modifiers.Primary.Grade, Is.EqualTo(WeaponScalingGrade.D));
            Assert.That(modifiers.Imbue, Is.EqualTo(imbue));
        }

        [Test]
        public void Apply_ANonEquipmentBackpackSlot_IsAnInvalidTarget()
        {
            State state = BackpackWithMaterials();
            state.Request = SocketAltarRequest.ForBackpackTarget(3, SocketAltarPaymentKind.Materials); // the fragment stack

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InvalidTarget));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_AnEmptyBackpackTargetSlot_IsAnInvalidTarget()
        {
            State state = BackpackWithMaterials();
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InvalidTarget));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_AnEquippedTargetThatIsNotEquipment_IsAnInvalidTarget()
        {
            State state = BackpackWithMaterials();
            state.Request = SocketAltarRequest.ForEquippedTarget(BoneIndex, default, SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out EquipmentUnitNetworkData equipped), Is.EqualTo(SocketAltarFailure.InvalidTarget));
            Assert.That(equipped, Is.EqualTo(default(EquipmentUnitNetworkData)));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_ATargetSlotOutsideTheBackpack_IsAnInvalidRequest()
        {
            State state = BackpackWithMaterials();

            state.Request = SocketAltarRequest.ForBackpackTarget(-1, SocketAltarPaymentKind.Materials);
            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InvalidRequest));

            state.Request = SocketAltarRequest.ForBackpackTarget(LootInventoryRules.PhysicalSlotCount, SocketAltarPaymentKind.Materials);
            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InvalidRequest));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_ARecordThatDoesNotDecode_IsRejectedNotTruncated()
        {
            // Bit 15 of word 0 is reserved: the record is not representable, so nothing is grown and nothing is spent.
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, ChestIndex, EquipmentUnitNetworkData.FromWords(1 << 15, 0));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.NotRepresentable));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_AnUnusableSpanSetOrCatalog_IsAnInvalidRequest()
        {
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", 0));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            Assert.That(SocketAltarRules.TryApply(state.Slots, state.Records, state.Request, null, out _),
                Is.EqualTo(SocketAltarFailure.InvalidRequest));
            Assert.That(SocketAltarRules.TryApply(state.Slots, new EquipmentUnitNetworkData[3], state.Request, _catalog, out _),
                Is.EqualTo(SocketAltarFailure.InvalidRequest));
            Assert.That(SocketAltarRules.TryApply(new LootInventorySlot[3], new EquipmentUnitNetworkData[3], state.Request, _catalog, out _),
                Is.EqualTo(SocketAltarFailure.InvalidRequest));
        }

        // ---- paying with materials ----------------------------------------------------------------------------------------

        [Test]
        public void Apply_Materials_RemoveTheExactQuantitiesSummedAcrossStacksLowestSlotFirst()
        {
            // Third socket: 5 fragments + 1 gem. Fragments sit in slots 2 (1), 7 (2) and 11 (4); gems in 5 (1) and 12 (2).
            State state = Backpack();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", 2));
            state.Put(2, IndexOf(SocketAltarRules.FragmentLootId), 1);
            state.Put(5, IndexOf(SocketAltarRules.AttunementGemLootId), 1);
            state.Put(7, IndexOf(SocketAltarRules.FragmentLootId), 2);
            state.Put(11, IndexOf(SocketAltarRules.FragmentLootId), 4);
            state.Put(12, IndexOf(SocketAltarRules.AttunementGemLootId), 2);
            state.Put(20, BoneIndex, 3);
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            SocketAltarFailure failure = state.Apply(out _);

            Assert.That(failure, Is.EqualTo(SocketAltarFailure.None));
            Assert.That(state.Slots[2], Is.EqualTo(default(LootInventorySlot)), "an emptied stack clears its slot");
            Assert.That(state.Slots[7], Is.EqualTo(default(LootInventorySlot)), "an emptied stack clears its slot");
            Assert.That(state.Slots[11].Quantity, Is.EqualTo(2), "the last stack gives only the missing two");
            Assert.That(state.Slots[11].CatalogIndex, Is.EqualTo(IndexOf(SocketAltarRules.FragmentLootId)));
            Assert.That(state.Slots[5], Is.EqualTo(default(LootInventorySlot)));
            Assert.That(state.Slots[12], Is.EqualTo(state.OriginalSlots[12]), "the attunement gem cost was already met by slot 5");
            state.AssertOnlyChanged(2, 5, 7, 11, TargetSlot);
            Assert.That(SocketCountOf("TEST_CHEST", state.Records[TargetSlot]), Is.EqualTo(3));
        }

        [Test]
        public void Apply_Materials_NeverTouchEquipmentInTheBackpack()
        {
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", 0));
            state.Put(SacrificeSlot, IndexOf("TEST_BOOTS"), Piece("TEST_BOOTS", 0, armorLevel: 3));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.None));

            // The first socket costs 2 fragments and 1 attunement gem (Doc 25 section 7): the unlock really took the materials.
            Assert.That(SocketCountOf("TEST_CHEST", state.Records[TargetSlot]), Is.EqualTo(1));
            Assert.That(state.Slots[3].Quantity, Is.EqualTo(97), "99 fragments minus 2");
            Assert.That(state.Slots[4].Quantity, Is.EqualTo(98), "99 attunement gems minus 1");
            Assert.That(state.Slots[SacrificeSlot], Is.EqualTo(state.OriginalSlots[SacrificeSlot]), "materials never touch equipment");
            Assert.That(state.Records[SacrificeSlot], Is.EqualTo(state.OriginalRecords[SacrificeSlot]));
        }

        [Test]
        public void Apply_Materials_WithTooFewFragments_AreRejectedAndChangeNothing()
        {
            // The third socket needs 5 fragments; 4 are spread over two stacks, and the gem is available.
            State state = Backpack();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", 2));
            state.Put(2, IndexOf(SocketAltarRules.FragmentLootId), 2);
            state.Put(6, IndexOf(SocketAltarRules.FragmentLootId), 2);
            state.Put(8, IndexOf(SocketAltarRules.AttunementGemLootId), 5);
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InsufficientMaterials));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_Materials_WithTooFewAttunementGems_AreRejectedAndChangeNothing()
        {
            // The fourth socket needs 10 fragments and 2 gems; there are plenty of fragments and one gem.
            State state = Backpack();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", 3));
            state.Put(2, IndexOf(SocketAltarRules.FragmentLootId), 99);
            state.Put(8, IndexOf(SocketAltarRules.AttunementGemLootId), 1);
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InsufficientMaterials));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_Materials_WithAnEquippedTargetAndTooFewMaterials_DoNotProduceAnOutput()
        {
            State state = Backpack();
            state.Request = SocketAltarRequest.ForEquippedTarget(ChestIndex, Piece("TEST_CHEST", 0), SocketAltarPaymentKind.Materials);

            Assert.That(state.Apply(out EquipmentUnitNetworkData equipped), Is.EqualTo(SocketAltarFailure.InsufficientMaterials));
            Assert.That(equipped, Is.EqualTo(default(EquipmentUnitNetworkData)));
            state.AssertUnchanged();
        }

        // ---- paying with a sacrifice --------------------------------------------------------------------------------------

        [Test]
        public void Apply_ASacrificeEqualToTheThreshold_IsAcceptedAndClearsItsSlotAndRecord()
        {
            // First socket: 200. TEST_BOOTS is worth 140 and the level 3 armor bonus (+60) brings the instance to exactly 200.
            State state = SacrificeScenario(sacrificeId: "TEST_BOOTS", sacrificeRecord: Piece("TEST_BOOTS", 0, armorLevel: 3));
            state.Put(3, IndexOf(SocketAltarRules.FragmentLootId), 10);

            SocketAltarFailure failure = state.Apply(out _);

            Assert.That(failure, Is.EqualTo(SocketAltarFailure.None));
            Assert.That(state.Slots[SacrificeSlot], Is.EqualTo(default(LootInventorySlot)));
            Assert.That(state.Records[SacrificeSlot], Is.EqualTo(default(EquipmentUnitNetworkData)));
            Assert.That(SocketCountOf("TEST_CHEST", state.Records[TargetSlot]), Is.EqualTo(1));
            state.AssertOnlyChanged(SacrificeSlot, TargetSlot);
        }

        [Test]
        public void Apply_ASacrificeOneBelowTheThreshold_IsRejectedAndChangesNothing()
        {
            // TEST_GLOVES is worth 139: with the level 3 bonus the instance is 199, one below the 200 of the first socket.
            State state = SacrificeScenario(sacrificeId: "TEST_GLOVES", sacrificeRecord: Piece("TEST_GLOVES", 0, armorLevel: 3));

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InsufficientSacrificeValue));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_TheSacrificeIsMeasuredByItsInstanceValue_ImbuingIncluded()
        {
            // 139 alone is not enough; the Toxic 4 imbuing (+540) makes the instance worth far more than the template.
            State state = SacrificeScenario(sacrificeId: "TEST_GLOVES",
                sacrificeRecord: Piece("TEST_GLOVES", 0, imbue: new EquipmentImbue(ImbueElement.Toxic)));

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.None));
            Assert.That(state.Slots[SacrificeSlot].IsEmpty, Is.True);
        }

        [Test]
        public void Apply_TheThresholdFollowsTheOrdinal_TheFourthSocketNeedsOneThousand()
        {
            // TEST_CHEST (100) with level 3 and a Toxic 3 imbuing is worth 100 + 60 + 180 = 340: enough for the 2nd socket (300),
            // not for the 4th (1000).
            EquipmentUnitNetworkData offering = Piece("TEST_CHEST", 0, armorLevel: 3, imbue: new EquipmentImbue(ImbueElement.Toxic));

            State second = SacrificeScenario("TEST_CHEST", offering, targetSockets: 1);
            Assert.That(second.Apply(out _), Is.EqualTo(SocketAltarFailure.None));

            State fourth = SacrificeScenario("TEST_CHEST", offering, targetSockets: 3);
            Assert.That(fourth.Apply(out _), Is.EqualTo(SocketAltarFailure.InsufficientSacrificeValue));
            fourth.AssertUnchanged();
        }

        [Test]
        public void Apply_ASacrificeWithItsGemsSocketed_StillClearsTheWholeInstance()
        {
            State state = SacrificeScenario(sacrificeId: "TEST_BOOTS",
                sacrificeRecord: Piece("TEST_BOOTS", 2, new[] { 0, 1 }, armorLevel: 3));

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.None));
            Assert.That(state.Slots[SacrificeSlot], Is.EqualTo(default(LootInventorySlot)));
            Assert.That(state.Records[SacrificeSlot], Is.EqualTo(default(EquipmentUnitNetworkData)));
        }

        [Test]
        public void Apply_ASacrificeSlotThatIsNotEquipment_IsRejectedAndChangesNothing()
        {
            State state = SacrificeScenario(sacrificeId: "TEST_BOOTS", sacrificeRecord: Piece("TEST_BOOTS", 0, armorLevel: 3));
            state.Put(SacrificeSlot, BoneIndex, 5);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InvalidSacrifice));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_AnEmptySacrificeSlot_IsRejectedAndChangesNothing()
        {
            State state = SacrificeScenario(sacrificeId: "TEST_BOOTS", sacrificeRecord: Piece("TEST_BOOTS", 0, armorLevel: 3));
            state.Clear(SacrificeSlot);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InvalidSacrifice));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_TheSacrificeCannotBeTheTargetItself()
        {
            // The chest in slot 9 is worth 300+ with level 3 and an imbuing, but it is the piece being unlocked.
            State state = Backpack();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", 0, armorLevel: 3, imbue: new EquipmentImbue(ImbueElement.Toxic)));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Sacrifice, TargetSlot);

            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.SacrificeIsTarget));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_ASacrificeSlotOutsideTheBackpack_IsAnInvalidRequest()
        {
            State state = SacrificeScenario(sacrificeId: "TEST_BOOTS", sacrificeRecord: Piece("TEST_BOOTS", 0, armorLevel: 3));

            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Sacrifice, -1);
            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InvalidRequest));

            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Sacrifice,
                LootInventoryRules.PhysicalSlotCount);
            Assert.That(state.Apply(out _), Is.EqualTo(SocketAltarFailure.InvalidRequest));
            state.AssertUnchanged();
        }

        [Test]
        public void Apply_AnEquippedTargetPaidWithASacrifice_ReturnsTheGrownRecordAndClearsTheSacrifice()
        {
            State state = Backpack();
            state.Put(SacrificeSlot, IndexOf("TEST_BOOTS"), Piece("TEST_BOOTS", 0, armorLevel: 3));
            state.Request = SocketAltarRequest.ForEquippedTarget(ChestIndex, Piece("TEST_CHEST", 0), SocketAltarPaymentKind.Sacrifice,
                SacrificeSlot);

            SocketAltarFailure failure = state.Apply(out EquipmentUnitNetworkData equipped);

            Assert.That(failure, Is.EqualTo(SocketAltarFailure.None));
            Assert.That(SocketCountOf("TEST_CHEST", equipped), Is.EqualTo(1));
            Assert.That(state.Slots[SacrificeSlot], Is.EqualTo(default(LootInventorySlot)));
            Assert.That(state.Records[SacrificeSlot], Is.EqualTo(default(EquipmentUnitNetworkData)));
        }

        // ---- evaluation without mutation ----------------------------------------------------------------------------------

        [Test]
        public void Evaluate_ASuccessfulRequest_ReportsTheCostAndTheGrownRecordWithoutTouchingAnything()
        {
            EquipmentUnitNetworkData before = Piece("TEST_CHEST", 2, new[] { 0 }, armorLevel: 1);
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, ChestIndex, before);
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            SocketAltarEvaluation evaluation = state.Evaluate();

            Assert.That(evaluation.Failure, Is.EqualTo(SocketAltarFailure.None));
            Assert.That(evaluation.Cost.Ordinal, Is.EqualTo(3));
            Assert.That(evaluation.Cost.FragmentQuantity, Is.EqualTo(5));
            Assert.That(evaluation.Cost.AttunementGemQuantity, Is.EqualTo(1));
            Assert.That(evaluation.UpgradedRecord.Word0, Is.EqualTo(before.Word0 + (1 << 12)));
            state.AssertUnchanged();
        }

        [Test]
        public void Evaluate_AFailedPayment_StillReportsTheCostSoThePlayerSeesWhatIsMissing()
        {
            State state = Backpack();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", 3));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            SocketAltarEvaluation evaluation = state.Evaluate();

            Assert.That(evaluation.Failure, Is.EqualTo(SocketAltarFailure.InsufficientMaterials));
            Assert.That(evaluation.Cost.Ordinal, Is.EqualTo(4));
            Assert.That(evaluation.Cost.FragmentQuantity, Is.EqualTo(10));
            Assert.That(evaluation.Cost.AttunementGemQuantity, Is.EqualTo(2));
            Assert.That(evaluation.Cost.MinimumSacrificeValue, Is.EqualTo(1000));
            Assert.That(evaluation.UpgradedRecord, Is.EqualTo(default(EquipmentUnitNetworkData)));
        }

        [Test]
        public void Evaluate_AMaximumPiece_ReportsAnUnresolvedCost()
        {
            State state = BackpackWithMaterials();
            state.Put(TargetSlot, IndexOf("TEST_HELMET"), Piece("TEST_HELMET", 1));
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);

            SocketAltarEvaluation evaluation = state.Evaluate();

            Assert.That(evaluation.Failure, Is.EqualTo(SocketAltarFailure.MaximumReached));
            Assert.That(evaluation.Cost.IsResolved, Is.False);
        }

        [Test]
        public void Evaluate_GivesTheSameVerdictAsApply_AndApplyWritesTheEvaluatedRecord()
        {
            var scenarios = new List<Func<State>>
            {
                () => ChestWithMaterials(sockets: 1),
                () => ChestWithMaterials(sockets: 5),
                () => ChestWithMaterials(sockets: 3, fragments: 9),
                () => ChestWithMaterials(sockets: 3, gems: 1),
                () => SacrificeScenario("TEST_BOOTS", Piece("TEST_BOOTS", 0, armorLevel: 3)),
                () => SacrificeScenario("TEST_GLOVES", Piece("TEST_GLOVES", 0, armorLevel: 3)),
                () =>
                {
                    State state = SacrificeScenario("TEST_BOOTS", Piece("TEST_BOOTS", 0, armorLevel: 3));
                    state.Put(SacrificeSlot, BoneIndex, 1);
                    return state;
                },
                () =>
                {
                    State state = ChestWithMaterials(sockets: 0);
                    state.Request = SocketAltarRequest.ForBackpackTarget(3, SocketAltarPaymentKind.Materials);
                    return state;
                }
            };

            for (int index = 0; index < scenarios.Count; index++)
            {
                State evaluated = scenarios[index]();
                SocketAltarEvaluation evaluation = evaluated.Evaluate();
                evaluated.AssertUnchanged();

                State applied = scenarios[index]();
                SocketAltarFailure failure = applied.Apply(out _);

                Assert.That(failure, Is.EqualTo(evaluation.Failure), $"scenario {index}");
                if (failure == SocketAltarFailure.None)
                    Assert.That(applied.Records[TargetSlot], Is.EqualTo(evaluation.UpgradedRecord), $"scenario {index}");
                else
                    applied.AssertUnchanged();
            }
        }

        // ---- fixture ------------------------------------------------------------------------------------------------------

        private static readonly LootId FortitudeId = new("GEM_FORTITUDE_FRAGMENT");

        private int IndexOf(string id)
        {
            Assert.That(_catalog.TryGetIndex(new LootId(id), out int index), Is.True, id);
            return index;
        }

        private LootDefinition Definition(int index)
        {
            Assert.That(_catalog.TryGetByIndex(index, out LootDefinition definition), Is.True);
            return definition;
        }

        private int SocketCountOf(string pieceId, EquipmentUnitNetworkData record)
        {
            LootDefinition definition = Definition(IndexOf(pieceId));
            Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
            string error;
            if (kind == GemSocketPieceKind.Weapon)
            {
                Assert.That(record.TryResolveWeapon(CharacterAttribute.Strength, _catalog, out WeaponInstanceModifiers modifiers, out error),
                    Is.True, error);
                return modifiers.GemSocketCount;
            }

            Assert.That(record.TryResolve(kind, _catalog, out GemSocketSet sockets, out _, out error), Is.True, error);
            return sockets.Count;
        }

        private static void AssertSocket(GemSocketSet sockets, int index, LootId? expected)
        {
            Assert.That(sockets.TryGetSocket(index, out WeaponGemSocket socket), Is.True, $"socket {index} exists");
            if (expected.HasValue) Assert.That(socket.GemLootId, Is.EqualTo(expected.Value), $"socket {index}");
            else Assert.That(socket.IsOccupied, Is.False, $"socket {index} stays empty");
        }

        private EquipmentUnitNetworkData Piece(string id, int sockets, int[] filled = null, int armorLevel = 0,
            EquipmentImbue imbue = default, WeaponScalingGrade grade = WeaponScalingGrade.None)
        {
            LootDefinition definition = Definition(IndexOf(id));
            Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < sockets; index++)
            {
                WeaponGemSocket socket = default;
                if (filled != null && Array.IndexOf(filled, index) >= 0)
                    Assert.That(WeaponGemSocket.TryCreateOccupied(FortitudeId, out socket, out _), Is.True);
                list.Add(socket);
            }

            Assert.That(GemSocketSet.TryCreate(kind, list, out GemSocketSet set, out string error), Is.True, error);
            EquipmentUnitNetworkData record;
            if (kind == GemSocketPieceKind.Weapon)
            {
                WeaponScalingModifier primary = default;
                if (grade != WeaponScalingGrade.None)
                    Assert.That(WeaponScalingModifier.TryCreate(CharacterAttribute.Strength, grade, out primary, out error), Is.True, error);
                Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, CharacterAttribute.Strength, set, imbue,
                    out WeaponInstanceModifiers modifiers, out error), Is.True, error);
                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, _catalog, out record, out error),
                    Is.True, error);
                return record;
            }

            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, kind == GemSocketPieceKind.Shield ? 0 : armorLevel, imbue, _catalog,
                out record, out error), Is.True, error);
            return record;
        }

        private State Backpack() => new(this);

        /// <summary>A backpack with 99 fragments in slot 3 and 99 attunement gems in slot 4: any unlock can be paid with materials.</summary>
        private State BackpackWithMaterials()
        {
            State state = Backpack();
            state.Put(3, IndexOf(SocketAltarRules.FragmentLootId), 99);
            state.Put(4, IndexOf(SocketAltarRules.AttunementGemLootId), 99);
            return state;
        }

        private State ChestWithMaterials(int sockets, int fragments = 99, int gems = 99)
        {
            State state = Backpack();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", sockets));
            state.Put(3, IndexOf(SocketAltarRules.FragmentLootId), fragments);
            state.Put(4, IndexOf(SocketAltarRules.AttunementGemLootId), gems);
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Materials);
            return state;
        }

        /// <summary>A chest target in <see cref="TargetSlot"/> and one equipment piece to sacrifice in <see cref="SacrificeSlot"/>.</summary>
        private State SacrificeScenario(string sacrificeId, EquipmentUnitNetworkData sacrificeRecord, int targetSockets = 0)
        {
            State state = Backpack();
            state.Put(TargetSlot, ChestIndex, Piece("TEST_CHEST", targetSockets));
            state.Put(SacrificeSlot, IndexOf(sacrificeId), sacrificeRecord);
            state.Request = SocketAltarRequest.ForBackpackTarget(TargetSlot, SocketAltarPaymentKind.Sacrifice, SacrificeSlot);
            return state;
        }

        /// <summary>A copy of the backpack, its records and the request, plus the snapshot taken before every call.</summary>
        private sealed class State
        {
            public readonly LootInventorySlot[] Slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
            public readonly EquipmentUnitNetworkData[] Records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];
            public LootInventorySlot[] OriginalSlots;
            public EquipmentUnitNetworkData[] OriginalRecords;
            public SocketAltarRequest Request;
            private readonly SocketAltarRulesTests _owner;

            public State(SocketAltarRulesTests owner)
            {
                _owner = owner;
                Snapshot();
            }

            /// <summary>Puts <paramref name="quantity"/> units of a catalog entry in a slot.</summary>
            public void Put(int slot, int catalogIndex, int quantity) => Put(slot, catalogIndex, default(EquipmentUnitNetworkData), quantity);

            public void Put(int slot, int catalogIndex, EquipmentUnitNetworkData record, int quantity = 1)
            {
                Assert.That(LootInventorySlot.TryCreate(catalogIndex, quantity, RaidLootOrigin.Dungeon, out Slots[slot]), Is.True);
                Records[slot] = record;
                Snapshot();
            }

            public void Clear(int slot)
            {
                Slots[slot] = default;
                Records[slot] = default;
                Snapshot();
            }

            public void Snapshot()
            {
                OriginalSlots = (LootInventorySlot[])Slots.Clone();
                OriginalRecords = (EquipmentUnitNetworkData[])Records.Clone();
            }

            public SocketAltarFailure Apply(out EquipmentUnitNetworkData equipped) =>
                SocketAltarRules.TryApply(Slots, Records, Request, _owner._catalog, out equipped);

            public SocketAltarEvaluation Evaluate() => SocketAltarRules.Evaluate(Slots, Records, Request, _owner._catalog);

            public void AssertUnchanged() => AssertOnlyChanged();

            /// <summary>Every slot and record outside <paramref name="changed"/> is exactly what it was before the call.</summary>
            public void AssertOnlyChanged(params int[] changed)
            {
                for (int index = 0; index < Slots.Length; index++)
                {
                    if (Array.IndexOf(changed, index) >= 0) continue;
                    Assert.That(Slots[index], Is.EqualTo(OriginalSlots[index]), $"slot {index} changed");
                    Assert.That(Records[index], Is.EqualTo(OriginalRecords[index]), $"record {index} changed");
                }
            }
        }

        private LootDefinitionCatalog CreateCatalog()
        {
            var definitions = new List<LootDefinition>
            {
                Define("TEST_SHIELD", LootCategory.Shield, 80),
                Define("TEST_CHEST", LootCategory.Armor, 100),
                Define("TEST_HELMET", LootCategory.Helmet, 50),
                Define("TEST_GLOVES", LootCategory.Gloves, 139),
                Define("TEST_BOOTS", LootCategory.Boots, 140),
                Define("TEST_NECKLACE", LootCategory.Necklace, 60),
                DefineWeapon("TEST_SWORD", 100),
                DefineGem("GEM_FORTITUDE_FRAGMENT", GemType.Fortitude),
                Define("TEST_BONE", LootCategory.Resource, 0),
                Define(SocketAltarRules.FragmentLootId, LootCategory.Resource, 0),
                Define(SocketAltarRules.AttunementGemLootId, LootCategory.Resource, 0)
            };
            LootDefinitionCatalog catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(catalog);
            SetField(catalog, "_definitions", definitions);
            return catalog;
        }

        private LootDefinition Define(string id, LootCategory category, int objectValue)
        {
            LootDefinition definition = ScriptableObject.CreateInstance<LootDefinition>();
            _created.Add(definition);
            SetField(definition, "_id", id);
            SetField(definition, "_category", category);
            SetField(definition, "_objectValue", objectValue);
            return definition;
        }

        private LootDefinition DefineWeapon(string id, int objectValue)
        {
            WeaponDefinition weapon = ScriptableObject.CreateInstance<WeaponDefinition>();
            _created.Add(weapon);
            SetField(weapon, "_naturalScalingAttribute", CharacterAttribute.Strength);
            LootDefinition definition = Define(id, LootCategory.Weapon, objectValue);
            SetField(definition, "_weaponDefinition", weapon);
            return definition;
        }

        private LootDefinition DefineGem(string id, GemType type)
        {
            GemDefinition gem = GemTestFactory.CreateDefinition(type, GemSize.Fragment);
            _created.Add(gem);
            LootDefinition definition = Define(id, LootCategory.Resource, 0);
            SetField(definition, "_gemDefinition", gem);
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
