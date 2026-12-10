#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Equipment
{
    /// <summary>
    /// TASK-348 T3 (S7): an imbued unit keeps its elemental imbuing through the real equipment paths of a started Raid player:
    /// equip and unequip from the backpack, equip from a container, Raid admission into the backpack and the eight slots (and the
    /// equipped-versus-admitted match), and the extraction staging that rebuilds the unit. Fixture in the style of
    /// <c>PlayerEquipmentPlayModeTests</c> over the production loot definitions. The state of containers, pickups, drops, corpses and
    /// the Host Migration state copy are in <c>ImbuedUnitRaidStatePlayModeTests</c>.
    /// </summary>
    public sealed class ImbuedUnitEquipmentPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string ContainerPrefabGuid = "2c19a78647c64b84a765ff0280706b7d";
        private const string Definitions = "Assets/Scriptable Objects/Loot/Definitions/";
        // The admission codec writes the reservation as raw GUID bytes, so the id must be a GUID in "N" format.
        private const string ReservationId = "0123456789abcdef0123456789abcdef";

        private static readonly EquipmentImbue FireImbue = new(ImbueElement.Fire);
        private static readonly EquipmentImbue IceImbue = new(ImbueElement.Ice);
        private static readonly EquipmentImbue LightningImbue = new(ImbueElement.Lightning);
        private static readonly EquipmentImbue ToxicImbue = new(ImbueElement.Toxic);

        private NetworkRunner _runner;
        private PlayerEquipmentSimulationDriver _driver;
        private ExtractionProgressSimulationDriver _slotActionDriver;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private PlayerLootReceiver _receiver;
        private NetworkObject _participantObject;
        private NetworkObject _playerObject;

        private LootDefinition _sword;
        private LootDefinition _wand;
        private LootDefinition _training;
        private LootDefinition _shield;
        private LootDefinition _helmet;
        private LootDefinition _armor;
        private LootDefinition _gloves;
        private LootDefinition _boots;
        private LootDefinition _gem;
        private LootDefinitionCatalog _catalog;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            if (_runner != null && _runner.IsRunning)
            {
                _runner.Shutdown();
                while (_runner != null && _runner.IsRunning) yield return null;
            }

            if (_runner != null) Object.DestroyImmediate(_runner.gameObject);
            _runner = null;
            EquipmentTestContent.Cleanup();
        }

        // ---- equip and unequip ------------------------------------------------------------------------------------------------

        private (LootDefinition Definition, EquipmentSlot Slot, EquipmentUnitNetworkData Record)[] EveryKind() => new[]
        {
            (_sword, EquipmentSlot.WeaponSetAMainHand, Record(GemSocketPieceKind.Weapon, FireImbue, sockets: 2)),
            (_shield, EquipmentSlot.WeaponSetAOffHand, Record(GemSocketPieceKind.Shield, IceImbue)),
            (_helmet, EquipmentSlot.Helmet, Record(GemSocketPieceKind.Helmet, LightningImbue)),
            (_armor, EquipmentSlot.Armor, Record(GemSocketPieceKind.Chest, ToxicImbue, sockets: 3, level: 3)),
            (_gloves, EquipmentSlot.Gloves, Record(GemSocketPieceKind.Gloves, FireImbue, level: 1)),
            (_boots, EquipmentSlot.Boots, Record(GemSocketPieceKind.Boots, IceImbue))
        };

        [UnityTest]
        public IEnumerator EquipAndUnequip_EveryImbuedKind_KeepsTheExactRecord()
        {
            yield return StartRaidPlayer();
            var pieces = EveryKind();
            foreach (var piece in pieces) yield return ReceiveUnit(piece.Definition, piece.Record);

            foreach (var piece in pieces)
            {
                int source = FindUnitSlot(piece.Definition, piece.Record);
                Assert.That(source, Is.GreaterThanOrEqualTo(0), $"{piece.Definition.Id} waits in the backpack.");
                yield return EquipFromBackpack(piece.Definition, piece.Slot, source);
                AssertSlotRecord(piece.Slot, piece.Record);
                Assert.That(FindUnitSlot(piece.Definition, piece.Record), Is.EqualTo(-1), "The unit left the backpack with its record.");
            }

            foreach (var piece in pieces)
            {
                AssertSlotRecord(piece.Slot, piece.Record);
                Assert.That(_equipment.TryGetSlotRecord(piece.Slot, out EquipmentUnitNetworkData slotRecord), Is.True);
                Assert.That(slotRecord.Imbue, Is.EqualTo(piece.Record.Imbue), $"The State Authority reads the imbuing of {piece.Slot} from its slot record.");
            }

            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
            foreach (var piece in pieces)
            {
                yield return Unequip(piece.Slot);
                AssertSlotRecord(piece.Slot, default);
                Assert.That(FindUnitSlot(piece.Definition, piece.Record), Is.GreaterThanOrEqualTo(0),
                    $"{piece.Definition.Id} returns with its exact imbued record.");
            }

            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(pieces.Length));
        }

        [UnityTest]
        public IEnumerator ContainerEquip_EveryImbuedKind_KeepsTheExactRecord()
        {
            yield return StartRaidPlayer();
            var pieces = EveryKind();
            NetworkLootContainer container = SpawnEquipmentContainer();
            yield return InSlotSimulation(() =>
            {
                foreach (var piece in pieces) GrantContainerUnit(container, piece.Definition, piece.Record);
            });
            Assert.That(container.OccupiedSlotCount, Is.EqualTo(pieces.Length));

            foreach (var piece in pieces)
            {
                yield return EquipFromContainer(container, piece.Definition, piece.Slot);
                AssertSlotRecord(piece.Slot, piece.Record);
                Assert.That(container.GetLootAmount(piece.Definition.LootId), Is.Zero, $"{piece.Definition.Id} left the container.");
            }

            Assert.That(container.IsEmpty, Is.True);
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "Nothing passed through the backpack.");
        }

        [UnityTest]
        public IEnumerator Equip_OfAnImbuedTrainingWeapon_IsNeverPossible_TheBackpackNeverHoldsOne()
        {
            yield return StartRaidPlayer();
            EquipmentUnitNetworkData imbued = Record(GemSocketPieceKind.Weapon, FireImbue);
            yield return InSlotSimulation(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(_training.LootId, RaidLootOrigin.Dungeon, imbued, out LootTransferFailureReason failure), Is.False);
                Assert.That(failure, Is.EqualTo(LootTransferFailureReason.InvalidLoot));
            });
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator Equip_OfAnImbuedMagicWeapon_IsPossible_TheImbuingTravelsWithTheUnit_S6()
        {
            yield return StartRaidPlayer();
            EquipmentUnitNetworkData imbued = Record(GemSocketPieceKind.Weapon, FireImbue);
            yield return InSlotSimulation(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(_wand.LootId, RaidLootOrigin.Dungeon, imbued, out LootTransferFailureReason failure), Is.True,
                    failure.ToString());
            });
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(1));
        }

        // ---- Raid admission ------------------------------------------------------------------------------------------------------

        private LootEntry ImbuedWeaponEntry(EquipmentImbue imbue, int sockets = 0)
        {
            GemSocketSet set = default;
            if (sockets > 0) Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, sockets, out set, out string socketError), Is.True, socketError);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, _sword.WeaponDefinition.NaturalScalingAttribute, set, imbue,
                out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            return new LootEntry(_sword.LootId, 1, modifiers, isEquipmentUnit: true);
        }

        private static LootEntry PieceEntry(LootDefinition definition, GemSocketPieceKind kind, EquipmentImbue imbue, int level = 0) =>
            new(definition.LootId, 1, armorUpgradeLevel: level, imbue: imbue, pieceKind: kind);

        private EquipmentUnitNetworkData Bound(LootEntry entry)
        {
            Assert.That(_catalog.TryGet(entry.LootId.Value, out LootDefinition definition), Is.True);
            Assert.That(entry.TryToUnitRecord(definition, _catalog, out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private RaidAdmissionData ImbuedAdmission(out List<LootEntry> entries, out int[] indices)
        {
            entries = new List<LootEntry>
            {
                ImbuedWeaponEntry(FireImbue, 2),                                          // 1 set A main hand
                ImbuedWeaponEntry(ToxicImbue),                                            // 2 set B main hand
                PieceEntry(_shield, GemSocketPieceKind.Shield, IceImbue),                 // 3 set A off hand
                PieceEntry(_helmet, GemSocketPieceKind.Helmet, LightningImbue),           // 4
                PieceEntry(_armor, GemSocketPieceKind.Chest, ToxicImbue, 2),              // 5
                PieceEntry(_gloves, GemSocketPieceKind.Gloves, FireImbue),                // 6
                PieceEntry(_boots, GemSocketPieceKind.Boots, IceImbue, 3),                // 7
                PieceEntry(_armor, GemSocketPieceKind.Chest, FireImbue),                  // backpack from here
                PieceEntry(_shield, GemSocketPieceKind.Shield, ToxicImbue),
                new LootEntry(_boots.LootId, 1, isEquipmentUnit: true)                // plain
            };
            int[] map = new int[EquipmentSlotRules.AllSlots.Length];
            indices = map;
            void Reference(EquipmentSlot slot, int entry) => map[Array.IndexOf(EquipmentSlotRules.AllSlots, slot)] = entry;
            Reference(EquipmentSlot.WeaponSetAMainHand, 1);
            Reference(EquipmentSlot.WeaponSetBMainHand, 2);
            Reference(EquipmentSlot.WeaponSetAOffHand, 3);
            Reference(EquipmentSlot.Helmet, 4);
            Reference(EquipmentSlot.Armor, 5);
            Reference(EquipmentSlot.Gloves, 6);
            Reference(EquipmentSlot.Boots, 7);
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            return new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), ReservationId, entries,
                CreateAttributes(strength: 10), map);
        }

        [UnityTest]
        public IEnumerator RaidAdmission_ImbuedPiecesOfEveryKind_ReachTheBackpackAndTheEightSlotsWhole()
        {
            yield return StartRaidPlayer();
            RaidAdmissionData admission = ImbuedAdmission(out List<LootEntry> entries, out int[] indices);
            Assert.That(admission.IsValid, Is.True);
            Assert.That(RaidAdmissionDataCodec.TryEncode(admission, out byte[] token), Is.True);
            Assert.That(token[0], Is.EqualTo(14), "An imbued unit forces the version 14 token.");
            Assert.That(RaidAdmissionDataCodec.TryDecode(token, _catalog, out RaidAdmissionData fromToken), Is.True);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(fromToken, _catalog, CapacityParticipant(), _receiver, _equipment,
                    out string error), Is.True, error);

                for (int slot = 0; slot < EquipmentSlotRules.AllSlots.Length; slot++)
                {
                    int reference = indices[slot];
                    Assert.That(_equipment.TryGetSlotRecord(EquipmentSlotRules.AllSlots[slot], out EquipmentUnitNetworkData record), Is.True);
                    if (reference == 0) Assert.That(record.IsEmpty, Is.True, EquipmentSlotRules.AllSlots[slot].ToString());
                    else
                    {
                        Assert.That(record, Is.EqualTo(Bound(entries[reference - 1])), EquipmentSlotRules.AllSlots[slot].ToString());
                        Assert.That(record.Imbue, Is.EqualTo(entries[reference - 1].Imbue), $"The imbuing of {EquipmentSlotRules.AllSlots[slot]}.");
                    }
                }

                var expected = new List<(string, EquipmentUnitNetworkData)>();
                for (int unit = 7; unit < entries.Count; unit++) expected.Add((entries[unit].LootId.Value, Bound(entries[unit])));
                for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                {
                    if (!_receiver.TryGetInventorySlot(index, out LootInventorySlot slot) || !slot.IsValid) continue;
                    Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                    Assert.That(_catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition), Is.True);
                    Assert.That(expected.Remove((definition.LootId.Value, record)), Is.True,
                        $"Backpack unit {definition.LootId.Value} carries a record admission did not name.");
                }

                Assert.That(expected, Is.Empty, "Every backpack unit reached the Raid state with its record.");
                Assert.That(PlayerExpeditionLootSnapshot.TryCapture(_receiver, _equipment, out var snapshot, out error), Is.True, error);
                Assert.That(snapshot.EquipmentUnits.Count, Is.EqualTo(entries.Count));
                Assert.That(snapshot.EquipmentUnits.Count(unit => unit.Record.HasImbue), Is.EqualTo(entries.Count - 1));
                Assert.That(RaidAdmissionLoadoutMatcher.Matches(fromToken, snapshot, _equipment, _catalog), Is.True);
            });
        }

        [UnityTest]
        public IEnumerator RaidAdmission_AnImbuedTrainingWeapon_IsRejectedWithoutMutation()
        {
            yield return StartRaidPlayer();
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, _training.WeaponDefinition.NaturalScalingAttribute, default, FireImbue,
                out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            var entries = new List<LootEntry>
            {
                new LootEntry(_sword.LootId, 1, isEquipmentUnit: true),
                new LootEntry(_training.LootId, 1, modifiers, isEquipmentUnit: true)
            };
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), ReservationId, entries,
                CreateAttributes(strength: 10), indices);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog, CapacityParticipant(), _receiver, _equipment,
                    out string initializeError), Is.False);
                Assert.That(initializeError, Does.Contain("imbuing"));
                Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "A rejected admission leaves the backpack untouched.");
                foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
                    Assert.That(_equipment.IsSlotOccupied(slot), Is.False, slot.ToString());
            });
        }

        // ---- extraction ------------------------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator ExtractionCapture_ImbuedUnitsInTheBackpackAndTheEightSlots_StageAndRebuildWhole()
        {
            yield return StartRaidPlayer();
            RaidAdmissionData admission = ImbuedAdmission(out List<LootEntry> entries, out int[] indices);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog, CapacityParticipant(), _receiver, _equipment,
                    out string error), Is.True, error);

                StageAndPair(out ExtractionPayloadBuilder.StagedHalf stage, out List<StashItem> items, out PreparedEquipmentLoadout prepared);

                Assert.That(items, Has.Count.EqualTo(3), "Three backpack pieces: one unit each, none merged.");
                var expected = new List<(string, EquipmentImbue)>();
                for (int unit = 7; unit < entries.Count; unit++) expected.Add((entries[unit].LootId.Value, entries[unit].Imbue));
                foreach (StashItem item in items)
                {
                    EquipmentImbue imbue = item.Instance?.Imbue ?? default;
                    Assert.That(expected.Remove((item.LootId.Value, imbue)), Is.True, $"Rebuilt {item.LootId.Value} with {imbue}.");
                }

                Assert.That(expected, Is.Empty);
                for (int slot = 0; slot < EquipmentSlotRules.AllSlots.Length; slot++)
                {
                    EquipmentSlot equipmentSlot = EquipmentSlotRules.AllSlots[slot];
                    int entry = indices[slot];
                    if (entry == 0)
                    {
                        Assert.That(prepared.Get(equipmentSlot).IsValid, Is.False, equipmentSlot.ToString());
                        continue;
                    }

                    EquipmentInstance rebuilt = prepared.GetInstance(equipmentSlot);
                    Assert.That(prepared.Get(equipmentSlot), Is.EqualTo(entries[entry - 1].LootId));
                    Assert.That(rebuilt.Imbue, Is.EqualTo(entries[entry - 1].Imbue), $"The imbuing of {equipmentSlot} was extracted.");
                    Assert.That(rebuilt.ArmorUpgradeLevel, Is.EqualTo(entries[entry - 1].ArmorUpgradeLevel), equipmentSlot.ToString());
                }

                // An owner on schema 5 cannot hold the imbued pieces; schema 6 can.
                Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(items, prepared, 5, out string schemaError), Is.False);
                Assert.That(schemaError, Does.Contain("imbuing"));
                Assert.That(ExtractionPayloadBuilder.TryRequireOwnerSchema(items, prepared, 6, out schemaError), Is.True, schemaError);
            });
        }

        [UnityTest]
        public IEnumerator ExtractionCapture_AnEquippedShieldWithOnlyAnImbuing_StagesWholeAndIsWrittenAsImbueAlone()
        {
            yield return StartRaidPlayer();
            var entries = new List<LootEntry> { new LootEntry(_sword.LootId, 1, isEquipmentUnit: true), PieceEntry(_shield, GemSocketPieceKind.Shield, IceImbue) };
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAOffHand)] = 2;
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), ReservationId, entries,
                CreateAttributes(strength: 10), indices);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog, CapacityParticipant(), _receiver, _equipment,
                    out string error), Is.True, error);
                Assert.That(_equipment.TryGetSlotRecord(EquipmentSlot.WeaponSetAOffHand, out EquipmentUnitNetworkData live), Is.True);
                Assert.That(live.Imbue, Is.EqualTo(IceImbue));
                Assert.That(live.Word0, Is.Zero, "No socket and no scaling: the imbuing is all the record holds.");

                StageAndPair(out ExtractionPayloadBuilder.StagedHalf stage, out List<StashItem> items, out PreparedEquipmentLoadout prepared);

                int position = Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.WeaponSetAOffHand);
                Assert.That(stage.SlotWords[position * 2], Is.EqualTo(live.Word0));
                Assert.That(stage.SlotWords[position * 2 + 1], Is.EqualTo(live.Word1));
                EquipmentInstance rebuilt = prepared.GetInstance(EquipmentSlot.WeaponSetAOffHand);
                Assert.That(rebuilt.Imbue, Is.EqualTo(IceImbue));
                Assert.That(rebuilt.PieceKind, Is.EqualTo(GemSocketPieceKind.Shield));
                Assert.That(Grimhold.Backend.EquipmentInstanceData.FromInstance(rebuilt).modifiers.IsShieldImbueShape, Is.True,
                    "A shield without sockets is written { imbue }, the shape the backend stores.");
            });
        }

        // ---- fixture ------------------------------------------------------------------------------------------------------------------

        private EquipmentUnitNetworkData Record(GemSocketPieceKind kind, EquipmentImbue imbue, int sockets = 0, int level = 0)
        {
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < sockets; index++)
            {
                WeaponGemSocket socket = default;
                if (index == 0)
                    Assert.That(WeaponGemSocket.TryCreateOccupied(_gem.LootId, out socket, out string socketError), Is.True, socketError);
                list.Add(socket);
            }

            string error;
            GemSocketSet set = default;
            if (sockets > 0) Assert.That(GemSocketSet.TryCreate(kind, list, out set, out error), Is.True, error);
            EquipmentUnitNetworkData record;
            if (kind == GemSocketPieceKind.Weapon)
            {
                Assert.That(WeaponInstanceModifiers.TryCreate(default, default, _sword.WeaponDefinition.NaturalScalingAttribute, set, imbue,
                    out WeaponInstanceModifiers modifiers, out error), Is.True, error);
                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, _sword.WeaponDefinition.NaturalScalingAttribute, _catalog,
                    out record, out error), Is.True, error);
            }
            else
                Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, imbue, _catalog, out record, out error), Is.True, error);
            return record;
        }

        private IEnumerator ReceiveUnit(LootDefinition definition, EquipmentUnitNetworkData record)
        {
            yield return InSlotSimulation(() =>
                Assert.That(_receiver.TryReceiveEquipmentUnit(definition.LootId, RaidLootOrigin.Dungeon, record, out LootTransferFailureReason failure),
                    Is.True, failure.ToString()));
        }

        /// <summary>First Inventory slot that holds this template with exactly this record, or -1.</summary>
        private int FindUnitSlot(LootDefinition definition, EquipmentUnitNetworkData record)
        {
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                if (_receiver.TryGetInventorySlot(index, out LootInventorySlot slot) && slot.IsValid &&
                    _catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition held) && held == definition &&
                    _receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData current) && current.Equals(record))
                    return index;
            return -1;
        }

        private IEnumerator EquipFromBackpack(LootDefinition definition, EquipmentSlot target, int sourceSlot)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                yield return InSlotSimulation(() =>
                    Assert.That(_equipment.TryRequestEquip(definition.LootId, target, sourceSlot, _receiver.Revision), Is.True));
                yield return WaitUntil(() => observed != EquipmentOperationResult.None, $"The addressed equip of {definition.Id} never resolved.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Equipping {definition.Id} into {target}.");
        }

        private IEnumerator Unequip(EquipmentSlot slot)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                Assert.That(_equipment.TryRequestUnequip(slot), Is.True, $"The unequip intention for {slot} was refused before reaching authority.");
                yield return WaitUntil(() => observed != EquipmentOperationResult.None, $"The authority never confirmed the unequip of {slot}.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Unequipping {slot}.");
        }

        private IEnumerator EquipFromContainer(NetworkLootContainer container, LootDefinition definition, EquipmentSlot target)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                yield return InSlotSimulation(() =>
                    Assert.That(_equipment.TryRequestContainerEquip(container.Id, definition.LootId, target), Is.True));
                yield return WaitUntil(() => observed != EquipmentOperationResult.None, $"The container equip of {definition.Id} never resolved.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Equipping {definition.Id} from a container into {target}.");
        }

        private void AssertSlotRecord(EquipmentSlot slot, EquipmentUnitNetworkData expected)
        {
            Assert.That(_equipment.TryGetSlotRecord(slot, out EquipmentUnitNetworkData actual), Is.True);
            Assert.That(actual, Is.EqualTo(expected), $"Record of the {slot} slot.");
        }

        /// <summary>Captures the live ownership snapshot, stages every equipment unit and pairs it with a commit half built from it.</summary>
        private void StageAndPair(
            out ExtractionPayloadBuilder.StagedHalf stage, out List<StashItem> items, out PreparedEquipmentLoadout prepared)
        {
            Assert.That(PlayerExpeditionLootSnapshot.TryCapture(_receiver, _equipment, out var snapshot, out string error), Is.True, error);
            Assert.That(PlayerExtractionLootSaver.TryCaptureUnits(snapshot, _catalog, out int[] unitIndices, out int[] unitWords,
                out int[] slotIndices, out int[] slotWords, out error), Is.True, error);
            var aggregates = new List<LootEntry>();
            foreach (LootEntry entry in snapshot.Inventory)
            {
                Assert.That(_catalog.TryGet(entry.LootId.Value, out LootDefinition definition), Is.True);
                if (!EquipmentInstance.IsEquipment(definition)) aggregates.Add(entry);
            }

            int[] aggregateIndices = new int[aggregates.Count];
            int[] aggregateAmounts = new int[aggregates.Count];
            for (int i = 0; i < aggregates.Count; i++)
            {
                Assert.That(_catalog.TryGetIndex(aggregates[i].LootId, out aggregateIndices[i]), Is.True);
                aggregateAmounts[i] = aggregates[i].Amount;
            }

            stage = new ExtractionPayloadBuilder.StagedHalf(7, unitIndices, unitWords, slotWords);
            var commit = new ExtractionPayloadBuilder.CommitHalf(7, aggregateIndices, aggregateAmounts, slotIndices, unitIndices.Length,
                ExtractionPayloadBuilder.ComputeDigest(7, unitIndices, unitWords, slotIndices, slotWords));
            Assert.That(ExtractionPayloadBuilder.TryPair(stage, commit, _catalog, out items, out prepared, out error),
                Is.EqualTo(ExtractionPayloadBuilder.PairOutcome.Paired), error);
        }

        private NetworkLootContainer SpawnEquipmentContainer()
        {
            NetworkObject prefab = LoadPrefab(ContainerPrefabGuid);
            bool initialized = false;
            NetworkObject spawned = _runner.Spawn(prefab, Vector3.zero, Quaternion.identity, PlayerRef.None,
                (runner, instance) =>
                {
                    var container = instance.GetComponent<NetworkLootContainer>();
                    EquipmentTestContent.SetField(container, "_lootCatalog", _catalog);
                    EquipmentTestContent.SetField(container, "_slotCapacity", 6);
                    initialized = container.TrySetInitialContentOverride(runner, instance, Array.Empty<LootEntry>());
                });
            Assert.That(initialized, Is.True);
            NetworkLootContainer result = spawned.GetComponent<NetworkLootContainer>();
            Assert.That((bool)result.IsAvailable, Is.True);
            return result;
        }

        private void GrantContainerUnit(NetworkLootContainer container, LootDefinition definition, EquipmentUnitNetworkData record)
        {
            var request = new LootTransferRequest(new EntityId(int.MaxValue), container.Id, definition.LootId, 1, _runner.Tick);
            Assert.That(container.ValidateReceive(request), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(RaidLootOriginTransfer.TryCreate(RaidLootOrigin.Dungeon, 1, out RaidLootOriginTransfer transfer), Is.True);
            transfer = transfer.WithRecord(record);
            Assert.That(container.ValidateRaidLootOriginReceive(request, transfer), Is.EqualTo(LootTransferFailureReason.None));
            container.CommitRaidLootReceive(request, transfer);
        }

        private IEnumerator StartRaidPlayer()
        {
            // The player prefab logs missing dependencies for systems this fixture does not host.
            LogAssert.ignoreFailingMessages = true;
            yield return StartRunner();

            CharacterAttributeState attributes = CreateAttributes(strength: 10);
            _participantObject = SpawnParticipant(attributes);
            _playerObject = SpawnPlayer(_participantObject);
            _equipment = _playerObject.GetComponent<PlayerWeaponEquipmentNetworkController>();
            _receiver = _playerObject.GetComponent<PlayerLootReceiver>();
            Assert.That(_equipment, Is.Not.Null);
            Assert.That(_receiver, Is.Not.Null);
            Assert.That(_equipment.HasStateAuthority, Is.True);
            Assert.That(_equipment.HasInputAuthority, Is.True);

            BuildTestContent();
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(_receiver, "_lootCatalog", _catalog);
            yield return SyncInventory(Array.Empty<LootEntry>());
        }

        private LootDefinition Load(string asset)
        {
            var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>(Definitions + asset);
            Assert.That(definition, Is.Not.Null, asset);
            return definition;
        }

        private void BuildTestContent()
        {
            _sword = Load("ArmingSword.asset");
            _wand = Load("MagicWand.asset");
            _training = Load("TrainingWand.asset");
            _shield = Load("Shield.asset");
            _helmet = Load("HeavyArmorHelmet.asset");
            _armor = Load("HeavyArmorBreastplate.asset");
            _gloves = Load("HeavyArmorGauntlets.asset");
            _boots = Load("HeavyArmorLegPlate.asset");
            _gem = Load("GEM_FORTITUDE_FRAGMENT.asset");
            _catalog = EquipmentTestContent.CreateCatalog(_sword, _wand, _training, _shield, _helmet, _armor, _gloves, _boots, _gem);
        }

        private NetworkObject SpawnParticipant(CharacterAttributeState attributes)
        {
            RaidParticipantId.TryCreate(1, out RaidParticipantId participantId);
            NetworkObject prefab = LoadPrefab(ParticipantPrefabGuid);
            return _runner.Spawn(prefab, Vector3.zero, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    "equipment-test-profile", participantId, attributes, ExperienceCurve.InitialLevel, 0, "equipment-test-generation"));
        }

        private NetworkObject SpawnPlayer(NetworkObject participantObject) =>
            _runner.Spawn(LoadPrefab(PlayerPrefabGuid), Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObject));

        private NetworkObject LoadPrefab(string prefabGuid)
        {
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(prefabGuid));
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, prefabGuid);
            return prefab;
        }

        private static CharacterAttributeState CreateAttributes(int strength)
        {
            Assert.That(CharacterAttributeState.TryCreate(5, 5, strength, 5, 5, 5, 0, out CharacterAttributeState attributes), Is.True);
            return attributes;
        }

        private static RaidParticipantId CapacityParticipant()
        {
            Assert.That(RaidParticipantId.TryCreate(1, out var participant), Is.True);
            return participant;
        }

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("ImbuedUnitEquipmentTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerEquipmentSimulationDriver>();
            _slotActionDriver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();
            _runner.ProvideInput = true;

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"imbue-equipment-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private IEnumerator SyncInventory(IReadOnlyList<LootEntry> items)
        {
            int previous = _driver.CompletionSequence;
            _driver.RequestForceSyncLoadout(_receiver, items);
            yield return WaitUntil(() => _driver.CompletionSequence != previous, "The inventory setup never ran inside Fusion simulation.");
            Assert.That(_driver.LastResult, Is.True, _driver.LastError);
        }

        private IEnumerator InSlotSimulation(Action action)
        {
            _slotActionDriver.ClearException();
            _slotActionDriver.PendingAction = _ => action();
            yield return WaitUntil(() => _slotActionDriver.PendingAction == null, "The addressed test action did not execute.");
            Assert.That(_slotActionDriver.LastException, Is.Null, _slotActionDriver.LastException?.ToString());
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, string failureMessage)
        {
            int framesRemaining = 300;
            while (!predicate() && framesRemaining-- > 0) yield return null;
            Assert.That(predicate(), Is.True, failureMessage);
        }
    }
}
#endif
