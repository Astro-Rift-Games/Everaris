#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Combat
{
    /// <summary>
    /// TASK-346 T3 (Doc 25 section 9, S2/S5): through the real avatar, Sanación multiplies the healing a player receives
    /// through <see cref="CharacterBase.ApplyHealing"/> (+25% per gem of the active set, additive, capped at +50%). Without the
    /// gem, for enemies and for the revive from Downed (L3) the healing never changes. The fixture mirrors
    /// <c>GemCombatEffectsPlayModeTests</c>: Input Authority intent, State Authority commit.
    /// </summary>
    public sealed class GemHealingPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string EnemyPrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string Definitions = "Assets/Scriptable Objects/Loot/Definitions/";

        private NetworkRunner _runner;
        private PlayerEquipmentSimulationDriver _driver;
        private ExtractionProgressSimulationDriver _slotActionDriver;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private PlayerLootReceiver _receiver;
        private PlayerCharacter _character;
        private NetworkObject _participantObject;
        private NetworkObject _playerObject;

        private LootDefinition _weapon;
        private LootDefinition _shield;
        private LootDefinition _armor;
        private LootDefinition _healingGem;
        private LootDefinitionCatalog _catalog;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            if (_runner != null && _runner.IsRunning)
            {
                _runner.Shutdown();
                while (_runner != null && _runner.IsRunning)
                {
                    yield return null;
                }
            }

            if (_runner != null)
            {
                Object.DestroyImmediate(_runner.gameObject);
            }

            _runner = null;
            EquipmentTestContent.Cleanup();
        }

        // ---- Sanación: received healing x(1 + 25% per gem), capped at +50% (S2, S5) ----

        [UnityTest]
        public IEnumerator NoHealingGem_LeavesTheReceivedHealingUnchanged()
        {
            yield return AssertHealingWithChestGems(gemCount: 0, expectedBonus: 0f, expectedMultiplier: 1f);
        }

        [UnityTest]
        public IEnumerator OneHealingGem_RaisesTheReceivedHealingByAQuarter()
        {
            yield return AssertHealingWithChestGems(gemCount: 1, expectedBonus: 0.25f, expectedMultiplier: 1.25f);
        }

        [UnityTest]
        public IEnumerator TwoHealingGems_RaiseTheReceivedHealingByHalf()
        {
            yield return AssertHealingWithChestGems(gemCount: 2, expectedBonus: 0.5f, expectedMultiplier: 1.5f);
        }

        [UnityTest]
        public IEnumerator ThreeHealingGems_AreCappedAtHalf()
        {
            yield return AssertHealingWithChestGems(gemCount: 3, expectedBonus: 0.5f, expectedMultiplier: 1.5f);
        }

        [UnityTest]
        public IEnumerator HealingGem_NeverHealsPastTheMaximumHealth_AndReportsTheAppliedAmount()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            yield return EquipChestWithHealingGems(3);
            float max = _character.MaxHealth;
            ApplyDamage(max * 0.1f);
            float wounded = _character.Health;
            Assert.That(wounded, Is.EqualTo(max * 0.9f).Within(0.001f));

            HealResult result = _character.ApplyHealing(new HealRequest(max * 10f));

            Assert.That(result.Success, Is.True, result.FailureReason.ToString());
            Assert.That(_character.Health, Is.EqualTo(max).Within(0.001f), "The cap still holds after the multiplier.");
            Assert.That(result.NewHealth, Is.EqualTo(max).Within(0.001f));
            Assert.That(result.AmountHealed, Is.EqualTo(max - wounded).Within(0.001f), "The result reports the applied amount, not the multiplied request.");

            HealResult full = _character.ApplyHealing(new HealRequest(5f));
            Assert.That(full.Success, Is.False);
            Assert.That(full.FailureReason, Is.EqualTo(HealFailureReason.HealthFull));
            Assert.That(_character.Health, Is.EqualTo(max).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator HealingGem_RejectedHealRequests_KeepTheirFailureAndLeaveHealthUntouched()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            yield return EquipChestWithHealingGems(2);
            float max = _character.MaxHealth;
            ApplyDamage(max * 0.5f);
            float wounded = _character.Health;

            HealResult invalid = _character.ApplyHealing(new HealRequest(0f));

            Assert.That(invalid.Success, Is.False);
            Assert.That(invalid.FailureReason, Is.EqualTo(HealFailureReason.InvalidAmount));
            Assert.That(invalid.AmountHealed, Is.Zero);
            Assert.That(_character.Health, Is.EqualTo(wounded).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator HealingGem_InTheInactiveWeaponSet_DoesNotApply()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_weapon.LootId, 1) });
            // The weapon in Set A makes it the active set; Set B only holds a shield carrying two Sanación gems.
            yield return EquipPlain(_weapon, EquipmentSlot.WeaponSetAMainHand);
            EquipmentUnitNetworkData shieldRecord = GemRecord(GemSocketPieceKind.Shield, 2, _healingGem, _healingGem);
            yield return ReceiveUnit(_shield, shieldRecord);
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetBOffHand, FindUnitSlot(_shield, shieldRecord));
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            Assert.That(_equipment.TryGetGemEffects(out GemEffectTotals totals), Is.True);
            Assert.That(totals.HealingBonus, Is.Zero, "Only the active set's gems count.");

            float max = _character.MaxHealth;
            ApplyDamage(max * 0.6f);
            float wounded = _character.Health;
            float request = max * 0.2f;

            HealResult result = _character.ApplyHealing(new HealRequest(request));

            Assert.That(result.Success, Is.True, result.FailureReason.ToString());
            Assert.That(result.AmountHealed, Is.EqualTo(request).Within(0.001f));
            Assert.That(_character.Health, Is.EqualTo(wounded + request).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator HealingGem_UnequippedAgain_StopsMultiplyingTheHealing()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            yield return EquipChestWithHealingGems(2);
            float max = _character.MaxHealth;
            ApplyDamage(max * 0.7f);
            float request = max * 0.1f;
            Assert.That(_character.ApplyHealing(new HealRequest(request)).AmountHealed, Is.EqualTo(request * 1.5f).Within(0.001f));

            yield return Unequip(EquipmentSlot.Armor);

            HealResult result = _character.ApplyHealing(new HealRequest(request));
            Assert.That(result.AmountHealed, Is.EqualTo(request).Within(0.001f));
        }

        // ---- Not scaled: revive from Downed (L3) and every other character (S5) ----

        [UnityTest]
        public IEnumerator HealingGems_DoNotScaleTheRestoredHealthOfAReviveFromDowned()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            yield return EquipChestWithHealingGems(3);
            var downed = _playerObject.GetComponent<PlayerDownedStateNetworkController>();
            Assert.That(downed, Is.Not.Null);
            float restored = _character.MaxHealth * 0.2f;

            yield return InSlotSimulation(() =>
            {
                typeof(CharacterBase).GetProperty("Health", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    .SetValue(_character, 0f);
                Assert.That(downed.TryEnterDowned(), Is.True);
            });
            Assert.That(_character.IsDowned, Is.True);
            HealResult refused = _character.ApplyHealing(new HealRequest(10f));
            Assert.That(refused.Success, Is.False, "Conventional healing still does not restore Health while Downed.");
            Assert.That(_character.Health, Is.Zero);

            yield return InSlotSimulation(() => Assert.That(_character.TryRestoreFromDowned(restored), Is.True));

            Assert.That(_character.IsDowned, Is.False);
            Assert.That(_character.Health, Is.EqualTo(restored).Within(0.001f), "The revive keeps its configured value.");
        }

        [UnityTest]
        public IEnumerator Enemy_ReceivedHealing_IsNeverMultiplied()
        {
            LogAssert.ignoreFailingMessages = true;
            yield return StartRunner();
            string lootError = null;
            bool lootConfigured = false;
            NetworkObject spawned = _runner.Spawn(LoadPrefab(EnemyPrefabGuid), Vector3.zero, Quaternion.identity,
                inputAuthority: null, onBeforeSpawned: (runner, instance) =>
                    lootConfigured = NetworkSpawnManager.TryConfigureEnemyLootBeforeSpawn(runner, instance, 346_001UL, 0, out lootError));
            Assert.That(lootConfigured, Is.True, lootError);
            var enemy = spawned.GetComponent<EnemyCharacter>();
            Assert.That(enemy, Is.Not.Null);
            Assert.That(enemy.HasStateAuthority, Is.True);

            float max = enemy.MaxHealth;
            DamageResult damage = enemy.ApplyDamage(new DamageRequest(
                new EntityId(-1), enemy.Id, max * 0.6f, DamageType.TrueDamage, Vector2.right, enemy.transform.position, _runner.Tick));
            Assert.That(damage.IsApplied, Is.True, damage.FailureReason.ToString());
            float wounded = enemy.Health;
            float request = max * 0.2f;

            HealResult result = enemy.ApplyHealing(new HealRequest(request));

            Assert.That(result.Success, Is.True, result.FailureReason.ToString());
            Assert.That(result.AmountHealed, Is.EqualTo(request).Within(0.001f));
            Assert.That(enemy.Health, Is.EqualTo(wounded + request).Within(0.001f));
        }

        // ---- scenarios ----

        private IEnumerator AssertHealingWithChestGems(int gemCount, float expectedBonus, float expectedMultiplier)
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            yield return EquipChestWithHealingGems(gemCount);
            Assert.That(_equipment.TryGetGemEffects(out GemEffectTotals totals), Is.True);
            Assert.That(totals.HealingBonus, Is.EqualTo(expectedBonus).Within(0.0001f));

            float max = _character.MaxHealth;
            ApplyDamage(max * 0.6f);
            float wounded = _character.Health;
            float request = max * 0.2f;

            HealResult result = _character.ApplyHealing(new HealRequest(request));

            float expected = request * expectedMultiplier;
            Assert.That(result.Success, Is.True, result.FailureReason.ToString());
            Assert.That(result.AmountHealed, Is.EqualTo(expected).Within(0.001f));
            Assert.That(result.NewHealth, Is.EqualTo(wounded + expected).Within(0.001f));
            Assert.That(_character.Health, Is.EqualTo(wounded + expected).Within(0.001f));
        }

        private IEnumerator EquipChestWithHealingGems(int gemCount)
        {
            var gems = new LootDefinition[gemCount];
            for (int index = 0; index < gemCount; index++)
                gems[index] = _healingGem;
            EquipmentUnitNetworkData record = GemRecord(GemSocketPieceKind.Chest, 3, gems);
            yield return ReceiveUnit(_armor, record);
            yield return EquipFromBackpack(_armor, EquipmentSlot.Armor, FindUnitSlot(_armor, record));
        }

        // ---- fixture ----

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
            _character = _playerObject.GetComponent<PlayerCharacter>();
            Assert.That(_equipment, Is.Not.Null);
            Assert.That(_receiver, Is.Not.Null);
            Assert.That(_character, Is.Not.Null);
            Assert.That(_equipment.HasStateAuthority, Is.True);
            Assert.That(_equipment.HasInputAuthority, Is.True);

            _weapon = Load<LootDefinition>("MagicWand");
            _shield = Load<LootDefinition>("Shield");
            _healingGem = Load<LootDefinition>("GEM_HEALING_GEM");
            _armor = EquipmentTestContent.CreateArmorDefinition(
                "test_armor", LootCategory.Armor, 20, 2, MaximumResourceType.Stamina, 30);
            _catalog = EquipmentTestContent.CreateCatalog(_weapon, _shield, _armor, _healingGem);
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(_receiver, "_lootCatalog", _catalog);
        }

        private static T Load<T>(string name) where T : Object
        {
            T asset = AssetDatabase.LoadAssetAtPath<T>($"{Definitions}{name}.asset");
            Assert.That(asset, Is.Not.Null, name);
            return asset;
        }

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("GemHealingTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerEquipmentSimulationDriver>();
            _slotActionDriver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();
            _runner.ProvideInput = true;

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"gem-healing-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });

            while (!start.IsCompleted)
            {
                yield return null;
            }

            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private NetworkObject SpawnParticipant(CharacterAttributeState attributes)
        {
            RaidParticipantId.TryCreate(1, out RaidParticipantId participantId);
            return _runner.Spawn(
                LoadPrefab(ParticipantPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        "gem-healing-test-profile",
                        participantId,
                        attributes,
                        ExperienceCurve.InitialLevel,
                        0,
                        "gem-healing-test-generation"));
        }

        private NetworkObject SpawnPlayer(NetworkObject participantObject) =>
            _runner.Spawn(
                LoadPrefab(PlayerPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObject));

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

        /// <summary>A record whose first sockets hold <paramref name="gems"/> in order and whose remaining sockets are empty.</summary>
        private EquipmentUnitNetworkData GemRecord(GemSocketPieceKind kind, int sockets, params LootDefinition[] gems)
        {
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < sockets; index++)
            {
                WeaponGemSocket socket = default;
                if (index < gems.Length)
                    Assert.That(WeaponGemSocket.TryCreateOccupied(gems[index].LootId, out socket, out string socketError), Is.True, socketError);
                list.Add(socket);
            }

            Assert.That(GemSocketSet.TryCreate(kind, list, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, 0, _catalog, out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private IEnumerator ReceiveUnit(LootDefinition definition, EquipmentUnitNetworkData record)
        {
            yield return InSlotSimulation(() =>
                Assert.That(_receiver.TryReceiveEquipmentUnit(definition.LootId, RaidLootOrigin.Dungeon, record,
                    out LootTransferFailureReason failure), Is.True, failure.ToString()));
        }

        /// <summary>First Inventory slot that holds this template with exactly this record, or -1.</summary>
        private int FindUnitSlot(LootDefinition definition, EquipmentUnitNetworkData record)
        {
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                if (_receiver.TryGetInventorySlot(index, out LootInventorySlot slot) && slot.IsValid &&
                    _catalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition held) && held == definition &&
                    _receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData current) && current.Equals(record))
                    return index;
            Assert.Fail($"No Inventory slot holds the requested {definition.Id} record.");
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
                yield return WaitUntil(() => observed != EquipmentOperationResult.None,
                    $"The addressed equip of {definition.Id} never resolved.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Equipping {definition.Id} into {target}.");
        }

        private IEnumerator EquipPlain(LootDefinition definition, EquipmentSlot target)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                Assert.That(_equipment.TryRequestEquip(definition.LootId, target), Is.True);
                yield return WaitUntil(() => observed != EquipmentOperationResult.None,
                    $"The equip of {definition.Id} never resolved.");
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
                Assert.That(_equipment.TryRequestUnequip(slot), Is.True);
                yield return WaitUntil(() => observed != EquipmentOperationResult.None, $"The unequip of {slot} never resolved.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Unequipping {slot}.");
        }

        /// <summary>True damage, so the equipment defense and the gem protection never change the wound.</summary>
        private DamageResult ApplyDamage(float amount)
        {
            DamageResult result = _character.ApplyDamage(new DamageRequest(
                new EntityId(-1),
                _character.Id,
                amount,
                DamageType.TrueDamage,
                Vector2.right,
                _character.transform.position,
                _runner.Tick));
            Assert.That(result.IsApplied, Is.True, result.FailureReason.ToString());
            return result;
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, string failureMessage)
        {
            int framesRemaining = 300;
            while (!predicate() && framesRemaining-- > 0)
            {
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage);
        }
    }
}
#endif
