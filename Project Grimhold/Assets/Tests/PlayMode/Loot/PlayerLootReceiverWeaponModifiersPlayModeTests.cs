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
    /// TASK-283 T7b: PlayerLootReceiver replicates one packed modifier word per physical slot,
    /// kept in lockstep with the slot, and carries it through RaidLootOriginTransfer.
    /// TASK-344 T6a-2 (S7, S8, S10, S13): the slot now holds the two-word unit record of every equipment kind, each piece
    /// (plain ones included) is its own unit, and a record the one-word carriers cannot hold is rejected, never truncated.
    /// </summary>
    public sealed class PlayerLootReceiverWeaponModifiersPlayModeTests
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
        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private NetworkObject _prefab;
        private PlayerLootReceiver _receiver;
        private LootDefinitionCatalog _catalog;
        private WeaponInstanceModifiers _socketed;
        private WeaponInstanceModifiers _scaled;
        private WeaponInstanceModifiersNetworkData _socketedData;
        private WeaponInstanceModifiersNetworkData _scaledData;
        private EquipmentUnitNetworkData _socketedRecord;
        private EquipmentUnitNetworkData _scaledRecord;
        private readonly List<UnityEngine.Object> _ownedAssets = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(PlayerLootReceiverWeaponModifiersPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-283-modifiers-{Guid.NewGuid():N}",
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

            Assert.That(WeaponGemSocket.TryCreateOccupied(Ruby, out WeaponGemSocket rubySocket, out error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, 2,
                rubySocket, default, out _socketed, out error), Is.True, error);
            Assert.That(WeaponScalingModifier.TryCreate(CharacterAttribute.Strength, WeaponScalingGrade.E,
                out WeaponScalingModifier primary, out error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, CharacterAttribute.Strength,
                out _scaled, out error), Is.True, error);
            Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(_socketed, CharacterAttribute.Strength, _catalog,
                out _socketedData, out error), Is.True, error);
            Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(_scaled, CharacterAttribute.Strength, _catalog,
                out _scaledData, out error), Is.True, error);
            Assert.That(_socketedData.IsEmpty, Is.False);
            Assert.That(_scaledData.IsEmpty, Is.False);
            Assert.That(_socketedData.TryWiden(out _socketedRecord, out error), Is.True, error);
            Assert.That(_scaledData.TryWiden(out _scaledRecord, out error), Is.True, error);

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

        [UnityTest]
        public IEnumerator RaidLoadout_WritesEachWeaponUnitModifiersAndNoneForStacks()
        {
            yield return Execute(() => Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 3),
                Participant(1), out string error), Is.True, error));

            AssertModifiers(_receiver, 0, _socketedData);
            AssertModifiers(_receiver, 1, _scaledData);
            Assert.That(_receiver.TryGetInventorySlot(2, out LootInventorySlot bone), Is.True);
            Assert.That(bone.Quantity, Is.EqualTo(3));
            AssertModifiers(_receiver, 2, default);
            for (int index = 3; index < 30; index++)
                AssertModifiers(_receiver, index, default);
        }

        [UnityTest]
        public IEnumerator AddressedWeaponResolution_CarriesTheSelectedSlotModifiers()
        {
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Assert.That(_receiver.ResolveInventorySlotExtraction(new EntityId(int.MaxValue), Sword,
                    LootTransferQuantityMode.FullStack, 1, _receiver.Revision, _runner.Tick,
                    out LootTransferRequest request), Is.EqualTo(LootTransferFailureReason.None));
                Assert.That(_receiver.TryResolveRaidLootOriginTransfer(request, out RaidLootOriginTransfer transfer), Is.True);
                Assert.That(transfer.Modifiers, Is.EqualTo(_scaledData));
            });
        }

        [UnityTest]
        public IEnumerator AddressedWeaponTransfer_MovesModifiersToTheDestinationAndClearsTheSource()
        {
            PlayerLootReceiver destination = SpawnReceiver();
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Assert.That(_receiver.ResolveInventorySlotExtraction(destination.Id, Sword,
                    LootTransferQuantityMode.FullStack, 0, _receiver.Revision, _runner.Tick,
                    out LootTransferRequest request), Is.EqualTo(LootTransferFailureReason.None));
                Assert.That(LootTransferTransaction.Execute(_receiver, destination, request).Success, Is.True);
            });

            Assert.That(_receiver.TryGetInventorySlot(0, out LootInventorySlot emptied), Is.True);
            Assert.That(emptied.IsEmpty, Is.True);
            AssertModifiers(_receiver, 0, default);
            AssertModifiers(_receiver, 1, _scaledData);
            AssertModifiers(destination, 0, _socketedData);
        }

        [UnityTest]
        public IEnumerator UnaddressedWeaponExtraction_RemovesTheResolvedUnitOnly()
        {
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                var request = new LootTransferRequest(_receiver.Id, new EntityId(int.MaxValue), Sword, 1, _runner.Tick);
                Assert.That(_receiver.TryResolveRaidLootOriginTransfer(request, out RaidLootOriginTransfer transfer), Is.True);
                Assert.That(transfer.Modifiers, Is.EqualTo(_socketedData));
                _receiver.CommitRaidLootExtraction(request, transfer);
            });

            Assert.That(_receiver.TryGetInventorySlot(0, out LootInventorySlot first), Is.True);
            Assert.That(first.IsEmpty, Is.True);
            AssertModifiers(_receiver, 0, default);
            AssertModifiers(_receiver, 1, _scaledData);
        }

        [UnityTest]
        public IEnumerator Reception_RejectsModifiersOnStackableLootWithoutMutation()
        {
            yield return Execute(() =>
            {
                Assert.That(RaidLootOriginTransfer.TryCreate(RaidLootOrigin.Dungeon, 2, out RaidLootOriginTransfer plain), Is.True);
                RaidLootOriginTransfer tagged = plain.WithModifiers(_socketedData);
                var request = new LootTransferRequest(new EntityId(int.MaxValue), _receiver.Id, Bone, 2, _runner.Tick);
                int revision = _receiver.Revision;
                Assert.That(_receiver.ValidateRaidLootOriginReceive(request, tagged),
                    Is.EqualTo(LootTransferFailureReason.InvalidLoot));
                Assert.That(_receiver.Revision, Is.EqualTo(revision));
                Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
            });
        }

        [UnityTest]
        public IEnumerator BehaviourCopyStateFrom_PreservesModifiersAcrossSpawnedReplay()
        {
            PlayerLootReceiver restored = SpawnReceiver();
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 2),
                    Participant(1), out string error), Is.True, error);
                restored.CopyStateFrom(_receiver);
                restored.GetComponent<PlayerRaidLootOriginState>().CopyStateFrom(
                    _receiver.GetComponent<PlayerRaidLootOriginState>());
                Assert.That(_runner.GetComponent<EntityRegistry>().TryUnregisterLootReceiver(restored.Id, restored), Is.True);
                restored.Spawned();
            });

            AssertModifiers(restored, 0, _socketedData);
            AssertModifiers(restored, 1, _scaledData);
            AssertModifiers(restored, 2, default);
        }

        [UnityTest]
        public IEnumerator Deposit_StoresEachWeaponUnitWithItsModifiersAndOrigin()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Deposit(container, 1);
                Deposit(container, 0);
            });

            Assert.That(container.GetLootAmount(Sword), Is.EqualTo(2));
            AssertUnit(container, 0, Sword, PlayerOrigin(1), _scaledData);
            AssertUnit(container, 1, Sword, PlayerOrigin(1), _socketedData);
            AssertModifiers(_receiver, 0, default);
            AssertModifiers(_receiver, 1, default);
        }

        [UnityTest]
        public IEnumerator Withdrawal_ReturnsTheResolvedUnitWithItsModifiers()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Deposit(container, 0);
                var request = new LootTransferRequest(container.Id, _receiver.Id, Sword, 1, _runner.Tick);
                Assert.That(LootTransferTransaction.Execute(container, _receiver, request).Success, Is.True);
            });

            Assert.That(container.GetLootAmount(Sword), Is.Zero);
            Assert.That(container.TryGetWeaponUnit(0, out ContainerWeaponUnit unit), Is.True);
            Assert.That(unit.IsEmpty, Is.True);
            AssertModifiers(_receiver, 0, _socketedData);
            AssertModifiers(_receiver, 1, _scaledData);
        }

        // TASK-344 T6a-3 (S13): equipment never moves as a quantity. The T6a-2 contract (several units only move together as
        // plain units, so two swords answered InsufficientAmount) became InvalidAmount: each unit leaves alone.
        [UnityTest]
        public IEnumerator MultiUnitWithdrawal_RejectsAnyQuantityOfEquipmentWithoutMutation()
        {
            NetworkLootContainer container = SpawnContainer(6, new[] { new LootEntry(Sword, 1) });
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Deposit(container, 0);
                int revision = container.LootChangeSequence;
                var request = new LootTransferRequest(container.Id, _receiver.Id, Sword, 2, _runner.Tick);
                Assert.That(container.ValidateExtraction(request), Is.EqualTo(LootTransferFailureReason.InvalidAmount),
                    "Equipment never moves as a quantity: two swords are two requests.");
                Assert.That(container.LootChangeSequence, Is.EqualTo(revision));
                Assert.That(container.GetLootAmount(Sword), Is.EqualTo(2));
            });
        }

        [UnityTest]
        public IEnumerator WorldContainer_CountsEveryWeaponUnitAsOneEntry()
        {
            NetworkLootContainer container = SpawnContainer(2, new[] { new LootEntry(Sword, 2) });
            yield return Execute(() =>
            {
                AssertUnit(container, 0, Sword, RaidLootOrigin.Dungeon, default);
                AssertUnit(container, 1, Sword, RaidLootOrigin.Dungeon, default);
                var request = new LootTransferRequest(_receiver.Id, container.Id, Bone, 1, _runner.Tick);
                Assert.That(container.ValidateReceive(request), Is.EqualTo(LootTransferFailureReason.InventoryFull),
                    "Two sword units already fill a two-entry container.");
            });
        }

        [UnityTest]
        public IEnumerator AddressedUnitWithdrawal_TakesExactlyTheSelectedUnit()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            LootTransferConfirmation confirmation = default;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Deposit(container, 0);
                Deposit(container, 1);
                AssertUnit(container, 0, Sword, PlayerOrigin(1), _socketedData);
                AssertUnit(container, 1, Sword, PlayerOrigin(1), _scaledData);
                confirmation = Process(UnitWithdrawal(container, 1, _scaledData));
            });

            Assert.That(confirmation.Result.Success, Is.True, confirmation.Result.FailureReason.ToString());
            Assert.That(confirmation.Result.TransferredAmount, Is.EqualTo(1));
            AssertUnit(container, 0, Sword, PlayerOrigin(1), _socketedData);
            Assert.That(container.TryGetWeaponUnit(1, out ContainerWeaponUnit taken), Is.True);
            Assert.That(taken.IsEmpty, Is.True, "Only the addressed unit leaves the container.");
            AssertModifiers(_receiver, 0, _scaledData);
        }

        [UnityTest]
        public IEnumerator AddressedUnitWithdrawal_StaleModifiersRejectWithoutMutation()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            LootTransferConfirmation confirmation = default;
            int revision = 0;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Deposit(container, 0);
                revision = container.LootChangeSequence;
                confirmation = Process(UnitWithdrawal(container, 0, _scaledData));
            });

            Assert.That(confirmation.Result.Success, Is.False);
            Assert.That(confirmation.Result.FailureReason, Is.EqualTo(LootTransferFailureReason.ContainerUnavailable));
            Assert.That(container.LootChangeSequence, Is.EqualTo(revision));
            AssertUnit(container, 0, Sword, PlayerOrigin(1), _socketedData);
            AssertModifiers(_receiver, 1, _scaledData);
        }

        [UnityTest]
        public IEnumerator UnitAddress_OnADepositIsRejectedWithoutMutation()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            LootTransferConfirmation confirmation = default;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Assert.That(_catalog.TryGetIndex(Sword, out int swordIndex), Is.True);
                confirmation = Process(LootTransferRequestIdentity.ForSourceUnit(1, _receiver.Id, container.Id, swordIndex,
                    LootTransferQuantityMode.SingleUnit, 0, _socketedData));
            });

            Assert.That(confirmation.Result.Success, Is.False);
            Assert.That(confirmation.Result.FailureReason, Is.EqualTo(LootTransferFailureReason.MissingAuthority));
            Assert.That(container.GetLootAmount(Sword), Is.Zero);
            AssertModifiers(_receiver, 0, _socketedData);
        }

        private LootTransferRequestIdentity UnitWithdrawal(NetworkLootContainer container, int unitIndex,
            WeaponInstanceModifiersNetworkData expected)
        {
            Assert.That(_catalog.TryGetIndex(Sword, out int swordIndex), Is.True);
            return LootTransferRequestIdentity.ForSourceUnit(1, container.Id, _receiver.Id, swordIndex,
                LootTransferQuantityMode.SingleUnit, unitIndex, expected);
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

        [UnityTest]
        public IEnumerator Pickup_CarriesWeaponModifiersIntoTheInventory()
        {
            NetworkLootPickup pickup = SpawnWeaponPickup(Sword, _socketedData, out bool accepted);
            Assert.That(accepted, Is.True);
            // TASK-344 T6a-3: the pickup holds the two-word record (a two-socket weapon widens losslessly from its word).
            Assert.That(pickup.Modifiers, Is.EqualTo(_socketedRecord));
            Assert.That(pickup.TryResolveRaidOriginTransfer(out RaidLootOriginTransfer origins), Is.True);
            Assert.That(origins.Record, Is.EqualTo(_socketedRecord));
            InteractionResult result = default;
            yield return Execute(() => result = pickup.Interact(new InteractionRequest(_receiver.Id, pickup.Id, _runner.Tick)));

            Assert.That(result.Success, Is.True);
            AssertModifiers(_receiver, 0, _socketedData);
        }

        [UnityTest]
        public IEnumerator Pickup_RejectsModifiersOnStackableLoot()
        {
            SpawnWeaponPickup(Bone, _socketedData, out bool accepted);
            Assert.That(accepted, Is.False, "Modifiers belong to one weapon unit only.");
            yield return null;
        }

        [UnityTest]
        public IEnumerator Drop_SpawnsAPickupThatKeepsTheDroppedUnitModifiers()
        {
            PlayerLootDropNetworkController drop = _receiver.GetComponent<PlayerLootDropNetworkController>();
            var dropCatalog = (LootDefinitionCatalog)typeof(PlayerLootDropNetworkController)
                .GetField("_lootCatalog", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(drop);
            // The drop controller and the pickup prefab use the production catalog, so the receiver does too.
            SetField(_receiver, "_lootCatalog", dropCatalog);
            Assert.That(dropCatalog.TryGetIndex(Sword, out int swordIndex), Is.True);
            Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(_socketed, CharacterAttribute.Strength, dropCatalog,
                out WeaponInstanceModifiersNetworkData productionSocketed, out string encodeError), Is.True, encodeError);
            Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(_scaled, CharacterAttribute.Strength, dropCatalog,
                out WeaponInstanceModifiersNetworkData productionScaled, out encodeError), Is.True, encodeError);
            object confirmation = null;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Physics2D.SyncTransforms();
                MethodInfo process = typeof(PlayerLootDropNetworkController).GetMethod("ProcessAuthoritativeRequest",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                confirmation = process.Invoke(drop, new object[]
                {
                    new LootDropRequestIdentity(1, swordIndex, LootTransferQuantityMode.FullStack, 0, _receiver.Revision)
                });
            });

            var result = (LootDropResult)confirmation.GetType().GetProperty("Result").GetValue(confirmation);
            Assert.That(result.Success, Is.True, result.FailureReason.ToString());
            AssertModifiers(_receiver, 0, default);
            AssertModifiers(_receiver, 1, productionScaled);
            NetworkLootPickup dropped = null;
            foreach (NetworkLootPickup candidate in UnityEngine.Object.FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None))
                if (candidate.IsAvailable && candidate.LootDefinition != null && candidate.LootDefinition.LootId == Sword)
                    dropped = candidate;
            Assert.That(dropped, Is.Not.Null, "The drop published a sword pickup.");
            Assert.That(productionSocketed.TryWiden(out EquipmentUnitNetworkData productionRecord, out encodeError), Is.True, encodeError);
            Assert.That(dropped.Modifiers, Is.EqualTo(productionRecord), "The dropped pickup keeps the unit's record.");
        }

        private NetworkLootPickup SpawnWeaponPickup(LootId lootId, WeaponInstanceModifiersNetworkData modifiers,
            out bool accepted)
        {
            const string pickupGuid = "5d26f13a358d7894b9419465e4ba1869";
            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(pickupGuid));
            Assert.That(id.IsValid, Is.True);
            NetworkObject prefab = _runner.Config.PrefabTable.Load(id, true);
            bool applied = false;
            NetworkObject instance = _runner.Spawn(prefab, new Vector3(2f, 0f, 0f), Quaternion.identity,
                onBeforeSpawned: (runner, spawned) =>
                {
                    var pickup = spawned.GetComponent<NetworkLootPickup>();
                    SetField(pickup, "_lootCatalog", _catalog);
                    applied = pickup.TrySetSpawnContentOverride(runner, spawned, new LootEntry(lootId, 1), true, 1,
                        RaidLootOriginTransfer.Dungeon(1).WithModifiers(modifiers));
                });
            accepted = applied;
            return instance.GetComponent<NetworkLootPickup>();
        }

        private NetworkLootContainer SpawnContainer(int slotCapacity, IReadOnlyList<LootEntry> content)
        {
            const string containerGuid = "2c19a78647c64b84a765ff0280706b7d";
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(containerGuid));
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

        private void Deposit(NetworkLootContainer container, int slot)
        {
            Assert.That(_receiver.ResolveInventorySlotExtraction(container.Id, Sword, LootTransferQuantityMode.FullStack,
                slot, _receiver.Revision, _runner.Tick, out LootTransferRequest request),
                Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(LootTransferTransaction.Execute(_receiver, container, request).Success, Is.True);
        }

        private static void AssertUnit(NetworkLootContainer container, int index, LootId lootId,
            RaidLootOrigin origin, WeaponInstanceModifiersNetworkData modifiers)
        {
            Assert.That(container.TryGetWeaponUnit(index, out ContainerWeaponUnit unit), Is.True);
            Assert.That(unit.IsEmpty, Is.False, $"Weapon unit {index} is empty.");
            Assert.That(container.LootCatalog.TryGetByIndex(unit.CatalogIndex, out LootDefinition definition), Is.True);
            Assert.That(definition.LootId, Is.EqualTo(lootId));
            Assert.That(unit.Origin, Is.EqualTo(origin));
            Assert.That(unit.Modifiers, Is.EqualTo(modifiers), $"Modifiers of weapon unit {index}.");
        }

        private static RaidLootOrigin PlayerOrigin(int value)
        {
            Assert.That(RaidLootOrigin.TryCreatePlayer(Participant(value), out RaidLootOrigin origin), Is.True);
            return origin;
        }

        private IReadOnlyList<LootEntry> LoadoutOf(WeaponInstanceModifiers first, WeaponInstanceModifiers second, int bones)
        {
            var entries = new List<LootEntry>
            {
                new(Sword, 1, first, isEquipmentUnit: true),
                new(Sword, 1, second, isEquipmentUnit: true)
            };
            if (bones > 0)
                entries.Add(new LootEntry(Bone, bones));
            return entries;
        }

        private static void AssertModifiers(PlayerLootReceiver receiver, int slot, WeaponInstanceModifiersNetworkData expected)
        {
            Assert.That(receiver.TryGetInventorySlotModifiers(slot, out WeaponInstanceModifiersNetworkData actual), Is.True);
            Assert.That(actual, Is.EqualTo(expected), $"Modifiers of slot {slot}.");
        }

        [UnityTest]
        public IEnumerator Corpse_KeepsEachModifiedWeaponUnitAndLeavesPlainUnitsPlain()
        {
            NetworkLootContainer corpse = _receiver.GetComponent<NetworkLootContainer>();
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, default, 3),
                    Participant(1), out string error), Is.True, error);
                Assert.That(_receiver.GetComponent<PlayerCorpseGenerationController>()
                    .TryConvertInventoryToCorpseLoot(_runner.Tick), Is.True);
            });

            Assert.That(corpse.GetLootAmount(Sword), Is.EqualTo(2));
            var modifiers = new List<WeaponInstanceModifiersNetworkData>();
            for (int index = 0; index < NetworkLootContainer.MaxWeaponUnits; index++)
            {
                Assert.That(corpse.TryGetWeaponUnit(index, out ContainerWeaponUnit unit), Is.True);
                if (unit.IsEmpty) continue;
                Assert.That(unit.Origin, Is.EqualTo(PlayerOrigin(1)));
                modifiers.Add(unit.Modifiers);
            }
            Assert.That(modifiers, Is.EquivalentTo(new[] { _socketedData, default(WeaponInstanceModifiersNetworkData) }));
            AssertModifiers(_receiver, 0, default);
            AssertModifiers(_receiver, 1, default);
        }

        [UnityTest]
        public IEnumerator Corpse_ExactContentRejectsDifferentModifiers()
        {
            NetworkLootContainer corpse = _receiver.GetComponent<NetworkLootContainer>();
            PlayerWeaponEquipmentNetworkController equipment = _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Assert.That(PlayerExpeditionLootSnapshot.TryCapture(_receiver, equipment,
                    out PlayerExpeditionLootSnapshot snapshot, out error), Is.True, error);
                Assert.That(snapshot.ModifiedWeaponUnits, Has.Count.EqualTo(2));
                Assert.That(corpse.TryLoadExactContent(snapshot.Combined, snapshot.CombinedOrigins,
                    snapshot.ModifiedWeaponUnits, out error), Is.True, error);
                Assert.That(corpse.HasExactContent(snapshot.Combined, snapshot.CombinedOrigins,
                    snapshot.ModifiedWeaponUnits), Is.True);

                var swapped = new List<ExpeditionWeaponUnit>
                {
                    new(Sword, PlayerOrigin(1), _socketedData),
                    new(Sword, PlayerOrigin(1), _socketedData)
                };
                Assert.That(corpse.HasExactContent(snapshot.Combined, snapshot.CombinedOrigins, swapped), Is.False);
                Assert.That(corpse.HasExactContent(snapshot.Combined, snapshot.CombinedOrigins), Is.False,
                    "Plain expectations never match modified units.");
                Assert.That(corpse.TryClearExactContent(snapshot.Combined, snapshot.CombinedOrigins, swapped, out _),
                    Is.False);
                Assert.That(corpse.GetLootAmount(Sword), Is.EqualTo(2));
                Assert.That(corpse.TryClearExactContent(snapshot.Combined, snapshot.CombinedOrigins,
                    snapshot.ModifiedWeaponUnits, out error), Is.True, error);
                Assert.That(corpse.GetLootAmount(Sword), Is.Zero);
            });
        }

        [UnityTest]
        public IEnumerator ContainerCopyStateFrom_PreservesWeaponUnitsWithTheirModifiers()
        {
            NetworkLootContainer source = SpawnContainer(6, Array.Empty<LootEntry>());
            NetworkLootContainer restored = SpawnContainer(6, Array.Empty<LootEntry>());
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(LoadoutOf(_socketed, _scaled, 0),
                    Participant(1), out string error), Is.True, error);
                Deposit(source, 0);
                Deposit(source, 1);
                restored.CopyStateFrom(source);
                restored.GetComponent<ContainerRaidLootOriginState>().CopyStateFrom(
                    source.GetComponent<ContainerRaidLootOriginState>());
            });

            Assert.That(restored.GetLootAmount(Sword), Is.EqualTo(2));
            AssertUnit(restored, 0, Sword, PlayerOrigin(1), _socketedData);
            AssertUnit(restored, 1, Sword, PlayerOrigin(1), _scaledData);
        }

        [UnityTest]
        public IEnumerator PickupCopyStateFrom_PreservesTheUnitModifiers()
        {
            NetworkLootPickup source = SpawnWeaponPickup(Sword, _socketedData, out bool accepted);
            Assert.That(accepted, Is.True);
            NetworkLootPickup restored = SpawnWeaponPickup(Sword, default, out accepted);
            Assert.That(accepted, Is.True);
            yield return Execute(() => restored.CopyStateFrom(source));

            Assert.That(restored.Modifiers, Is.EqualTo(_socketedRecord), "The state copy restores the two-word record.");
        }

        // Deliberate change (T6a-2): the eight slots are records and SetSlotModifiers takes one.
        [UnityTest]
        public IEnumerator EquipmentCopyStateFrom_PreservesTheRecordOfAllEightSlots()
        {
            PlayerWeaponEquipmentNetworkController source =
                _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            PlayerLootReceiver other = SpawnReceiver();
            PlayerWeaponEquipmentNetworkController restored =
                other.GetComponent<PlayerWeaponEquipmentNetworkController>();
            MethodInfo setModifiers = typeof(PlayerWeaponEquipmentNetworkController).GetMethod(
                "SetSlotModifiers", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(setModifiers, Is.Not.Null);
            MethodInfo setCatalog = typeof(PlayerWeaponEquipmentNetworkController).GetMethod(
                "SetCatalogIndexPlusOne", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(setCatalog, Is.Not.Null);
            SetField(source, "_lootCatalog", _catalog);
            SetField(restored, "_lootCatalog", _catalog);
            var occupants = new (EquipmentSlot Slot, LootId Id)[]
            {
                (EquipmentSlot.WeaponSetAMainHand, Sword), (EquipmentSlot.WeaponSetBMainHand, Sword),
                (EquipmentSlot.WeaponSetAOffHand, Sword), (EquipmentSlot.WeaponSetBOffHand, Shield),
                (EquipmentSlot.Helmet, Helmet), (EquipmentSlot.Armor, Chest),
                (EquipmentSlot.Gloves, Gloves), (EquipmentSlot.Boots, Boots)
            };
            EquipmentUnitNetworkData helmet = KindRecord(GemSocketPieceKind.Helmet, 1, 1, 2);
            EquipmentUnitNetworkData chest = KindRecord(GemSocketPieceKind.Chest, 5, 5, 3);
            EquipmentUnitNetworkData gloves = KindRecord(GemSocketPieceKind.Gloves, 2, 1, 1);
            EquipmentUnitNetworkData boots = KindRecord(GemSocketPieceKind.Boots, 2, 2, 0);
            EquipmentUnitNetworkData offHand = KindRecord(GemSocketPieceKind.Shield, 4, 3, 0);
            EquipmentUnitNetworkData fourSockets = KindRecord(GemSocketPieceKind.Weapon, 4, 2, 0);
            yield return Execute(() =>
            {
                // The catalog index first: SetCatalogIndexPlusOne clears the slot record, which is written right after.
                foreach (var occupant in occupants)
                {
                    Assert.That(_catalog.TryGetIndex(occupant.Id, out int occupantIndex), Is.True);
                    setCatalog.Invoke(source, new object[] { occupant.Slot, occupantIndex + 1 });
                }
                setModifiers.Invoke(source, new object[] { EquipmentSlot.WeaponSetAMainHand, _socketedRecord });
                setModifiers.Invoke(source, new object[] { EquipmentSlot.WeaponSetBOffHand, offHand });
                setModifiers.Invoke(source, new object[] { EquipmentSlot.WeaponSetAOffHand, _scaledRecord });
                setModifiers.Invoke(source, new object[] { EquipmentSlot.WeaponSetBMainHand, fourSockets });
                setModifiers.Invoke(source, new object[] { EquipmentSlot.Helmet, helmet });
                setModifiers.Invoke(source, new object[] { EquipmentSlot.Armor, chest });
                setModifiers.Invoke(source, new object[] { EquipmentSlot.Gloves, gloves });
                setModifiers.Invoke(source, new object[] { EquipmentSlot.Boots, boots });
                restored.CopyStateFrom(source);
            });

            var expected = new Dictionary<EquipmentSlot, EquipmentUnitNetworkData>
            {
                { EquipmentSlot.WeaponSetAMainHand, _socketedRecord }, { EquipmentSlot.WeaponSetBOffHand, offHand },
                { EquipmentSlot.WeaponSetAOffHand, _scaledRecord }, { EquipmentSlot.WeaponSetBMainHand, fourSockets },
                { EquipmentSlot.Helmet, helmet }, { EquipmentSlot.Armor, chest },
                { EquipmentSlot.Gloves, gloves }, { EquipmentSlot.Boots, boots }
            };
            foreach (KeyValuePair<EquipmentSlot, EquipmentUnitNetworkData> pair in expected)
            {
                Assert.That(restored.TryGetSlotRecord(pair.Key, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(pair.Value), $"Record of {pair.Key} after the state copy.");
            }

            // The one-word view keeps answering for weapons that fit it and refuses every record it cannot hold.
            Assert.That(restored.TryGetSlotModifiers(EquipmentSlot.WeaponSetAMainHand, out var mainHand), Is.True);
            Assert.That(mainHand, Is.EqualTo(_socketedData));
            Assert.That(restored.TryGetSlotModifiers(EquipmentSlot.WeaponSetAOffHand, out var offHandWord), Is.True);
            Assert.That(offHandWord, Is.EqualTo(_scaledData));
            Assert.That(restored.TryGetSlotModifiers(EquipmentSlot.WeaponSetBMainHand, out var wide), Is.False);
            Assert.That(wide.IsEmpty, Is.True);
        }

        [UnityTest]
        public IEnumerator EquipmentCopyStateFrom_LeavesEmptySlotsPlain()
        {
            PlayerWeaponEquipmentNetworkController source =
                _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            PlayerLootReceiver other = SpawnReceiver();
            PlayerWeaponEquipmentNetworkController restored =
                other.GetComponent<PlayerWeaponEquipmentNetworkController>();
            yield return Execute(() => restored.CopyStateFrom(source));

            foreach (EquipmentSlot slot in PlayerWeaponEquipmentNetworkController.AllSlots)
            {
                Assert.That(restored.TryGetSlotRecord(slot, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record.IsEmpty, Is.True, $"{slot} starts as the plain zero record.");
                Assert.That(restored.TryGetSlotModifiers(slot, out WeaponInstanceModifiersNetworkData word), Is.True);
                Assert.That(word.IsEmpty, Is.True);
            }
        }

        // ---- T6a-2: every equipment kind is a unit with a two-word record -------------------------------------------------

        private static readonly (LootId Id, GemSocketPieceKind Kind, int Sockets, int Level)[] EveryKind =
        {
            (Sword, GemSocketPieceKind.Weapon, 4, 0), (Shield, GemSocketPieceKind.Shield, 4, 0),
            (Chest, GemSocketPieceKind.Chest, 5, 3), (Gloves, GemSocketPieceKind.Gloves, 2, 1),
            (Helmet, GemSocketPieceKind.Helmet, 1, 2), (Boots, GemSocketPieceKind.Boots, 2, 1)
        };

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

        [UnityTest]
        public IEnumerator EveryEquipmentKind_IsReceivedAsItsOwnUnitCarryingItsRecord()
        {
            var records = new EquipmentUnitNetworkData[EveryKind.Length];
            yield return Execute(() =>
            {
                for (int index = 0; index < EveryKind.Length; index++)
                {
                    var piece = EveryKind[index];
                    records[index] = KindRecord(piece.Kind, piece.Sockets, piece.Sockets, piece.Level);
                    Assert.That(_receiver.TryReceiveEquipmentUnit(piece.Id, PlayerOrigin(1), records[index],
                        out LootTransferFailureReason failure), Is.True, $"{piece.Id}: {failure}");
                }
            });

            for (int index = 0; index < EveryKind.Length; index++)
            {
                Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
                Assert.That(slot.IsValid, Is.True);
                Assert.That(slot.Quantity, Is.EqualTo(1), $"{EveryKind[index].Id} is one unit.");
                Assert.That(slot.Origin, Is.EqualTo(PlayerOrigin(1)));
                Assert.That(_receiver.GetLootAmount(EveryKind[index].Id), Is.EqualTo(1));
                Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(records[index]), $"{EveryKind[index].Id} keeps every socket and its level.");
                Assert.That(record.IsEmpty, Is.False);
            }
        }

        [UnityTest]
        public IEnumerator PlainArmorPieces_EachTakeOneSlot_ThroughTheLoadoutAndTheOriginTransfer()
        {
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(new[]
                {
                    new LootEntry(Helmet, 3), new LootEntry(Boots, 1)
                }, Participant(1), out string error), Is.True, error);
                var request = new LootTransferRequest(new EntityId(int.MaxValue), _receiver.Id, Gloves, 2, _runner.Tick);
                Assert.That(RaidLootOriginTransfer.TryCreate(PlayerOrigin(2), 2, out RaidLootOriginTransfer transfer), Is.True);
                Assert.That(_receiver.ValidateRaidLootOriginReceive(request, transfer), Is.EqualTo(LootTransferFailureReason.None));
                _receiver.CommitRaidLootReceive(request, transfer);
            });

            LootId[] expected = { Helmet, Helmet, Helmet, Boots, Gloves, Gloves };
            for (int index = 0; index < expected.Length; index++)
            {
                Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
                Assert.That(slot.Quantity, Is.EqualTo(1), $"Slot {index} holds one piece, never a stack.");
                Assert.That(_catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition), Is.True);
                Assert.That(definition.LootId, Is.EqualTo(expected[index]));
                AssertModifiers(_receiver, index, default);
            }
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(expected.Length));
            Assert.That(_receiver.GetLootAmount(Helmet), Is.EqualTo(3), "The derived per-template count stays.");
        }

        [UnityTest]
        public IEnumerator EquipmentUnitsWithARecord_RejectAnAmountAboveOneAndAWeaponWordOnArmor()
        {
            yield return Execute(() =>
            {
                int revision = _receiver.Revision;
                var twoBoots = new LootTransferRequest(new EntityId(int.MaxValue), _receiver.Id, Boots, 2, _runner.Tick);
                Assert.That(RaidLootOriginTransfer.TryCreate(RaidLootOrigin.Dungeon, 2, out RaidLootOriginTransfer plainPair), Is.True);
                Assert.That(_receiver.ValidateRaidLootOriginReceive(twoBoots, plainPair.WithModifiers(_socketedData)),
                    Is.EqualTo(LootTransferFailureReason.InvalidLoot), "A unit with a record is exactly one piece.");

                var oneHelmet = new LootTransferRequest(new EntityId(int.MaxValue), _receiver.Id, Helmet, 1, _runner.Tick);
                Assert.That(RaidLootOriginTransfer.TryCreate(RaidLootOrigin.Dungeon, 1, out RaidLootOriginTransfer single), Is.True);
                Assert.That(_receiver.ValidateRaidLootOriginReceive(oneHelmet, single.WithModifiers(_socketedData)),
                    Is.EqualTo(LootTransferFailureReason.InvalidLoot),
                    "The one-word carrier is a weapon word: armor never accepts it as its record.");
                Assert.That(_receiver.Revision, Is.EqualTo(revision));
                Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
            });
        }

        [UnityTest]
        public IEnumerator Receive_RejectsARecordThatDoesNotDecodeForItsTemplateKind_WithoutMutation()
        {
            EquipmentUnitNetworkData threeChestSockets = KindRecord(GemSocketPieceKind.Chest, 3, 3, 0);
            EquipmentUnitNetworkData twoBootsSockets = KindRecord(GemSocketPieceKind.Boots, 2, 2, 0);
            EquipmentUnitNetworkData oneSocket = KindRecord(GemSocketPieceKind.Shield, 1, 1, 0);
            Assert.That(_catalog.TryGetIndex(Bone, out int boneIndex), Is.True);
            var cases = new (string Name, LootId Id, EquipmentUnitNetworkData Record)[]
            {
                ("scaling on a shield", Shield, EquipmentUnitNetworkData.FromWords(0x9, 0)),
                ("an armor level on a weapon", Sword, EquipmentUnitNetworkData.FromWords(0, 1 << 24)),
                ("an armor level on a shield", Shield, EquipmentUnitNetworkData.FromWords(0, 2 << 24)),
                ("three sockets on gloves", Gloves, EquipmentUnitNetworkData.FromWords(threeChestSockets.Word0, threeChestSockets.Word1)),
                ("two sockets on a helmet", Helmet, EquipmentUnitNetworkData.FromWords(twoBootsSockets.Word0, twoBootsSockets.Word1)),
                ("a gem that is not socketable", Shield, EquipmentUnitNetworkData.FromWords(1 << 12 | (boneIndex + 1) << 16, 0)),
                ("a reserved bit", Boots, EquipmentUnitNetworkData.FromWords(1 << 15, 0)),
                ("a record on a resource", Bone, oneSocket)
            };
            yield return Execute(() =>
            {
                int revision = _receiver.Revision;
                foreach (var testCase in cases)
                {
                    Assert.That(_receiver.TryReceiveEquipmentUnit(testCase.Id, RaidLootOrigin.Dungeon, testCase.Record,
                        out LootTransferFailureReason failure), Is.False, testCase.Name);
                    Assert.That(failure, Is.EqualTo(LootTransferFailureReason.InvalidLoot), testCase.Name);
                    Assert.That(_receiver.Revision, Is.EqualTo(revision), testCase.Name);
                    Assert.That(_receiver.OccupiedSlotCount, Is.Zero, testCase.Name);
                }
            });
        }

        [UnityTest]
        public IEnumerator Backpack_HoldsThirtyUnitsWithTheirOwnRecords_AndTheNextOneIsRejectedUnchanged()
        {
            var records = new EquipmentUnitNetworkData[PlayerLootReceiver.PhysicalSlotCount];
            yield return Execute(() =>
            {
                for (int index = 0; index < records.Length; index++)
                {
                    var piece = EveryKind[index % EveryKind.Length];
                    int sockets = 1 + index % piece.Sockets;
                    records[index] = KindRecord(piece.Kind, sockets, 1 + index % sockets, index % 3 == 0 && piece.Level > 0 ? 1 : 0);
                    Assert.That(_receiver.TryReceiveEquipmentUnit(piece.Id, PlayerOrigin(1), records[index],
                        out LootTransferFailureReason failure), Is.True, $"Unit {index}: {failure}");
                }
                int revision = _receiver.Revision;
                Assert.That(_receiver.TryReceiveEquipmentUnit(Boots, PlayerOrigin(1), default, out LootTransferFailureReason full),
                    Is.False);
                Assert.That(full, Is.EqualTo(LootTransferFailureReason.InventoryFull));
                Assert.That(_receiver.Revision, Is.EqualTo(revision));
            });

            for (int index = 0; index < records.Length; index++)
            {
                Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(records[index]), $"Slot {index}");
            }
        }

        [UnityTest]
        public IEnumerator Units_NeverMergeOrSplit_EvenWhenIdentical()
        {
            EquipmentUnitNetworkData shield = KindRecord(GemSocketPieceKind.Shield, 2, 1, 0);
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(Shield, PlayerOrigin(1), shield, out _), Is.True);
                Assert.That(_receiver.TryReceiveEquipmentUnit(Shield, PlayerOrigin(1), shield, out _), Is.True);
                Assert.That(_receiver.TryReceiveEquipmentUnit(Shield, PlayerOrigin(1), default, out _), Is.True);
                int revision = _receiver.Revision;
                Assert.That(_receiver.TrySplitStack(0, 1, 5, revision), Is.EqualTo(LootTransferFailureReason.InvalidAmount),
                    "A unit has no quantity to split.");
                Assert.That(_receiver.Revision, Is.EqualTo(revision));
            });

            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(3), "Identical pieces never merge into one slot.");
            for (int index = 0; index < 3; index++)
            {
                Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
                Assert.That(slot.Quantity, Is.EqualTo(1));
            }
            Assert.That(_receiver.TryGetInventorySlotRecord(1, out EquipmentUnitNetworkData second), Is.True);
            Assert.That(second, Is.EqualTo(shield));
            Assert.That(_receiver.TryGetInventorySlotRecord(2, out EquipmentUnitNetworkData plain), Is.True);
            Assert.That(plain.IsEmpty, Is.True);
        }

        // TASK-344 T6a-3: replaces OneWordCarriers_RejectUnitsTheyCannotHold_WithoutMutation. The container stores the two-word
        // record, so the units the one-word carrier could not hold (a socketed shield, a leveled chest, a three-socket sword)
        // deposit whole. What stays rejected is the one-word VIEW (extraction still reads it until T6a-5): it never answers a record
        // it cannot hold, and never truncates it.
        [UnityTest]
        public IEnumerator Containers_CarryTheUnitsTheOneWordCarrierCannotHold_WhileTheWordViewsStillRefuseThem()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            EquipmentUnitNetworkData socketedShield = KindRecord(GemSocketPieceKind.Shield, 1, 1, 0);
            EquipmentUnitNetworkData leveledChest = KindRecord(GemSocketPieceKind.Chest, 0, 0, 2);
            EquipmentUnitNetworkData threeSocketSword = KindRecord(GemSocketPieceKind.Weapon, 3, 3, 0);
            var pieces = new (LootId Id, EquipmentUnitNetworkData Record)[]
            {
                (Shield, socketedShield), (Chest, leveledChest), (Sword, threeSocketSword), (Sword, _socketedRecord)
            };
            yield return Execute(() =>
            {
                for (int index = 0; index < pieces.Length; index++)
                    Assert.That(_receiver.TryReceiveEquipmentUnit(pieces[index].Id, PlayerOrigin(1), pieces[index].Record,
                        out LootTransferFailureReason failure), Is.True, failure.ToString());
                Assert.That(_receiver.TryGetInventorySlotModifiers(0, out WeaponInstanceModifiersNetworkData shieldWord), Is.False);
                Assert.That(shieldWord.IsEmpty, Is.True);
                Assert.That(_receiver.TryGetInventorySlotModifiers(1, out _), Is.False);
                Assert.That(_receiver.TryGetInventorySlotModifiers(2, out _), Is.False);
                Assert.That(_receiver.TryGetInventorySlotModifiers(3, out WeaponInstanceModifiersNetworkData fitting), Is.True);
                Assert.That(fitting, Is.EqualTo(_socketedData), "A weapon with two sockets keeps answering in one word.");

                for (int index = 0; index < pieces.Length; index++)
                {
                    Assert.That(_receiver.ResolveInventorySlotExtraction(container.Id, pieces[index].Id,
                        LootTransferQuantityMode.FullStack, index, _receiver.Revision, _runner.Tick,
                        out LootTransferRequest request), Is.EqualTo(LootTransferFailureReason.None),
                        $"{pieces[index].Id} unit {index} resolves for the container.");
                    Assert.That(_receiver.TryResolveRaidLootOriginTransfer(request, out RaidLootOriginTransfer transfer), Is.True);
                    Assert.That(transfer.Record, Is.EqualTo(pieces[index].Record), "The transfer carries the whole record.");
                    LootTransferResult result = LootTransferTransaction.Execute(_receiver, container, request);
                    Assert.That(result.Success, Is.True, $"Depositing {pieces[index].Id} unit {index}: {result.FailureReason}.");
                }
            });

            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
            Assert.That(container.GetLootAmount(Shield), Is.EqualTo(1));
            Assert.That(container.GetLootAmount(Chest), Is.EqualTo(1));
            Assert.That(container.GetLootAmount(Sword), Is.EqualTo(2));
            for (int index = 0; index < pieces.Length; index++)
            {
                Assert.That(container.TryGetWeaponUnit(index, out ContainerWeaponUnit unit), Is.True);
                Assert.That(container.LootCatalog.TryGetByIndex(unit.CatalogIndex, out LootDefinition definition), Is.True);
                Assert.That(definition.LootId, Is.EqualTo(pieces[index].Id));
                Assert.That(unit.Record, Is.EqualTo(pieces[index].Record), $"Unit {index} keeps its exact record.");
            }
        }

        [UnityTest]
        public IEnumerator PlainShieldAndArmor_StillDepositIntoAContainerAsBefore()
        {
            NetworkLootContainer container = SpawnContainer(6, Array.Empty<LootEntry>());
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(new[] { new LootEntry(Shield, 1), new LootEntry(Chest, 1) },
                    Participant(1), out string error), Is.True, error);
                Assert.That(_receiver.ResolveInventorySlotExtraction(container.Id, Shield, LootTransferQuantityMode.FullStack,
                    0, _receiver.Revision, _runner.Tick, out LootTransferRequest request), Is.EqualTo(LootTransferFailureReason.None));
                Assert.That(LootTransferTransaction.Execute(_receiver, container, request).Success, Is.True);
                Assert.That(_receiver.ResolveInventorySlotExtraction(container.Id, Chest, LootTransferQuantityMode.FullStack,
                    1, _receiver.Revision, _runner.Tick, out request), Is.EqualTo(LootTransferFailureReason.None));
                Assert.That(LootTransferTransaction.Execute(_receiver, container, request).Success, Is.True);
            });

            Assert.That(container.GetLootAmount(Shield), Is.EqualTo(1));
            Assert.That(container.GetLootAmount(Chest), Is.EqualTo(1));
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator ReceiverCopyStateFrom_PreservesTheRecordOfEveryKindAcrossSpawnedReplay()
        {
            PlayerLootReceiver restored = SpawnReceiver();
            var records = new EquipmentUnitNetworkData[EveryKind.Length];
            yield return Execute(() =>
            {
                for (int index = 0; index < EveryKind.Length; index++)
                {
                    var piece = EveryKind[index];
                    records[index] = KindRecord(piece.Kind, piece.Sockets, piece.Sockets, piece.Level);
                    Assert.That(_receiver.TryReceiveEquipmentUnit(piece.Id, PlayerOrigin(1), records[index], out _), Is.True);
                }
                Assert.That(_receiver.TryReceiveEquipmentUnit(Helmet, PlayerOrigin(1), default, out _), Is.True);
                restored.CopyStateFrom(_receiver);
                restored.GetComponent<PlayerRaidLootOriginState>().CopyStateFrom(
                    _receiver.GetComponent<PlayerRaidLootOriginState>());
                Assert.That(_runner.GetComponent<EntityRegistry>().TryUnregisterLootReceiver(restored.Id, restored), Is.True);
                restored.Spawned();
            });

            for (int index = 0; index < EveryKind.Length; index++)
            {
                Assert.That(restored.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(records[index]), $"{EveryKind[index].Id} survives the state copy and Spawned().");
            }
            Assert.That(restored.TryGetInventorySlotRecord(EveryKind.Length, out EquipmentUnitNetworkData plain), Is.True);
            Assert.That(plain.IsEmpty, Is.True, "The plain unit is restored as a plain unit, not rebuilt.");
            Assert.That(restored.OccupiedSlotCount, Is.EqualTo(EveryKind.Length + 1));
        }

        [UnityTest]
        public IEnumerator Snapshot_ListsEveryBackpackUnitWithItsRecord_PlainOnesIncluded()
        {
            PlayerWeaponEquipmentNetworkController equipment = _receiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            EquipmentUnitNetworkData chest = KindRecord(GemSocketPieceKind.Chest, 5, 4, 2);
            PlayerExpeditionLootSnapshot snapshot = null;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(Chest, PlayerOrigin(1), chest, out _), Is.True);
                Assert.That(_receiver.TryReceiveEquipmentUnit(Boots, PlayerOrigin(2), default, out _), Is.True);
                Assert.That(_receiver.TryReceiveEquipmentUnit(Boots, PlayerOrigin(2), default, out _), Is.True);
                Assert.That(PlayerExpeditionLootSnapshot.TryCapture(_receiver, equipment, out snapshot, out string error),
                    Is.True, error);
            });

            Assert.That(snapshot.EquipmentUnits, Is.EqualTo(new[]
            {
                new ExpeditionEquipmentUnit(Chest, PlayerOrigin(1), chest),
                new ExpeditionEquipmentUnit(Boots, PlayerOrigin(2), default),
                new ExpeditionEquipmentUnit(Boots, PlayerOrigin(2), default)
            }), "Every unit is listed one by one, plain ones too, in Inventory order.");
            // TASK-344 T6a-3: the corpse container stores the two-word record, so the five-socket chest fits it.
            Assert.That(snapshot.TryEnsureCorpseContainerCanCarry(out string carrierError), Is.True, carrierError);
        }

        // TASK-344 T6a-3: replaces Corpse_RejectsAUnitItsContainerCannotCarry_KeepingEveryItemWithThePlayer. The corpse container
        // stores the two-word record, so a socketed shield and a socketed sword no longer fail the corpse: both arrive whole.
        // The full 30 plus 8 scenario lives in LootContainerSocketedUnitsPlayModeTests.
        [UnityTest]
        public IEnumerator Corpse_CarriesASocketedShieldAndSwordWhole_LeavingNothingWithThePlayer()
        {
            NetworkLootContainer corpse = _receiver.GetComponent<NetworkLootContainer>();
            EquipmentUnitNetworkData socketedShield = KindRecord(GemSocketPieceKind.Shield, 2, 2, 0);
            bool converted = false;
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryReceiveEquipmentUnit(Shield, PlayerOrigin(1), socketedShield, out _), Is.True);
                Assert.That(_receiver.TryReceiveEquipmentUnit(Sword, PlayerOrigin(1), _socketedRecord, out _), Is.True);
                converted = _receiver.GetComponent<PlayerCorpseGenerationController>()
                    .TryConvertInventoryToCorpseLoot(_runner.Tick);
            });

            Assert.That(converted, Is.True, "The corpse carries a socketed shield: nothing is rejected.");
            Assert.That(corpse.GetLootAmount(Shield), Is.EqualTo(1));
            Assert.That(corpse.GetLootAmount(Sword), Is.EqualTo(1));
            var records = new Dictionary<LootId, EquipmentUnitNetworkData>();
            for (int index = 0; index < NetworkLootContainer.MaxWeaponUnits; index++)
            {
                Assert.That(corpse.TryGetWeaponUnit(index, out ContainerWeaponUnit unit), Is.True);
                if (unit.IsEmpty) continue;
                Assert.That(corpse.LootCatalog.TryGetByIndex(unit.CatalogIndex, out LootDefinition definition), Is.True);
                records[definition.LootId] = unit.Record;
            }
            Assert.That(records[Shield], Is.EqualTo(socketedShield), "The shield keeps its sockets in the corpse.");
            Assert.That(records[Sword], Is.EqualTo(_socketedRecord));
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "The player keeps nothing.");
        }

        [UnityTest]
        public IEnumerator Corpse_StillCarriesPlainArmorAndShields_AsBefore()
        {
            NetworkLootContainer corpse = _receiver.GetComponent<NetworkLootContainer>();
            yield return Execute(() =>
            {
                Assert.That(_receiver.TryInitializeRaidLoadout(new[]
                {
                    new LootEntry(Helmet, 2), new LootEntry(Shield, 1), new LootEntry(Chest, 1)
                }, Participant(1), out string error), Is.True, error);
                Assert.That(_receiver.GetComponent<PlayerCorpseGenerationController>()
                    .TryConvertInventoryToCorpseLoot(_runner.Tick), Is.True);
            });

            Assert.That(corpse.GetLootAmount(Helmet), Is.EqualTo(2));
            Assert.That(corpse.GetLootAmount(Shield), Is.EqualTo(1));
            Assert.That(corpse.GetLootAmount(Chest), Is.EqualTo(1));
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);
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

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(target, value);
        }
    }
}
#endif
