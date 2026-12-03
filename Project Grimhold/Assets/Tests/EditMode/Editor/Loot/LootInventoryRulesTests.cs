using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Loot
{
    public sealed class LootInventoryRulesTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void CanDiscardItem_FollowsDefinitionCanBeDiscarded(bool canBeDiscarded)
        {
            var definition = ScriptableObject.CreateInstance<LootDefinition>();
            try
            {
                FieldInfo field = typeof(LootDefinition).GetField("_canBeDiscarded",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(field, Is.Not.Null);
                field.SetValue(definition, canBeDiscarded);

                Assert.That(LootInventoryRules.CanDiscardItem(definition), Is.EqualTo(canBeDiscarded));
            }
            finally { Object.DestroyImmediate(definition); }
        }

        [Test]
        public void CanDiscardItem_MissingDefinition_IsRejected()
        {
            Assert.That(LootInventoryRules.CanDiscardItem(null), Is.False);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CanTransferItem_FollowsDefinitionCanBeTransferred(bool canBeTransferred)
        {
            var definition = ScriptableObject.CreateInstance<LootDefinition>();
            try
            {
                FieldInfo field = typeof(LootDefinition).GetField("_canBeTransferred",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(field, Is.Not.Null);
                field.SetValue(definition, canBeTransferred);

                Assert.That(LootInventoryRules.CanTransferItem(definition), Is.EqualTo(canBeTransferred));
            }
            finally { Object.DestroyImmediate(definition); }
        }

        [Test]
        public void CanTransferItem_MissingDefinition_IsRejected()
        {
            Assert.That(LootInventoryRules.CanTransferItem(null), Is.False);
        }

        [Test]
        public void NotTransferable_IsRecognizedAsRejectionReason()
        {
            LootTransferResult result = LootTransferResult.Rejected(LootTransferFailureReason.NotTransferable);
            Assert.That(result.Success, Is.False);
            Assert.That(result.FailureReason, Is.EqualTo(LootTransferFailureReason.NotTransferable));
        }

        // T6a-2: the physical Inventory keeps one two-word record per slot (ItemInstanceArchitecture section 6.4).
        private static EquipmentUnitNetworkData Record(int word0, int word1 = 0) =>
            EquipmentUnitNetworkData.FromWords(word0, word1);

        [Test]
        public void WeaponReceptionExtractionAndRejectedSplit_KeepParallelModifiersInLockstep()
        {
            var slots = new LootInventorySlot[30];
            var modifiers = new EquipmentUnitNetworkData[30];
            EquipmentUnitNetworkData first = Record(2 << 12);
            EquipmentUnitNetworkData second = Record(1 << 12);
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 0, RaidLootOrigin.Dungeon,
                1, 0, 1, true, first), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 0, RaidLootOrigin.Dungeon,
                1, 0, 1, true, second), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(slots[0].Quantity, Is.EqualTo(1));
            Assert.That(slots[1].Quantity, Is.EqualTo(1));
            Assert.That(modifiers[0], Is.EqualTo(first));
            Assert.That(modifiers[1], Is.EqualTo(second));
            var before = (LootInventorySlot[])slots.Clone();
            var modifiersBefore = (EquipmentUnitNetworkData[])modifiers.Clone();
            Assert.That(LootInventoryRules.TrySplit(slots, modifiers, 0, 1, 2), Is.EqualTo(LootTransferFailureReason.InvalidAmount));
            Assert.That(slots, Is.EqualTo(before));
            Assert.That(modifiers, Is.EqualTo(modifiersBefore));
            Assert.That(LootInventoryRules.TryExtract(slots, modifiers, 1, 1), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(slots[1].IsEmpty, Is.True);
            Assert.That(modifiers[1].IsEmpty, Is.True);
            Assert.That(modifiers[0], Is.EqualTo(first));
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 1, RaidLootOrigin.Dungeon,
                10, 0, 3, false, default), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(modifiers[1].IsEmpty, Is.True, "A reused non-equipment slot must not retain a unit record.");
            Assert.That(LootInventoryRules.TrySplit(slots, modifiers, 1, 1, 2), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(slots[1].Quantity, Is.EqualTo(2));
            Assert.That(slots[2].Quantity, Is.EqualTo(1));
            Assert.That(modifiers[1].IsEmpty && modifiers[2].IsEmpty, Is.True);
        }

        [Test]
        public void EquipmentBulkReceptionOrNonEquipmentRecord_RejectWithoutMutation()
        {
            var slots = new LootInventorySlot[30];
            var modifiers = new EquipmentUnitNetworkData[30];
            EquipmentUnitNetworkData weapon = Record(2 << 12);
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 0, RaidLootOrigin.Dungeon,
                10, 0, 2, true, weapon), Is.EqualTo(LootTransferFailureReason.InvalidAmount));
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 0, RaidLootOrigin.Dungeon,
                10, 0, 1, false, weapon), Is.EqualTo(LootTransferFailureReason.InvalidLoot));
            Assert.That(slots, Is.EqualTo(new LootInventorySlot[30]));
            Assert.That(modifiers, Is.EqualTo(new EquipmentUnitNetworkData[30]));
        }

        // S13: every equipment piece, plain ones included, is its own unit with its own slot and record.
        [Test]
        public void EquipmentUnits_TakeOneSlotEachWithTheirRecordAndNeverStack()
        {
            var slots = new LootInventorySlot[30];
            var modifiers = new EquipmentUnitNetworkData[30];
            EquipmentUnitNetworkData fiveSockets = Record(5 << 12 | 0x10 << 16 | 0x20 << 24, 0x30 | 0x40 << 8 | 0x50 << 16);
            EquipmentUnitNetworkData leveled = Record(0, 2 << 24);
            for (int unit = 0; unit < 3; unit++)
                Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 4, RaidLootOrigin.Dungeon,
                    1, 0, 1, true, default), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 4, RaidLootOrigin.Dungeon,
                1, 0, 1, true, fiveSockets), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 4, RaidLootOrigin.Dungeon,
                1, 0, 1, true, leveled), Is.EqualTo(LootTransferFailureReason.None));

            for (int index = 0; index < 5; index++)
            {
                Assert.That(slots[index].CatalogIndex, Is.EqualTo(4));
                Assert.That(slots[index].Quantity, Is.EqualTo(1), $"Plain pieces never share slot {index}.");
            }
            Assert.That(slots[5].IsEmpty, Is.True);
            Assert.That(modifiers[3], Is.EqualTo(fiveSockets));
            Assert.That(modifiers[4], Is.EqualTo(leveled));
            Assert.That(modifiers[0].IsEmpty && modifiers[1].IsEmpty && modifiers[2].IsEmpty, Is.True);
        }

        [Test]
        public void EquipmentQuantityAboveOne_IsRejectedWithoutMutation_EvenForAStackableTemplate()
        {
            var slots = new LootInventorySlot[30];
            var modifiers = new EquipmentUnitNetworkData[30];
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 4, RaidLootOrigin.Dungeon,
                5, 0, 2, true, default), Is.EqualTo(LootTransferFailureReason.InvalidAmount));
            Assert.That(slots, Is.EqualTo(new LootInventorySlot[30]));
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 4, RaidLootOrigin.Dungeon,
                5, 0, 1, true, default), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(slots[0].Quantity, Is.EqualTo(1), "Equipment ignores StackMax: one unit per slot.");
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 4, RaidLootOrigin.Dungeon,
                5, 0, 1, true, default), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(slots[0].Quantity, Is.EqualTo(1), "A second identical piece never merges into the first.");
            Assert.That(slots[1].Quantity, Is.EqualTo(1));
        }

        [Test]
        public void EquipmentUnit_CannotBeSplit_AndExtractionClearsItsRecord()
        {
            var slots = new LootInventorySlot[30];
            var modifiers = new EquipmentUnitNetworkData[30];
            EquipmentUnitNetworkData record = Record(3 << 12 | 0x11 << 16, 0);
            Assert.That(LootInventoryRules.TryReceive(slots, modifiers, 4, RaidLootOrigin.Dungeon,
                1, 0, 1, true, record), Is.EqualTo(LootTransferFailureReason.None));
            var slotsBefore = (LootInventorySlot[])slots.Clone();
            var modifiersBefore = (EquipmentUnitNetworkData[])modifiers.Clone();

            Assert.That(LootInventoryRules.TrySplit(slots, modifiers, 0, 1, 1), Is.EqualTo(LootTransferFailureReason.InvalidAmount));
            Assert.That(slots, Is.EqualTo(slotsBefore));
            Assert.That(modifiers, Is.EqualTo(modifiersBefore));
            Assert.That(LootInventoryRules.TryExtract(slots, modifiers, 0, 1), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(slots[0].IsEmpty && modifiers[0].IsEmpty, Is.True);
        }

        // S8: a 2-word record crosses into a 1-word carrier (container, pickup, transfer RPC) only when the word can
        // hold it and the kind is a weapon; a shield or armor record is never read as weapon modifiers.
        [Test]
        public void OneWordCarrier_NarrowsAWeaponRecordItCanHold_AndTheZeroRecordOfAnyKind()
        {
            foreach (GemSocketPieceKind kind in System.Enum.GetValues(typeof(GemSocketPieceKind)))
            {
                Assert.That(WeaponInstanceModifiersNetworkData.TryFromUnit(default, kind,
                    out WeaponInstanceModifiersNetworkData plain, out string error), Is.True, $"{kind}: {error}");
                Assert.That(plain.IsEmpty, Is.True);
            }

            EquipmentUnitNetworkData twoSockets = Record(2 << 12 | 0x11 << 16 | 0x22 << 24);
            Assert.That(WeaponInstanceModifiersNetworkData.TryFromUnit(twoSockets, GemSocketPieceKind.Weapon,
                out WeaponInstanceModifiersNetworkData word, out string weaponError), Is.True, weaponError);
            Assert.That(word.TryWiden(out EquipmentUnitNetworkData widened, out _), Is.True);
            Assert.That(widened, Is.EqualTo(twoSockets), "Narrowing then widening a weapon record is lossless.");
        }

        [TestCase(GemSocketPieceKind.Weapon, 3 << 12 | 0x11 << 16, 0, TestName = "ThreeWeaponSockets")]
        [TestCase(GemSocketPieceKind.Weapon, 0, 0x10, TestName = "WeaponGemInWordOne")]
        [TestCase(GemSocketPieceKind.Weapon, 0, 1 << 24, TestName = "WeaponArmorLevel")]
        [TestCase(GemSocketPieceKind.Shield, 1 << 12 | 0x11 << 16, 0, TestName = "ShieldWithOneSocket")]
        [TestCase(GemSocketPieceKind.Chest, 0, 2 << 24, TestName = "LeveledChest")]
        [TestCase(GemSocketPieceKind.Boots, 2 << 12 | 0x11 << 16 | 0x22 << 24, 0, TestName = "BootsWithTwoSockets")]
        [TestCase(GemSocketPieceKind.Helmet, 1 << 12 | 0x11 << 16, 3 << 24, TestName = "SocketedLeveledHelmet")]
        public void OneWordCarrier_RejectsEverythingItCannotHold_NeverTruncatingOrReadingArmorAsAWeapon(
            GemSocketPieceKind kind, int word0, int word1)
        {
            Assert.That(WeaponInstanceModifiersNetworkData.TryFromUnit(Record(word0, word1), kind,
                out WeaponInstanceModifiersNetworkData word, out string error), Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(word.IsEmpty, Is.True, "A rejected narrowing writes nothing.");
        }

        [TestCase(1, true)]
        [TestCase(16, true)]
        [TestCase(30, true)]
        [TestCase(31, false)]
        [TestCase(64, false)]
        [TestCase(0, false)]
        [TestCase(-1, false)]
        [TestCase(65, false)]
        public void SlotCapacity_MustFitTechnicalRepresentation(int slotCapacity, bool expected)
        {
            Assert.That(
                LootInventoryRules.IsValidSlotCapacity(slotCapacity, PlayerLootReceiver.MaxDistinctLootTypes),
                Is.EqualTo(expected));
        }

        [Test]
        public void Receive_NewLootWithFreeSlot_IsAccepted()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                false,
                0,
                0,
                2,
                3);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.None));
        }

        [Test]
        public void Receive_ExistingLoot_StacksWithoutUsingAnotherSlot()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                true,
                4,
                2,
                2,
                3);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(LootInventoryRules.CalculateReceivedAmount(4, 3), Is.EqualTo(7));
        }

        [Test]
        public void Receive_NewLootAtSlotCapacity_IsInventoryFull()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                false,
                0,
                2,
                2,
                1);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.InventoryFull));
        }

        [Test]
        public void Receive_Overflow_IsRejected()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                true,
                int.MaxValue,
                1,
                2,
                1);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.Overflow));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void Receive_NonPositiveAmount_IsRejected(int requestedAmount)
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                false,
                0,
                0,
                2,
                requestedAmount);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.InvalidAmount));
        }

        [TestCase(0, 0)]
        [TestCase(-1, 0)]
        [TestCase(2, 3)]
        public void Receive_InvalidCapacityState_IsContainerUnavailable(
            int slotCapacity,
            int occupiedSlotCount)
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                false,
                0,
                occupiedSlotCount,
                slotCapacity,
                1);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.ContainerUnavailable));
        }

        [Test]
        public void Receive_NonPositiveStoredStack_IsContainerUnavailable()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                true,
                0,
                1,
                2,
                1);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.ContainerUnavailable));
        }

        [Test]
        public void Receive_WithMaxTransportable_WithinLimit_IsAccepted()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                alreadyHeld: false,
                currentAmount: 0,
                occupiedSlotCount: 0,
                slotCapacity: 5,
                requestedAmount: 1,
                maxTransportable: 1);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.None));
        }

        [Test]
        public void Receive_WithMaxTransportable_ExceedingLimit_IsMaxTransportableExceeded()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                alreadyHeld: true,
                currentAmount: 1,
                occupiedSlotCount: 1,
                slotCapacity: 5,
                requestedAmount: 1,
                maxTransportable: 1);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.MaxTransportableExceeded));
        }

        [Test]
        public void Receive_WithMaxTransportable_InitialAmountExceedingLimit_IsMaxTransportableExceeded()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateReceive(
                alreadyHeld: false,
                currentAmount: 0,
                occupiedSlotCount: 0,
                slotCapacity: 5,
                requestedAmount: 2,
                maxTransportable: 1);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.MaxTransportableExceeded));
        }

        [Test]
        public void Extraction_PartialAmount_IsAccepted()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateExtraction(
                true,
                5,
                2);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(LootInventoryRules.CalculateRemainingAmount(5, 2), Is.EqualTo(3));
        }

        [Test]
        public void Extraction_CompleteAmount_IsAccepted()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateExtraction(
                true,
                5,
                5);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(LootInventoryRules.CalculateRemainingAmount(5, 5), Is.Zero);
        }

        [Test]
        public void Extraction_MoreThanStored_IsInsufficient()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateExtraction(
                true,
                5,
                6);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.InsufficientAmount));
        }

        [Test]
        public void Extraction_MissingStack_IsInsufficient()
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateExtraction(
                false,
                0,
                1);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.InsufficientAmount));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void Extraction_NonPositiveAmount_IsRejected(int requestedAmount)
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateExtraction(
                true,
                5,
                requestedAmount);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.InvalidAmount));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void Extraction_NonPositiveStoredStack_IsContainerUnavailable(int currentAmount)
        {
            LootTransferFailureReason result = LootInventoryRules.ValidateExtraction(
                true,
                currentAmount,
                1);

            Assert.That(result, Is.EqualTo(LootTransferFailureReason.ContainerUnavailable));
        }
    }
}
