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
    /// TASK-344 T6a-3 (S7, S8, S10, S13): world containers, corpses, ground pickups and the transfer guard carry every
    /// equipment unit as its own entry with its exact two-word record (ItemInstanceArchitecture section 6.4). A plain piece is a
    /// unit too: N identical plain pieces take N container entries and become N pickups, never a count.
    /// </summary>
    public sealed class LootContainerSocketedUnitsPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ContainerPrefabGuid = "2c19a78647c64b84a765ff0280706b7d";
        private const string PickupPrefabGuid = "5d26f13a358d7894b9419465e4ba1869";
        private static readonly LootId Sword = new("arming_sword");
        private static readonly LootId Ruby = new("GEM_FORTITUDE_FRAGMENT");
        private static readonly LootId Bone = new("RES_WITHERED_BONE");
        private static readonly LootId Shield = new("shield");
        private static readonly LootId Chest = new("heavy_armor_breastplate");
        private static readonly LootId Gloves = new("heavy_armor_gauntlets");
        private static readonly LootId Helmet = new("heavy_armor_helmet");
        private static readonly LootId Boots = new("heavy_armor_leg_plate");

        private static readonly (LootId Id, GemSocketPieceKind Kind, int Sockets, int Level)[] EveryKind =
        {
            (Sword, GemSocketPieceKind.Weapon, 4, 0), (Shield, GemSocketPieceKind.Shield, 4, 0),
            (Chest, GemSocketPieceKind.Chest, 5, 3), (Gloves, GemSocketPieceKind.Gloves, 2, 1),
            (Helmet, GemSocketPieceKind.Helmet, 1, 2), (Boots, GemSocketPieceKind.Boots, 2, 1)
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
            var holder = new GameObject(nameof(LootContainerSocketedUnitsPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-344-t6a3-{Guid.NewGuid():N}",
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
                Clone(source, Sword), Clone(source, Ruby), Clone(source, Bone), Clone(source, Shield),
                Clone(source, Chest), Clone(source, Gloves), Clone(source, Helmet), Clone(source, Boots)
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

        // ---- containers: every kind is a unit with its exact record --------------------------------------------------------

        [UnityTest]
        public IEnumerator Container_StoresAUnitOfEveryKindAndGivesItBackWithTheExactRecord()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            var records = new EquipmentUnitNetworkData[EveryKind.Length];
            yield return Execute(() =>
            {
                for (int index = 0; index < EveryKind.Length; index++)
                {
                    var piece = EveryKind[index];
                    records[index] = KindRecord(piece.Kind, piece.Sockets, piece.Sockets, piece.Level);
                    Assert.That(_receiver.TryReceiveEquipmentUnit(piece.Id, PlayerOrigin(1), records[index], out _), Is.True);
                }

                for (int index = 0; index < EveryKind.Length; index++)
                    Assert.That(Deposit(container, EveryKind[index].Id, index).Success, Is.True,
                        $"{EveryKind[index].Id} deposits with its sockets and level.");
            });

            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
            Assert.That(container.OccupiedSlotCount, Is.EqualTo(EveryKind.Length), "One entry per unit.");
            for (int index = 0; index < EveryKind.Length; index++)
            {
                AssertUnit(container, index, EveryKind[index].Id, PlayerOrigin(1), records[index]);
                Assert.That(container.GetLootAmount(EveryKind[index].Id), Is.EqualTo(1));
            }

            for (int index = 0; index < EveryKind.Length; index++)
            {
                LootTransferConfirmation confirmation = default;
                int unitIndex = index;
                yield return Execute(() => confirmation = Process(UnitWithdrawal(container, unitIndex, EveryKind[unitIndex].Id,
                    records[unitIndex])));
                Assert.That(confirmation.Result.Success, Is.True,
                    $"{EveryKind[index].Id}: {confirmation.Result.FailureReason}");
            }

            Assert.That(container.IsEmpty, Is.True);
            for (int index = 0; index < EveryKind.Length; index++)
            {
                Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
                Assert.That(_catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition held), Is.True);
                Assert.That(held.LootId, Is.EqualTo(EveryKind[index].Id));
                Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(records[index]), $"{EveryKind[index].Id} comes back with its exact record.");
            }
        }

        [UnityTest]
        public IEnumerator TakingOneUnit_MovesExactlyThatRecord_AndLeavesTheOthersAtTheirAddresses()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            EquipmentUnitNetworkData plain = default;
            EquipmentUnitNetworkData twoSockets = default;
            EquipmentUnitNetworkData leveled = default;
            LootTransferConfirmation confirmation = default;
            yield return Execute(() =>
            {
                plain = default;
                twoSockets = KindRecord(GemSocketPieceKind.Boots, 2, 2, 0);
                leveled = KindRecord(GemSocketPieceKind.Boots, 1, 1, 1);
                foreach (EquipmentUnitNetworkData record in new[] { plain, twoSockets, leveled })
                    Assert.That(_receiver.TryReceiveEquipmentUnit(Boots, PlayerOrigin(1), record, out _), Is.True);
                for (int slot = 0; slot < 3; slot++)
                    Assert.That(Deposit(container, Boots, slot).Success, Is.True);
                confirmation = Process(UnitWithdrawal(container, 1, Boots, twoSockets));
            });

            Assert.That(confirmation.Result.Success, Is.True, confirmation.Result.FailureReason.ToString());
            Assert.That(confirmation.Result.TransferredAmount, Is.EqualTo(1));
            AssertUnit(container, 0, Boots, PlayerOrigin(1), plain);
            AssertEmptyUnit(container, 1);
            AssertUnit(container, 2, Boots, PlayerOrigin(1), leveled);
            Assert.That(container.GetLootAmount(Boots), Is.EqualTo(2), "The derived counter equals the units left.");
            Assert.That(_receiver.TryGetInventorySlotRecord(0, out EquipmentUnitNetworkData taken), Is.True);
            Assert.That(taken, Is.EqualTo(twoSockets), "Exactly the addressed record reaches the player.");
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(1));
        }

        // ---- Risk item 4: a replaced or stale unit never substitutes another -----------------------------------------------

        [UnityTest]
        public IEnumerator TransferGuard_RejectsAStaleRecord_AndEveryWordOfTheRecordCounts()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            // The two records share word 0 (five filled sockets) and differ only in word 1 (the armor level).
            EquipmentUnitNetworkData levelTwo = KindRecord(GemSocketPieceKind.Chest, 5, 5, 2);
            EquipmentUnitNetworkData levelThree = KindRecord(GemSocketPieceKind.Chest, 5, 5, 3);
            Assert.That(levelTwo.Word0, Is.EqualTo(levelThree.Word0));
            Assert.That(levelTwo.Word1, Is.Not.EqualTo(levelThree.Word1));
            EquipmentUnitNetworkData replacement = KindRecord(GemSocketPieceKind.Chest, 3, 1, 0);
            LootTransferConfirmation stale = default;
            LootTransferConfirmation wrongLevel = default;
            LootTransferConfirmation replaced = default;
            LootTransferConfirmation wrongTemplate = default;
            int sequenceAfterDeposit = 0;
            int sequenceAfterReplacement = 0;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(Chest, PlayerOrigin(1), levelTwo, out _), Is.True);
                Assert.That(_receiver.TryReceiveEquipmentUnit(Chest, PlayerOrigin(1), replacement, out _), Is.True);
                Assert.That(_receiver.TryReceiveEquipmentUnit(Shield, PlayerOrigin(1), default, out _), Is.True);
                Assert.That(Deposit(container, Chest, 0).Success, Is.True);
                Assert.That(Deposit(container, Shield, 2).Success, Is.True);
                sequenceAfterDeposit = container.LootChangeSequence;
                wrongLevel = Process(UnitWithdrawal(container, 0, Chest, levelThree));
                // Address 0 holds a chest: naming the shield template (which the container also holds) never takes it.
                wrongTemplate = Process(UnitWithdrawal(container, 0, Shield, levelTwo));
                Assert.That(container.LootChangeSequence, Is.EqualTo(sequenceAfterDeposit), "Rejections change nothing.");

                // The addressed unit leaves; another one is deposited and takes the freed address.
                Assert.That(Process(UnitWithdrawal(container, 0, Chest, levelTwo)).Result.Success, Is.True);
                Assert.That(Deposit(container, Chest, 1).Success, Is.True);
                AssertUnit(container, 0, Chest, PlayerOrigin(1), replacement);
                sequenceAfterReplacement = container.LootChangeSequence;
                stale = Process(UnitWithdrawal(container, 0, Chest, levelTwo));
                replaced = Process(UnitWithdrawal(container, 1, Chest, replacement));
            });

            Assert.That(wrongLevel.Result.Success, Is.False);
            Assert.That(wrongLevel.Result.FailureReason, Is.EqualTo(LootTransferFailureReason.ContainerUnavailable),
                "A record that differs only in word 1 is another unit.");
            Assert.That(wrongTemplate.Result.Success, Is.False);
            Assert.That(stale.Result.Success, Is.False);
            Assert.That(stale.Result.FailureReason, Is.EqualTo(LootTransferFailureReason.ContainerUnavailable),
                "The address now holds a replacement: the stale record never takes it.");
            Assert.That(replaced.Result.Success, Is.False, "An address that holds no unit never answers for another one.");
            Assert.That(container.LootChangeSequence, Is.EqualTo(sequenceAfterReplacement));
            AssertUnit(container, 0, Chest, PlayerOrigin(1), replacement);
            Assert.That(container.GetLootAmount(Chest), Is.EqualTo(1));
            Assert.That(container.GetLootAmount(Shield), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator Container_RejectsAUnitWhoseRecordDoesNotDecodeForItsTemplate_WithoutMutation()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            EquipmentUnitNetworkData chestRecord = KindRecord(GemSocketPieceKind.Chest, 5, 5, 3);
            LootTransferFailureReason helmetFailure = LootTransferFailureReason.None;
            LootTransferFailureReason boneFailure = LootTransferFailureReason.None;
            LootTransferFailureReason twoPiecesFailure = LootTransferFailureReason.None;
            int sequence = -1;
            yield return Execute(() =>
            {
                sequence = container.LootChangeSequence;
                helmetFailure = ReceiveWithRecord(container, Helmet, 1, chestRecord);
                boneFailure = ReceiveWithRecord(container, Bone, 1, chestRecord);
                twoPiecesFailure = ReceiveWithRecord(container, Boots, 2, default);
            });

            Assert.That(helmetFailure, Is.EqualTo(LootTransferFailureReason.InvalidLoot),
                "Five sockets and a level do not fit a helmet: rejected, never truncated.");
            Assert.That(boneFailure, Is.EqualTo(LootTransferFailureReason.InvalidLoot), "A record belongs to equipment only.");
            Assert.That(twoPiecesFailure, Is.EqualTo(LootTransferFailureReason.InvalidAmount),
                "Equipment never arrives as a quantity.");
            Assert.That(container.LootChangeSequence, Is.EqualTo(sequence));
            Assert.That(container.IsEmpty, Is.True);
        }

        // ---- no equipment stacks: N identical plain pieces are N units and N entries ------------------------------------------

        [UnityTest]
        public IEnumerator IdenticalPlainBoots_TakeOneContainerEntryEach()
        {
            NetworkLootContainer container = SpawnContainer(6, new[] { new LootEntry(Boots, 3) });

            Assert.That(container.GetLootAmount(Boots), Is.EqualTo(3), "The derived counter still reads three.");
            Assert.That(container.OccupiedSlotCount, Is.EqualTo(3), "Three plain boots take three of the six entries.");
            for (int index = 0; index < 3; index++)
                AssertUnit(container, index, Boots, RaidLootOrigin.Dungeon, default);
            AssertEmptyUnit(container, 3);

            // Taking all three leaves one at a time, each as its own unit.
            LootTransferConfirmation first = default;
            yield return Execute(() =>
            {
                var bulkRequest = new LootTransferRequest(container.Id, _receiver.Id, Boots, 3, _runner.Tick);
                Assert.That(container.ValidateExtraction(bulkRequest), Is.EqualTo(LootTransferFailureReason.InvalidAmount),
                    "A quantity of equipment is not a request.");
                first = Process(UnitWithdrawal(container, 1, Boots, default));
            });
            Assert.That(first.Result.Success, Is.True, first.Result.FailureReason.ToString());
            Assert.That(container.GetLootAmount(Boots), Is.EqualTo(2));
            AssertUnit(container, 0, Boots, RaidLootOrigin.Dungeon, default);
            AssertEmptyUnit(container, 1);
            AssertUnit(container, 2, Boots, RaidLootOrigin.Dungeon, default);
        }

        [UnityTest]
        public IEnumerator EntryLimit_CountsEveryEquipmentUnit_AndNonEquipmentKeepsItsStack()
        {
            NetworkLootContainer container = SpawnContainer(6, new[]
            {
                new LootEntry(Boots, 3), new LootEntry(Shield, 2), new LootEntry(Bone, 4)
            });
            Assert.That(container.OccupiedSlotCount, Is.EqualTo(6), "3 boots + 2 shields + one bone stack.");
            LootTransferFailureReason extraPiece = LootTransferFailureReason.None;
            LootTransferFailureReason extraBone = LootTransferFailureReason.None;
            LootTransferConfirmation bonePartial = default;
            yield return Execute(() =>
            {
                extraPiece = container.ValidateReceive(new LootTransferRequest(
                    new EntityId(int.MaxValue), container.Id, Helmet, 1, _runner.Tick));
                extraBone = container.ValidateReceive(new LootTransferRequest(
                    new EntityId(int.MaxValue), container.Id, Bone, 2, _runner.Tick));
                bonePartial = Process(StackWithdrawal(container, Bone, LootTransferQuantityMode.FullStack));
            });

            Assert.That(extraPiece, Is.EqualTo(LootTransferFailureReason.InventoryFull),
                "A seventh entry does not fit, whatever the piece.");
            Assert.That(extraBone, Is.EqualTo(LootTransferFailureReason.None),
                "A stack of a non-equipment item still joins its own entry.");
            Assert.That(bonePartial.Result.Success, Is.True, bonePartial.Result.FailureReason.ToString());
            Assert.That(bonePartial.Result.TransferredAmount, Is.EqualTo(4), "A non-equipment stack still moves whole.");
            Assert.That(container.GetLootAmount(Bone), Is.Zero);
            Assert.That(container.OccupiedSlotCount, Is.EqualTo(5));
        }

        // ---- ground pickups: one piece, one pickup, one record ---------------------------------------------------------------

        [UnityTest]
        public IEnumerator Pickup_RoundTripsTheRecordOfEveryKind_IntoTheInventory()
        {
            for (int index = 0; index < EveryKind.Length; index++)
            {
                var piece = EveryKind[index];
                EquipmentUnitNetworkData record = KindRecord(piece.Kind, piece.Sockets, piece.Sockets, piece.Level);
                NetworkLootPickup pickup = SpawnEquipmentPickup(piece.Id, record, out bool accepted);
                Assert.That(accepted, Is.True, $"{piece.Id} pickup is accepted with its record.");
                Assert.That(pickup.Modifiers, Is.EqualTo(record));
                Assert.That(pickup.TryResolveRaidOriginTransfer(out RaidLootOriginTransfer origins), Is.True);
                Assert.That(origins.Record, Is.EqualTo(record), "The transfer carries the whole record.");
                InteractionResult result = default;
                yield return Execute(() => result = pickup.Interact(new InteractionRequest(_receiver.Id, pickup.Id, _runner.Tick)));

                Assert.That(result.Success, Is.True, piece.Id.Value);
                Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData stored), Is.True);
                Assert.That(stored, Is.EqualTo(record), $"{piece.Id} arrives with its sockets and level.");
            }
        }

        [UnityTest]
        public IEnumerator Pickup_RejectsWhatItCannotCarry_NeverTruncating()
        {
            EquipmentUnitNetworkData chest = KindRecord(GemSocketPieceKind.Chest, 5, 5, 3);
            SpawnEquipmentPickup(Helmet, chest, out bool onHelmet);
            SpawnEquipmentPickup(Bone, chest, out bool onBone);
            SpawnEquipmentPickup(Boots, default, out bool plain, amount: 1);
            SpawnEquipmentPickup(Boots, default, out bool twoPieces, amount: 2);
            yield return null;

            Assert.That(onHelmet, Is.False, "Five sockets and a level do not decode for a helmet.");
            Assert.That(onBone, Is.False, "A record belongs to equipment only.");
            Assert.That(plain, Is.True);
            Assert.That(twoPieces, Is.False, "A pickup holds one equipment piece: two pieces are two pickups.");
        }

        // ---- weapons with 0 to 2 sockets and non-equipment stacks behave as today (S10) -------------------------------------

        [UnityTest]
        public IEnumerator Regression_AWeaponWithTwoSocketsStillTravelsThroughTheContainerAndIsReadAsAWord()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            EquipmentUnitNetworkData twoSockets = KindRecord(GemSocketPieceKind.Weapon, 2, 1, 0);
            LootTransferConfirmation confirmation = default;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(Sword, PlayerOrigin(1), twoSockets, out _), Is.True);
                Assert.That(Deposit(container, Sword, 0).Success, Is.True);
                confirmation = Process(UnitWithdrawal(container, 0, Sword, twoSockets));
            });

            Assert.That(confirmation.Result.Success, Is.True);
            Assert.That(_receiver.TryGetInventorySlotModifiers(0, out WeaponInstanceModifiersNetworkData word), Is.True,
                "A two-socket weapon still answers in one word.");
            Assert.That(twoSockets.TryNarrow(out WeaponInstanceModifiersNetworkData expected, out string error), Is.True, error);
            Assert.That(word, Is.EqualTo(expected));
        }

        [UnityTest]
        public IEnumerator Regression_NonEquipmentStacksKeepTheirAggregateInAContainer()
        {
            NetworkLootContainer container = SpawnContainer(6, new[] { new LootEntry(Bone, 5) });
            Assert.That(container.GetLootAmount(Bone), Is.EqualTo(5));
            Assert.That(container.OccupiedSlotCount, Is.EqualTo(1), "A stack is one entry whatever its amount.");
            yield return Execute(() =>
            {
                var request = new LootTransferRequest(container.Id, _receiver.Id, Bone, 2, _runner.Tick);
                Assert.That(LootTransferTransaction.Execute(container, _receiver, request).Success, Is.True);
            });

            Assert.That(container.GetLootAmount(Bone), Is.EqualTo(3));
            Assert.That(_receiver.TryGetInventorySlot(0, out LootInventorySlot slot), Is.True);
            Assert.That(slot.Quantity, Is.EqualTo(2));
        }

        // ---- corpses: the container carries every unit ---------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Corpse_CarriesEveryRecord_ThirtyBackpackUnitsPlusEightEquipmentSlots()
        {
            NetworkLootContainer corpse = _receiver.GetComponent<NetworkLootContainer>();
            PlayerWeaponEquipmentNetworkController equipment = _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            PlayerRaidLootOriginState origins = _receiver.GetComponent<PlayerRaidLootOriginState>();
            SetField(equipment, "_lootCatalog", _catalog);
            MethodInfo setModifiers = typeof(PlayerWeaponEquipmentNetworkController).GetMethod(
                "SetSlotModifiers", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo setCatalog = typeof(PlayerWeaponEquipmentNetworkController).GetMethod(
                "SetCatalogIndexPlusOne", BindingFlags.Instance | BindingFlags.NonPublic);
            var occupants = new (EquipmentSlot Slot, LootId Id, GemSocketPieceKind Kind, int Sockets, int Level)[]
            {
                (EquipmentSlot.WeaponSetAMainHand, Sword, GemSocketPieceKind.Weapon, 4, 0),
                (EquipmentSlot.WeaponSetBMainHand, Sword, GemSocketPieceKind.Weapon, 0, 0),
                (EquipmentSlot.WeaponSetAOffHand, Shield, GemSocketPieceKind.Shield, 3, 0),
                (EquipmentSlot.WeaponSetBOffHand, Shield, GemSocketPieceKind.Shield, 0, 0),
                (EquipmentSlot.Helmet, Helmet, GemSocketPieceKind.Helmet, 1, 2),
                (EquipmentSlot.Armor, Chest, GemSocketPieceKind.Chest, 5, 3),
                (EquipmentSlot.Gloves, Gloves, GemSocketPieceKind.Gloves, 0, 0),
                (EquipmentSlot.Boots, Boots, GemSocketPieceKind.Boots, 2, 1)
            };
            var expected = new List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            bool converted = false;
            yield return Execute(() =>
            {
                for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                {
                    var piece = EveryKind[index % EveryKind.Length];
                    int sockets = index % (piece.Sockets + 1);
                    // Every third unit stays plain; the others carry sockets and a level where the kind has one.
                    EquipmentUnitNetworkData record = index % 3 == 2
                        ? default
                        : KindRecord(piece.Kind, sockets, (index / 2) % (sockets + 1),
                            piece.Level > 0 ? index % 4 : 0);
                    RaidLootOrigin origin = index % 2 == 0 ? PlayerOrigin(1) : RaidLootOrigin.Dungeon;
                    Assert.That(_receiver.TryReceiveEquipmentUnit(piece.Id, origin, record, out _), Is.True, $"unit {index}");
                    expected.Add((piece.Id, origin, record));
                }

                foreach (var occupant in occupants)
                {
                    Assert.That(_catalog.TryGetIndex(occupant.Id, out int catalogIndex), Is.True);
                    setCatalog.Invoke(equipment, new object[] { occupant.Slot, catalogIndex + 1 });
                    EquipmentUnitNetworkData record = occupant.Sockets == 0 && occupant.Level == 0
                        ? default
                        : KindRecord(occupant.Kind, occupant.Sockets, occupant.Sockets, occupant.Level);
                    setModifiers.Invoke(equipment, new object[] { occupant.Slot, record });
                    Assert.That(origins.TrySetEquipmentOrigin(occupant.Slot, PlayerOrigin(2)), Is.True);
                    expected.Add((occupant.Id, PlayerOrigin(2), record));
                }

                converted = _receiver.GetComponent<PlayerCorpseGenerationController>()
                    .TryConvertInventoryToCorpseLoot(_runner.Tick);
            });

            Assert.That(converted, Is.True, "A corpse carries every unit, socketed or leveled, up to 30 plus 8.");
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "The player keeps nothing.");
            var actual = new List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            for (int index = 0; index < NetworkLootContainer.MaxWeaponUnits; index++)
            {
                Assert.That(corpse.TryGetWeaponUnit(index, out ContainerWeaponUnit unit), Is.True);
                if (unit.IsEmpty) continue;
                Assert.That(corpse.LootCatalog.TryGetByIndex(unit.CatalogIndex, out LootDefinition definition), Is.True);
                actual.Add((definition.LootId, unit.Origin, unit.Record));
            }

            Assert.That(NetworkLootContainer.MaxWeaponUnits, Is.EqualTo(39), "30 backpack units plus the nine equipment slots (US-95: the necklace is the ninth; this fixture fills eight).");
            Assert.That(actual, Has.Count.EqualTo(38), "The fixture carries 30 backpack units and eight equipped ones.");
            Assert.That(actual, Is.EquivalentTo(expected), "Every unit keeps its template, origin and exact record.");
            foreach (var piece in EveryKind)
                Assert.That(corpse.GetLootAmount(piece.Id), Is.GreaterThan(0));
            Assert.That(corpse.OccupiedSlotCount, Is.GreaterThan(0));
        }

        // ---- Host Migration: the units are restored by the state copy, never rebuilt ------------------------------------------

        [UnityTest]
        public IEnumerator ContainerCopyStateFrom_PreservesEveryUnitOfEveryKind_PlainOnesToo()
        {
            NetworkLootContainer source = SpawnContainer(6, Array.Empty<LootEntry>());
            NetworkLootContainer restored = SpawnContainer(6, Array.Empty<LootEntry>());
            var records = new EquipmentUnitNetworkData[EveryKind.Length];
            yield return Execute(() =>
            {
                for (int index = 0; index < EveryKind.Length; index++)
                {
                    var piece = EveryKind[index];
                    // The last piece stays plain: it must come back as the same unit, not as a count.
                    records[index] = index == EveryKind.Length - 1
                        ? default
                        : KindRecord(piece.Kind, piece.Sockets, piece.Sockets, piece.Level);
                    Assert.That(_receiver.TryReceiveEquipmentUnit(piece.Id, PlayerOrigin(1), records[index], out _), Is.True);
                }

                for (int index = 0; index < EveryKind.Length; index++)
                    Assert.That(Deposit(source, EveryKind[index].Id, index).Success, Is.True);
                restored.CopyStateFrom(source);
                restored.GetComponent<ContainerRaidLootOriginState>().CopyStateFrom(
                    source.GetComponent<ContainerRaidLootOriginState>());
            });

            for (int index = 0; index < EveryKind.Length; index++)
            {
                AssertUnit(restored, index, EveryKind[index].Id, PlayerOrigin(1), records[index]);
                Assert.That(restored.GetLootAmount(EveryKind[index].Id), Is.EqualTo(1));
            }

            Assert.That(restored.OccupiedSlotCount, Is.EqualTo(EveryKind.Length));
        }

        [UnityTest]
        public IEnumerator PickupCopyStateFrom_PreservesTheRecordOfEveryKind()
        {
            for (int index = 0; index < EveryKind.Length; index++)
            {
                var piece = EveryKind[index];
                EquipmentUnitNetworkData record = KindRecord(piece.Kind, piece.Sockets, piece.Sockets, piece.Level);
                NetworkLootPickup source = SpawnEquipmentPickup(piece.Id, record, out bool accepted);
                Assert.That(accepted, Is.True);
                NetworkLootPickup restored = SpawnEquipmentPickup(piece.Id, default, out accepted);
                Assert.That(accepted, Is.True);
                Assert.That(restored.Modifiers.IsEmpty, Is.True, "The receiver starts as a plain pickup.");
                yield return Execute(() => restored.CopyStateFrom(source));

                Assert.That(restored.Modifiers, Is.EqualTo(record), $"{piece.Id} keeps its record after the state copy.");
            }
        }

        // ---- the transfer request carries and compares the whole record ----------------------------------------------------------

        [Test]
        public void TransferIdentity_ComparesBothWordsOfTheObservedRecord()
        {
            EquipmentUnitNetworkData levelTwo = KindRecord(GemSocketPieceKind.Chest, 5, 5, 2);
            EquipmentUnitNetworkData levelThree = KindRecord(GemSocketPieceKind.Chest, 5, 5, 3);
            Assert.That(levelTwo.Word0, Is.EqualTo(levelThree.Word0), "The records differ only in word 1.");
            var source = new EntityId(10);
            var destination = new EntityId(11);

            LootTransferRequestIdentity first = LootTransferRequestIdentity.ForSourceUnit(
                7, source, destination, 3, LootTransferQuantityMode.SingleUnit, 4, levelTwo);
            LootTransferRequestIdentity same = LootTransferRequestIdentity.ForSourceUnit(
                7, source, destination, 3, LootTransferQuantityMode.SingleUnit, 4, levelTwo);
            LootTransferRequestIdentity other = LootTransferRequestIdentity.ForSourceUnit(
                7, source, destination, 3, LootTransferQuantityMode.SingleUnit, 4, levelThree);

            Assert.That(first, Is.EqualTo(same));
            Assert.That(first, Is.Not.EqualTo(other), "Replaying a request with a different second word is another payload.");
            Assert.That(first.SourceUnitRecord, Is.EqualTo(levelTwo));
            Assert.That(first.GetHashCode(), Is.Not.EqualTo(other.GetHashCode()));
        }

        [Test]
        public void ClientRequestState_AndDomainRequest_CarryTheFullRecordOfTheAddressedUnit()
        {
            EquipmentUnitNetworkData record = KindRecord(GemSocketPieceKind.Gloves, 2, 2, 1);
            Assert.That(_catalog.TryGetIndex(Gloves, out int catalogIndex), Is.True);
            var state = new LootTransferClientRequestState();

            Assert.That(state.TryCreateUnitCandidate(new EntityId(20), new EntityId(21), catalogIndex, 5, record,
                out LootTransferRequestIdentity identity), Is.True);
            Assert.That(identity.HasSourceUnitAddress, Is.True);
            Assert.That(identity.SourceUnitIndex, Is.EqualTo(5));
            Assert.That(identity.SourceUnitRecord, Is.EqualTo(record));

            LootTransferRequest request = LootTransferRequest.ForSourceUnit(new EntityId(20), new EntityId(21), Gloves, 1, 5, record);
            Assert.That(request.IsValid, Is.True);
            Assert.That(request.SourceUnitRecord, Is.EqualTo(record));
            Assert.That(LootTransferRequest.IsValidSourceUnitAddress(NetworkLootContainer.MaxWeaponUnits - 1), Is.True);
            Assert.That(LootTransferRequest.IsValidSourceUnitAddress(NetworkLootContainer.MaxWeaponUnits), Is.False,
                "The address space is the 39 container units (30 backpack plus nine equipment slots).");
        }

        [UnityTest]
        public IEnumerator TransferRpc_CarriesTheRecordAsTwoWords_AndTheHostRebuildsTheSameIdentity()
        {
            // The RPC sends word 0 and word 1 of the observed record; the receiving side rebuilds the identity from them.
            EquipmentUnitNetworkData record = KindRecord(GemSocketPieceKind.Chest, 5, 5, 3);
            MethodInfo rpc = typeof(PlayerLootTransferNetworkController).GetMethod("RPC_RequestTransfer",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(rpc, Is.Not.Null);
            ParameterInfo[] parameters = rpc.GetParameters();
            int wordParameters = 0;
            foreach (ParameterInfo parameter in parameters)
                if (parameter.Name.StartsWith("sourceUnitWord", StringComparison.Ordinal)) wordParameters++;
            Assert.That(wordParameters, Is.EqualTo(2), "The sourceUnit argument is two ints, never one.");

            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            LootTransferConfirmation confirmation = default;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(Chest, PlayerOrigin(1), record, out _), Is.True);
                Assert.That(Deposit(container, Chest, 0).Success, Is.True);
                // The identity as the host rebuilds it from the two words in flight.
                EquipmentUnitNetworkData rebuilt = EquipmentUnitNetworkData.FromWords(record.Word0, record.Word1);
                confirmation = Process(UnitWithdrawal(container, 0, Chest, rebuilt));
            });

            Assert.That(confirmation.Result.Success, Is.True, confirmation.Result.FailureReason.ToString());
        }

        // ---- helpers -----------------------------------------------------------------------------------------------------------

        private LootTransferResult Deposit(NetworkLootContainer container, LootId lootId, int slot)
        {
            Assert.That(_receiver.ResolveInventorySlotExtraction(container.Id, lootId, LootTransferQuantityMode.FullStack,
                slot, _receiver.Revision, _runner.Tick, out LootTransferRequest request),
                Is.EqualTo(LootTransferFailureReason.None));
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

        private LootTransferRequestIdentity StackWithdrawal(NetworkLootContainer container, LootId lootId,
            LootTransferQuantityMode mode)
        {
            Assert.That(_catalog.TryGetIndex(lootId, out int catalogIndex), Is.True);
            return new LootTransferRequestIdentity(1, container.Id, _receiver.Id, catalogIndex, mode);
        }

        private LootTransferConfirmation Process(LootTransferRequestIdentity identity)
        {
            PlayerLootTransferNetworkController controller = _receiver.GetComponent<PlayerLootTransferNetworkController>();
            SetField(controller, "_lootCatalog", _catalog);
            MethodInfo process = controller.GetType().GetMethod("ProcessAuthoritativeRequest",
                BindingFlags.Instance | BindingFlags.NonPublic);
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

        private EquipmentUnitNetworkData KindRecord(GemSocketPieceKind kind, int sockets, int filled, int level)
        {
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < sockets; index++)
            {
                WeaponGemSocket socket = default;
                if (index < filled)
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
                Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set,
                    out WeaponInstanceModifiers modifiers, out error), Is.True, error);
                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, _catalog,
                    out record, out error), Is.True, error);
            }
            else
                Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, _catalog, out record, out error),
                    Is.True, error);
            return record;
        }

        private NetworkLootPickup SpawnEquipmentPickup(LootId lootId, EquipmentUnitNetworkData record, out bool accepted,
            int amount = 1)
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
                    applied = pickup.TrySetSpawnContentOverride(runner, spawned, new LootEntry(lootId, amount), true, amount,
                        RaidLootOriginTransfer.Dungeon(amount).WithRecord(record));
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
