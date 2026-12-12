#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Loot
{
    /// <summary>
    /// TASK-344 T6a-6 (S9): Host Migration restore of the two-word equipment unit records. Fusion restores a migrated object by
    /// <c>CopyStateFrom</c> before <c>Spawned()</c> (HostMigrationSnapshotRestorer.RestoreDynamicObjects); these tests read the
    /// copy back from a second object, in the pattern of <c>PlayerLootReceiverWeaponModifiersPlayModeTests</c>.
    /// Already covered elsewhere and not repeated here: the world container with six units of every kind
    /// (<c>LootContainerSocketedUnitsPlayModeTests.ContainerCopyStateFrom_PreservesEveryUnitOfEveryKind_PlainOnesToo</c>), the
    /// pickup of every kind (<c>PickupCopyStateFrom_PreservesTheRecordOfEveryKind</c>), the eight slot records alone
    /// (<c>PlayerLootReceiverWeaponModifiersPlayModeTests.EquipmentCopyStateFrom_PreservesTheRecordOfAllEightSlots</c>) and the
    /// receiver with seven units across <c>Spawned()</c> (<c>ReceiverCopyStateFrom_PreservesTheRecordOfEveryKindAcrossSpawnedReplay</c>).
    /// What these tests add: the full 30 backpack units, the nine slots (the Necklace included, US-95) with template and origin as well as the record, and the
    /// 39 units of a corpse container, each with units of every kind, sockets and armor level.
    /// Limits, stated so they are not read as proof: a single-peer runner is never <c>IsResume</c>, so
    /// <c>HostMigrationRestoreUtility.IsRestoreSpawn</c> is false here. The receiver's <c>Spawned()</c> never initializes or repacks
    /// slots, so it is replayed for real. The <c>Spawned()</c> of the equipment controller, the container and the pickup skip their
    /// fresh-spawn initialization only behind that restore guard, which no single-runner test can open: those three replays, and
    /// the real Host plus two Clients migration, are the manual multi-process check (T7).
    /// Each test first asserts that its own comparison FAILS on the object that was not copied yet (negative control: the same
    /// mutation as skipping the copy), then copies and asserts it passes.
    /// </summary>
    public sealed class EquipmentUnitStateCopyPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private static readonly LootId Sword = new("arming_sword");
        private static readonly LootId Ruby = new("GEM_FORTITUDE_FRAGMENT");
        private static readonly LootId Bone = new("RES_WITHERED_BONE");
        private static readonly LootId Shield = new("shield");
        private static readonly LootId Chest = new("heavy_armor_breastplate");
        private static readonly LootId Gloves = new("heavy_armor_gauntlets");
        private static readonly LootId Helmet = new("heavy_armor_helmet");
        private static readonly LootId Boots = new("heavy_armor_leg_plate");
        private static readonly LootId Necklace = new("vitality_necklace");

        private static readonly (LootId Id, GemSocketPieceKind Kind, int Sockets, int Level)[] EveryKind =
        {
            (Sword, GemSocketPieceKind.Weapon, 4, 0), (Shield, GemSocketPieceKind.Shield, 4, 0),
            (Chest, GemSocketPieceKind.Chest, 5, 3), (Gloves, GemSocketPieceKind.Gloves, 2, 1),
            (Helmet, GemSocketPieceKind.Helmet, 1, 2), (Boots, GemSocketPieceKind.Boots, 2, 1),
            (Necklace, GemSocketPieceKind.Necklace, 1, 0)
        };

        // The nine slots, each with sockets and, for armor, a level (the necklace holds one socket and no level).
        private static readonly (EquipmentSlot Slot, LootId Id, GemSocketPieceKind Kind, int Sockets, int Level)[] Occupants =
        {
            (EquipmentSlot.WeaponSetAMainHand, Sword, GemSocketPieceKind.Weapon, 4, 0),
            (EquipmentSlot.WeaponSetBMainHand, Sword, GemSocketPieceKind.Weapon, 3, 0),
            (EquipmentSlot.WeaponSetAOffHand, Shield, GemSocketPieceKind.Shield, 4, 0),
            (EquipmentSlot.WeaponSetBOffHand, Shield, GemSocketPieceKind.Shield, 1, 0),
            (EquipmentSlot.Helmet, Helmet, GemSocketPieceKind.Helmet, 1, 2),
            (EquipmentSlot.Armor, Chest, GemSocketPieceKind.Chest, 5, 3),
            (EquipmentSlot.Gloves, Gloves, GemSocketPieceKind.Gloves, 2, 1),
            (EquipmentSlot.Boots, Boots, GemSocketPieceKind.Boots, 2, 1),
            (EquipmentSlot.Necklace, Necklace, GemSocketPieceKind.Necklace, 1, 0)
        };

        // Nine distinct templates, one per Equipment slot (the Necklace included): the corpse's distinct-template worst case.
        private static readonly LootId Rapier = new("rapier");
        private static readonly LootId LongSword = new("long_sword");
        private static readonly (EquipmentSlot Slot, LootId Id)[] DistinctOccupants =
        {
            (EquipmentSlot.WeaponSetAMainHand, Sword), (EquipmentSlot.WeaponSetBMainHand, Rapier),
            (EquipmentSlot.WeaponSetAOffHand, LongSword), (EquipmentSlot.WeaponSetBOffHand, Shield),
            (EquipmentSlot.Helmet, Helmet), (EquipmentSlot.Armor, Chest), (EquipmentSlot.Gloves, Gloves),
            (EquipmentSlot.Boots, Boots), (EquipmentSlot.Necklace, Necklace)
        };

        private readonly List<LootId> _fillerIds = new();
        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private NetworkObject _prefab;
        private PlayerLootReceiver _receiver;
        private LootDefinitionCatalog _catalog;
        private readonly List<UnityEngine.Object> _ownedAssets = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(EquipmentUnitStateCopyPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-344-t6a6-{Guid.NewGuid():N}",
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
            var definitions = new List<LootDefinition>
            {
                Clone(source, Sword), Clone(source, Ruby), Clone(source, Bone), Clone(source, Shield),
                Clone(source, Chest), Clone(source, Gloves), Clone(source, Helmet), Clone(source, Boots), Clone(source, Necklace),
                Clone(source, Rapier), Clone(source, LongSword)
            };
            // Thirty more distinct non-equipment templates: with the nine equipped pieces they make 39 distinct corpse entries.
            _fillerIds.Clear();
            for (int index = 0; index < source.DefinitionCount && _fillerIds.Count < PlayerLootReceiver.PhysicalSlotCount; index++)
            {
                if (!source.TryGetByIndex(index, out LootDefinition candidate) || candidate == null ||
                    EquipmentInstance.IsEquipment(candidate) || candidate.GemDefinition != null ||
                    candidate.LootId == Ruby || candidate.LootId == Bone) continue;
                definitions.Add(Clone(source, candidate.LootId));
                _fillerIds.Add(candidate.LootId);
            }
            Assert.That(_fillerIds, Has.Count.EqualTo(PlayerLootReceiver.PhysicalSlotCount), "The real catalog offers thirty more distinct templates.");
            SetField(_catalog, "_definitions", definitions);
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

        // ---- the receiver: the full thirty-unit backpack ------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Receiver_AllThirtyBackpackUnits_KeepTemplateOriginAndRecord_ThroughTheCopyAndTwoSpawnedReplays()
        {
            PlayerLootReceiver restored = SpawnReceiver();
            var expected = new List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            yield return Execute(() => FillBackpack(_receiver, expected));

            Assert.That(expected, Has.Count.EqualTo(PlayerLootReceiver.PhysicalSlotCount));
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(PlayerLootReceiver.PhysicalSlotCount));
            AssertCoversEveryKindWithSocketsAndLevels(expected);
            Assert.Throws<AssertionException>(() => AssertBackpack(restored, expected),
                "Control: the comparison must reject the receiver that was not copied.");

            yield return Execute(() =>
            {
                restored.CopyStateFrom(_receiver);
                restored.GetComponent<PlayerRaidLootOriginState>().CopyStateFrom(
                    _receiver.GetComponent<PlayerRaidLootOriginState>());
                // Fusion runs Spawned() after the state copy; replaying it twice also proves it is idempotent.
                ReplaySpawned(restored);
                ReplaySpawned(restored);
            });

            AssertBackpack(restored, expected);
            Assert.That(restored.OccupiedSlotCount, Is.EqualTo(PlayerLootReceiver.PhysicalSlotCount));
        }

        // ---- the nine equipment slots ----------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator EquipmentSlots_AllNine_KeepTemplateOriginAndRecordOfEveryKind_AfterTheCopy()
        {
            PlayerWeaponEquipmentNetworkController source =
                _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            PlayerLootReceiver other = SpawnReceiver();
            PlayerWeaponEquipmentNetworkController restored =
                other.GetComponent<PlayerWeaponEquipmentNetworkController>();
            SetField(source, "_lootCatalog", _catalog);
            SetField(restored, "_lootCatalog", _catalog);
            var expected = new Dictionary<EquipmentSlot, (LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            yield return Execute(() => FillEquipment(_receiver, expected));

            Assert.That(expected, Has.Count.EqualTo(9));
            Assert.That(expected.Values, Has.All.Matches<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>(
                entry => !entry.Record.IsEmpty), "Every slot carries sockets or a level.");
            Assert.Throws<AssertionException>(() => AssertEquipment(restored, expected),
                "Control: the comparison must reject the controller that was not copied.");

            yield return Execute(() =>
            {
                restored.CopyStateFrom(source);
                other.GetComponent<PlayerRaidLootOriginState>().CopyStateFrom(
                    _receiver.GetComponent<PlayerRaidLootOriginState>());
            });

            AssertEquipment(restored, expected);
        }

        // ---- the corpse container: thirty backpack units plus the nine equipment slots -----------------------------------------------

        [UnityTest]
        public IEnumerator CorpseContainer_AllThirtyNineUnits_KeepTemplateOriginAndRecord_AfterTheCopy()
        {
            NetworkLootContainer corpse = _receiver.GetComponent<NetworkLootContainer>();
            PlayerWeaponEquipmentNetworkController equipment = _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            SetField(equipment, "_lootCatalog", _catalog);
            PlayerLootReceiver other = SpawnReceiver();
            NetworkLootContainer restored = other.GetComponent<NetworkLootContainer>();
            var backpack = new List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            var slots = new Dictionary<EquipmentSlot, (LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>();
            bool converted = false;
            yield return Execute(() =>
            {
                FillBackpack(_receiver, backpack);
                FillEquipment(_receiver, slots);
                converted = _receiver.GetComponent<PlayerCorpseGenerationController>()
                    .TryConvertInventoryToCorpseLoot(_runner.Tick);
            });

            Assert.That(converted, Is.True);
            Assert.That(NetworkLootContainer.MaxWeaponUnits, Is.EqualTo(39), "30 backpack units plus the nine equipment slots, the necklace included.");
            var expected = new List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)>(backpack);
            expected.AddRange(slots.Values);
            var source = ReadUnits(corpse);
            Assert.That(source, Is.EquivalentTo(expected), "The corpse holds the 39 units to be migrated.");
            Assert.That(ReadUnits(restored), Is.Empty, "The receiving container starts without units.");
            Assert.That(ReadUnits(restored), Is.Not.EquivalentTo(expected),
                "Control: the comparison must reject the container that was not copied.");

            yield return Execute(() =>
            {
                restored.CopyStateFrom(corpse);
                restored.GetComponent<ContainerRaidLootOriginState>().CopyStateFrom(
                    corpse.GetComponent<ContainerRaidLootOriginState>());
            });

            Assert.That(ReadUnits(restored), Is.EquivalentTo(expected), "Every unit keeps its template, origin and exact record.");
            int[] originalEquippedCounts = new int[EquipmentSlotRules.SlotCount];
            for (int index = 0; index < NetworkLootContainer.MaxWeaponUnits; index++)
            {
                Assert.That(corpse.TryGetWeaponUnit(index, out ContainerWeaponUnit original), Is.True);
                Assert.That(restored.TryGetWeaponUnit(index, out ContainerWeaponUnit copy), Is.True);
                Assert.That(copy.CatalogIndex, Is.EqualTo(original.CatalogIndex), $"Template of unit {index}.");
                Assert.That(copy.Origin, Is.EqualTo(original.Origin), $"Origin of unit {index}.");
                Assert.That(copy.Record, Is.EqualTo(original.Record), $"Record of unit {index}.");
                Assert.That(copy.EquippedSlot, Is.EqualTo(original.EquippedSlot), $"EquippedSlot of unit {index}.");
                if (original.EquippedSlot != EquipmentSlot.None)
                {
                    int slotIdx = Array.IndexOf(EquipmentSlotRules.AllSlots, original.EquippedSlot);
                    Assert.That(slotIdx, Is.GreaterThanOrEqualTo(0));
                    originalEquippedCounts[slotIdx]++;
                }
            }
            Assert.That(originalEquippedCounts, Has.All.EqualTo(1), "Each of the 9 equipped slots is attributed once in the corpse container.");
            foreach (var piece in EveryKind)
                Assert.That(restored.GetLootAmount(piece.Id), Is.EqualTo(corpse.GetLootAmount(piece.Id)), piece.Id.Value);
        }

        // US-95: the corpse holds everything a player carries. Thirty distinct backpack templates plus nine distinct equipped ones
        // are 39 distinct entries: the origin buffer and the replicated loot dictionaries must cover the ninth slot too.
        [UnityTest]
        public IEnumerator CorpseContainer_ThirtyDistinctBackpackTemplatesPlusNineDistinctEquipped_GeneratesTheCorpse()
        {
            NetworkLootContainer corpse = _receiver.GetComponent<NetworkLootContainer>();
            PlayerWeaponEquipmentNetworkController equipment = _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            SetField(equipment, "_lootCatalog", _catalog);
            var backpack = new List<LootEntry>();
            foreach (LootId id in _fillerIds) backpack.Add(new LootEntry(id, 1));
            bool converted = false;
            string error = null;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(backpack, Participant(1), out error), Is.True, error);
                MethodInfo setCatalog = typeof(PlayerWeaponEquipmentNetworkController).GetMethod(
                    "SetCatalogIndexPlusOne", BindingFlags.Instance | BindingFlags.NonPublic);
                PlayerRaidLootOriginState origins = _receiver.GetComponent<PlayerRaidLootOriginState>();
                foreach (var occupant in DistinctOccupants)
                {
                    Assert.That(_catalog.TryGetIndex(occupant.Id, out int catalogIndex), Is.True);
                    setCatalog.Invoke(equipment, new object[] { occupant.Slot, catalogIndex + 1 });
                    Assert.That(origins.TrySetEquipmentOrigin(occupant.Slot, PlayerOrigin(1)), Is.True);
                }

                converted = _receiver.GetComponent<PlayerCorpseGenerationController>().TryConvertInventoryToCorpseLoot(_runner.Tick);
            });

            Assert.That(converted, Is.True, "The corpse of 30 distinct backpack templates plus 9 distinct equipped ones is generated.");
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "The player keeps nothing.");
            Assert.That(equipment.HasAnyEquipment, Is.False);
            Assert.That(corpse.TryGetLootContent(out IReadOnlyList<LootEntry> content), Is.True);
            Assert.That(content, Has.Count.EqualTo(PlayerLootReceiver.PhysicalSlotCount + EquipmentSlotRules.SlotCount));
            Assert.That(content.Select(entry => entry.LootId).Distinct().Count(), Is.EqualTo(39), "Every template is one corpse entry.");
            Assert.That(ReadUnits(corpse), Has.Count.EqualTo(EquipmentSlotRules.SlotCount), "The nine equipped units travel as units.");
        }

        // ---- fixtures -----------------------------------------------------------------------------------------------------------

        // Thirty units: every kind in turn, sockets 0..max, a level where the kind has one, every fifth one plain (the zero
        // record), three origins.
        private void FillBackpack(PlayerLootReceiver receiver,
            List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> expected)
        {
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
            {
                var piece = EveryKind[index % EveryKind.Length];
                int sockets = index % (piece.Sockets + 1);
                EquipmentUnitNetworkData record = index % 5 == 4
                    ? default
                    : KindRecord(piece.Kind, sockets, (index / 2) % (sockets + 1), piece.Level > 0 ? index % 4 : 0);
                RaidLootOrigin origin = index % 3 == 0 ? PlayerOrigin(1) : index % 3 == 1 ? PlayerOrigin(2) : RaidLootOrigin.Dungeon;
                Assert.That(receiver.TryReceiveEquipmentUnit(piece.Id, origin, record, out _), Is.True, $"unit {index}");
                expected.Add((piece.Id, origin, record));
            }
        }

        private void FillEquipment(PlayerLootReceiver receiver,
            Dictionary<EquipmentSlot, (LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> expected)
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
                EquipmentUnitNetworkData record = KindRecord(occupant.Kind, occupant.Sockets, occupant.Sockets, occupant.Level);
                setModifiers.Invoke(equipment, new object[] { occupant.Slot, record });
                RaidLootOrigin origin = number++ % 2 == 0 ? PlayerOrigin(2) : PlayerOrigin(1);
                Assert.That(origins.TrySetEquipmentOrigin(occupant.Slot, origin), Is.True);
                expected[occupant.Slot] = (occupant.Id, origin, record);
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
            }
        }

        private static void AssertEquipment(PlayerWeaponEquipmentNetworkController controller,
            Dictionary<EquipmentSlot, (LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> expected)
        {
            foreach (var pair in expected)
            {
                Assert.That(controller.TryGetSlotDefinition(pair.Key, out LootDefinition definition), Is.True,
                    $"{pair.Key} is occupied.");
                Assert.That(definition.LootId, Is.EqualTo(pair.Value.Id), $"Template of {pair.Key}.");
                Assert.That(controller.TryGetSlotRaidOrigin(pair.Key, out RaidLootOrigin origin), Is.True);
                Assert.That(origin, Is.EqualTo(pair.Value.Origin), $"Origin of {pair.Key}.");
                Assert.That(controller.TryGetSlotRecord(pair.Key, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(pair.Value.Record), $"Record of {pair.Key}.");
            }
        }

        private static void AssertCoversEveryKindWithSocketsAndLevels(
            List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> units)
        {
            var distinct = new HashSet<EquipmentUnitNetworkData>();
            foreach (var piece in EveryKind)
            {
                bool carriesARecord = false;
                foreach (var unit in units)
                    if (unit.Id == piece.Id && !unit.Record.IsEmpty)
                    {
                        carriesARecord = true;
                        distinct.Add(unit.Record);
                    }
                Assert.That(carriesARecord, Is.True, $"{piece.Id} has at least one socketed or leveled unit.");
            }
            Assert.That(distinct.Count, Is.GreaterThan(10), "The units must differ from one another.");
        }

        private static List<(LootId Id, RaidLootOrigin Origin, EquipmentUnitNetworkData Record)> ReadUnits(
            NetworkLootContainer container)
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
            Assert.That(GemSocketSet.TryCreate(kind, list, out GemSocketSet set, out string error), Is.True, error);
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
