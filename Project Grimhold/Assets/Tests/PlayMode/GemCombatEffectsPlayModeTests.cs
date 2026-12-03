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
    /// TASK-345 T3 (Doc 25 section 8): through the real avatar, Rapidez shortens only the normal attack interval and
    /// Protección Física/Mágica reduce only their damage type after the equipment defense. Weapon damage never depends on
    /// gems (S5). The fixture mirrors the Equipment PlayMode one: Input Authority intent, State Authority commit.
    /// </summary>
    public sealed class GemCombatEffectsPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string Definitions = "Assets/Scriptable Objects/Loot/Definitions/";

        private NetworkRunner _runner;
        private PlayerEquipmentSimulationDriver _driver;
        private ExtractionProgressSimulationDriver _slotActionDriver;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private PlayerLootReceiver _receiver;
        private PlayerCombatNetworkController _combat;
        private PlayerCharacter _character;
        private NetworkObject _participantObject;
        private NetworkObject _playerObject;

        private LootDefinition _weapon;
        private LootDefinition _shield;
        private LootDefinition _helmet;
        private LootDefinition _armor;
        private LootDefinition _swiftnessPerfect;
        private LootDefinition _physicalProtectionPerfect;
        private LootDefinition _magicProtectionPerfect;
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

        // ---- Rapidez: the normal attack interval only, never the damage (S2, S5) ----

        [UnityTest]
        public IEnumerator Rapidez_ShortensTheNormalAttackInterval_OfTheActiveSetOnly_AndNeverChangesDamage()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_weapon.LootId, 1) });
            yield return EquipPlain(_weapon, EquipmentSlot.WeaponSetAMainHand);
            EquipmentUnitNetworkData swift = GemRecord(GemSocketPieceKind.Weapon, 2, _swiftnessPerfect, _swiftnessPerfect);
            yield return ReceiveUnit(_weapon, swift);
            yield return EquipFromBackpack(_weapon, EquipmentSlot.WeaponSetBMainHand, FindUnitSlot(_weapon, swift));
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            float baseInterval = _weapon.WeaponDefinition.AttackIntervalSeconds;
            Assert.That(baseInterval, Is.GreaterThan(0f));

            // Set A has no gems: its attack keeps the template interval and the damage the sword always had.
            Assert.That(_equipment.TryPrepareAttack(EquipmentSlot.WeaponSetAMainHand, out IAttack plain, out _), Is.True);
            float plainDamage = RuntimeDamage(plain);
            Assert.That(plain.CooldownSeconds, Is.EqualTo(baseInterval));

            var input = _runner.gameObject.AddComponent<AttackInputDriver>();
            _runner.AddCallbacks(input);
            input.PrimaryHeld = true;
            yield return WaitUntilRealtime(() => IntervalOf(EquipmentSlot.WeaponSetAMainHand) > 0f, () => "Set A never accepted an attack.");
            input.PrimaryHeld = false;
            Assert.That(IntervalOf(EquipmentSlot.WeaponSetAMainHand), Is.EqualTo(baseInterval).Within(0.0001f));

            // A set button pressed during the swing is dropped (and its edge consumed), so let the swing finish first.
            yield return WaitUntilRealtime(() => !_combat.IsExecutingWeaponAttack && !_combat.HasPendingAttackRelease,
                () => "The first attack never finished.");

            // Set B carries two perfect Rapidez gems (+10% each): T = T_base / 1.2 once its set is the active one.
            input.SetBHeld = true;
            yield return WaitUntilRealtime(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetB, () => "Could not switch to Set B.");
            input.SetBHeld = false;
            Assert.That(_equipment.TryGetGemEffects(out GemEffectTotals totals), Is.True);
            Assert.That(totals.AttackSpeedBonus, Is.EqualTo(0.2f).Within(0.0001f));

            Assert.That(_equipment.TryPrepareAttack(EquipmentSlot.WeaponSetBMainHand, out IAttack gemmed, out _), Is.True);
            Assert.That(gemmed.CooldownSeconds, Is.EqualTo(baseInterval / 1.2f).Within(0.0001f));
            Assert.That(RuntimeDamage(gemmed), Is.EqualTo(plainDamage), "Rapidez and gems must not change the weapon damage.");

            input.PrimaryHeld = true;
            yield return WaitUntilRealtime(() => IntervalOf(EquipmentSlot.WeaponSetBMainHand) > 0f, () => "Set B never accepted an attack.");
            input.PrimaryHeld = false;
            Assert.That(IntervalOf(EquipmentSlot.WeaponSetBMainHand), Is.EqualTo(baseInterval / 1.2f).Within(0.0001f),
                "The replicated hand interval is the gem-adjusted one.");

            yield return WaitUntilRealtime(() => !_combat.IsExecutingWeaponAttack && !_combat.HasPendingAttackRelease,
                () => "The second attack never finished.");

            // Back to the set without gems: the previous configuration is never reused (the bonus is part of its key).
            input.SetAHeld = true;
            yield return WaitUntilRealtime(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetA, () => "Could not return to Set A.");
            input.SetAHeld = false;
            Assert.That(_equipment.TryPrepareAttack(EquipmentSlot.WeaponSetAMainHand, out IAttack again, out _), Is.True);
            Assert.That(again.CooldownSeconds, Is.EqualTo(baseInterval));
            Assert.That(RuntimeDamage(again), Is.EqualTo(plainDamage));
        }

        [UnityTest]
        public IEnumerator Rapidez_OnAnArmorPiece_UpdatesTheSameEquippedWeapon_AndStopsWhenTheArmorIsRemoved()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_weapon.LootId, 1) });
            yield return EquipPlain(_weapon, EquipmentSlot.WeaponSetAMainHand);
            float baseInterval = _weapon.WeaponDefinition.AttackIntervalSeconds;
            Assert.That(_equipment.TryPrepareAttack(EquipmentSlot.WeaponSetAMainHand, out IAttack plain, out _), Is.True);
            float plainDamage = RuntimeDamage(plain);
            Assert.That(plain.CooldownSeconds, Is.EqualTo(baseInterval));

            // The weapon unit is untouched: only the helmet changes, so the prepared attack must notice the new bonus.
            EquipmentUnitNetworkData helmet = GemRecord(GemSocketPieceKind.Helmet, 1, _swiftnessPerfect);
            yield return ReceiveUnit(_helmet, helmet);
            yield return EquipFromBackpack(_helmet, EquipmentSlot.Helmet, FindUnitSlot(_helmet, helmet));
            Assert.That(_equipment.TryPrepareAttack(EquipmentSlot.WeaponSetAMainHand, out IAttack swift, out _), Is.True);
            Assert.That(swift.CooldownSeconds, Is.EqualTo(baseInterval / 1.1f).Within(0.0001f));
            Assert.That(RuntimeDamage(swift), Is.EqualTo(plainDamage), "Rapidez must not change the weapon damage.");

            yield return Unequip(EquipmentSlot.Helmet);
            Assert.That(_equipment.TryPrepareAttack(EquipmentSlot.WeaponSetAMainHand, out IAttack again, out _), Is.True);
            Assert.That(again.CooldownSeconds, Is.EqualTo(baseInterval));
            Assert.That(RuntimeDamage(again), Is.EqualTo(plainDamage));
        }

        // ---- Protección Física / Mágica: independent, multiplicative, after the equipment defense (S2) ----

        [UnityTest]
        public IEnumerator ProtectionGems_ReduceOnlyTheirDamageType_AfterTheEquipmentDefense()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentUnitNetworkData helmet = GemRecord(GemSocketPieceKind.Helmet, 1, _physicalProtectionPerfect);
            EquipmentUnitNetworkData armor = GemRecord(GemSocketPieceKind.Chest, 1, _magicProtectionPerfect);
            yield return ReceiveUnit(_helmet, helmet);
            yield return ReceiveUnit(_armor, armor);
            yield return EquipFromBackpack(_helmet, EquipmentSlot.Helmet, FindUnitSlot(_helmet, helmet));
            yield return EquipFromBackpack(_armor, EquipmentSlot.Armor, FindUnitSlot(_armor, armor));
            Assert.That(_equipment.TryGetGemEffects(out GemEffectTotals totals), Is.True);
            Assert.That(totals.PhysicalProtection, Is.EqualTo(0.05f).Within(0.0001f));
            Assert.That(totals.MagicProtection, Is.EqualTo(0.05f).Within(0.0001f));

            // Helmet and chest defend 30 physical and 3 magical (constant 100): 50 -> floor(38.46) = 38 and
            // 25 -> floor(24.27) = 24; each gem then takes its own 5% of that and nothing of the other type.
            Assert.That(ApplyDamage(50f, DamageType.Physical).AppliedDamage, Is.EqualTo(38f * 0.95f).Within(0.001f));
            Assert.That(ApplyDamage(25f, DamageType.Magical).AppliedDamage, Is.EqualTo(24f * 0.95f).Within(0.001f));
            Assert.That(ApplyDamage(1f, DamageType.TrueDamage).AppliedDamage, Is.EqualTo(1f), "True damage bypasses every layer.");
        }

        [UnityTest]
        public IEnumerator PhysicalProtectionAlone_LeavesMagicalDamageUntouched_AndStopsWhenUnequipped()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentUnitNetworkData helmet = GemRecord(GemSocketPieceKind.Helmet, 1, _physicalProtectionPerfect);
            yield return ReceiveUnit(_helmet, helmet);
            yield return EquipFromBackpack(_helmet, EquipmentSlot.Helmet, FindUnitSlot(_helmet, helmet));

            Assert.That(ApplyDamage(50f, DamageType.Physical).AppliedDamage, Is.EqualTo(45f * 0.95f).Within(0.001f));
            Assert.That(ApplyDamage(25f, DamageType.Magical).AppliedDamage, Is.EqualTo(24f), "Only the equipment defense applies.");

            yield return Unequip(EquipmentSlot.Helmet);
            Assert.That(ApplyDamage(10f, DamageType.Physical).AppliedDamage, Is.EqualTo(10f), "No piece, no defense, no gem.");
        }

        // The layer order is pinned, not just the product: equipment defense (floored) -> gem protection -> shield -> passives.
        [UnityTest]
        public IEnumerator PhysicalProtection_WithARaisedShield_AppliesAfterTheFlooredEquipmentDefense_AndBeforeTheShield()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_weapon.LootId, 1), new LootEntry(_helmet.LootId, 1) });
            // A shield alone never activates a Weapon Set: the weapon in the Main Hand makes Set A the active one.
            yield return EquipPlain(_weapon, EquipmentSlot.WeaponSetAMainHand);
            yield return EquipPlain(_helmet, EquipmentSlot.Helmet);
            EquipmentUnitNetworkData shieldRecord = GemRecord(GemSocketPieceKind.Shield, 1, _physicalProtectionPerfect);
            yield return ReceiveUnit(_shield, shieldRecord);
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetAOffHand, FindUnitSlot(_shield, shieldRecord));
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            Assert.That(_equipment.TryGetGemEffects(out GemEffectTotals totals), Is.True);
            Assert.That(totals.PhysicalProtection, Is.EqualTo(0.05f).Within(0.0001f), "The shield is in the active set.");
            Assert.That(_equipment.TryGetActiveShieldDefinition(out ShieldDefinition shield), Is.True);

            // Face the attacker (attack direction is +X, so the shield looks toward -X) and raise the Off Hand shield through
            // the real input path (SecondaryAction).
            var input = _runner.gameObject.AddComponent<AttackInputDriver>();
            _runner.AddCallbacks(input);
            input.Aim = Vector2.left * 10f;
            input.SecondaryHeld = true;
            var defense = _playerObject.GetComponent<PlayerShieldDefenseNetworkController>();
            var movement = _playerObject.GetComponent<PlayerMovementNetworkController>();
            yield return WaitUntilRealtime(() => defense.IsDefending && movement.FacingDirection.x < -0.99f,
                () => "The shield never raised facing the attacker.");

            // Helmet defends 10 physical (constant 100): 50 -> floor(45.45) = 45; Protección Física takes 5% of that
            // (42.75) and the shield half of what is left. Flooring last, or applying the gem before the floor, gives
            // a different number.
            float expected = 45f * (1f - 0.05f) * (1f - shield.DamageReduction);
            Assert.That(expected, Is.EqualTo(21.375f).Within(0.0001f));
            Assert.That(ApplyDamage(50f, DamageType.Physical).AppliedDamage, Is.EqualTo(expected).Within(0.001f));
            Assert.That(ApplyDamage(1f, DamageType.TrueDamage).AppliedDamage, Is.EqualTo(1f), "True damage bypasses every layer.");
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
            _combat = _playerObject.GetComponent<PlayerCombatNetworkController>();
            _character = _playerObject.GetComponent<PlayerCharacter>();
            Assert.That(_equipment, Is.Not.Null);
            Assert.That(_receiver, Is.Not.Null);
            Assert.That(_combat, Is.Not.Null);
            Assert.That(_character, Is.Not.Null);
            Assert.That(_equipment.HasStateAuthority, Is.True);
            Assert.That(_equipment.HasInputAuthority, Is.True);

            _weapon = Load<LootDefinition>("MagicWand");
            _shield = Load<LootDefinition>("Shield");
            _swiftnessPerfect = Load<LootDefinition>("GEM_SWIFTNESS_PERFECT");
            _physicalProtectionPerfect = Load<LootDefinition>("GEM_PHYSICAL_PROTECTION_PERFECT");
            _magicProtectionPerfect = Load<LootDefinition>("GEM_MAGIC_PROTECTION_PERFECT");
            _helmet = EquipmentTestContent.CreateArmorDefinition(
                "test_helmet", LootCategory.Helmet, 10, 1, MaximumResourceType.Health, 20);
            _armor = EquipmentTestContent.CreateArmorDefinition(
                "test_armor", LootCategory.Armor, 20, 2, MaximumResourceType.Stamina, 30);
            _catalog = EquipmentTestContent.CreateCatalog(
                _weapon, _shield, _helmet, _armor, _swiftnessPerfect, _physicalProtectionPerfect, _magicProtectionPerfect);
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
            var runnerObject = new GameObject("GemCombatEffectsTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerEquipmentSimulationDriver>();
            _slotActionDriver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();
            _runner.ProvideInput = true;

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"gem-combat-{Guid.NewGuid():N}",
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
                        "gem-combat-test-profile",
                        participantId,
                        attributes,
                        ExperienceCurve.InitialLevel,
                        0,
                        "gem-combat-test-generation"));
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
            EquipmentUnitNetworkData record;
            if (kind == GemSocketPieceKind.Weapon)
            {
                Assert.That(WeaponInstanceModifiers.TryCreate(default, default,
                    _weapon.WeaponDefinition.NaturalScalingAttribute, set, out WeaponInstanceModifiers modifiers, out error),
                    Is.True, error);
                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers,
                    _weapon.WeaponDefinition.NaturalScalingAttribute, _catalog, out record, out error), Is.True, error);
            }
            else
                Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, 0, _catalog, out record, out error), Is.True, error);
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

        private float IntervalOf(EquipmentSlot slot) =>
            _combat.TryGetAttackStatus(slot, out PrimaryAttackStatus status) ? status.CooldownDurationSeconds : 0f;

        private static float RuntimeDamage(IAttack attack)
        {
            FieldInfo field = attack.GetType().GetField("_runtimeParameters", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "The attack no longer keeps its resolved parameters in _runtimeParameters.");
            return ((AttackExecutionParameters)field.GetValue(attack)).Damage;
        }

        private DamageResult ApplyDamage(float amount, DamageType damageType)
        {
            DamageResult result = _character.ApplyDamage(new DamageRequest(
                new EntityId(-1),
                _character.Id,
                amount,
                damageType,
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

        // Weapon intervals and set switches span more time than the frame budget of WaitUntil when the Editor renders fast.
        private static IEnumerator WaitUntilRealtime(Func<bool> predicate, Func<string> failureMessage, float timeoutSeconds = 10f)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!predicate() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage());
        }

        private sealed class AttackInputDriver : NetworkRunnerCallbacksAdapter
        {
            public bool PrimaryHeld { get; set; }
            public bool SecondaryHeld { get; set; }
            public Vector2 Aim { get; set; } = new Vector2(10, 10);
            public bool SetBHeld { get; set; }
            public bool SetAHeld { get; set; }

            public override void OnInput(NetworkRunner runner, NetworkInput input)
            {
                PlayerNetworkInput playerInput = default;
                playerInput.Buttons.Set(PlayerInputButton.PrimaryAttack, PrimaryHeld);
                playerInput.Buttons.Set(PlayerInputButton.SecondaryAction, SecondaryHeld);
                playerInput.Buttons.Set(PlayerInputButton.WeaponSetB, SetBHeld);
                playerInput.Buttons.Set(PlayerInputButton.WeaponSetA, SetAHeld);
                playerInput.AimWorldPosition = Aim;
                input.Set(playerInput);
            }
        }
    }
}
#endif
