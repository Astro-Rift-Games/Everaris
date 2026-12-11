#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Loot
{
    /// <summary>
    /// TASK-348 T3 (S7): an elemental imbuing travels with its unit through the Raid state: the admitted loadout, the backpack, the
    /// equipment slots, world containers, ground pickups and drops, the transfer guard and the corpse, and survives the Host
    /// Migration state copy (<c>CopyStateFrom</c>, then <c>Spawned()</c>). Every unit is its own unit: two pieces that differ only in
    /// imbuing never merge. A training weapon never carries an imbuing (a magic weapon does, S6). Fixture in the style of
    /// <c>LootContainerSocketedUnitsPlayModeTests</c> and <c>EquipmentUnitStateCopyPlayModeTests</c>. The equip, unequip, admission
    /// and extraction paths are in <c>ImbuedUnitEquipmentPlayModeTests</c>.
    /// Limits, as in the state-copy tests of TASK-344 T6a-6: a single-peer runner is never <c>IsResume</c>, so the restore guards of
    /// the equipment controller, the container and the pickup <c>Spawned()</c> cannot be opened here; the real Host plus two Clients
    /// migration stays a manual check.
    /// </summary>
    public sealed class ImbuedUnitRaidStatePlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ContainerPrefabGuid = "2c19a78647c64b84a765ff0280706b7d";
        private const string PickupPrefabGuid = "5d26f13a358d7894b9419465e4ba1869";
        private static readonly LootId Sword = new("arming_sword");
        private static readonly LootId Wand = new("magic_wand");
        private static readonly LootId TrainingWand = new("training_wand");
        private static readonly LootId Ruby = new("GEM_FORTITUDE_FRAGMENT");
        private static readonly LootId Bone = new("RES_WITHERED_BONE");
        private static readonly LootId Shield = new("shield");
        private static readonly LootId Chest = new("heavy_armor_breastplate");
        private static readonly LootId Gloves = new("heavy_armor_gauntlets");
        private static readonly LootId Helmet = new("heavy_armor_helmet");
        private static readonly LootId Boots = new("heavy_armor_leg_plate");
        private static readonly LootId Necklace = new("vitality_necklace");

        private static readonly EquipmentImbue FireImbue = new(ImbueElement.Fire);
        private static readonly EquipmentImbue IceImbue = new(ImbueElement.Ice);
        private static readonly EquipmentImbue LightningImbue = new(ImbueElement.Lightning);
        private static readonly EquipmentImbue ToxicImbue = new(ImbueElement.Toxic);

        // One piece of every kind with an imbuing, no sockets or with them, with an armor level where the kind has one.
        private static readonly (LootId Id, GemSocketPieceKind Kind, EquipmentImbue Imbue, int Sockets, int Level)[] ImbuedPieces =
        {
            (Sword, GemSocketPieceKind.Weapon, FireImbue, 0, 0), (Shield, GemSocketPieceKind.Shield, IceImbue, 0, 0),
            (Chest, GemSocketPieceKind.Chest, ToxicImbue, 2, 3), (Gloves, GemSocketPieceKind.Gloves, LightningImbue, 0, 1),
            (Helmet, GemSocketPieceKind.Helmet, FireImbue, 1, 0), (Boots, GemSocketPieceKind.Boots, IceImbue, 0, 0),
            (Necklace, GemSocketPieceKind.Necklace, LightningImbue, 1, 0)
        };

        // A world container holds at most six distinct templates (LootContainerInitializationRules), so the six kinds that existed before the necklace
        // fill one container; the necklace has its own container tests below.
        private static readonly (LootId Id, GemSocketPieceKind Kind, EquipmentImbue Imbue, int Sockets, int Level)[] ContainerPieces = ImbuedPieces[..6];

        private static readonly (EquipmentSlot Slot, LootId Id, GemSocketPieceKind Kind, EquipmentImbue Imbue, int Sockets, int Level)[] Occupants =
        {
            (EquipmentSlot.WeaponSetAMainHand, Sword, GemSocketPieceKind.Weapon, FireImbue, 1, 0),
            (EquipmentSlot.WeaponSetBMainHand, Sword, GemSocketPieceKind.Weapon, ToxicImbue, 0, 0),
            (EquipmentSlot.WeaponSetAOffHand, Shield, GemSocketPieceKind.Shield, IceImbue, 0, 0),
            (EquipmentSlot.WeaponSetBOffHand, Shield, GemSocketPieceKind.Shield, LightningImbue, 2, 0),
            (EquipmentSlot.Helmet, Helmet, GemSocketPieceKind.Helmet, FireImbue, 0, 2),
            (EquipmentSlot.Armor, Chest, GemSocketPieceKind.Chest, ToxicImbue, 0, 0),
            (EquipmentSlot.Gloves, Gloves, GemSocketPieceKind.Gloves, LightningImbue, 2, 1),
            (EquipmentSlot.Boots, Boots, GemSocketPieceKind.Boots, IceImbue, 0, 3),
            (EquipmentSlot.Necklace, Necklace, GemSocketPieceKind.Necklace, ToxicImbue, 0, 0)
        };

        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private NetworkObject _prefab;
        private PlayerLootReceiver _receiver;
        private LootDefinitionCatalog _catalog;
        private readonly List<UnityEngine.Object> _ownedAssets = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(ImbuedUnitRaidStatePlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-348-t3-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted)
                yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PlayerPrefabGuid));
            Assert.That(id.IsValid, Is.True);
            _prefab = _runner.Config.PrefabTable.Load(id, true);
            LootDefinitionCatalog source = _prefab.GetComponent<PlayerLootReceiver>().LootCatalog;
            _catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _ownedAssets.Add(_catalog);
            SetField(_catalog, "_definitions", new List<LootDefinition>
            {
                Clone(source, Sword), Clone(source, Wand), Clone(source, TrainingWand), Clone(source, Ruby), Clone(source, Bone), Clone(source, Shield),
                Clone(source, Chest), Clone(source, Gloves), Clone(source, Helmet), Clone(source, Boots), Clone(source, Necklace)
            });
            Assert.That(_catalog.TryValidate(out string error), Is.True, error);

            _receiver = SpawnReceiver();
            yield return null;
            Assert.That(_receiver.HasStateAuthority, Is.True);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                _runner.Shutdown();
                while (_runner.IsRunning)
                    yield return null;
            }
            if (_runner != null)
                UnityEngine.Object.DestroyImmediate(_runner.gameObject);
            foreach (UnityEngine.Object asset in _ownedAssets)
                UnityEngine.Object.DestroyImmediate(asset);
            _ownedAssets.Clear();
        }

        // ---- the admitted loadout: an imbuing without sockets or level is not a plain unit ----------------------------------

        [UnityTest]
        public IEnumerator RaidLoadout_BindsTheImbuingOfEveryKind_EvenWhenTheUnitHasNoSocketAndNoLevel()
        {
            var entries = new List<LootEntry>
            {
                new(Sword, 1, Weapon(FireImbue), isEquipmentUnit: true),
                new(Shield, 1, imbue: IceImbue, pieceKind: GemSocketPieceKind.Shield),
                new(Chest, 1, imbue: ToxicImbue, pieceKind: GemSocketPieceKind.Chest),
                new(Helmet, 1, imbue: LightningImbue, pieceKind: GemSocketPieceKind.Helmet),
                new(Necklace, 1, imbue: FireImbue, pieceKind: GemSocketPieceKind.Necklace),
                new(Boots, 1, isEquipmentUnit: true)
            };
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(entries, Participant(1), out string error), Is.True, error);

                var found = new List<(LootId, EquipmentUnitNetworkData)>();
                for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                {
                    if (!_receiver.TryGetInventorySlot(index, out LootInventorySlot slot) || !slot.IsValid) continue;
                    Assert.That(_catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition), Is.True);
                    Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                    found.Add((definition.LootId, record));
                }

                Assert.That(found, Has.Count.EqualTo(6), "One unit each, never merged.");
                foreach (LootEntry entry in entries)
                {
                    Assert.That(entry.TryToUnitRecord(_catalog.TryGet(entry.LootId.Value, out LootDefinition template) ? template : null, _catalog,
                        out EquipmentUnitNetworkData expected, out error), Is.True, error);
                    Assert.That(found, Does.Contain((entry.LootId, expected)), entry.LootId.Value);
                    Assert.That(expected.Imbue, Is.EqualTo(entry.Imbue), $"{entry.LootId.Value} carries its imbuing in the record.");
                }
            });
        }

        [UnityTest]
        public IEnumerator RaidLoadout_RejectsAnImbuedTrainingWeapon_WithoutMutation()
        {
            var entries = new List<LootEntry> { new(Sword, 1, isEquipmentUnit: true), new(TrainingWand, 1, Weapon(FireImbue), isEquipmentUnit: true) };
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(entries, Participant(1), out string error), Is.False);
                Assert.That(error, Does.Contain("imbuing"));
                Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "A rejected loadout leaves the backpack untouched.");
            });
        }

        // ---- the backpack ------------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Backpack_HoldsImbuedUnitsOfEveryKind_EachItsOwnUnit_NeverMerged()
        {
            var records = new List<(LootId Id, EquipmentUnitNetworkData Record)>();
            yield return Execute(() =>
            {
                // Three swords that differ only in imbuing, and two shields likewise.
                foreach (EquipmentUnitNetworkData record in new[] { Record(GemSocketPieceKind.Weapon, FireImbue), Record(GemSocketPieceKind.Weapon, IceImbue),
                    Record(GemSocketPieceKind.Weapon, default, 1) })
                    records.Add((Sword, record));
                foreach (EquipmentUnitNetworkData record in new[] { Record(GemSocketPieceKind.Shield, FireImbue), Record(GemSocketPieceKind.Shield, IceImbue) })
                    records.Add((Shield, record));
                foreach (var piece in ImbuedPieces)
                    if (piece.Id != Sword && piece.Id != Shield)
                        records.Add((piece.Id, Record(piece.Kind, piece.Imbue, piece.Sockets, piece.Level)));
                foreach (var unit in records)
                    Assert.That(_receiver.TryReceiveEquipmentUnit(unit.Id, PlayerOrigin(1), unit.Record, out _), Is.True, unit.Id.Value);
            });

            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(records.Count), "Every unit takes its own slot.");
            Assert.That(_receiver.GetLootAmount(Sword), Is.EqualTo(3));
            for (int index = 0; index < records.Count; index++)
            {
                Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
                Assert.That(slot.Quantity, Is.EqualTo(1));
                Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(records[index].Record), $"Record of slot {index}.");
            }
        }

        [UnityTest]
        public IEnumerator Backpack_RejectsAnImbuedRecordOnATrainingWeapon_WithoutMutation()
        {
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(TrainingWand, PlayerOrigin(1), Record(GemSocketPieceKind.Weapon, FireImbue), out LootTransferFailureReason failure),
                    Is.False);
                Assert.That(failure, Is.EqualTo(LootTransferFailureReason.InvalidLoot));
                Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
                // The same training weapon without an imbuing is received as before.
                Assert.That(_receiver.TryReceiveEquipmentUnit(TrainingWand, PlayerOrigin(1), default, out _), Is.True);
                Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(1));
            });
        }

        [UnityTest]
        public IEnumerator Backpack_AcceptsAnImbuedRecordOnAMagicWeapon_AndKeepsItsImbuing_S6()
        {
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Weapon, FireImbue);
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(Wand, PlayerOrigin(1), record, out LootTransferFailureReason failure), Is.True, failure.ToString());
                Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(1));
            });
        }

        // ---- containers: the unit comes back with its exact record -------------------------------------------------------------

        [UnityTest]
        public IEnumerator Container_StoresAnImbuedUnitOfEveryKindAndGivesItBackWithTheExactRecord()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            var records = new EquipmentUnitNetworkData[ContainerPieces.Length];
            yield return Execute(() =>
            {
                for (int index = 0; index < ContainerPieces.Length; index++)
                {
                    var piece = ContainerPieces[index];
                    records[index] = Record(piece.Kind, piece.Imbue, piece.Sockets, piece.Level);
                    Assert.That(_receiver.TryReceiveEquipmentUnit(piece.Id, PlayerOrigin(1), records[index], out _), Is.True);
                }

                for (int index = 0; index < ContainerPieces.Length; index++)
                    Assert.That(Deposit(container, ContainerPieces[index].Id, index).Success, Is.True, ContainerPieces[index].Id.Value);
            });

            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
            Assert.That(container.OccupiedSlotCount, Is.EqualTo(ContainerPieces.Length), "One entry per unit.");
            for (int index = 0; index < ContainerPieces.Length; index++)
                AssertUnit(container, index, ContainerPieces[index].Id, PlayerOrigin(1), records[index]);

            for (int index = 0; index < ContainerPieces.Length; index++)
            {
                LootTransferConfirmation confirmation = default;
                int unitIndex = index;
                yield return Execute(() => confirmation = Process(UnitWithdrawal(container, unitIndex, ContainerPieces[unitIndex].Id, records[unitIndex])));
                Assert.That(confirmation.Result.Success, Is.True, $"{ContainerPieces[index].Id}: {confirmation.Result.FailureReason}");
            }

            Assert.That(container.IsEmpty, Is.True);
            for (int index = 0; index < ContainerPieces.Length; index++)
            {
                Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(records[index]), $"{ContainerPieces[index].Id} comes back with its exact record.");
                Assert.That(record.Imbue, Is.EqualTo(ContainerPieces[index].Imbue));
            }
        }

        [UnityTest]
        public IEnumerator Container_StoresAnImbuedNecklaceAndGivesItBackWithTheExactRecord_AndKeepsItThroughTheStateCopy()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            NetworkLootContainer restored = SpawnContainer(6, Array.Empty<LootEntry>());
            EquipmentUnitNetworkData record = Record(GemSocketPieceKind.Necklace, ToxicImbue, 1);
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(Necklace, PlayerOrigin(1), record, out _), Is.True);
                Assert.That(Deposit(container, Necklace, 0).Success, Is.True);
                restored.CopyStateFrom(container);
                restored.GetComponent<ContainerRaidLootOriginState>().CopyStateFrom(container.GetComponent<ContainerRaidLootOriginState>());
            });

            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
            AssertUnit(container, 0, Necklace, PlayerOrigin(1), record);
            AssertUnit(restored, 0, Necklace, PlayerOrigin(1), record);
            LootTransferConfirmation confirmation = default;
            yield return Execute(() => confirmation = Process(UnitWithdrawal(container, 0, Necklace, record)));
            Assert.That(confirmation.Result.Success, Is.True, confirmation.Result.FailureReason.ToString());
            Assert.That(_receiver.TryGetInventorySlotRecord(0, out EquipmentUnitNetworkData back), Is.True);
            Assert.That(back, Is.EqualTo(record), "The necklace comes back with its exact record.");
            Assert.That(back.Imbue, Is.EqualTo(ToxicImbue));
        }

        [UnityTest]
        public IEnumerator TransferGuard_AnImbuingIsPartOfTheObservedRecord_AndTheAddressedUnitIsTheOneThatLeaves()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            EquipmentUnitNetworkData fire = Record(GemSocketPieceKind.Shield, FireImbue);
            EquipmentUnitNetworkData ice = Record(GemSocketPieceKind.Shield, IceImbue);
            LootTransferConfirmation wrongElement = default;
            LootTransferConfirmation plainObserved = default;
            LootTransferConfirmation exact = default;
            int sequenceAfterDeposit = 0;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(Shield, PlayerOrigin(1), fire, out _), Is.True);
                Assert.That(_receiver.TryReceiveEquipmentUnit(Shield, PlayerOrigin(1), ice, out _), Is.True);
                Assert.That(Deposit(container, Shield, 0).Success, Is.True);
                Assert.That(Deposit(container, Shield, 1).Success, Is.True);
                sequenceAfterDeposit = container.LootChangeSequence;

                wrongElement = Process(UnitWithdrawal(container, 0, Shield, ice));
                plainObserved = Process(UnitWithdrawal(container, 0, Shield, default));
                Assert.That(container.LootChangeSequence, Is.EqualTo(sequenceAfterDeposit), "Rejections change nothing.");
                exact = Process(UnitWithdrawal(container, 1, Shield, ice));
            });

            Assert.That(wrongElement.Result.Success, Is.False, "A record that differs only in its imbuing is another unit.");
            Assert.That(wrongElement.Result.FailureReason, Is.EqualTo(LootTransferFailureReason.ContainerUnavailable));
            Assert.That(plainObserved.Result.Success, Is.False, "A plain observation never takes an imbued unit.");
            Assert.That(exact.Result.Success, Is.True, exact.Result.FailureReason.ToString());
            AssertUnit(container, 0, Shield, PlayerOrigin(1), fire);
            AssertEmptyUnit(container, 1);
            Assert.That(_receiver.TryGetInventorySlotRecord(0, out EquipmentUnitNetworkData taken), Is.True);
            Assert.That(taken, Is.EqualTo(ice), "Exactly the addressed record reaches the player.");
        }

        [UnityTest]
        public IEnumerator TransferIdentity_ComparesTheImbuingOfTheObservedRecord()
        {
            EquipmentUnitNetworkData fire = Record(GemSocketPieceKind.Chest, FireImbue, 0, 2);
            EquipmentUnitNetworkData ice = Record(GemSocketPieceKind.Chest, IceImbue, 0, 2);
            Assert.That(fire.Word0, Is.EqualTo(ice.Word0), "The records differ only in word 1.");
            var source = new EntityId(10);
            var destination = new EntityId(11);

            LootTransferRequestIdentity first = LootTransferRequestIdentity.ForSourceUnit(7, source, destination, 3, LootTransferQuantityMode.SingleUnit, 4, fire);
            LootTransferRequestIdentity same = LootTransferRequestIdentity.ForSourceUnit(7, source, destination, 3, LootTransferQuantityMode.SingleUnit, 4, fire);
            LootTransferRequestIdentity other = LootTransferRequestIdentity.ForSourceUnit(7, source, destination, 3, LootTransferQuantityMode.SingleUnit, 4, ice);

            Assert.That(first, Is.EqualTo(same));
            Assert.That(first, Is.Not.EqualTo(other), "Replaying a request with another imbuing is another payload.");
            Assert.That(LootTransferRequest.ForSourceUnit(source, destination, Chest, 1, 4, fire).SourceUnitRecord, Is.EqualTo(fire));
            yield break;
        }

        [UnityTest]
        public IEnumerator Container_AcceptsAnImbuedUnitOnAMagicWeapon_ButNeverOnATrainingWeapon_WithoutMutation()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            LootTransferFailureReason imbuedWand = LootTransferFailureReason.None;
            LootTransferFailureReason plainWand = LootTransferFailureReason.None;
            LootTransferFailureReason imbuedMagicWand = LootTransferFailureReason.InvalidLoot;
            yield return Execute(() =>
            {
                imbuedWand = ReceiveWithRecord(container, TrainingWand, 1, Record(GemSocketPieceKind.Weapon, FireImbue));
                plainWand = ReceiveWithRecord(container, TrainingWand, 1, default);
                imbuedMagicWand = ReceiveWithRecord(container, Wand, 1, Record(GemSocketPieceKind.Weapon, FireImbue));
            });

            // A training weapon is returned to the Trainer and is never transferable, imbued or not (that rule answers first); the
            // imbuing rule of the template (EquipmentUnitNetworkData.TryValidateFor) is pinned by the EditMode record tests.
            Assert.That(imbuedWand, Is.EqualTo(LootTransferFailureReason.NotTransferable));
            Assert.That(plainWand, Is.EqualTo(LootTransferFailureReason.NotTransferable), "The same training weapon without an imbuing was never accepted either.");
            Assert.That(imbuedMagicWand, Is.EqualTo(LootTransferFailureReason.None), "S6: a magic weapon may carry an imbuing.");
            Assert.That(container.IsEmpty, Is.True, "Validation alone never stores a unit.");
        }

        // ---- ground pickups and drops -----------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Pickup_RoundTripsTheImbuingOfEveryKind_IntoTheInventory()
        {
            for (int index = 0; index < ImbuedPieces.Length; index++)
            {
                var piece = ImbuedPieces[index];
                EquipmentUnitNetworkData record = Record(piece.Kind, piece.Imbue, piece.Sockets, piece.Level);
                NetworkLootPickup pickup = SpawnEquipmentPickup(piece.Id, record, out bool accepted);
                Assert.That(accepted, Is.True, $"{piece.Id} pickup is accepted with its imbuing.");
                Assert.That(pickup.Modifiers, Is.EqualTo(record));
                Assert.That(pickup.TryResolveRaidOriginTransfer(out RaidLootOriginTransfer origins), Is.True);
                Assert.That(origins.Record, Is.EqualTo(record), "The transfer carries the whole record.");
                InteractionResult result = default;
                yield return Execute(() => result = pickup.Interact(new InteractionRequest(_receiver.Id, pickup.Id, _runner.Tick)));

                Assert.That(result.Success, Is.True, piece.Id.Value);
                Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData stored), Is.True);
                Assert.That(stored, Is.EqualTo(record), $"{piece.Id} arrives with its imbuing.");
                Assert.That(stored.Imbue, Is.EqualTo(piece.Imbue));
            }
        }

        [UnityTest]
        public IEnumerator Pickup_RejectsAnImbuedTrainingWeapon_NeverStrippingTheImbuing()
        {
            SpawnEquipmentPickup(TrainingWand, Record(GemSocketPieceKind.Weapon, FireImbue), out bool imbued);
            SpawnEquipmentPickup(TrainingWand, default, out bool plain);
            SpawnEquipmentPickup(Wand, Record(GemSocketPieceKind.Weapon, FireImbue), out bool magic);

            Assert.That(imbued, Is.False);
            Assert.That(plain, Is.True, "The same training weapon without an imbuing is a valid pickup.");
            Assert.That(magic, Is.True, "S6: an imbued magic weapon is a valid pickup.");
            yield break;
        }

        [UnityTest] public IEnumerator Drop_OfAnImbuedWeapon_SpawnsAPickupThatKeepsItsImbuing() => DropKeepsTheImbuing(Sword, GemSocketPieceKind.Weapon, FireImbue);
        [UnityTest] public IEnumerator Drop_OfAnImbuedShield_SpawnsAPickupThatKeepsItsImbuing() => DropKeepsTheImbuing(Shield, GemSocketPieceKind.Shield, IceImbue);
        [UnityTest] public IEnumerator Drop_OfAnImbuedArmorPiece_SpawnsAPickupThatKeepsItsImbuing() => DropKeepsTheImbuing(Chest, GemSocketPieceKind.Chest, ToxicImbue);
        [UnityTest] public IEnumerator Drop_OfAnImbuedNecklace_SpawnsAPickupThatKeepsItsImbuing() => DropKeepsTheImbuing(Necklace, GemSocketPieceKind.Necklace, LightningImbue);

        private IEnumerator DropKeepsTheImbuing(LootId lootId, GemSocketPieceKind kind, EquipmentImbue imbue)
        {
            PlayerLootDropNetworkController drop = _receiver.GetComponent<PlayerLootDropNetworkController>();
            var dropCatalog = (LootDefinitionCatalog)typeof(PlayerLootDropNetworkController)
                .GetField("_lootCatalog", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(drop);
            // The drop controller and the pickup prefab use the production catalog, so the receiver does too.
            SetField(_receiver, "_lootCatalog", dropCatalog);
            Assert.That(dropCatalog.TryGetIndex(lootId, out int catalogIndex), Is.True);
            LootEntry entry = kind == GemSocketPieceKind.Weapon
                ? new LootEntry(lootId, 1, Weapon(imbue), isEquipmentUnit: true)
                : new LootEntry(lootId, 1, imbue: imbue, pieceKind: kind);
            Assert.That(dropCatalog.TryGet(lootId.Value, out LootDefinition definition), Is.True);
            Assert.That(entry.TryToUnitRecord(definition, dropCatalog, out EquipmentUnitNetworkData expected, out string bindError), Is.True, bindError);
            Assert.That(expected.Imbue, Is.EqualTo(imbue));
            object confirmation = null;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(new[] { entry }, Participant(1), out string error), Is.True, error);
                Physics2D.SyncTransforms();
                MethodInfo process = typeof(PlayerLootDropNetworkController).GetMethod("ProcessAuthoritativeRequest",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                confirmation = process.Invoke(drop, new object[]
                {
                    new LootDropRequestIdentity(1, catalogIndex, LootTransferQuantityMode.FullStack, 0, _receiver.Revision)
                });
            });

            var result = (LootDropResult)confirmation.GetType().GetProperty("Result").GetValue(confirmation);
            Assert.That(result.Success, Is.True, result.FailureReason.ToString());
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "The unit left the player.");
            NetworkLootPickup dropped = null;
            foreach (NetworkLootPickup candidate in UnityEngine.Object.FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None))
                if (candidate.IsAvailable && candidate.LootDefinition != null && candidate.LootDefinition.LootId == lootId)
                    dropped = candidate;
            Assert.That(dropped, Is.Not.Null, "The drop published a pickup.");
            Assert.That(dropped.Modifiers, Is.EqualTo(expected), "The dropped pickup keeps the unit's record, imbuing included.");
            Assert.That(dropped.Modifiers.Imbue, Is.EqualTo(imbue));
        }

        // ---- the corpse ----------------------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Corpse_CarriesEveryImbuedUnit_BackpackAndEquipmentSlots_WithTheExactRecord()
        {
            NetworkLootContainer corpse = _receiver.GetComponent<NetworkLootContainer>();
            PlayerWeaponEquipmentNetworkController equipment = _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            SetField(equipment, "_lootCatalog", _catalog);
            var expected = new List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            bool converted = false;
            yield return Execute(() =>
            {
                FillBackpack(_receiver, expected);
                FillEquipment(_receiver, new Dictionary<EquipmentSlot, (LootId, RaidLootOrigin, EquipmentUnitNetworkData)>(), expected);
                converted = _receiver.GetComponent<PlayerCorpseGenerationController>().TryConvertInventoryToCorpseLoot(_runner.Tick);
            });

            Assert.That(converted, Is.True, "A corpse carries every imbued unit, with or without sockets and level.");
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "The player keeps nothing.");
            Assert.That(ReadUnits(corpse), Is.EquivalentTo(expected), "Every unit keeps its template, origin and exact record.");
            int imbued = expected.FindAll(unit => unit.Record.HasImbue).Count;
            Assert.That(imbued, Is.GreaterThan(Occupants.Length), "Backpack and equipment both hold imbued units.");
            Assert.That(ReadUnits(corpse).FindAll(unit => unit.Record.HasImbue).Count, Is.EqualTo(imbued));
        }

        // ---- Host Migration: restored by the state copy, never rebuilt -----------------------------------------------------------

        [UnityTest]
        public IEnumerator Receiver_StateCopy_PreservesTheImbuingOfEveryBackpackUnit_AcrossTwoSpawnedReplays()
        {
            PlayerLootReceiver restored = SpawnReceiver();
            var expected = new List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            yield return Execute(() => FillBackpack(_receiver, expected));

            Assert.Throws<AssertionException>(() => AssertBackpack(restored, expected),
                "Control: the comparison must reject the receiver that was not copied.");

            yield return Execute(() =>
            {
                restored.CopyStateFrom(_receiver);
                restored.GetComponent<PlayerRaidLootOriginState>().CopyStateFrom(_receiver.GetComponent<PlayerRaidLootOriginState>());
                // Fusion runs Spawned() after the state copy; replaying it twice also proves it is idempotent.
                ReplaySpawned(restored);
                ReplaySpawned(restored);
            });

            AssertBackpack(restored, expected);
            Assert.That(restored.OccupiedSlotCount, Is.EqualTo(expected.Count));
        }

        [UnityTest]
        public IEnumerator EquipmentSlots_StateCopy_PreservesTheImbuingOfAllNineSlots()
        {
            PlayerWeaponEquipmentNetworkController source = _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            PlayerLootReceiver other = SpawnReceiver();
            PlayerWeaponEquipmentNetworkController restored = other.GetComponent<PlayerWeaponEquipmentNetworkController>();
            SetField(source, "_lootCatalog", _catalog);
            SetField(restored, "_lootCatalog", _catalog);
            var expected = new Dictionary<EquipmentSlot, (LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            yield return Execute(() => FillEquipment(_receiver, expected, null));

            Assert.That(expected, Has.Count.EqualTo(9));
            Assert.That(expected.ContainsKey(EquipmentSlot.Necklace), Is.True, "The necklace is the ninth slot.");
            Assert.That(expected.Values, Has.All.Matches<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>(
                entry => entry.Record.HasImbue), "Every slot carries an imbuing.");
            Assert.Throws<AssertionException>(() => AssertEquipment(restored, expected),
                "Control: the comparison must reject the controller that was not copied.");

            yield return Execute(() =>
            {
                restored.CopyStateFrom(source);
                other.GetComponent<PlayerRaidLootOriginState>().CopyStateFrom(_receiver.GetComponent<PlayerRaidLootOriginState>());
            });

            AssertEquipment(restored, expected);
        }

        [UnityTest]
        public IEnumerator Container_StateCopy_PreservesTheImbuingOfEveryUnit()
        {
            NetworkLootContainer source = SpawnContainer(6, Array.Empty<LootEntry>());
            NetworkLootContainer restored = SpawnContainer(6, Array.Empty<LootEntry>());
            var records = new EquipmentUnitNetworkData[ContainerPieces.Length];
            yield return Execute(() =>
            {
                for (int index = 0; index < ContainerPieces.Length; index++)
                {
                    var piece = ContainerPieces[index];
                    records[index] = Record(piece.Kind, piece.Imbue, piece.Sockets, piece.Level);
                    Assert.That(_receiver.TryReceiveEquipmentUnit(piece.Id, PlayerOrigin(1), records[index], out _), Is.True);
                }

                for (int index = 0; index < ContainerPieces.Length; index++)
                    Assert.That(Deposit(source, ContainerPieces[index].Id, index).Success, Is.True);
                restored.CopyStateFrom(source);
                restored.GetComponent<ContainerRaidLootOriginState>().CopyStateFrom(source.GetComponent<ContainerRaidLootOriginState>());
            });

            for (int index = 0; index < ContainerPieces.Length; index++)
            {
                AssertUnit(restored, index, ContainerPieces[index].Id, PlayerOrigin(1), records[index]);
                Assert.That(restored.GetLootAmount(ContainerPieces[index].Id), Is.EqualTo(1));
            }
        }

        [UnityTest]
        public IEnumerator Pickup_StateCopy_PreservesTheImbuingOfEveryKind()
        {
            for (int index = 0; index < ImbuedPieces.Length; index++)
            {
                var piece = ImbuedPieces[index];
                EquipmentUnitNetworkData record = Record(piece.Kind, piece.Imbue, piece.Sockets, piece.Level);
                NetworkLootPickup source = SpawnEquipmentPickup(piece.Id, record, out bool accepted);
                Assert.That(accepted, Is.True);
                NetworkLootPickup restored = SpawnEquipmentPickup(piece.Id, default, out accepted);
                Assert.That(accepted, Is.True);
                Assert.That(restored.Modifiers.IsEmpty, Is.True, "The receiver starts as a plain pickup.");
                yield return Execute(() => restored.CopyStateFrom(source));

                Assert.That(restored.Modifiers, Is.EqualTo(record), $"{piece.Id} keeps its record after the state copy.");
                Assert.That(restored.Modifiers.Imbue, Is.EqualTo(piece.Imbue));
            }
        }

        [UnityTest]
        public IEnumerator CorpseContainer_StateCopy_PreservesTheImbuingOfEveryUnit()
        {
            NetworkLootContainer corpse = _receiver.GetComponent<NetworkLootContainer>();
            SetField(_receiver.GetComponent<PlayerWeaponEquipmentNetworkController>(), "_lootCatalog", _catalog);
            PlayerLootReceiver other = SpawnReceiver();
            NetworkLootContainer restored = other.GetComponent<NetworkLootContainer>();
            var expected = new List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            bool converted = false;
            yield return Execute(() =>
            {
                FillBackpack(_receiver, expected);
                FillEquipment(_receiver, new Dictionary<EquipmentSlot, (LootId, RaidLootOrigin, EquipmentUnitNetworkData)>(), expected);
                converted = _receiver.GetComponent<PlayerCorpseGenerationController>().TryConvertInventoryToCorpseLoot(_runner.Tick);
            });

            Assert.That(converted, Is.True);
            Assert.That(ReadUnits(corpse), Is.EquivalentTo(expected));
            Assert.That(ReadUnits(restored), Is.Not.EquivalentTo(expected), "Control: the comparison must reject the container that was not copied.");

            yield return Execute(() =>
            {
                restored.CopyStateFrom(corpse);
                restored.GetComponent<ContainerRaidLootOriginState>().CopyStateFrom(corpse.GetComponent<ContainerRaidLootOriginState>());
            });

            Assert.That(ReadUnits(restored), Is.EquivalentTo(expected), "Every unit keeps its template, origin and exact record.");
            for (int index = 0; index < NetworkLootContainer.MaxWeaponUnits; index++)
            {
                Assert.That(corpse.TryGetWeaponUnit(index, out ContainerWeaponUnit original), Is.True);
                Assert.That(restored.TryGetWeaponUnit(index, out ContainerWeaponUnit copy), Is.True);
                Assert.That(copy.Record, Is.EqualTo(original.Record), $"Record of unit {index}.");
            }
        }

        // ---- fixtures -----------------------------------------------------------------------------------------------------------

        // The backpack of the imbued units: every kind in turn, with and without sockets and level, three origins; every third
        // unit has no imbuing so the plain unit stays a plain unit beside them.
        private void FillBackpack(PlayerLootReceiver receiver,
            List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> expected)
        {
            for (int index = 0; index < 12; index++)
            {
                var piece = ImbuedPieces[index % ImbuedPieces.Length];
                EquipmentUnitNetworkData record = index % 3 == 2
                    ? default
                    : Record(piece.Kind, Elements[index % Elements.Length], piece.Sockets, piece.Level);
                RaidLootOrigin origin = index % 3 == 0 ? PlayerOrigin(1) : index % 3 == 1 ? PlayerOrigin(2) : RaidLootOrigin.Dungeon;
                Assert.That(receiver.TryReceiveEquipmentUnit(piece.Id, origin, record, out _), Is.True, $"unit {index}");
                expected.Add((piece.Id, origin, record));
            }
        }

        private static readonly EquipmentImbue[] Elements =
        {
            new(ImbueElement.Fire), new(ImbueElement.Ice), new(ImbueElement.Lightning), new(ImbueElement.Toxic)
        };

        private void FillEquipment(PlayerLootReceiver receiver,
            Dictionary<EquipmentSlot, (LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> slotsExpected,
            List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> listExpected)
        {
            PlayerWeaponEquipmentNetworkController equipment = receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            PlayerRaidLootOriginState origins = receiver.GetComponent<PlayerRaidLootOriginState>();
            MethodInfo setModifiers = typeof(PlayerWeaponEquipmentNetworkController).GetMethod(
                "SetSlotModifiers", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo setCatalog = typeof(PlayerWeaponEquipmentNetworkController).GetMethod(
                "SetCatalogIndexPlusOne", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(setModifiers, Is.Not.Null);
            Assert.That(setCatalog, Is.Not.Null);
            int number = 0;
            foreach (var occupant in Occupants)
            {
                // The catalog index first: SetCatalogIndexPlusOne clears the slot record, which is written right after.
                Assert.That(_catalog.TryGetIndex(occupant.Id, out int catalogIndex), Is.True);
                setCatalog.Invoke(equipment, new object[] { occupant.Slot, catalogIndex + 1 });
                EquipmentUnitNetworkData record = Record(occupant.Kind, occupant.Imbue, occupant.Sockets, occupant.Level);
                setModifiers.Invoke(equipment, new object[] { occupant.Slot, record });
                RaidLootOrigin origin = number++ % 2 == 0 ? PlayerOrigin(2) : PlayerOrigin(1);
                Assert.That(origins.TrySetEquipmentOrigin(occupant.Slot, origin), Is.True);
                slotsExpected[occupant.Slot] = (occupant.Id, origin, record);
                listExpected?.Add((occupant.Id, origin, record));
            }
        }

        private void AssertBackpack(PlayerLootReceiver receiver,
            List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> expected)
        {
            for (int index = 0; index < expected.Count; index++)
            {
                Assert.That(receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
                Assert.That(slot.IsValid, Is.True, $"Slot {index} is occupied.");
                Assert.That(slot.Quantity, Is.EqualTo(1), $"Slot {index} is one unit, never a count.");
                Assert.That(_catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition), Is.True);
                Assert.That(definition.LootId, Is.EqualTo(expected[index].Id), $"Template of slot {index}.");
                Assert.That(slot.Origin, Is.EqualTo(expected[index].Origin), $"Origin of slot {index}.");
                Assert.That(receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(expected[index].Record), $"Record of slot {index}.");
                Assert.That(record.Imbue, Is.EqualTo(expected[index].Record.Imbue), $"Imbuing of slot {index}.");
            }
        }

        private static void AssertEquipment(PlayerWeaponEquipmentNetworkController controller,
            Dictionary<EquipmentSlot, (LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> expected)
        {
            foreach (var pair in expected)
            {
                Assert.That(controller.TryGetSlotDefinition(pair.Key, out LootDefinition definition), Is.True, $"{pair.Key} is occupied.");
                Assert.That(definition.LootId, Is.EqualTo(pair.Value.Id), $"Template of {pair.Key}.");
                Assert.That(controller.TryGetSlotRaidOrigin(pair.Key, out RaidLootOrigin origin), Is.True);
                Assert.That(origin, Is.EqualTo(pair.Value.Origin), $"Origin of {pair.Key}.");
                Assert.That(controller.TryGetSlotRecord(pair.Key, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(pair.Value.Record), $"Record of {pair.Key}.");
                Assert.That(record.Imbue, Is.EqualTo(pair.Value.Record.Imbue), $"Imbuing of {pair.Key}.");
            }
        }

        private static List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> ReadUnits(NetworkLootContainer container)
        {
            var units = new List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            for (int index = 0; index < NetworkLootContainer.MaxWeaponUnits; index++)
            {
                Assert.That(container.TryGetWeaponUnit(index, out ContainerWeaponUnit unit), Is.True);
                if (unit.IsEmpty) continue;
                Assert.That(container.LootCatalog.TryGetByIndex(unit.CatalogIndex, out LootDefinition definition), Is.True);
                units.Add((definition.LootId, unit.Origin, unit.Record));
            }
            return units;
        }

        private void ReplaySpawned(PlayerLootReceiver restored)
        {
            // The first Spawned() registered the receiver; the replay would register the same id again.
            Assert.That(_runner.GetComponent<EntityRegistry>().TryUnregisterLootReceiver(restored.Id, restored), Is.True);
            restored.Spawned();
        }

        private static WeaponInstanceModifiers Weapon(EquipmentImbue imbue, int sockets = 0)
        {
            GemSocketSet set = default;
            if (sockets > 0) Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, sockets, out set, out string socketError), Is.True, socketError);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set, imbue,
                out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            return modifiers;
        }

        /// <summary>A record of any kind with its imbuing, <paramref name="sockets"/> sockets (the first one holding a ruby) and level.</summary>
        private EquipmentUnitNetworkData Record(GemSocketPieceKind kind, EquipmentImbue imbue, int sockets = 0, int level = 0)
        {
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < sockets; index++)
            {
                WeaponGemSocket socket = default;
                if (index == 0)
                    Assert.That(WeaponGemSocket.TryCreateOccupied(Ruby, out socket, out string socketError), Is.True, socketError);
                list.Add(socket);
            }

            string error;
            GemSocketSet set = default;
            if (sockets > 0)
                Assert.That(GemSocketSet.TryCreate(kind, list, out set, out error), Is.True, error);
            EquipmentUnitNetworkData record;
            if (kind == GemSocketPieceKind.Weapon)
            {
                Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set, imbue,
                    out WeaponInstanceModifiers modifiers, out error), Is.True, error);
                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, _catalog, out record, out error),
                    Is.True, error);
            }
            else
                Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, imbue, _catalog, out record, out error), Is.True, error);
            return record;
        }

        private LootTransferResult Deposit(NetworkLootContainer container, LootId lootId, int slot)
        {
            Assert.That(_receiver.ResolveInventorySlotExtraction(container.Id, lootId, LootTransferQuantityMode.FullStack,
                slot, _receiver.Revision, _runner.Tick, out LootTransferRequest request), Is.EqualTo(LootTransferFailureReason.None));
            return LootTransferTransaction.Execute(_receiver, container, request);
        }

        private LootTransferFailureReason ReceiveWithRecord(NetworkLootContainer container, LootId lootId, int amount,
            EquipmentUnitNetworkData record)
        {
            var request = new LootTransferRequest(new EntityId(int.MaxValue), container.Id, lootId, amount, _runner.Tick);
            LootTransferFailureReason failure = container.ValidateReceive(request);
            if (failure != LootTransferFailureReason.None) return failure;
            Assert.That(RaidLootOriginTransfer.TryCreate(PlayerOrigin(2), amount, out RaidLootOriginTransfer transfer), Is.True);
            return container.ValidateRaidLootOriginReceive(request, transfer.WithRecord(record));
        }

        private LootTransferRequestIdentity UnitWithdrawal(NetworkLootContainer container, int unitIndex, LootId lootId,
            EquipmentUnitNetworkData expected)
        {
            Assert.That(_catalog.TryGetIndex(lootId, out int catalogIndex), Is.True);
            return LootTransferRequestIdentity.ForSourceUnit(1, container.Id, _receiver.Id, catalogIndex,
                LootTransferQuantityMode.SingleUnit, unitIndex, expected);
        }

        private LootTransferConfirmation Process(LootTransferRequestIdentity identity)
        {
            PlayerLootTransferNetworkController controller = _receiver.GetComponent<PlayerLootTransferNetworkController>();
            SetField(controller, "_lootCatalog", _catalog);
            MethodInfo process = controller.GetType().GetMethod("ProcessAuthoritativeRequest", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(process, Is.Not.Null);
            return (LootTransferConfirmation)process.Invoke(controller, new object[] { identity });
        }

        private static void AssertUnit(NetworkLootContainer container, int index, LootId lootId, RaidLootOrigin origin,
            EquipmentUnitNetworkData record)
        {
            Assert.That(container.TryGetWeaponUnit(index, out ContainerWeaponUnit unit), Is.True);
            Assert.That(unit.IsEmpty, Is.False, $"Equipment unit {index} is empty.");
            Assert.That(container.LootCatalog.TryGetByIndex(unit.CatalogIndex, out LootDefinition definition), Is.True);
            Assert.That(definition.LootId, Is.EqualTo(lootId), $"Template of unit {index}.");
            Assert.That(unit.Origin, Is.EqualTo(origin), $"Origin of unit {index}.");
            Assert.That(unit.Record, Is.EqualTo(record), $"Record of unit {index}.");
        }

        private static void AssertEmptyUnit(NetworkLootContainer container, int index)
        {
            Assert.That(container.TryGetWeaponUnit(index, out ContainerWeaponUnit unit), Is.True);
            Assert.That(unit.IsEmpty, Is.True, $"Equipment unit {index} is not empty.");
        }

        private NetworkLootPickup SpawnEquipmentPickup(LootId lootId, EquipmentUnitNetworkData record, out bool accepted)
        {
            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PickupPrefabGuid));
            Assert.That(id.IsValid, Is.True);
            NetworkObject prefab = _runner.Config.PrefabTable.Load(id, true);
            bool applied = false;
            NetworkObject instance = _runner.Spawn(prefab, new Vector3(2f, 0f, 0f), Quaternion.identity,
                onBeforeSpawned: (runner, spawned) =>
                {
                    var pickup = spawned.GetComponent<NetworkLootPickup>();
                    SetField(pickup, "_lootCatalog", _catalog);
                    applied = pickup.TrySetSpawnContentOverride(runner, spawned, new LootEntry(lootId, 1), true, 1,
                        RaidLootOriginTransfer.Dungeon(1).WithRecord(record));
                });
            accepted = applied;
            return instance.GetComponent<NetworkLootPickup>();
        }

        private NetworkLootContainer SpawnContainer(int slotCapacity, IReadOnlyList<LootEntry> content)
        {
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(ContainerPrefabGuid));
            Assert.That(prefabId.IsValid, Is.True);
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            bool initialized = false;
            NetworkObject instance = _runner.Spawn(prefab, Vector3.right, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (runner, spawned) =>
                {
                    var spawnedContainer = spawned.GetComponent<NetworkLootContainer>();
                    SetField(spawnedContainer, "_lootCatalog", _catalog);
                    SetField(spawnedContainer, "_slotCapacity", slotCapacity);
                    initialized = spawnedContainer.TrySetInitialContentOverride(runner, spawned, content);
                });
            Assert.That(initialized, Is.True);
            NetworkLootContainer container = instance.GetComponent<NetworkLootContainer>();
            Assert.That((bool)container.IsAvailable, Is.True);
            Physics2D.SyncTransforms();
            return container;
        }

        private PlayerLootReceiver SpawnReceiver()
        {
            NetworkObject avatar = _runner.Spawn(_prefab, Vector3.zero, Quaternion.identity,
                inputAuthority: null, onBeforeSpawned: (_, instance) =>
                {
                    SetField(instance.GetComponent<PlayerLootReceiver>(), "_lootCatalog", _catalog);
                    SetField(instance.GetComponent<NetworkLootContainer>(), "_lootCatalog", _catalog);
                });
            return avatar.GetComponent<PlayerLootReceiver>();
        }

        private IEnumerator Execute(Action action)
        {
            _driver.ClearException();
            _driver.PendingAction = _ => action();
            int frames = 120;
            while (_driver.PendingAction != null && frames-- > 0)
                yield return null;
            Assert.That(_driver.PendingAction, Is.Null, "No authoritative simulation tick executed the test action.");
            Assert.That(_driver.LastException, Is.Null, _driver.LastException?.ToString());
        }

        private LootDefinition Clone(LootDefinitionCatalog source, LootId id)
        {
            Assert.That(source.TryGet(id.Value, out LootDefinition original), Is.True, id.Value);
            LootDefinition clone = UnityEngine.Object.Instantiate(original);
            _ownedAssets.Add(clone);
            SetField(clone, "_maxTransportable", 0);
            return clone;
        }

        private static RaidParticipantId Participant(int value)
        {
            Assert.That(RaidParticipantId.TryCreate(value, out RaidParticipantId participant), Is.True);
            return participant;
        }

        private static RaidLootOrigin PlayerOrigin(int value)
        {
            Assert.That(RaidLootOrigin.TryCreatePlayer(Participant(value), out RaidLootOrigin origin), Is.True);
            return origin;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(target, value);
        }
    }
}
#endif
