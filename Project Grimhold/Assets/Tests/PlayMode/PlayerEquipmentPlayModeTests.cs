#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    /// Exercises the authoritative Equipment invariants over the eight MVP slots through the real
    /// request path: Input Authority expresses intent, State Authority validates and commits.
    /// Armor definitions are built in memory because no production armor content exists yet.
    /// </summary>
    public sealed class PlayerEquipmentPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string MeleeWeaponPath =
            "Assets/Scriptable Objects/Loot/Definitions/ArmingSword.asset";
        private const string RangedWeaponPath =
            "Assets/Scriptable Objects/Loot/Definitions/MagicWand.asset";
        private const string ShieldPath =
            "Assets/Scriptable Objects/Loot/Definitions/Shield.asset";
        private const string GreatswordPath =
            "Assets/Scriptable Objects/Loot/Definitions/LongSwordLoot.asset";
        private const string GemPath =
            "Assets/Scriptable Objects/Loot/Definitions/GEM_FORTITUDE_FRAGMENT.asset";
        private const string FortitudePerfectGemPath =
            "Assets/Scriptable Objects/Loot/Definitions/GEM_FORTITUDE_PERFECT.asset";
        private const string EnergyGemPath =
            "Assets/Scriptable Objects/Loot/Definitions/GEM_ENERGY_GEM.asset";
        private const string NecklaceFolder = "Assets/Scriptable Objects/Loot/Definitions/";
        private const string ManaShardGemPath =
            "Assets/Scriptable Objects/Loot/Definitions/GEM_MANA_SHARD.asset";

        private NetworkRunner _runner;
        private PlayerEquipmentSimulationDriver _driver;
        private PrimaryAttackStatusSimulationDriver _cooldownDriver;
        private ExtractionProgressSimulationDriver _slotActionDriver;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private PlayerLootReceiver _receiver;
        private PlayerCombatNetworkController _combat;
        private PlayerCharacter _character;
        private PlayerStaminaNetworkController _stamina;
        private NetworkRaidParticipant _participant;
        private RuntimeAttributeOverrideNetworkController _attributeOverride;
        private NetworkObject _participantObject;
        private NetworkObject _playerObject;

        private LootDefinition _meleeWeapon;
        private LootDefinition _rangedWeapon;
        private LootDefinition _greatsword;
        private LootDefinition _shield;
        private LootDefinition _helmet;
        private LootDefinition _armor;
        private LootDefinition _gloves;
        private LootDefinition _boots;
        private LootDefinition _trinket;
        private LootDefinition _gem;
        private LootDefinition _fortitudePerfect;
        private LootDefinition _energyGem;
        private LootDefinition _manaShard;
        private LootDefinition _vitalityNecklace;
        private LootDefinition _enduranceNecklace;
        private LootDefinition _arcaneNecklace;
        private LootDefinition _protectionNecklace;
        private LootDefinition _mysticNecklace;
        private LootDefinitionCatalog _catalog;
        private readonly List<Object> _ownedDefinitions = new();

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
            foreach (Object asset in _ownedDefinitions) Object.DestroyImmediate(asset);
            _ownedDefinitions.Clear();
        }

        [UnityTest]
        public IEnumerator SprintHeld_AttackUsesOnlyWeaponCostOnAcceptingTick_ThenSprintResumes()
        {
            yield return StartRaidPlayer();
            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 0f);
            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            var movement = _character.GetComponent<PlayerMovementNetworkController>();
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            var observer = _runner.gameObject.AddComponent<CombatTickObservationDriver>();
            _runner.AddGlobal(observer);
            bool accepted = false, sprintedDuringExecution = false, sawPendingAfterWindow = false;
            bool sprintOnAcceptance = true;
            float previousStamina = _stamina.CurrentStamina, acceptingCost = 0f, acceptingDistance = 0f;
            int rejectionSequence = movement.SprintRejectedSequence;
            observer.OnTick = () =>
            {
                if (!accepted && _combat.IsExecutingWeaponAttack)
                {
                    accepted = true;
                    sprintOnAcceptance = movement.IsSprinting;
                    acceptingCost = previousStamina - _stamina.CurrentStamina;
                    acceptingDistance = movement.LastAppliedDisplacement.magnitude;
                }
                if (_combat.HasPendingAttackRelease && !_combat.IsExecutingWeaponAttack)
                    sawPendingAfterWindow = true;
                if (_combat.IsExecutingWeaponAttack || _combat.HasPendingAttackRelease)
                    sprintedDuringExecution |= movement.IsSprinting;
                previousStamina = _stamina.CurrentStamina;
            };
            input.MoveDirection = Vector2.right;
            input.SprintHeld = true;
            yield return WaitUntil(() => movement.IsSprinting, "The fixture never started Sprint.");
            input.PrimaryHeld = true;
            yield return WaitUntil(() => accepted, "The attack was not accepted while Sprint was held.");
            input.PrimaryHeld = false;
            Assert.That(sprintOnAcceptance, Is.False);
            Assert.That(acceptingCost, Is.EqualTo(_rangedWeapon.WeaponDefinition.StaminaCost).Within(0.0001f),
                "The accepting tick must debit the full weapon cost, with no Sprint drain.");
            float walkSpeed = (float)typeof(PlayerMovementNetworkController)
                .GetField("_moveSpeed", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(movement);
            Assert.That(acceptingDistance, Is.EqualTo(walkSpeed * _runner.DeltaTime).Within(0.001f),
                "The accepting tick must retain normal locomotion, not Sprint speed.");
            yield return WaitUntil(() => !_combat.IsExecutingWeaponAttack && !_combat.HasPendingAttackRelease && movement.IsSprinting,
                "Held Sprint did not resume after execution without a new press.");
            Assert.That(sawPendingAfterWindow, Is.True, "The ranged release must outlast its execution window in this fixture.");
            Assert.That(sprintedDuringExecution, Is.False, "Pending release still counts as execution for Sprint.");
            Assert.That(movement.SprintRejectedSequence, Is.EqualTo(rejectionSequence),
                "Action incompatibility must not emit insufficient-Stamina feedback.");
        }

        [UnityTest]
        public IEnumerator ReloadWeapon_IsUnavailableAfterShotUntilReloadCompletesWithoutExtraStaminaCost()
        {
            yield return StartReloadWeapon();
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            float staminaBefore = _stamina.CurrentStamina;
            AttackPerformedEvent shot = default;
            bool observed = false;
            _combat.AttackPerformed += attack => { shot = attack; observed = true; };
            input.PrimaryHeld = true;
            yield return WaitUntil(() => _combat.HasPendingAttackRelease, "The shot was not accepted.");
            input.PrimaryHeld = false;
            Assert.That(IsReloadHandAvailable(), Is.False);
            yield return WaitUntil(() => observed && !_combat.HasPendingAttackRelease, "Shot never released.");
            yield return WaitTicks(Mathf.CeilToInt(0.3f / _runner.DeltaTime));
            Assert.That(IsReloadHandAvailable(), Is.False, "Shot Interval is zero; Reload must independently block the hand.");
            yield return WaitForReload("Reload never completed.");
            Assert.That((int)_runner.Tick, Is.GreaterThanOrEqualTo(
                shot.ReleaseTick + Mathf.CeilToInt(1.2f / _runner.DeltaTime)));
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(staminaBefore - _rangedWeapon.WeaponDefinition.StaminaCost).Within(0.0001f),
                "Reload has no Stamina cost.");
        }

        [UnityTest]
        public IEnumerator ReloadWeapon_SprintDiscardsPartialReload_AndRestartNeedsFullDuration()
        {
            yield return StartReloadWeapon();
            var movement = _character.GetComponent<PlayerMovementNetworkController>();
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            input.PrimaryHeld = true;
            yield return WaitUntil(() => _combat.HasPendingAttackRelease, "The shot was not accepted.");
            input.PrimaryHeld = false;
            yield return WaitUntil(() => !_combat.HasPendingAttackRelease && !_combat.IsExecutingWeaponAttack,
                "Execution never ended.");
            yield return WaitTicks(Mathf.CeilToInt(0.3f / _runner.DeltaTime));
            input.MoveDirection = Vector2.right;
            input.SprintHeld = true;
            yield return WaitUntil(() => movement.IsSprinting, "Sprint did not start during Reload.");
            yield return WaitTicks(Mathf.CeilToInt(1.3f / _runner.DeltaTime));
            Assert.That(IsReloadHandAvailable(), Is.False, "Reload progressed while Sprint was held.");
            int restartTick = -1;
            var observer = _runner.gameObject.AddComponent<CombatTickObservationDriver>();
            _runner.AddGlobal(observer);
            observer.OnTick = () =>
            {
                if (restartTick < 0 && !movement.IsSprinting) restartTick = _runner.Tick;
            };
            input.SprintHeld = false;
            yield return WaitUntil(() => restartTick >= 0, "Sprint did not stop.");
            yield return WaitTicks(Mathf.CeilToInt(0.95f / _runner.DeltaTime));
            Assert.That(IsReloadHandAvailable(), Is.False, "Partial Reload was preserved instead of discarded.");
            yield return WaitForReload("Reload did not restart after Sprint.");
            Assert.That((int)_runner.Tick - restartTick, Is.GreaterThanOrEqualTo(Mathf.CeilToInt(1.2f / _runner.DeltaTime)));
        }

        [UnityTest]
        public IEnumerator ReloadWeapon_SetSwitchDiscardsPartialReload_ButStowedLoadedWeaponStaysLoaded()
        {
            yield return StartReloadWeapon();
            yield return EquipThroughAuthority(_meleeWeapon, EquipmentSlot.WeaponSetBMainHand, EquipmentOperationResult.Succeeded);
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            input.PrimaryHeld = true;
            yield return WaitUntil(() => _combat.HasPendingAttackRelease, "The shot was not accepted.");
            input.PrimaryHeld = false;
            yield return WaitUntil(() => !_combat.HasPendingAttackRelease && !_combat.IsExecutingWeaponAttack,
                "Execution never ended.");
            yield return WaitTicks(Mathf.CeilToInt(0.3f / _runner.DeltaTime));
            input.SetBHeld = true;
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetB,
                "Reload incorrectly blocked a set switch after the window.");
            input.SetBHeld = false;
            yield return WaitTicks(Mathf.CeilToInt(1.3f / _runner.DeltaTime));
            int restartTick = -1;
            var observer = _runner.gameObject.AddComponent<CombatTickObservationDriver>();
            _runner.AddGlobal(observer);
            observer.OnTick = () =>
            {
                if (restartTick < 0 && _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetA) restartTick = _runner.Tick;
            };
            input.SetAHeld = true;
            yield return WaitUntil(() => restartTick >= 0, "Could not return to Set A.");
            input.SetAHeld = false;
            yield return WaitTicks(Mathf.CeilToInt(0.95f / _runner.DeltaTime));
            Assert.That(IsReloadHandAvailable(), Is.False, "Stowed or partial Reload progress was preserved.");
            yield return WaitForReload("Reload did not restart after returning to the set.");
            Assert.That((int)_runner.Tick - restartTick, Is.GreaterThanOrEqualTo(Mathf.CeilToInt(1.2f / _runner.DeltaTime)));
            input.SetBHeld = true;
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetB, "Could not stow the Loaded weapon.");
            input.SetBHeld = false;
            yield return WaitTicks(Mathf.CeilToInt(0.3f / _runner.DeltaTime));
            input.SetAHeld = true;
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetA, "Could not retrieve the Loaded weapon.");
            Assert.That(IsReloadHandAvailable(), Is.True, "A Loaded stowed weapon must remain Loaded.");
        }

        [UnityTest]
        public IEnumerator Consuming_RejectsBothHandInputsWithoutSpendingOrStartingIntervals()
        {
            yield return StartRaidPlayer();
            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 0f);
            yield return EquipThroughAuthority(_meleeWeapon, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetAOffHand, EquipmentOperationResult.Succeeded);
            var consumables = _combat.GetComponent<PlayerConsumableNetworkController>();
            Assert.That(consumables, Is.Not.Null);
            typeof(PlayerConsumableNetworkController).GetProperty("ConsumptionTimer", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(consumables, TickTimer.CreateFromSeconds(_runner, 30f));
            Assert.That(consumables.IsConsuming, Is.True);
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            var feedback = new List<CombatPresentationEvent>();
            _combat.CombatFeedbackResolved += feedback.Add;
            int attacks = 0;
            _combat.AttackPerformed += _ => attacks++;
            float stamina = _stamina.CurrentStamina;
            input.PrimaryHeld = input.SecondaryHeld = true;
            int until = _runner.Tick + 5;
            yield return WaitUntil(() => _runner.Tick >= until, "Input was not sampled.");
            Assert.That(attacks, Is.Zero);
            Assert.That(feedback.Exists(item => item.Kind == CombatFeedbackKind.AttackRejected &&
                item.AttackFailureReason == AttackFailureReason.CooldownActive), Is.False,
                "Consumption must not publish false cooldown feedback when no interval started.");
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(stamina));
            Assert.That(_combat.IsExecutingWeaponAttack, Is.False);
            Assert.That(_combat.HasPendingAttackRelease, Is.False);
            foreach (EquipmentSlot slot in new[] { EquipmentSlot.WeaponSetAMainHand, EquipmentSlot.WeaponSetAOffHand })
            {
                Assert.That(_combat.TryGetAttackStatus(slot, out PrimaryAttackStatus status), Is.True);
                Assert.That(status.IsAvailable, Is.False);
                Assert.That(status.CooldownDurationSeconds, Is.Zero);
            }
        }

        [UnityTest]
        public IEnumerator DualWield_WindowExpiresBeforeRelease_AndBothHandsKeepPendingPayloads()
        {
            yield return StartRaidPlayer();
            LootDefinition sword = Object.Instantiate(_meleeWeapon);
            WeaponDefinition weapon = Object.Instantiate(_meleeWeapon.WeaponDefinition);
            _ownedDefinitions.Add(sword);
            _ownedDefinitions.Add(weapon);
            EquipmentTestContent.SetField(weapon, "_attackReleaseSeconds", 0.8f);
            EquipmentTestContent.SetField(weapon, "_executionWindowSeconds", 0.1f);
            EquipmentTestContent.SetField(sword, "_weaponDefinition", weapon);
            _catalog = EquipmentTestContent.CreateCatalog(sword, _rangedWeapon, _greatsword,
                _helmet, _armor, _gloves, _boots, _trinket, _shield, _gem,
                _fortitudePerfect, _energyGem, _manaShard,
                _vitalityNecklace, _enduranceNecklace, _arcaneNecklace, _protectionNecklace, _mysticNecklace);
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(_receiver, "_lootCatalog", _catalog);
            yield return EquipThroughAuthority(sword, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetAOffHand, EquipmentOperationResult.Succeeded);
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            input.PrimaryHeld = true;
            yield return WaitUntil(() => _combat.IsExecutingWeaponAttack, "Main did not start.");
            input.PrimaryHeld = false;
            yield return WaitUntil(() => !_combat.IsExecutingWeaponAttack, "Window did not expire.");
            input.SecondaryHeld = true;
            var property = typeof(PlayerCombatNetworkController).GetProperty("HandAttacks", BindingFlags.Instance | BindingFlags.NonPublic);
            yield return WaitUntil(() => ((NetworkArray<WeaponHandAttackState>)property.GetValue(_combat))[1].Sequence > 0,
                "The first pending release incorrectly blocked the other hand.");
            var hands = (NetworkArray<WeaponHandAttackState>)property.GetValue(_combat);
            Assert.That((bool)hands[0].Melee.Pending, Is.True);
            Assert.That(_combat.HasPendingAttackRelease, Is.True, "Consumables must see equipped-hand pending releases.");
            Assert.That(hands[0].Melee.WeaponCatalogIndexPlusOne, Is.Not.EqualTo(hands[1].WeaponCatalogIndexPlusOne));
            Assert.That(hands[0].Melee.ReleaseTick, Is.GreaterThan((int)_runner.Tick));
            Assert.That(hands[1].Sequence, Is.GreaterThan(hands[0].Sequence));
        }

        [UnityTest]
        public IEnumerator WeaponSetSwitch_IsBlockedOnlyDuringWindow_AndDoesNotResetInterval()
        {
            yield return StartRaidPlayer();
            yield return EquipThroughAuthority(_meleeWeapon, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetBMainHand, EquipmentOperationResult.Succeeded);
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            input.PrimaryHeld = true;
            yield return WaitUntil(() => _combat.IsExecutingWeaponAttack, "Attack did not start its window.");
            input.PrimaryHeld = false;
            input.SetBHeld = true;
            int until = _runner.Tick + 2;
            yield return WaitUntil(() => _runner.Tick >= until, "Input was not sampled.");
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            input.SetBHeld = false;
            yield return WaitUntil(() => !_combat.IsExecutingWeaponAttack, "Window did not expire.");
            input.SetBHeld = true;
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetB, "Cooldown incorrectly blocked switching.");
            Assert.That(_combat.TryGetAttackStatus(EquipmentSlot.WeaponSetAMainHand, out PrimaryAttackStatus inactive), Is.True);
            Assert.That(inactive.CooldownRemainingSeconds, Is.GreaterThan(0f));
            input.SetBHeld = false;
            input.SetAHeld = true;
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetA, "Could not return to Set A.");
            Assert.That(_combat.TryGetPrimaryAttackStatus(out PrimaryAttackStatus restored), Is.True);
            Assert.That(restored.CooldownRemainingSeconds, Is.LessThanOrEqualTo(inactive.CooldownRemainingSeconds));
        }

        [UnityTest]
        public IEnumerator InsufficientStamina_RejectsBothHandsWithoutCooldownOrAttack()
        {
            yield return StartRaidPlayer();
            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 0f);
            yield return EquipThroughAuthority(_meleeWeapon, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetAOffHand, EquipmentOperationResult.Succeeded);
            Assert.That((bool)typeof(PlayerStaminaNetworkController).GetMethod("ForceDepleteForRecovery", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_stamina, null), Is.True);
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            int attacks = 0;
            _combat.AttackPerformed += _ => attacks++;
            input.PrimaryHeld = input.SecondaryHeld = true;
            int until = _runner.Tick + 5;
            yield return WaitUntil(() => _runner.Tick >= until, "Input was not sampled.");
            Assert.That(attacks, Is.Zero);
            Assert.That(_stamina.CurrentStamina, Is.Zero);
            Assert.That(_combat.IsExecutingWeaponAttack, Is.False);
            Assert.That(_combat.TryGetAttackStatus(EquipmentSlot.WeaponSetAMainHand, out PrimaryAttackStatus main), Is.True);
            Assert.That(_combat.TryGetAttackStatus(EquipmentSlot.WeaponSetAOffHand, out PrimaryAttackStatus off), Is.True);
            Assert.That(main.CooldownDurationSeconds, Is.Zero);
            Assert.That(off.CooldownDurationSeconds, Is.Zero);
        }

        [UnityTest]
        public IEnumerator DualWield_RejectsWindowWithoutCost_ThenUsesIndependentOffHandInterval()
        {
            yield return StartRaidPlayer();
            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 0f);
            yield return EquipThroughAuthority(_meleeWeapon, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetAOffHand, EquipmentOperationResult.Succeeded);
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            var events = new List<AttackPerformedEvent>();
            _combat.AttackPerformed += events.Add;
            float initialStamina = _stamina.CurrentStamina;
            input.PrimaryHeld = true;
            input.SecondaryHeld = true;
            yield return WaitUntil(() => events.Count > 0, "Neither hand attacked.");
            Assert.That(events[0].IsOffHand, Is.False, "Main wins simultaneous offensive intent.");
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(initialStamina - _meleeWeapon.WeaponDefinition.StaminaCost).Within(0.01f));
            Assert.That(_combat.TryGetAttackStatus(EquipmentSlot.WeaponSetAOffHand, out PrimaryAttackStatus blocked), Is.True);
            Assert.That(blocked.IsAvailable, Is.False);
            Assert.That(blocked.CooldownRemainingSeconds, Is.Zero);
            input.PrimaryHeld = false;
            input.SecondaryHeld = false;
            yield return WaitUntil(() => !_combat.IsExecutingWeaponAttack, "Execution Window never ended.");
            input.SecondaryHeld = true;
            yield return WaitUntil(() => events.Count >= 2, "Off Hand did not attack after the window.");
            Assert.That(events[1].IsOffHand, Is.True);
            Assert.That(events[1].WeaponCatalogIndexPlusOne, Is.Not.EqualTo(events[0].WeaponCatalogIndexPlusOne));
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(initialStamina - _meleeWeapon.WeaponDefinition.StaminaCost - _rangedWeapon.WeaponDefinition.StaminaCost).Within(0.01f));
            Assert.That(_combat.TryGetAttackStatus(EquipmentSlot.WeaponSetAMainHand, out PrimaryAttackStatus main), Is.True);
            Assert.That(main.CooldownRemainingSeconds, Is.GreaterThan(0f));
        }

        [UnityTest]
        public IEnumerator MainShield_UsesPrimaryInput_AndOffWeaponUsesSecondaryInput()
        {
            yield return StartRaidPlayer();
            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetAOffHand, EquipmentOperationResult.Succeeded);
            yield return EquipThroughAuthority(_shield, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            var shield = _character.GetComponent<PlayerShieldDefenseNetworkController>();
            input.PrimaryHeld = true;
            yield return WaitUntil(() => shield.IsDefending, "Main Hand shield ignored primary input.");
            input.PrimaryHeld = false;
            yield return WaitUntil(() => !shield.IsDefending, "Shield did not lower.");
            bool offAttacked = false;
            _combat.AttackPerformed += attack => offAttacked |= attack.IsOffHand;
            input.SecondaryHeld = true;
            yield return WaitUntil(() => offAttacked, "Off weapon did not use secondary input.");
        }

        [UnityTest]
        public IEnumerator EquipAndUnequip_MovesExactlyOneUnitForEverySlot()
        {
            yield return StartRaidPlayer();

            var expectations = new (LootDefinition Definition, EquipmentSlot Slot)[]
            {
                (_meleeWeapon, EquipmentSlot.WeaponSetAMainHand),
                (_helmet, EquipmentSlot.Helmet),
                (_armor, EquipmentSlot.Armor),
                (_gloves, EquipmentSlot.Gloves),
                (_boots, EquipmentSlot.Boots)
            };

            for (int index = 0; index < expectations.Length; index++)
            {
                (LootDefinition definition, EquipmentSlot slot) = expectations[index];
                int inventoryBefore = _receiver.GetLootAmount(definition.LootId);

                yield return Equip(definition, EquipmentOperationResult.Succeeded);

                Assert.That(_equipment.IsSlotOccupied(slot), Is.True, slot.ToString());
                Assert.That(_equipment.TryGetSlotLoot(slot, out LootEntry entry), Is.True);
                Assert.That(entry.LootId, Is.EqualTo(definition.LootId));
                Assert.That(entry.Amount, Is.EqualTo(1), "Equipment always owns a single unit.");
                Assert.That(
                    _receiver.GetLootAmount(definition.LootId),
                    Is.EqualTo(inventoryBefore - 1),
                    $"Equipping {slot} must remove exactly one unit.");
            }

            for (int index = 0; index < expectations.Length; index++)
            {
                (LootDefinition definition, EquipmentSlot slot) = expectations[index];
                int inventoryBefore = _receiver.GetLootAmount(definition.LootId);

                yield return Unequip(slot, EquipmentOperationResult.Succeeded);

                Assert.That(_equipment.IsSlotOccupied(slot), Is.False, slot.ToString());
                Assert.That(_equipment.TryGetSlotLoot(slot, out _), Is.False);
                Assert.That(
                    _receiver.GetLootAmount(definition.LootId),
                    Is.EqualTo(inventoryBefore + 1),
                    $"Unequipping {slot} must return exactly one unit.");
            }

            Assert.That(_equipment.HasAnyEquipment, Is.False);
        }

        [UnityTest]
        public IEnumerator EquipmentMutations_AreRefusedWhileDowned()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            PlayerDownedStateNetworkController downed =
                _character.GetComponent<PlayerDownedStateNetworkController>();
            Assert.That(downed.TryEnterDowned(), Is.True);

            yield return EquipThroughAuthority(_helmet, EquipmentOperationResult.PlayerUnavailable);
            yield return Unequip(
                EquipmentSlot.WeaponSetAMainHand,
                EquipmentOperationResult.PlayerUnavailable);

            Assert.That(_equipment.IsSlotOccupied(EquipmentSlot.WeaponSetAMainHand), Is.True);
            Assert.That(_equipment.IsSlotOccupied(EquipmentSlot.Helmet), Is.False);
        }

        [UnityTest]
        public IEnumerator ShieldDefense_StopsWhileDowned()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            yield return EquipThroughAuthority(
                _shield,
                EquipmentSlot.WeaponSetAOffHand,
                EquipmentOperationResult.Succeeded);
            PlayerShieldDefenseNetworkController shield =
                _character.GetComponent<PlayerShieldDefenseNetworkController>();
            PlayerDownedStateNetworkController downed =
                _character.GetComponent<PlayerDownedStateNetworkController>();
            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            input.SecondaryHeld = true;
            yield return WaitUntil(() => shield.IsDefending, "The shield never raised before Downed.");

            Assert.That(downed.TryEnterDowned(), Is.True);

            yield return WaitUntil(() => !shield.IsDefending, "The shield stayed raised while Downed.");
        }

        [UnityTest]
        public IEnumerator WeaponVisuals_AreHiddenWhileDownedAndRestoredWhenAlive()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            yield return EquipThroughAuthority(
                _shield,
                EquipmentSlot.WeaponSetAOffHand,
                EquipmentOperationResult.Succeeded);
            PlayerWeaponPresenter presenter = _character.GetComponentInChildren<PlayerWeaponPresenter>(true);
            Assert.That(presenter, Is.Not.Null);
            SpriteRenderer mainHand = ReadRenderer(presenter, "_mainHandRenderer");
            SpriteRenderer offHand = ReadRenderer(presenter, "_offHandRenderer");
            PlayerDownedStateNetworkController downed =
                _character.GetComponent<PlayerDownedStateNetworkController>();
            yield return WaitUntil(
                () => mainHand.enabled && offHand.enabled,
                "The equipped weapon and shield were not visible before Downed.");

            Assert.That(downed.TryEnterDowned(), Is.True);

            yield return WaitUntil(
                () => !mainHand.enabled && !offHand.enabled,
                "The weapon visuals stayed visible while Downed.");

            downed.ClearDownedState();

            yield return WaitUntil(
                () => mainHand.enabled && offHand.enabled,
                "The weapon visuals were not restored after Downed ended while alive.");
        }

        // The real replicated state and frame order drive the Animator here; PlayerDownedAnimationTests covers the details.
        [UnityTest]
        public IEnumerator DownedAnimation_FollowsTheReplicatedStateThroughRevive()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            Animator animator = _character.GetComponentInChildren<PlayerAnimatorView>(true).GetComponent<Animator>();
            PlayerDownedStateNetworkController downed =
                _character.GetComponent<PlayerDownedStateNetworkController>();
            SpriteRenderer mainHand = ReadRenderer(
                _character.GetComponentInChildren<PlayerWeaponPresenter>(true), "_mainHandRenderer");
            yield return WaitUntilRealtime(
                () => mainHand.enabled && IsOnEveryLayer(animator, "Idle"),
                "The player did not start in Idle with its weapon visible.", 5f);

            Assert.That(downed.TryEnterDowned(), Is.True);
            yield return WaitUntilRealtime(() => IsOnEveryLayer(animator, "Downed-Enter"), "Downed did not play Enter.", 5f);
            yield return WaitUntilRealtime(() => IsOnEveryLayer(animator, "Downed-Idle"), "Enter did not settle in Downed Idle.", 5f);

            downed.ClearDownedState();
            yield return WaitUntilRealtime(() => IsOnEveryLayer(animator, "Downed-Recover"), "The revive did not play Recover.", 5f);
            Assert.That(mainHand.enabled, Is.False, "The weapon must stay hidden during Recover.");
            yield return WaitUntilRealtime(
                () => mainHand.enabled && IsOnEveryLayer(animator, "Idle"),
                "Recover did not hand back to Idle with the weapon visible.", 5f);
        }

        private static bool IsOnEveryLayer(Animator animator, string state) =>
            animator.GetCurrentAnimatorStateInfo(0).IsName(state) &&
            animator.GetCurrentAnimatorStateInfo(1).IsName("RightHand-" + state) &&
            animator.GetCurrentAnimatorStateInfo(2).IsName("LeftHand-" + state);

        [UnityTest]
        public IEnumerator WeaponVisuals_StayHiddenWhenDownedEndsInDefeat()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            PlayerWeaponPresenter presenter = _character.GetComponentInChildren<PlayerWeaponPresenter>(true);
            SpriteRenderer mainHand = ReadRenderer(presenter, "_mainHandRenderer");
            PlayerDownedStateNetworkController downed =
                _character.GetComponent<PlayerDownedStateNetworkController>();
            var driver = _runner.gameObject.AddComponent<PlayerCombatStrategySimulationDriver>();
            _runner.AddGlobal(driver);
            yield return WaitUntil(() => mainHand.enabled, "The weapon was not visible before Downed.");
            driver.RequestDefeatCharacter(_character);
            yield return WaitUntil(() => downed.IsDowned, "The fatal hit did not leave the player Downed.");
            yield return WaitUntil(() => !mainHand.enabled, "The weapon stayed visible while Downed.");

            driver.RequestDefeatCharacter(_character);
            yield return WaitUntil(() => !_character.IsAlive, "The Downed player was not defeated.");
            Animator animator = _character.GetComponentInChildren<PlayerAnimatorView>(true).GetComponent<Animator>();
            for (int frame = 0; frame < 10; frame++)
            {
                yield return null;
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName("Downed-Recover"), Is.False,
                    "A definitive defeat must not play the get-up.");
            }

            Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName("Defeated"), Is.True);
            Assert.That(mainHand.enabled, Is.False, "A defeated player must keep its weapon hidden.");
        }

        private static SpriteRenderer ReadRenderer(PlayerWeaponPresenter presenter, string fieldName)
        {
            FieldInfo field = typeof(PlayerWeaponPresenter).GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            return (SpriteRenderer)field.GetValue(presenter);
        }

        [UnityTest]
        public IEnumerator CopyStateFrom_PreservesRaidParticipantIdsAndEquipmentOrigins()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);

            PlayerRaidLootOriginState source =
                _receiver.GetComponent<PlayerRaidLootOriginState>();
            NetworkObject restoredObject = Spawn(PlayerPrefabGuid, PlayerRef.None);
            PlayerRaidLootOriginState restored =
                restoredObject.GetComponent<PlayerRaidLootOriginState>();

            Assert.That(source, Is.Not.Null);
            Assert.That(restored, Is.Not.Null);
            PlayerLootReceiver restoredReceiver = restoredObject.GetComponent<PlayerLootReceiver>();
            EquipmentTestContent.SetField(restoredReceiver, "_lootCatalog", _catalog);
            restoredReceiver.CopyStateFrom(_receiver);
            restored.CopyStateFrom(source);
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
            {
                Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot expectedSlot), Is.True);
                Assert.That(restoredReceiver.TryGetInventorySlot(index, out LootInventorySlot actualSlot), Is.True);
                Assert.That(actualSlot, Is.EqualTo(expectedSlot));
            }

            Assert.That(
                source.TryGetInventoryEntries(_catalog, out IReadOnlyList<RaidLootOriginEntry> expected),
                Is.True);
            Assert.That(
                restored.TryGetInventoryEntries(_catalog, out IReadOnlyList<RaidLootOriginEntry> actual),
                Is.True);
            Assert.That(actual, Is.EqualTo(expected));
            Assert.That(
                source.TryGetEquipmentOrigin(EquipmentSlot.WeaponSetAMainHand, out RaidLootOrigin expectedOrigin),
                Is.True);
            Assert.That(
                restored.TryGetEquipmentOrigin(EquipmentSlot.WeaponSetAMainHand, out RaidLootOrigin actualOrigin),
                Is.True);
            Assert.That(actualOrigin, Is.EqualTo(expectedOrigin));
        }

        [UnityTest]
        public IEnumerator ArmorPiece_OnlyReachesItsOwnSlotAndLeavesTheOthersEmpty()
        {
            yield return StartRaidPlayer();

            var pieces = new (LootDefinition Definition, EquipmentSlot Slot)[]
            {
                (_helmet, EquipmentSlot.Helmet),
                (_armor, EquipmentSlot.Armor),
                (_gloves, EquipmentSlot.Gloves),
                (_boots, EquipmentSlot.Boots)
            };

            for (int index = 0; index < pieces.Length; index++)
            {
                yield return Equip(pieces[index].Definition, EquipmentOperationResult.Succeeded);
            }

            for (int index = 0; index < pieces.Length; index++)
            {
                (LootDefinition definition, EquipmentSlot expectedSlot) = pieces[index];
                Assert.That(_equipment.TryGetSlotDefinition(expectedSlot, out LootDefinition resolved), Is.True);
                Assert.That(resolved.LootId, Is.EqualTo(definition.LootId));

                EquipmentSlot[] slots = PlayerWeaponEquipmentNetworkController.AllSlots;
                for (int other = 0; other < slots.Length; other++)
                {
                    if (slots[other] == expectedSlot ||
                        !_equipment.TryGetSlotLoot(slots[other], out LootEntry occupant))
                    {
                        continue;
                    }

                    Assert.That(
                        occupant.LootId,
                        Is.Not.EqualTo(definition.LootId),
                        $"{definition.Id} leaked into {slots[other]}.");
                }
            }
        }

        [UnityTest]
        public IEnumerator OccupiedArmorSlot_RejectsASecondPieceWithoutMutatingAnyState()
        {
            yield return StartRaidPlayer();
            yield return Equip(_helmet, EquipmentOperationResult.Succeeded);

            int inventoryBefore = _receiver.GetLootAmount(_helmet.LootId);
            int revisionBefore = _equipment.ObservedEquipmentRevision;
            Assert.That(inventoryBefore, Is.GreaterThan(0), "The fixture must own a spare helmet.");
            Assert.That(_equipment.CanEquip(_helmet.LootId, EquipmentSlot.Helmet), Is.False);

            // The client-side guard already refuses, so drive the authority path directly to
            // prove the rejection is authoritative and not merely a UI convenience.
            yield return EquipThroughAuthority(_helmet, EquipmentOperationResult.SlotOccupied);

            Assert.That(_receiver.GetLootAmount(_helmet.LootId), Is.EqualTo(inventoryBefore));
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(revisionBefore));
            Assert.That(_equipment.TryGetSlotLoot(EquipmentSlot.Helmet, out LootEntry entry), Is.True);
            Assert.That(entry.LootId, Is.EqualTo(_helmet.LootId));
        }

        [UnityTest]
        public IEnumerator NonEquippableLoot_IsRejectedWithoutMutatingAnyState()
        {
            yield return StartRaidPlayer();

            int inventoryBefore = _receiver.GetLootAmount(_trinket.LootId);
            int revisionBefore = _equipment.ObservedEquipmentRevision;

            Assert.That(_equipment.CanEquip(_trinket.LootId, EquipmentSlot.WeaponSetAMainHand), Is.False);
            Assert.That(_equipment.TryRequestEquip(_trinket.LootId, EquipmentSlot.WeaponSetAMainHand), Is.False);
            yield return EquipThroughAuthority(_trinket, EquipmentOperationResult.InvalidEquipment);

            Assert.That(_receiver.GetLootAmount(_trinket.LootId), Is.EqualTo(inventoryBefore));
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(revisionBefore));
            Assert.That(_equipment.HasAnyEquipment, Is.False);
        }

        [UnityTest]
        public IEnumerator WeaponWithUnmetRequirements_IsRejectedByAuthorityWithoutMutation()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 5));

            int inventoryBefore = _receiver.GetLootAmount(_greatsword.LootId);
            int revisionBefore = _equipment.ObservedEquipmentRevision;

            Assert.That(_equipment.CanEquip(_greatsword.LootId, EquipmentSlot.WeaponSetAMainHand), Is.False);
            Assert.That(_equipment.TryRequestEquip(_greatsword.LootId, EquipmentSlot.WeaponSetAMainHand), Is.False);
            yield return EquipThroughAuthority(
                _greatsword,
                EquipmentOperationResult.AttributeRequirementsNotMet);

            Assert.That(_receiver.GetLootAmount(_greatsword.LootId), Is.EqualTo(inventoryBefore));
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(revisionBefore));
            Assert.That(_equipment.HasAnyEquipment, Is.False);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.None));
        }

        [UnityTest]
        public IEnumerator WeaponWithSatisfiedRequirements_CanEquipAndBecomeActive()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));

            yield return Equip(_greatsword, EquipmentOperationResult.Succeeded);

            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            Assert.That(
                _equipment.TryGetEquippedDefinition(out LootDefinition equipped),
                Is.True);
            Assert.That(equipped, Is.SameAs(_greatsword));
        }

        [UnityTest]
        public IEnumerator RuntimeAttributeOverride_DrivesRequirementsScalingAndReset()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 5));

            Assert.That(
                _equipment.CanEquip(_greatsword.LootId, EquipmentSlot.WeaponSetAMainHand),
                Is.False);
            Assert.That(_attributeOverride.RequestAdjustment(CharacterAttribute.Strength, 5), Is.True);
            yield return WaitUntil(
                () => TryGetEffectiveStrength(out int value) && value == 10,
                "The first authoritative Strength override was not applied.");
            Assert.That(_attributeOverride.RequestAdjustment(CharacterAttribute.Strength, 5), Is.True);
            yield return WaitUntil(
                () => TryGetEffectiveStrength(out int value) && value == 15,
                "Persistent Strength 5 plus the runtime +10 did not produce 15.");

            Assert.That(
                _equipment.CanEquip(_greatsword.LootId, EquipmentSlot.WeaponSetAMainHand),
                Is.True);
            yield return Equip(_greatsword, EquipmentOperationResult.Succeeded);
            // The production Longsword (1eb624c75) deals its base 45 and carries no offensive scaling coefficient.
            AssertRuntimeParameters(
                _equipment.GetComponent<MeleeAttack>(),
                45f,
                DamageType.Physical,
                1.4f,
                2f,
                10f);

            Assert.That(_attributeOverride.RequestAdjustment(CharacterAttribute.Strength, 5), Is.True);
            yield return WaitUntil(
                () => TryGetEffectiveStrength(out int value) && value == 20,
                "Effective Strength 20 was not applied.");
            yield return WaitUntil(
                () => TryGetRuntimeDamage(_equipment.GetComponent<MeleeAttack>(), out float damage) &&
                    Mathf.Approximately(damage, 45f),
                "The active weapon did not stay valid with its unscaled damage after Strength 20.");

            Assert.That(_attributeOverride.RequestReset(CharacterAttribute.Strength), Is.True);
            yield return WaitUntil(
                () => TryGetEffectiveStrength(out int value) && value == 5 &&
                    _equipment.ActiveWeaponSetSlot == WeaponSetSlot.None,
                "Reset did not restore persistent Strength and invalidate the active weapon.");
            Assert.That(
                _participant.TryGetPersistentCharacterAttributeState(out CharacterAttributeState persistent),
                Is.True);
            Assert.That(persistent.Strength, Is.EqualTo(5));
        }

        [UnityTest]
        public IEnumerator PreparedWeaponWithUnmetRequirements_IsRejectedBeforeInventoryMutation()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 5));
            int inventoryBefore = _receiver.GetLootAmount(_greatsword.LootId);
            int revisionBefore = _equipment.ObservedEquipmentRevision;
            var reserved = new[] { new LootEntry(_greatsword.LootId, inventoryBefore) };
            var indices = new[] { 1, 0, 0, 0, 0, 0, 0, 0, 0 };

            Assert.That(
                _equipment.TryInitializePreparedEquipment(reserved, indices, WeaponSetSlot.SetA, out string error),
                Is.False);
            Assert.That(error, Does.Contain("attribute requirements"));
            Assert.That(_receiver.GetLootAmount(_greatsword.LootId), Is.EqualTo(inventoryBefore));
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(revisionBefore));
            Assert.That(_equipment.HasAnyEquipment, Is.False);
        }

        [UnityTest]
        public IEnumerator UnequipWithFullInventory_LeavesInventoryAndEquipmentUnchanged()
        {
            yield return StartRaidPlayer();
            yield return Equip(_helmet, EquipmentOperationResult.Succeeded);

            // Shrink the inventory to a capacity it already fills, so returning the helmet would
            // need a new stack that cannot fit.
            yield return SyncInventory(new[]
            {
                new LootEntry(_meleeWeapon.LootId, 1),
                new LootEntry(_trinket.LootId, 1)
            });
            EquipmentTestContent.SetField(_receiver, "_slotCapacity", _receiver.OccupiedSlotCount);

            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(_receiver.SlotCapacity));
            Assert.That(_receiver.GetLootAmount(_helmet.LootId), Is.Zero);
            int revisionBefore = _equipment.ObservedEquipmentRevision;
            IReadOnlyList<LootEntry> inventoryBefore = _receiver.GetLootContent();
            int distinctBefore = inventoryBefore.Count;

            yield return Unequip(EquipmentSlot.Helmet, EquipmentOperationResult.InventoryFull);

            Assert.That(_receiver.GetLootContent().Count, Is.EqualTo(distinctBefore));
            Assert.That(_receiver.GetLootAmount(_helmet.LootId), Is.Zero);
            Assert.That(_equipment.IsSlotOccupied(EquipmentSlot.Helmet), Is.True);
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(revisionBefore));
        }

        [UnityTest]
        public IEnumerator SecondMainHand_FillsTheOtherWeaponSetAndKeepsTheActiveOne()
        {
            yield return StartRaidPlayer();

            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));

            yield return Equip(_rangedWeapon, EquipmentOperationResult.Succeeded);

            Assert.That(_equipment.TryGetSlotLoot(EquipmentSlot.WeaponSetAMainHand, out LootEntry first), Is.True);
            Assert.That(first.LootId, Is.EqualTo(_meleeWeapon.LootId), "The first weapon was replaced.");
            Assert.That(_equipment.TryGetSlotLoot(EquipmentSlot.WeaponSetBMainHand, out LootEntry second), Is.True);
            Assert.That(second.LootId, Is.EqualTo(_rangedWeapon.LootId));
            Assert.That(
                _equipment.ActiveWeaponSetSlot,
                Is.EqualTo(WeaponSetSlot.SetA),
                "Inserting an inactive weapon must not change the active selection.");

            // Explicit targeting replaces only the requested Set's Main Hand.
            yield return EquipThroughAuthority(
                _meleeWeapon,
                EquipmentSlot.WeaponSetAMainHand,
                EquipmentOperationResult.Succeeded);
        }

        [UnityTest]
        public IEnumerator AddressedEquip_SecondSameOriginStackLeavesFirstUntouched()
        {
            yield return StartRaidPlayer();
            LogAssert.ignoreFailingMessages = false;
            yield return SyncInventory(new[] { new LootEntry(_meleeWeapon.LootId, 2) });
            Assert.That(_receiver.TryGetInventorySlot(0, out LootInventorySlot first), Is.True);
            int revision = _receiver.Revision;

            yield return EquipInventorySlot(1, revision, EquipmentOperationResult.Succeeded);

            Assert.That(_receiver.TryGetInventorySlot(0, out LootInventorySlot remainingFirst), Is.True);
            Assert.That(remainingFirst, Is.EqualTo(first));
            Assert.That(_receiver.TryGetInventorySlot(1, out LootInventorySlot second), Is.True);
            Assert.That(second.IsEmpty, Is.True);
            Assert.That(_receiver.Revision, Is.EqualTo(revision + 1));
            Assert.That(_receiver.GetLootAmount(_meleeWeapon.LootId), Is.EqualTo(1));
            Assert.That(_equipment.TryGetSlotLoot(EquipmentSlot.WeaponSetAMainHand, out LootEntry equipped), Is.True);
            Assert.That(equipped.LootId, Is.EqualTo(_meleeWeapon.LootId));
        }

        [UnityTest]
        public IEnumerator AddressedEquip_UsesSecondStacksParticipantOriginNotCanonicalFirst()
        {
            yield return StartRaidPlayer();
            LogAssert.ignoreFailingMessages = false;
            yield return SyncInventory(new[] { new LootEntry(_meleeWeapon.LootId, 1) });
            Assert.That(_receiver.TryGetInventorySlot(0, out LootInventorySlot first), Is.True);
            yield return InSlotSimulation(() => GrantSlotTestLoot(_meleeWeapon.LootId, playerOrigin: 2));

            yield return EquipInventorySlot(1, _receiver.Revision, EquipmentOperationResult.Succeeded);

            Assert.That(_receiver.TryGetInventorySlot(0, out LootInventorySlot remainingFirst), Is.True);
            Assert.That(remainingFirst, Is.EqualTo(first));
            Assert.That(_receiver.TryGetInventorySlot(1, out LootInventorySlot second), Is.True);
            Assert.That(second.IsEmpty, Is.True);
            Assert.That(_equipment.TryGetSlotRaidOrigin(EquipmentSlot.WeaponSetAMainHand, out RaidLootOrigin origin), Is.True);
            Assert.That(origin.PlayerParticipantId.Value, Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator AddressedEquip_RevisionChangedAfterSendRejectsWithoutRetargeting()
        {
            yield return StartRaidPlayer();
            LogAssert.ignoreFailingMessages = false;
            yield return SyncInventory(new[] { new LootEntry(_meleeWeapon.LootId, 2) });
            Assert.That(_receiver.TryGetInventorySlot(0, out LootInventorySlot first), Is.True);
            Assert.That(_receiver.TryGetInventorySlot(1, out LootInventorySlot second), Is.True);
            int revision = _receiver.Revision;
            int equipmentRevision = _equipment.ObservedEquipmentRevision;

            // The local envelope is valid when sent; a different Inventory mutation in the
            // same simulation action makes it stale before the queued authority request runs.
            yield return EquipInventorySlot(1, revision, EquipmentOperationResult.InvalidRequest,
                afterSent: () => GrantSlotTestLoot(_trinket.LootId, playerOrigin: 2));

            Assert.That(_receiver.TryGetInventorySlot(0, out LootInventorySlot remainingFirst), Is.True);
            Assert.That(_receiver.TryGetInventorySlot(1, out LootInventorySlot remainingSecond), Is.True);
            Assert.That(remainingFirst, Is.EqualTo(first));
            Assert.That(remainingSecond, Is.EqualTo(second));
            Assert.That(_receiver.Revision, Is.EqualTo(revision + 1), "Only the unrelated grant may advance Inventory.");
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(equipmentRevision));
            Assert.That(_equipment.IsSlotOccupied(EquipmentSlot.WeaponSetAMainHand), Is.False);
            Assert.That(_equipment.HasRequestInFlight, Is.False);
        }

        [UnityTest]
        public IEnumerator FullInventory_WeaponReplacementUsesOutgoingPhysicalSlot()
        {
            yield return StartRaidPlayer();
            LogAssert.ignoreFailingMessages = false;
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            yield return SyncInventory(new[] { new LootEntry(_rangedWeapon.LootId, 1), new LootEntry(_trinket.LootId, 1) });
            EquipmentTestContent.SetField(_receiver, "_slotCapacity", 2);
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(2));

            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);

            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(2));
            Assert.That(_receiver.GetLootAmount(_rangedWeapon.LootId), Is.Zero);
            Assert.That(_receiver.GetLootAmount(_meleeWeapon.LootId), Is.EqualTo(1));
            Assert.That(_receiver.GetLootAmount(_trinket.LootId), Is.EqualTo(1));
            Assert.That(_equipment.TryGetSlotLoot(EquipmentSlot.WeaponSetAMainHand, out LootEntry equipped), Is.True);
            Assert.That(equipped.LootId, Is.EqualTo(_rangedWeapon.LootId));
            Assert.That(_equipment.TryGetSlotRaidOrigin(EquipmentSlot.WeaponSetAMainHand, out RaidLootOrigin origin), Is.True);
            Assert.That(origin.PlayerParticipantId.Value, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator FullInventory_TwoHandDisplacementRejectsWithoutPartialMutation()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            LogAssert.ignoreFailingMessages = false;
            yield return EquipThroughAuthority(_meleeWeapon, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetAOffHand, EquipmentOperationResult.Succeeded);
            yield return SyncInventory(new[] { new LootEntry(_greatsword.LootId, 1), new LootEntry(_trinket.LootId, 1) });
            EquipmentTestContent.SetField(_receiver, "_slotCapacity", 2);
            Assert.That(PlayerExpeditionLootSnapshot.TryCapture(_receiver, _equipment,
                out PlayerExpeditionLootSnapshot before, out string error), Is.True, error);
            int inventoryRevision = _receiver.Revision;
            int equipmentRevision = _equipment.ObservedEquipmentRevision;

            yield return EquipThroughAuthority(_greatsword, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.InventoryFull);

            Assert.That(before.MatchesCurrent(_receiver, _equipment, out error), Is.True, error);
            Assert.That(_receiver.Revision, Is.EqualTo(inventoryRevision));
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(equipmentRevision));
        }

        [UnityTest]
        public IEnumerator TwoHandedWeapon_DisplacesBothHandsWithoutChangingTheOtherSet()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));

            Assert.That(
                _equipment.TryRequestEquip(_meleeWeapon.LootId, EquipmentSlot.WeaponSetAMainHand),
                Is.True);
            yield return AwaitResolution(EquipmentOperationResult.Succeeded);
            Assert.That(
                _equipment.TryRequestEquip(_rangedWeapon.LootId, EquipmentSlot.WeaponSetAOffHand),
                Is.True);
            yield return AwaitResolution(EquipmentOperationResult.Succeeded);
            Assert.That(
                _equipment.TryRequestEquip(_meleeWeapon.LootId, EquipmentSlot.WeaponSetBMainHand),
                Is.True);
            yield return AwaitResolution(EquipmentOperationResult.Succeeded);

            yield return EquipThroughAuthority(
                _greatsword,
                EquipmentSlot.WeaponSetAMainHand,
                EquipmentOperationResult.Succeeded);

            Assert.That(
                _equipment.TryGetSlotLoot(EquipmentSlot.WeaponSetAMainHand, out LootEntry setAMain),
                Is.True);
            Assert.That(setAMain.LootId, Is.EqualTo(_greatsword.LootId));
            Assert.That(_equipment.IsSlotOccupied(EquipmentSlot.WeaponSetAOffHand), Is.False);
            Assert.That(
                _equipment.TryGetSlotLoot(EquipmentSlot.WeaponSetBMainHand, out LootEntry setBMain),
                Is.True);
            Assert.That(setBMain.LootId, Is.EqualTo(_meleeWeapon.LootId));
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            Assert.That(ResolveActiveWeapon().LootId, Is.EqualTo(_greatsword.LootId));
            Assert.That(_receiver.GetLootAmount(_meleeWeapon.LootId), Is.EqualTo(1));
            Assert.That(_receiver.GetLootAmount(_rangedWeapon.LootId), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator ArmorMutations_NeverReconfigureTheActiveAttack()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);

            Assert.That(_combat.TryGetPrimaryAttackStatus(out _), Is.True);
            LootDefinition activeBefore = ResolveActiveWeapon();

            yield return Equip(_helmet, EquipmentOperationResult.Succeeded);
            yield return Equip(_boots, EquipmentOperationResult.Succeeded);
            yield return Unequip(EquipmentSlot.Helmet, EquipmentOperationResult.Succeeded);

            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            Assert.That(ResolveActiveWeapon(), Is.SameAs(activeBefore));
            Assert.That(_combat.TryGetPrimaryAttackStatus(out _), Is.True);
        }

        [UnityTest]
        public IEnumerator ArmorMutations_RebuildRuntimeStatisticsAndPreserveCurrentResources()
        {
            yield return StartRaidPlayer();

            AssertRuntimeStatistics(100, 100, 100, 0, 0);
            Assert.That(_character.Health, Is.EqualTo(100f));
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(100f));

            yield return Equip(_helmet, EquipmentOperationResult.Succeeded);
            AssertRuntimeStatistics(120, 100, 100, 10, 1);
            Assert.That(_character.Health, Is.EqualTo(100f), "Increasing Max Health must not heal.");

            HealResult heal = _character.ApplyHealing(new HealRequest(20f));
            Assert.That(heal.Success, Is.True);
            Assert.That(_character.Health, Is.EqualTo(120f));

            yield return Unequip(EquipmentSlot.Helmet, EquipmentOperationResult.Succeeded);
            yield return WaitUntil(
                () => Mathf.Approximately(_character.Health, 100f),
                "Removing a Health bonus did not clamp current Health.");
            AssertRuntimeStatistics(100, 100, 100, 0, 0);

            yield return Equip(_armor, EquipmentOperationResult.Succeeded);
            AssertRuntimeStatistics(100, 130, 100, 20, 2);
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(100f), "Increasing Max Stamina must not recover.");

            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 10_000f);
            EquipmentTestContent.SetField(_stamina, "_regenerationDelaySeconds", 0f);
            yield return WaitUntil(
                () => Mathf.Approximately(_stamina.CurrentStamina, 130f),
                "The fixture could not raise current Stamina to the equipment-adjusted maximum.");

            yield return Unequip(EquipmentSlot.Armor, EquipmentOperationResult.Succeeded);
            yield return WaitUntil(
                () => Mathf.Approximately(_stamina.CurrentStamina, 100f),
                "Removing a Stamina bonus did not clamp current Stamina.");

            yield return Equip(_gloves, EquipmentOperationResult.Succeeded);
            AssertRuntimeStatistics(100, 100, 140, 3, 30);
        }

        // ---- TASK-345 T2 (S2 Fortaleza/Energía/Maná, S3, S4): socketed gems move the maxima, the current value never refills ----

        [UnityTest]
        public IEnumerator GemmedArmor_RaisesHealthAndStaminaMaxima_WithoutRefill_AndRemovalClampsTheCurrentValue()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 0f);
            EquipmentUnitNetworkData helmet = GemRecord(GemSocketPieceKind.Helmet, 1, 0, _fortitudePerfect);
            EquipmentUnitNetworkData armor = GemRecord(GemSocketPieceKind.Chest, 5, 0, _energyGem, _manaShard);
            yield return ReceiveUnit(_helmet, helmet);
            yield return ReceiveUnit(_armor, armor);

            yield return EquipFromBackpack(_helmet, EquipmentSlot.Helmet, FindUnitSlot(_helmet, helmet));
            AssertRuntimeStatistics(100 + 20 + 30, 100, 100, 10, 1);
            Assert.That(_character.Health, Is.EqualTo(100f), "Equipping a Fortaleza gem must not heal.");
            Assert.That(_character.ApplyHealing(new HealRequest(50f)).Success, Is.True);
            Assert.That(_character.Health, Is.EqualTo(150f));

            yield return EquipFromBackpack(_armor, EquipmentSlot.Armor, FindUnitSlot(_armor, armor));
            AssertRuntimeStatistics(150, 100 + 30 + 25, 100 + 36, 30, 3);
            Assert.That(_character.Health, Is.EqualTo(150f), "A maximum that does not drop keeps the current value.");
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(100f), "Equipping an Energía gem must not recover Stamina.");

            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 10_000f);
            EquipmentTestContent.SetField(_stamina, "_regenerationDelaySeconds", 0f);
            yield return WaitUntil(() => Mathf.Approximately(_stamina.CurrentStamina, 155f),
                "The fixture could not raise Stamina to the gem-adjusted maximum.");
            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 0f);

            yield return Unequip(EquipmentSlot.Armor, EquipmentOperationResult.Succeeded);
            AssertRuntimeStatistics(150, 100, 100, 10, 1);
            yield return WaitUntil(() => Mathf.Approximately(_stamina.CurrentStamina, 100f),
                "Removing the Energía gem did not clamp the current Stamina to the lower maximum.");

            yield return Unequip(EquipmentSlot.Helmet, EquipmentOperationResult.Succeeded);
            AssertRuntimeStatistics(100, 100, 100, 0, 0);
            yield return WaitUntil(() => Mathf.Approximately(_character.Health, 100f),
                "Removing the Fortaleza gem did not clamp the current Health to the lower maximum.");
        }

        [UnityTest]
        public IEnumerator GemmedArmor_RaisesTheManaMaximum_WithoutRefill_AndRemovalClampsTheCurrentMana()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(Array.Empty<LootEntry>());
            var mana = _playerObject.GetComponent<PlayerManaNetworkController>();
            Assert.That(_participant.TrySetCurrentAvatar(_playerObject), Is.True);
            yield return WaitUntil(() => mana.IsInitialized, "Mana never initialized.");
            Assert.That(mana.CurrentMana, Is.EqualTo(100f));
            EquipmentUnitNetworkData gloves = GemRecord(GemSocketPieceKind.Gloves, 2, 0, _manaShard, _manaShard);
            yield return ReceiveUnit(_gloves, gloves);

            yield return EquipFromBackpack(_gloves, EquipmentSlot.Gloves, FindUnitSlot(_gloves, gloves));

            AssertRuntimeStatistics(100, 100, 100 + 40 + 72, 3, 30);
            Assert.That(mana.TryGetMaximumMana(out float raised), Is.True);
            Assert.That(raised, Is.EqualTo(212f));
            yield return WaitTicks(3);
            Assert.That(mana.CurrentMana, Is.EqualTo(100f), "Equipping Maná gems must not refill Mana.");

            yield return InSlotSimulation(() => Assert.That(mana.TryRestore(1000f), Is.True));
            Assert.That(mana.CurrentMana, Is.EqualTo(212f));

            yield return Unequip(EquipmentSlot.Gloves, EquipmentOperationResult.Succeeded);
            yield return WaitUntil(() => Mathf.Approximately(mana.CurrentMana, 100f),
                "Removing the Maná gems did not clamp the current Mana to the lower maximum.");
        }

        [UnityTest]
        public IEnumerator WeaponSetGems_ApplyOnlyWhileTheirSetIsActive_AndSwitchingNeverRefills()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 0f);
            EquipmentUnitNetworkData setA = GemRecord(GemSocketPieceKind.Weapon, 2, 0, _fortitudePerfect);
            EquipmentUnitNetworkData setB = GemRecord(GemSocketPieceKind.Weapon, 2, 0, _energyGem);
            yield return ReceiveUnit(_meleeWeapon, setA);
            yield return ReceiveUnit(_meleeWeapon, setB);
            yield return EquipFromBackpack(_meleeWeapon, EquipmentSlot.WeaponSetAMainHand, FindUnitSlot(_meleeWeapon, setA));
            yield return EquipFromBackpack(_meleeWeapon, EquipmentSlot.WeaponSetBMainHand, FindUnitSlot(_meleeWeapon, setB));
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));

            AssertRuntimeStatistics(130, 100, 100, 0, 0);
            Assert.That(_character.ApplyHealing(new HealRequest(30f)).Success, Is.True);
            Assert.That(_character.Health, Is.EqualTo(130f));

            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            input.SetBHeld = true;
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetB, "Could not switch to Set B.");
            input.SetBHeld = false;
            AssertRuntimeStatistics(100, 125, 100, 0, 0);
            yield return WaitUntil(() => Mathf.Approximately(_character.Health, 100f),
                "Leaving the Fortaleza set did not clamp the current Health.");
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(100f), "Entering the Energía set must not recover Stamina.");

            input.SetAHeld = true;
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetA, "Could not return to Set A.");
            input.SetAHeld = false;
            AssertRuntimeStatistics(130, 100, 100, 0, 0);
            yield return WaitTicks(3);
            Assert.That(_character.Health, Is.EqualTo(100f), "Returning to the Fortaleza set must not heal.");
        }

        // Doc 25 section 8: "al cambiar el máximo se conserva el valor actual absoluto, limitado al nuevo máximo, sin recarga gratuita".
        [UnityTest]
        public IEnumerator WeaponSetShieldFortitude_SwitchingSetsClampsHealthToTheLowerMaximum_AndSwitchingBackNeverRefills()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(new[] { new LootEntry(_meleeWeapon.LootId, 2) });
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded); // Set A main hand, no gems
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded); // Set B main hand, no gems
            EquipmentUnitNetworkData shieldRecord = GemRecord(GemSocketPieceKind.Shield, 2, 0, _fortitudePerfect);
            yield return ReceiveUnit(_shield, shieldRecord);
            yield return EquipFromBackpack(_shield, EquipmentSlot.WeaponSetAOffHand, FindUnitSlot(_shield, shieldRecord));
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));

            // Set A: 75 + 5 * 5 + 30 (perfect Fortaleza on the active shield) = 130; fill Health to it.
            AssertRuntimeStatistics(130, 100, 100, 0, 0);
            Assert.That(_character.ApplyHealing(new HealRequest(30f)).Success, Is.True);
            Assert.That(_character.Health, Is.EqualTo(130f));

            var input = _runner.gameObject.AddComponent<SecondaryActionInputDriver>();
            _runner.AddCallbacks(input);
            input.SetBHeld = true;
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetB, "Could not switch to Set B.");
            input.SetBHeld = false;
            AssertRuntimeStatistics(100, 100, 100, 0, 0);
            yield return WaitUntil(() => Mathf.Approximately(_character.Health, 100f),
                "Leaving the Fortaleza set did not clamp the current Health to the new maximum.");
            Assert.That(_character.Health, Is.EqualTo(_character.MaxHealth));

            input.SetAHeld = true;
            yield return WaitUntil(() => _equipment.ActiveWeaponSetSlot == WeaponSetSlot.SetA, "Could not return to Set A.");
            input.SetAHeld = false;
            AssertRuntimeStatistics(130, 100, 100, 0, 0);
            yield return WaitTicks(3);
            Assert.That(_character.Health, Is.EqualTo(100f), "Returning to the Fortaleza set must not heal.");
            Assert.That(_character.MaxHealth, Is.EqualTo(130f));
        }

        [UnityTest]
        public IEnumerator SpawnHealth_WithConfirmedVitality_StartsAtTheDerivedMaximum()
        {
            // Vitality 9 derives 75 + 5 * 9 = 120; the prefab fallback (100) must never be the start value.
            yield return StartRaidPlayer(CreateAttributes(strength: 5, vitality: 9, resistance: 7));

            AssertRuntimeStatistics(120, 110, 100, 0, 0);
            yield return WaitUntil(
                () => Mathf.Approximately(_character.Health, 120f),
                "Raid spawn Health did not start at the Vitality-derived maximum.");
            yield return WaitTicks(5);

            Assert.That(_character.Health, Is.EqualTo(120f));
            Assert.That(_character.MaxHealth, Is.EqualTo(120f));
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(110f), "Stamina must start at its derived maximum.");
        }

        // The avatar derives its statistics inside its own Spawned, which can run before the Equipment controller's: the gem
        // effects must still resolve then, or the avatar would start from the prefab fallback maximum (TASK-345 T2).
        [UnityTest]
        public IEnumerator SpawnHealth_GemEffectsResolveDuringSpawn_SoTheAvatarNeverStartsFromTheFallback()
        {
            var warnings = new List<string>();
            Application.LogCallback capture = (message, _, type) =>
            {
                if (type == UnityEngine.LogType.Warning && message.Contains("fallback maximum Health"))
                {
                    warnings.Add(message);
                }
            };
            Application.logMessageReceived += capture;
            try
            {
                yield return StartRaidPlayer(CreateAttributes(strength: 5, vitality: 9));

                Assert.That(warnings, Is.Empty, "Statistics must be resolvable at spawn, with the gem effects included.");
                Assert.That(_character.Health, Is.EqualTo(120f), "Spawn Health is the derived maximum, never the prefab fallback.");
                Assert.That(_equipment.TryGetGemEffects(out GemEffectTotals totals), Is.True);
                Assert.That(totals, Is.EqualTo(GemEffectTotals.None));
            }
            finally
            {
                Application.logMessageReceived -= capture;
            }
        }

        [UnityTest]
        public IEnumerator SpawnHealth_WhenStatisticsResolveAfterSpawned_InitializesOnceAtTheDerivedMaximum()
        {
            var warnings = new List<string>();
            Application.LogCallback capture = (message, _, type) =>
            {
                if (type == UnityEngine.LogType.Warning && message.Contains("fallback maximum Health"))
                {
                    warnings.Add(message);
                }
            };
            Application.logMessageReceived += capture;
            try
            {
                yield return StartRaidPlayer(CreateAttributes(strength: 5, vitality: 9), deferParticipantLink: true);
                Assert.That(_character.TryGetRuntimeStatistics(out _), Is.False,
                    "The fixture must start without resolvable statistics.");
                Assert.That(_character.Health, Is.EqualTo(100f), "Unresolved statistics start with the prefab fallback.");

                LinkParticipant();
                yield return WaitUntil(
                    () => TryGetRuntimeStatistics(out PlayerRuntimeStatistics statistics) &&
                        statistics.MaximumHealth == 120,
                    "Statistics never became resolvable after the participant link was set.");
                yield return WaitUntil(
                    () => Mathf.Approximately(_character.Health, 120f),
                    "Health stayed at the fallback after statistics resolved.");

                Assert.That(ApplyDamage(50f, DamageType.TrueDamage).IsApplied, Is.True);
                Assert.That(_character.Health, Is.EqualTo(70f));
                yield return WaitTicks(10);

                Assert.That(_character.Health, Is.EqualTo(70f), "Health must be initialized from statistics exactly once.");
                Assert.That(warnings, Has.Count.EqualTo(1), "The fallback spawn must warn exactly once.");
            }
            finally
            {
                Application.logMessageReceived -= capture;
            }
        }

        [UnityTest]
        public IEnumerator SpawnHealth_DamageBeforeStatisticsResolve_IsNotOverwrittenByInitialization()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 5, vitality: 9), deferParticipantLink: true);
            Assert.That(ApplyDamage(30f, DamageType.TrueDamage).IsApplied, Is.True);
            Assert.That(_character.Health, Is.EqualTo(70f));

            LinkParticipant();
            yield return WaitUntil(
                () => TryGetRuntimeStatistics(out _),
                "Statistics never became resolvable after the participant link was set.");
            yield return WaitTicks(10);

            Assert.That(_character.Health, Is.EqualTo(70f), "Damage taken before resolution must be preserved.");
        }

        [UnityTest]
        public IEnumerator EquippedArmor_MitigatesOnlyCompatibleDamageTypes()
        {
            yield return StartRaidPlayer();
            yield return Equip(_helmet, EquipmentOperationResult.Succeeded);

            DamageResult physical = ApplyDamage(50f, DamageType.Physical);
            DamageResult magical = ApplyDamage(25f, DamageType.Magical);
            DamageResult trueDamage = ApplyDamage(1f, DamageType.TrueDamage);

            Assert.That(physical.AppliedDamage, Is.EqualTo(45f));
            Assert.That(magical.AppliedDamage, Is.EqualTo(24f));
            Assert.That(trueDamage.AppliedDamage, Is.EqualTo(1f));
            Assert.That(_character.Health, Is.EqualTo(30f));
        }

        [UnityTest]
        public IEnumerator EffectiveAttributeRevision_InvalidatesFinalStatisticsWithoutEquipmentChange()
        {
            yield return StartRaidPlayer();
            // Passive regeneration would fill the raised maximum on its own and hide what the revision itself does.
            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 0f);
            int equipmentRevision = _equipment.ObservedEquipmentRevision;

            Assert.That(_attributeOverride.RequestAdjustment(CharacterAttribute.Vitality, 5), Is.True);
            yield return WaitUntil(
                () => TryGetRuntimeStatistics(out PlayerRuntimeStatistics statistics) &&
                    statistics.MaximumHealth == 125,
                "A Vitality revision did not invalidate final runtime statistics.");

            Assert.That(_attributeOverride.RequestAdjustment(CharacterAttribute.Resistance, 5), Is.True);
            yield return WaitUntil(
                () => TryGetRuntimeStatistics(out PlayerRuntimeStatistics statistics) &&
                    statistics.MaximumStamina == 125,
                "A Resistance revision did not invalidate final runtime statistics.");

            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(equipmentRevision));
            Assert.That(_character.Health, Is.EqualTo(100f), "Increasing Vitality must not heal.");
            Assert.That(_stamina.CurrentStamina, Is.EqualTo(100f), "Increasing Resistance must not recover Stamina.");
        }

        [UnityTest]
        public IEnumerator UnequippingTheActiveWeapon_FallsBackToTheOtherValidWeaponSet()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            AssertRuntimeParameters(
                _equipment.GetComponent<MeleeAttack>(),
                30f,
                DamageType.Physical,
                1f,
                1.5f,
                5f);
            yield return Equip(_rangedWeapon, EquipmentOperationResult.Succeeded);

            AssertRuntimeParameters(
                _equipment.GetComponent<RangedAttack>(),
                0f,
                DamageType.Physical,
                0f,
                0f,
                0f);

            yield return Unequip(EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);

            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetB));
            Assert.That(ResolveActiveWeapon().LootId, Is.EqualTo(_rangedWeapon.LootId));
            AssertRuntimeParameters(
                _equipment.GetComponent<RangedAttack>(),
                22f,
                DamageType.Magical,
                0.7f,
                5f,
                0f);

            yield return Unequip(EquipmentSlot.WeaponSetBMainHand, EquipmentOperationResult.Succeeded);

            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.None));
            Assert.That(_equipment.HasAnyWeapon, Is.False);
            Assert.That(_combat.TryGetPrimaryAttackStatus(out _), Is.False);
        }

        [UnityTest]
        public IEnumerator RebuildingForTheRemainingWeapon_DoesNotShareIntervalsAcrossSets()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            yield return Equip(_rangedWeapon, EquipmentOperationResult.Succeeded);

            _cooldownDriver.Target = _combat;
            _cooldownDriver.RequestedCooldownSeconds = 2f;
            _cooldownDriver.IsRequested = true;
            yield return WaitUntil(
                () => !_cooldownDriver.IsRequested,
                "The authoritative cooldown setup did not run.");
            Assert.That(_combat.TryGetPrimaryAttackStatus(out PrimaryAttackStatus before), Is.True);
            Assert.That(before.IsAvailable, Is.False);

            yield return Unequip(EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);

            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetB));
            Assert.That(_combat.TryGetPrimaryAttackStatus(out PrimaryAttackStatus after), Is.True);
            Assert.That(after.IsAvailable, Is.True);
            Assert.That(after.CooldownDurationSeconds, Is.Zero);
            Assert.That(after.CooldownRemainingSeconds, Is.Zero);
        }

        [UnityTest]
        public IEnumerator AddressedEquip_ModifiedWeaponKeepsBaseDamageAndUnequipReturnsItsModifiers()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            WeaponInstanceModifiers socketed = CreateGemSocketedSword();
            WeaponInstanceModifiersNetworkData socketedData = EncodeSword(socketed);
            yield return SyncInventory(new[]
            {
                new LootEntry(_meleeWeapon.LootId, 1, isEquipmentUnit: true),
                new LootEntry(_meleeWeapon.LootId, 1, socketed, isEquipmentUnit: true)
            });

            yield return EquipInventorySlot(1, _receiver.Revision, EquipmentOperationResult.Succeeded);

            Assert.That(_equipment.TryGetSlotModifiers(EquipmentSlot.WeaponSetAMainHand,
                out WeaponInstanceModifiersNetworkData equipped), Is.True);
            Assert.That(equipped, Is.EqualTo(socketedData));
            float expectedDamage = Mathf.Floor(_meleeWeapon.WeaponDefinition.BaseDamage);
            Assert.That(TryGetRuntimeDamage(_equipment.GetComponent<MeleeAttack>(), out float damage), Is.True);
            Assert.That(damage, Is.EqualTo(expectedDamage).Within(0.0001f),
                "None of the nine conventional gems adds weapon damage (TASK-345 S5): a gem changes its own statistic only.");
            AssertRuntimeStatistics(110, 100, 100, 0, 0);
            Assert.That(_receiver.TryGetInventorySlotModifiers(0, out WeaponInstanceModifiersNetworkData plain), Is.True);
            Assert.That(plain.IsEmpty, Is.True, "The plain sword stays in its slot.");

            yield return Unequip(EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            Assert.That(_equipment.TryGetSlotModifiers(EquipmentSlot.WeaponSetAMainHand,
                out WeaponInstanceModifiersNetworkData cleared), Is.True);
            Assert.That(cleared.IsEmpty, Is.True);
            Assert.That(CountInventoryUnits(socketedData), Is.EqualTo(1), "Unequip returns the exact modified unit.");
        }

        [UnityTest]
        public IEnumerator RaidAdmissionCapacity_FullBackpackKeepsModifiedEquipmentSeparate()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            RaidAdmissionData admission = CreateCapacityAdmission(30);
            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.True, error);
                Assert.That(_equipment.TryGetSlotModifiers(EquipmentSlot.WeaponSetAMainHand,
                    out var modifiers), Is.True);
                Assert.That(modifiers, Is.EqualTo(EncodeSword(CreateGemSocketedSword())));
                AssertCapacityOwnership(admission, 30, 31);
            });
        }

        [UnityTest]
        public IEnumerator RaidAdmissionCapacity_SharedLegacyReferencesConsumeOneUnitEach()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"),
                "capacity-legacy", new[] { new LootEntry(_meleeWeapon.LootId, 3) },
                CreateAttributes(strength: 10), new[] { 1, 1, 0, 0, 0, 0, 0, 0, 0 },
                activeWeaponSet: WeaponSetSlot.SetB);
            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.True, error);
                Assert.That(_equipment.TryGetSlotLoot(EquipmentSlot.WeaponSetBMainHand, out _), Is.True);
                AssertCapacityOwnership(admission, 1, 3);
            });
        }

        [UnityTest]
        public IEnumerator RaidAdmissionCapacity_TwoModifiedSetsPreserveExactUnitsAndActiveSet()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            RaidAdmissionData admission = CreateCapacityAdmission(30, twoSets: true);
            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.True, error);
                Assert.That(_equipment.TryGetSlotModifiers(EquipmentSlot.WeaponSetAMainHand,
                    out var first), Is.True);
                Assert.That(_equipment.TryGetSlotModifiers(EquipmentSlot.WeaponSetBMainHand,
                    out var second), Is.True);
                Assert.That(first, Is.EqualTo(EncodeSword(admission.ReservedLoadout[30].Modifiers.Value)));
                Assert.That(second, Is.EqualTo(EncodeSword(admission.ReservedLoadout[31].Modifiers.Value)));
                Assert.That(first, Is.Not.EqualTo(second));
                AssertCapacityOwnership(admission, 30, 32);
            });
        }

        [UnityTest]
        public IEnumerator RaidAdmissionCapacity_OverflowAndInvalidReferencesLeaveOwnershipUnchanged()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            var overflow = CreateCapacityAdmission(31);
            var invalid = new RaidAdmissionData(overflow.RaidCode, overflow.ProfileId,
                "capacity-invalid", new[] { new LootEntry(_meleeWeapon.LootId, 1, isEquipmentUnit: true) },
                CreateAttributes(strength: 10), new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 });
            yield return InSlotSimulation(() =>
            {
                int inventoryRevision = _receiver.Revision;
                int equipmentRevision = _equipment.EquipmentRevision;
                foreach (var admission in new[] { overflow, invalid })
                {
                    Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                        CapacityParticipant(), _receiver, _equipment, out string error), Is.False);
                    Assert.That(error, Is.Not.Empty);
                    Assert.That(_receiver.GetLootContent(), Is.Empty);
                    Assert.That(_equipment.HasAnyEquipment, Is.False);
                    Assert.That(_receiver.Revision, Is.EqualTo(inventoryRevision));
                    Assert.That(_equipment.EquipmentRevision, Is.EqualTo(equipmentRevision));
                }
            });
        }

        private RaidAdmissionData CreateCapacityAdmission(int backpackUnits, bool twoSets = false)
        {
            var combined = new List<LootEntry>();
            for (int i = 0; i < backpackUnits; i++)
                combined.Add(new LootEntry(_meleeWeapon.LootId, 1, isEquipmentUnit: true));
            combined.Add(new LootEntry(_meleeWeapon.LootId, 1, CreateGemSocketedSword(), isEquipmentUnit: true));
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            indices[0] = combined.Count;
            if (twoSets)
            {
                Assert.That(WeaponInstanceModifiers.TryCreate(default, default,
                    _meleeWeapon.WeaponDefinition.NaturalScalingAttribute, 2, default, default,
                    out var modifiers, out string error), Is.True, error);
                combined.Add(new LootEntry(_meleeWeapon.LootId, 1, modifiers, isEquipmentUnit: true));
                indices[1] = combined.Count;
            }
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            return new RaidAdmissionData(code, new ProfileId("equipment-test-profile"),
                "capacity-reservation", combined, CreateAttributes(strength: 10), indices,
                activeWeaponSet: twoSets ? WeaponSetSlot.SetB : WeaponSetSlot.SetA);
        }

        private static RaidParticipantId CapacityParticipant()
        {
            Assert.That(RaidParticipantId.TryCreate(1, out var participant), Is.True);
            return participant;
        }

        private void AssertCapacityOwnership(RaidAdmissionData admission, int backpackUnits, int combinedUnits)
        {
            Assert.That(_receiver.GetLootAmount(_meleeWeapon.LootId), Is.EqualTo(backpackUnits));
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(admission.ActiveWeaponSet));
            Assert.That(PlayerExpeditionLootSnapshot.TryCapture(_receiver, _equipment,
                out var snapshot, out string error), Is.True, error);
            Assert.That(TotalIn(snapshot.Combined, _meleeWeapon.LootId), Is.EqualTo(combinedUnits));
            Assert.That(RaidAdmissionLoadoutMatcher.Matches(admission, snapshot, _equipment, _catalog), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out var team), Is.True);
            Assert.That(RaidInitialAffiliationSnapshot.TryCreate(
                new[] { new RaidLaunchParticipant(admission.ProfileId, team) }, out var affiliations), Is.True);
            Assert.That(RaidLootEligibilityResolver.TryResolve(CapacityParticipant(), snapshot,
                affiliations, out var eligibility, out error), Is.True, error);
            Assert.That(eligibility.TotalAmount, Is.EqualTo(combinedUnits));
            Assert.That(eligibility.EligibleAmount, Is.Zero, "All introduced units retain their participant provenance.");
        }

        // ---- TASK-344 T6a-4: admission carries every socket and the armor level into the backpack and the eight slots ---------

        private GemSocketSet SocketsOf(GemSocketPieceKind kind, int count)
        {
            var list = new List<WeaponGemSocket>();
            for (int index = 0; index < count; index++)
            {
                WeaponGemSocket socket = default;
                if (index % 2 == 0)
                    Assert.That(WeaponGemSocket.TryCreateOccupied(_gem.LootId, out socket, out string socketError), Is.True, socketError);
                list.Add(socket);
            }
            Assert.That(GemSocketSet.TryCreate(kind, list, out GemSocketSet set, out string error), Is.True, error);
            return set;
        }

        private LootEntry WeaponUnit(int sockets)
        {
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, _meleeWeapon.WeaponDefinition.NaturalScalingAttribute,
                SocketsOf(GemSocketPieceKind.Weapon, sockets), out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            return new LootEntry(_meleeWeapon.LootId, 1, modifiers, isEquipmentUnit: true);
        }

        private static LootEntry PieceUnit(LootDefinition definition, GemSocketSet sockets, int level = 0) =>
            new LootEntry(definition.LootId, 1, gemSockets: sockets, armorUpgradeLevel: level, isEquipmentUnit: true);

        private EquipmentUnitNetworkData Bound(LootEntry entry)
        {
            Assert.That(_catalog.TryGet(entry.LootId.Value, out LootDefinition definition), Is.True);
            Assert.That(entry.TryToUnitRecord(definition, _catalog, out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        [UnityTest]
        public IEnumerator RaidAdmission_SocketedAndLeveledPiecesOfEveryKind_ReachTheBackpackAndTheEightSlotsWhole()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            var entries = new List<LootEntry>
            {
                WeaponUnit(4),                                                       // 1 set A main
                WeaponUnit(3),                                                       // 2 set B main
                PieceUnit(_shield, SocketsOf(GemSocketPieceKind.Shield, 2)),         // 3 set A off hand
                PieceUnit(_helmet, SocketsOf(GemSocketPieceKind.Helmet, 1), 3),      // 4
                PieceUnit(_armor, SocketsOf(GemSocketPieceKind.Chest, 5), 2),        // 5
                PieceUnit(_gloves, SocketsOf(GemSocketPieceKind.Gloves, 2)),         // 6
                PieceUnit(_boots, default, 1),                                       // 7 level only
                WeaponUnit(4),                                                       // backpack from here
                PieceUnit(_armor, SocketsOf(GemSocketPieceKind.Chest, 5), 3),
                PieceUnit(_shield, SocketsOf(GemSocketPieceKind.Shield, 4)),
                new LootEntry(_boots.LootId, 1, isEquipmentUnit: true)               // plain
            };
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            void Reference(EquipmentSlot slot, int entry) => indices[Array.IndexOf(EquipmentSlotRules.AllSlots, slot)] = entry;
            Reference(EquipmentSlot.WeaponSetAMainHand, 1);
            Reference(EquipmentSlot.WeaponSetBMainHand, 2);
            Reference(EquipmentSlot.WeaponSetAOffHand, 3);
            Reference(EquipmentSlot.Helmet, 4);
            Reference(EquipmentSlot.Armor, 5);
            Reference(EquipmentSlot.Gloves, 6);
            Reference(EquipmentSlot.Boots, 7);
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), "socket-admission", entries,
                CreateAttributes(strength: 10), indices);
            Assert.That(admission.IsValid, Is.True);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.True, error);

                for (int slot = 0; slot < EquipmentSlotRules.AllSlots.Length; slot++)
                {
                    int reference = indices[slot];
                    Assert.That(_equipment.TryGetSlotRecord(EquipmentSlotRules.AllSlots[slot], out EquipmentUnitNetworkData record), Is.True);
                    if (reference == 0) Assert.That(record.IsEmpty, Is.True, EquipmentSlotRules.AllSlots[slot].ToString());
                    else Assert.That(record, Is.EqualTo(Bound(entries[reference - 1])), EquipmentSlotRules.AllSlots[slot].ToString());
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
                Assert.That(RaidAdmissionLoadoutMatcher.Matches(admission, snapshot, _equipment, _catalog), Is.True);
            });
        }

        // TASK-344 T6a-5 replaces the T6a-4 guard: an equipped armor piece with a level or sockets is staged whole with its record,
        // and the stage pairs with the commit half and rebuilds the same piece (the guard tests became these extracts-whole tests).
        [UnityTest] public IEnumerator ExtractionCapture_AnEquippedArmorWithALevelOnly_StagesWhole() => ExtractionCaptureWith(0, 2);
        [UnityTest] public IEnumerator ExtractionCapture_AnEquippedArmorWithSocketsOnly_StagesWhole() => ExtractionCaptureWith(3, 0);
        [UnityTest] public IEnumerator ExtractionCapture_AnEquippedArmorWithSocketsAndALevel_StagesWhole() => ExtractionCaptureWith(1, 3);
        [UnityTest] public IEnumerator ExtractionCapture_PlainEquippedArmor_StillStagesAsAZeroRecord() => ExtractionCaptureWith(0, 0);

        private IEnumerator ExtractionCaptureWith(int sockets, int level)
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            LootEntry armor = sockets == 0 && level == 0 ? new LootEntry(_armor.LootId, 1, isEquipmentUnit: true)
                : PieceUnit(_armor, sockets == 0 ? default : SocketsOf(GemSocketPieceKind.Chest, sockets), level);
            yield return SyncInventory(Array.Empty<LootEntry>());
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Armor)] = 2;
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), "extraction-whole",
                new[] { new LootEntry(_meleeWeapon.LootId, 1, isEquipmentUnit: true), armor }, CreateAttributes(strength: 10), indices);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.True, error);
                EquipmentUnitNetworkData expected = Bound(armor);
                Assert.That(expected.IsEmpty, Is.EqualTo(sockets == 0 && level == 0));

                StageAndPair(out ExtractionPayloadBuilder.StagedHalf stage, out List<StashItem> items, out PreparedEquipmentLoadout prepared);

                int armorSlot = Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Armor);
                Assert.That(stage.SlotWords[armorSlot * 2], Is.EqualTo(expected.Word0));
                Assert.That(stage.SlotWords[armorSlot * 2 + 1], Is.EqualTo(expected.Word1));
                Assert.That(items, Is.Empty, "Only equipped pieces: the backpack holds nothing.");
                EquipmentInstance rebuilt = prepared.GetInstance(EquipmentSlot.Armor);
                Assert.That(prepared.Get(EquipmentSlot.Armor), Is.EqualTo(_armor.LootId));
                Assert.That(rebuilt?.GemSocketCount ?? 0, Is.EqualTo(sockets));
                Assert.That(rebuilt?.ArmorUpgradeLevel ?? 0, Is.EqualTo(level));
                Assert.That(prepared.Get(EquipmentSlot.WeaponSetAMainHand), Is.EqualTo(_meleeWeapon.LootId));
            });
        }

        private static int SocketCountOf(LootEntry entry) => entry.Modifiers.HasValue ? entry.Modifiers.Value.GemSocketCount : entry.GemSockets.Count;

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

        [UnityTest]
        public IEnumerator ExtractionCapture_EveryKindInTheBackpackAndTheEightSlots_StagesAndRebuildsWhole()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            var entries = new List<LootEntry>
            {
                WeaponUnit(4),                                                       // 1 set A main
                WeaponUnit(3),                                                       // 2 set B main
                PieceUnit(_shield, SocketsOf(GemSocketPieceKind.Shield, 2)),         // 3 set A off hand
                PieceUnit(_helmet, SocketsOf(GemSocketPieceKind.Helmet, 1), 3),      // 4
                PieceUnit(_armor, SocketsOf(GemSocketPieceKind.Chest, 5), 2),        // 5
                PieceUnit(_gloves, SocketsOf(GemSocketPieceKind.Gloves, 2)),         // 6
                PieceUnit(_boots, default, 1),                                       // 7 level only
                WeaponUnit(4),                                                       // backpack from here
                PieceUnit(_armor, SocketsOf(GemSocketPieceKind.Chest, 5), 3),
                PieceUnit(_shield, SocketsOf(GemSocketPieceKind.Shield, 4)),
                new LootEntry(_boots.LootId, 1, isEquipmentUnit: true),              // plain, one piece each, never merged
                new LootEntry(_boots.LootId, 1, isEquipmentUnit: true)
            };
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            void Reference(EquipmentSlot slot, int entry) => indices[Array.IndexOf(EquipmentSlotRules.AllSlots, slot)] = entry;
            Reference(EquipmentSlot.WeaponSetAMainHand, 1);
            Reference(EquipmentSlot.WeaponSetBMainHand, 2);
            Reference(EquipmentSlot.WeaponSetAOffHand, 3);
            Reference(EquipmentSlot.Helmet, 4);
            Reference(EquipmentSlot.Armor, 5);
            Reference(EquipmentSlot.Gloves, 6);
            Reference(EquipmentSlot.Boots, 7);
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), "extraction-every-kind", entries,
                CreateAttributes(strength: 10), indices);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.True, error);

                StageAndPair(out ExtractionPayloadBuilder.StagedHalf stage, out List<StashItem> items, out PreparedEquipmentLoadout prepared);

                Assert.That(stage.UnitIndices.Length, Is.EqualTo(5), "Five backpack pieces: one unit each, none merged.");
                Assert.That(items, Has.Count.EqualTo(5));
                Assert.That(items.TrueForAll(item => item.Amount == 1), Is.True, "No equipment stacks.");
                var expected = new List<(string, int, int)>();
                for (int unit = 7; unit < entries.Count; unit++)
                {
                    EquipmentUnitNetworkData record = Bound(entries[unit]);
                    expected.Add((entries[unit].LootId.Value, record.Word0, record.Word1));
                }

                for (int unit = 0; unit < stage.UnitIndices.Length; unit++)
                {
                    Assert.That(_catalog.TryGetByIndex(stage.UnitIndices[unit], out LootDefinition definition), Is.True);
                    Assert.That(expected.Remove((definition.LootId.Value, stage.UnitWords[unit * 2], stage.UnitWords[unit * 2 + 1])), Is.True,
                        $"Staged unit {definition.LootId.Value} carries a record the Raid did not hold.");
                }

                Assert.That(expected, Is.Empty, "Every backpack unit was staged with its record.");

                for (int slot = 0; slot < EquipmentSlotRules.AllSlots.Length; slot++)
                {
                    EquipmentSlot equipmentSlot = EquipmentSlotRules.AllSlots[slot];
                    int position = Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, equipmentSlot);
                    Assert.That(_equipment.TryGetSlotRecord(equipmentSlot, out EquipmentUnitNetworkData live), Is.True);
                    Assert.That(stage.SlotWords[position * 2], Is.EqualTo(live.Word0), equipmentSlot.ToString());
                    Assert.That(stage.SlotWords[position * 2 + 1], Is.EqualTo(live.Word1), equipmentSlot.ToString());
                    EquipmentInstance rebuilt = prepared.GetInstance(equipmentSlot);
                    int entry = indices[slot];
                    if (entry == 0)
                    {
                        Assert.That(prepared.Get(equipmentSlot).IsValid, Is.False, equipmentSlot.ToString());
                        Assert.That(live.IsEmpty, Is.True, equipmentSlot.ToString());
                        continue;
                    }

                    Assert.That(prepared.Get(equipmentSlot), Is.EqualTo(entries[entry - 1].LootId));
                    Assert.That(rebuilt?.GemSocketCount ?? 0, Is.EqualTo(SocketCountOf(entries[entry - 1])), equipmentSlot.ToString());
                    Assert.That(rebuilt?.ArmorUpgradeLevel ?? 0, Is.EqualTo(entries[entry - 1].ArmorUpgradeLevel), equipmentSlot.ToString());
                }
            });
        }

        [UnityTest]
        public IEnumerator RaidAdmission_ALegacyEquipmentStack_BecomesOneUnitPerPiece()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Boots)] = 2;
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), "legacy-stack",
                new[] { new LootEntry(_meleeWeapon.LootId, 1, isEquipmentUnit: true), new LootEntry(_boots.LootId, 3) },
                CreateAttributes(strength: 10), indices);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.True, error);
                int units = 0;
                for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                    if (_receiver.TryGetInventorySlot(index, out LootInventorySlot slot) && slot.IsValid)
                    {
                        Assert.That(slot.Quantity, Is.EqualTo(1), "Equipment never stacks.");
                        units++;
                    }
                Assert.That(units, Is.EqualTo(2), "Three boots, one of them equipped.");
                Assert.That(_equipment.TryGetSlotLoot(EquipmentSlot.Boots, out _), Is.True);
            });
        }

        [UnityTest]
        public IEnumerator RaidAdmission_APieceTheRecordCannotHold_IsRejectedWithoutMutation()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
            // A helmet holds one socket: a two-socket block (parsed without a catalog it is Chest-sized) must fail the admission.
            var tooMany = new LootEntry(_helmet.LootId, 1, gemSockets: SocketsOf(GemSocketPieceKind.Chest, 2), isEquipmentUnit: true);
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), "too-many-sockets",
                new[] { new LootEntry(_meleeWeapon.LootId, 1, isEquipmentUnit: true), tooMany },
                CreateAttributes(strength: 10), indices);

            yield return InSlotSimulation(() =>
            {
                int inventoryRevision = _receiver.Revision;
                int equipmentRevision = _equipment.EquipmentRevision;
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.False);
                Assert.That(error, Is.Not.Empty);
                Assert.That(_receiver.GetLootContent(), Is.Empty);
                Assert.That(_equipment.HasAnyEquipment, Is.False);
                Assert.That(_receiver.Revision, Is.EqualTo(inventoryRevision));
                Assert.That(_equipment.EquipmentRevision, Is.EqualTo(equipmentRevision));
            });
        }

        [UnityTest]
        public IEnumerator PreparedEquipment_EquipsTheReferencedUnitWithItsModifiers()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            WeaponInstanceModifiers socketed = CreateGemSocketedSword();
            WeaponInstanceModifiersNetworkData socketedData = EncodeSword(socketed);
            var reserved = new[]
            {
                new LootEntry(_meleeWeapon.LootId, 1, isEquipmentUnit: true),
                new LootEntry(_meleeWeapon.LootId, 1, socketed, isEquipmentUnit: true)
            };
            yield return SyncInventory(reserved);

            Assert.That(_equipment.TryInitializePreparedEquipment(
                reserved, new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }, WeaponSetSlot.SetA, out string error), Is.True, error);

            Assert.That(_equipment.TryGetSlotModifiers(EquipmentSlot.WeaponSetAMainHand,
                out WeaponInstanceModifiersNetworkData equipped), Is.True);
            Assert.That(equipped, Is.EqualTo(socketedData));
            Assert.That(CountInventoryUnits(socketedData), Is.Zero, "The referenced modified unit left the inventory.");
            Assert.That(_receiver.GetLootAmount(_meleeWeapon.LootId), Is.EqualTo(1), "The plain sword stays in inventory.");
        }

        private WeaponInstanceModifiers CreateGemSocketedSword()
        {
            Assert.That(WeaponGemSocket.TryCreateOccupied(_gem.LootId, out WeaponGemSocket socket, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default,
                _meleeWeapon.WeaponDefinition.NaturalScalingAttribute, 1, socket, default,
                out WeaponInstanceModifiers modifiers, out error), Is.True, error);
            return modifiers;
        }

        private WeaponInstanceModifiersNetworkData EncodeSword(in WeaponInstanceModifiers modifiers)
        {
            Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(modifiers,
                _meleeWeapon.WeaponDefinition.NaturalScalingAttribute, _catalog,
                out WeaponInstanceModifiersNetworkData data, out string error), Is.True, error);
            return data;
        }

        private int CountInventoryUnits(WeaponInstanceModifiersNetworkData modifiers)
        {
            int count = 0;
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                if (_receiver.TryGetInventorySlot(index, out LootInventorySlot slot) && slot.IsValid &&
                    _receiver.TryGetInventorySlotModifiers(index, out WeaponInstanceModifiersNetworkData current) &&
                    current.Equals(modifiers))
                    count++;
            return count;
        }

        // ---- TASK-344 T6a-2: every equipment kind is a unit that keeps its two-word record ----------------------------

        private EquipmentUnitNetworkData UnitRecord(GemSocketPieceKind kind, int sockets, int filled, int level = 0) =>
            GemRecord(kind, sockets, level, Enumerable.Repeat(_gem, filled).ToArray());

        /// <summary>A record whose first sockets hold <paramref name="gems"/> in order and whose remaining sockets are empty.</summary>
        private EquipmentUnitNetworkData GemRecord(GemSocketPieceKind kind, int sockets, int level, params LootDefinition[] gems)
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
                    _meleeWeapon.WeaponDefinition.NaturalScalingAttribute, set, out WeaponInstanceModifiers modifiers, out error),
                    Is.True, error);
                Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers,
                    _meleeWeapon.WeaponDefinition.NaturalScalingAttribute, _catalog, out record, out error), Is.True, error);
            }
            else
                Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, _catalog, out record, out error), Is.True, error);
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

        private void AssertSlotRecord(EquipmentSlot slot, EquipmentUnitNetworkData expected)
        {
            Assert.That(_equipment.TryGetSlotRecord(slot, out EquipmentUnitNetworkData actual), Is.True);
            Assert.That(actual, Is.EqualTo(expected), $"Record of the {slot} slot.");
        }

        [UnityTest]
        public IEnumerator EquipAndUnequip_EveryKind_KeepsTheExactRecord_EvenBeyondTheOneWordCarrier()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            var pieces = new (LootDefinition Definition, EquipmentSlot Slot, EquipmentUnitNetworkData Record)[]
            {
                (_meleeWeapon, EquipmentSlot.WeaponSetAMainHand, UnitRecord(GemSocketPieceKind.Weapon, 4, 3)),
                (_shield, EquipmentSlot.WeaponSetAOffHand, UnitRecord(GemSocketPieceKind.Shield, 4, 2)),
                (_helmet, EquipmentSlot.Helmet, UnitRecord(GemSocketPieceKind.Helmet, 1, 1, 2)),
                (_armor, EquipmentSlot.Armor, UnitRecord(GemSocketPieceKind.Chest, 5, 5, 3)),
                (_gloves, EquipmentSlot.Gloves, UnitRecord(GemSocketPieceKind.Gloves, 2, 1, 1)),
                (_boots, EquipmentSlot.Boots, UnitRecord(GemSocketPieceKind.Boots, 2, 2))
            };
            foreach (var piece in pieces)
                yield return ReceiveUnit(piece.Definition, piece.Record);

            foreach (var piece in pieces)
            {
                int source = FindUnitSlot(piece.Definition, piece.Record);
                Assert.That(source, Is.GreaterThanOrEqualTo(0), $"{piece.Definition.Id} waits in the backpack.");
                yield return EquipFromBackpack(piece.Definition, piece.Slot, source);
                AssertSlotRecord(piece.Slot, piece.Record);
                Assert.That(FindUnitSlot(piece.Definition, piece.Record), Is.EqualTo(-1), "The unit left the backpack with its record.");
                Assert.That(_equipment.TryGetSlotRaidOrigin(piece.Slot, out _), Is.True);
            }

            foreach (var piece in pieces)
                AssertSlotRecord(piece.Slot, piece.Record);
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);

            foreach (var piece in pieces)
            {
                yield return Unequip(piece.Slot, EquipmentOperationResult.Succeeded);
                AssertSlotRecord(piece.Slot, default);
                int back = FindUnitSlot(piece.Definition, piece.Record);
                Assert.That(back, Is.GreaterThanOrEqualTo(0), $"{piece.Definition.Id} returns with its exact record.");
                Assert.That(_receiver.TryGetInventorySlot(back, out LootInventorySlot slot), Is.True);
                Assert.That(slot.Quantity, Is.EqualTo(1));
            }
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(pieces.Length));
        }

        // TASK-344 T6a-3: a container hands over the two-word record on the transfer, so equipping from it keeps a weapon
        // with three or four sockets and a socketed or leveled shield or armor piece whole (the one-word view used to reject them).
        [UnityTest]
        public IEnumerator ContainerEquip_EveryKind_KeepsTheExactRecord_EvenBeyondTheOneWordCarrier()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            var pieces = new (LootDefinition Definition, EquipmentSlot Slot, EquipmentUnitNetworkData Record)[]
            {
                (_meleeWeapon, EquipmentSlot.WeaponSetAMainHand, UnitRecord(GemSocketPieceKind.Weapon, 4, 3)),
                (_shield, EquipmentSlot.WeaponSetAOffHand, UnitRecord(GemSocketPieceKind.Shield, 4, 2)),
                (_helmet, EquipmentSlot.Helmet, UnitRecord(GemSocketPieceKind.Helmet, 1, 1, 2)),
                (_armor, EquipmentSlot.Armor, UnitRecord(GemSocketPieceKind.Chest, 5, 5, 3)),
                (_gloves, EquipmentSlot.Gloves, UnitRecord(GemSocketPieceKind.Gloves, 2, 1, 1)),
                (_boots, EquipmentSlot.Boots, UnitRecord(GemSocketPieceKind.Boots, 2, 2))
            };
            NetworkLootContainer container = SpawnEquipmentContainer();
            yield return InSlotSimulation(() =>
            {
                foreach (var piece in pieces)
                    GrantContainerUnit(container, piece.Definition, piece.Record);
            });
            Assert.That(container.OccupiedSlotCount, Is.EqualTo(pieces.Length));

            foreach (var piece in pieces)
            {
                yield return EquipFromContainer(container, piece.Definition, piece.Slot);
                AssertSlotRecord(piece.Slot, piece.Record);
                Assert.That(container.GetLootAmount(piece.Definition.LootId), Is.Zero,
                    $"{piece.Definition.Id} left the container.");
                Assert.That(_equipment.TryGetSlotRaidOrigin(piece.Slot, out _), Is.True);
            }

            Assert.That(container.IsEmpty, Is.True);
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "Nothing passed through the backpack.");
        }

        [UnityTest]
        public IEnumerator ContainerEquip_OfAPlainPiece_StillEquipsAPlainUnit()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            NetworkLootContainer container = SpawnEquipmentContainer();
            yield return InSlotSimulation(() => GrantContainerUnit(container, _armor, default));

            yield return EquipFromContainer(container, _armor, EquipmentSlot.Armor);

            AssertSlotRecord(EquipmentSlot.Armor, default);
            Assert.That(_equipment.TryGetSlotLoot(EquipmentSlot.Armor, out LootEntry equipped), Is.True);
            Assert.That(equipped.LootId, Is.EqualTo(_armor.LootId));
            Assert.That(container.IsEmpty, Is.True);
        }

        private NetworkLootContainer SpawnEquipmentContainer()
        {
            NetworkObject prefab = LoadPrefab("2c19a78647c64b84a765ff0280706b7d");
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

        private IEnumerator EquipFromContainer(NetworkLootContainer container, LootDefinition definition, EquipmentSlot target)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                yield return InSlotSimulation(() =>
                    Assert.That(_equipment.TryRequestContainerEquip(container.Id, definition.LootId, target), Is.True));
                yield return WaitUntil(() => observed != EquipmentOperationResult.None,
                    $"The container equip of {definition.Id} never resolved.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }
            Assert.That(observed, Is.EqualTo(EquipmentOperationResult.Succeeded), $"Equipping {definition.Id} from a container into {target}.");
        }

        [UnityTest]
        public IEnumerator Swap_ReturnsTheDisplacedUnitWithItsRecord_AndEquipsTheNewOneWithItsOwn()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            EquipmentUnitNetworkData fourSockets = UnitRecord(GemSocketPieceKind.Weapon, 4, 4);
            EquipmentUnitNetworkData threeSockets = UnitRecord(GemSocketPieceKind.Weapon, 3, 1);
            yield return ReceiveUnit(_meleeWeapon, fourSockets);
            yield return ReceiveUnit(_meleeWeapon, threeSockets);

            yield return EquipFromBackpack(_meleeWeapon, EquipmentSlot.WeaponSetAMainHand,
                FindUnitSlot(_meleeWeapon, fourSockets));
            AssertSlotRecord(EquipmentSlot.WeaponSetAMainHand, fourSockets);
            yield return EquipFromBackpack(_meleeWeapon, EquipmentSlot.WeaponSetAMainHand,
                FindUnitSlot(_meleeWeapon, threeSockets));

            AssertSlotRecord(EquipmentSlot.WeaponSetAMainHand, threeSockets);
            Assert.That(FindUnitSlot(_meleeWeapon, fourSockets), Is.GreaterThanOrEqualTo(0),
                "The displaced four-socket weapon returns to the backpack with every socket.");
            Assert.That(FindUnitSlot(_meleeWeapon, threeSockets), Is.EqualTo(-1));
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator PlainArmor_EquipsAndUnequipsAsUnits_NeverAsAStack()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_helmet.LootId, 2), new LootEntry(_boots.LootId, 1) });
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(3), "Two plain helmets take two slots.");

            yield return Equip(_helmet, EquipmentOperationResult.Succeeded);
            AssertSlotRecord(EquipmentSlot.Helmet, default);
            Assert.That(_receiver.GetLootAmount(_helmet.LootId), Is.EqualTo(1));
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(2));

            yield return Unequip(EquipmentSlot.Helmet, EquipmentOperationResult.Succeeded);
            Assert.That(_receiver.GetLootAmount(_helmet.LootId), Is.EqualTo(2));
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(3), "The returned helmet takes its own slot again.");
            for (int index = 0; index < 3; index++)
            {
                Assert.That(_receiver.TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
                Assert.That(slot.Quantity, Is.EqualTo(1), $"Slot {index} never holds a stack of equipment.");
                Assert.That(_receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record.IsEmpty, Is.True);
            }
        }

        [UnityTest]
        public IEnumerator ExpeditionSnapshot_KeepsEveryUnitRecord_ThirtyBackpackUnitsThenNineSlots()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            var equipped = new (LootDefinition Definition, EquipmentSlot Slot, EquipmentUnitNetworkData Record)[]
            {
                (_meleeWeapon, EquipmentSlot.WeaponSetAMainHand, UnitRecord(GemSocketPieceKind.Weapon, 4, 2)),
                (_rangedWeapon, EquipmentSlot.WeaponSetBMainHand, default),
                (_helmet, EquipmentSlot.Helmet, UnitRecord(GemSocketPieceKind.Helmet, 1, 1, 3)),
                (_armor, EquipmentSlot.Armor, UnitRecord(GemSocketPieceKind.Chest, 5, 3, 1)),
                (_gloves, EquipmentSlot.Gloves, default),
                (_boots, EquipmentSlot.Boots, UnitRecord(GemSocketPieceKind.Boots, 2, 1)),
                (_shield, EquipmentSlot.WeaponSetAOffHand, UnitRecord(GemSocketPieceKind.Shield, 4, 4)),
                (_shield, EquipmentSlot.WeaponSetBOffHand, default),
                (_vitalityNecklace, EquipmentSlot.Necklace, UnitRecord(GemSocketPieceKind.Necklace, 1, 1))
            };
            foreach (var piece in equipped)
            {
                yield return ReceiveUnit(piece.Definition, piece.Record);
                yield return EquipFromBackpack(piece.Definition, piece.Slot, FindUnitSlot(piece.Definition, piece.Record));
            }
            Assert.That(_receiver.OccupiedSlotCount, Is.Zero);

            var backpackKinds = new (LootDefinition Definition, GemSocketPieceKind Kind, int Sockets, bool Level)[]
            {
                (_helmet, GemSocketPieceKind.Helmet, 1, true), (_armor, GemSocketPieceKind.Chest, 5, true),
                (_gloves, GemSocketPieceKind.Gloves, 2, true), (_boots, GemSocketPieceKind.Boots, 2, true),
                (_shield, GemSocketPieceKind.Shield, 4, false), (_meleeWeapon, GemSocketPieceKind.Weapon, 4, false)
            };
            var expectedBackpack = new List<ExpeditionEquipmentUnit>();
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
            {
                var kind = backpackKinds[index % backpackKinds.Length];
                int sockets = index % (kind.Sockets + 1);
                EquipmentUnitNetworkData record = index % 5 == 4 && !kind.Level
                    ? default
                    : UnitRecord(kind.Kind, sockets, (index / 2) % (sockets + 1), kind.Level ? index % 4 : 0);
                yield return ReceiveUnit(kind.Definition, record);
                expectedBackpack.Add(new ExpeditionEquipmentUnit(kind.Definition.LootId, RaidLootOrigin.Dungeon, record));
            }
            Assert.That(_receiver.OccupiedSlotCount, Is.EqualTo(PlayerLootReceiver.PhysicalSlotCount));

            PlayerExpeditionLootSnapshot snapshot = null;
            string error = null;
            yield return InSlotSimulation(() =>
                Assert.That(PlayerExpeditionLootSnapshot.TryCapture(_receiver, _equipment, out snapshot, out error), Is.True, error));

            Assert.That(snapshot.EquipmentUnits, Has.Count.EqualTo(39), "30 backpack units plus the nine slots.");
            Assert.That(snapshot.EquipmentUnits.Take(30), Is.EquivalentTo(expectedBackpack));
            for (int index = 0; index < EquipmentSlotRules.AllSlots.Length; index++)
            {
                EquipmentSlot slot = EquipmentSlotRules.AllSlots[index];
                var piece = Array.Find(equipped, candidate => candidate.Slot == slot);
                Assert.That(snapshot.EquipmentUnits[30 + index],
                    Is.EqualTo(new ExpeditionEquipmentUnit(piece.Definition.LootId, RaidLootOrigin.Dungeon, piece.Record, slot)),
                    $"The {slot} slot is listed after the backpack, in slot order, with its own record.");
            }
            Assert.That(snapshot.MatchesCurrent(_receiver, _equipment, out error), Is.True, error);
            // TASK-344 T6a-3 / US-95: the corpse container stores the two-word record, so every one of the 39 units fits it.
            Assert.That(snapshot.TryEnsureCorpseContainerCanCarry(out string carrierError), Is.True, carrierError);
        }

        [UnityTest]
        public IEnumerator ExpeditionSnapshot_AggregatesAndClearsAllNineSlots()
        {
            yield return StartRaidPlayer();
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            yield return Equip(_rangedWeapon, EquipmentOperationResult.Succeeded);
            yield return Equip(_helmet, EquipmentOperationResult.Succeeded);
            yield return Equip(_armor, EquipmentOperationResult.Succeeded);
            yield return Equip(_gloves, EquipmentOperationResult.Succeeded);
            yield return Equip(_boots, EquipmentOperationResult.Succeeded);
            yield return InSlotSimulation(() => GrantSlotTestLoot(_vitalityNecklace.LootId, playerOrigin: 1));
            yield return Equip(_vitalityNecklace, EquipmentOperationResult.Succeeded);

            Assert.That(
                PlayerExpeditionLootSnapshot.TryCapture(
                    _receiver, _equipment, out PlayerExpeditionLootSnapshot snapshot, out string error),
                Is.True,
                error);

            Assert.That(snapshot.WeaponSetAMainHand.HasValue, Is.True);
            Assert.That(snapshot.WeaponSetBMainHand.HasValue, Is.True);
            Assert.That(snapshot.Helmet.Value.LootId, Is.EqualTo(_helmet.LootId));
            Assert.That(snapshot.Armor.Value.LootId, Is.EqualTo(_armor.LootId));
            Assert.That(snapshot.Gloves.Value.LootId, Is.EqualTo(_gloves.LootId));
            Assert.That(snapshot.Boots.Value.LootId, Is.EqualTo(_boots.LootId));
            Assert.That(snapshot.Necklace.Value.LootId, Is.EqualTo(_vitalityNecklace.LootId), "The necklace is a ninth owned slot.");
            Assert.That(snapshot.NecklaceOrigin.HasValue, Is.True);

            foreach (LootDefinition equipped in
                     new[] { _helmet, _armor, _gloves, _boots, _vitalityNecklace })
            {
                int inInventory = _receiver.GetLootAmount(equipped.LootId);
                int inCombined = TotalIn(snapshot.Combined, equipped.LootId);
                Assert.That(
                    inCombined,
                    Is.EqualTo(inInventory + 1),
                    $"Combined must aggregate the equipped {equipped.Id} exactly once.");
            }

            var profile = new ProfileId("equipment-owner");
            RaidTeamId.TryCreate(1, out RaidTeamId teamId);
            Assert.That(
                RaidInitialAffiliationSnapshot.TryCreate(
                    new[] { new RaidLaunchParticipant(profile, teamId) },
                    out RaidInitialAffiliationSnapshot affiliations),
                Is.True);
            RaidParticipantIdAssignment.TryResolve(
                new[] { profile }, profile, out RaidParticipantId extractorId);
            Assert.That(
                RaidLootEligibilityResolver.TryResolve(
                    extractorId,
                    snapshot,
                    affiliations,
                    out RaidLootEligibilitySnapshot eligibility,
                    out error),
                Is.True,
                error);
            Assert.That(eligibility.TotalAmount, Is.GreaterThan(0));
            Assert.That(eligibility.EligibleAmount, Is.Zero,
                "Inventory and Equipment introduced by the extractor must remain ineligible.");

            Assert.That(snapshot.MatchesCurrent(_receiver, _equipment, out error), Is.True, error);
            Assert.That(snapshot.TryClearExact(_receiver, _equipment, out error), Is.True, error);

            Assert.That(_equipment.HasAnyEquipment, Is.False, "Every slot must be cleared exactly once.");
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.None));
            Assert.That(_receiver.GetLootContent(), Is.Empty);
        }

        // ---- US-95 / TASK-368 T3: the Necklace, the independent ninth slot (K5, K4, K6, K7, K11) ------------------------------

        private LootDefinition LoadNecklace(string assetName)
        {
            var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>($"{NecklaceFolder}{assetName}.asset");
            Assert.That(definition, Is.Not.Null, assetName);
            Assert.That(definition.Category, Is.EqualTo(LootCategory.Necklace), assetName);
            return definition;
        }

        [UnityTest]
        public IEnumerator Necklace_EquipsThroughTheRequestPath_ReplacesOnlyAfterAnUnequip_AndReturnsToTheInventory()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[]
            {
                new LootEntry(_vitalityNecklace.LootId, 1), new LootEntry(_protectionNecklace.LootId, 1)
            });
            int revisionBefore = _equipment.ObservedEquipmentRevision;

            Assert.That(_equipment.CanEquip(_vitalityNecklace.LootId, EquipmentSlot.Necklace), Is.True);
            Assert.That(_equipment.CanEquip(_vitalityNecklace.LootId, EquipmentSlot.Helmet), Is.False, "Intention guard: any other slot refuses a necklace.");
            yield return Equip(_vitalityNecklace, EquipmentOperationResult.Succeeded);

            Assert.That(_equipment.IsSlotOccupied(EquipmentSlot.Necklace), Is.True);
            Assert.That(_equipment.TryGetSlotDefinition(EquipmentSlot.Necklace, out LootDefinition equipped), Is.True);
            Assert.That(equipped.LootId, Is.EqualTo(_vitalityNecklace.LootId));
            Assert.That(_equipment.ObservedEquipmentRevision, Is.GreaterThan(revisionBefore), "EquipmentRevision advances on every mutation.");
            Assert.That(_receiver.GetLootAmount(_vitalityNecklace.LootId), Is.Zero, "The unit left the backpack.");
            Assert.That(_equipment.TryGetSlotRaidOrigin(EquipmentSlot.Necklace, out _), Is.True, "Its Raid provenance moved with it.");
            foreach (EquipmentSlot other in EquipmentSlotRules.AllSlots)
                if (other != EquipmentSlot.Necklace)
                    Assert.That(_equipment.IsSlotOccupied(other), Is.False, $"The necklace never leaks into {other}.");

            // A second necklace follows the armor rule: refused while the slot is occupied, with no state change at all.
            int revisionEquipped = _equipment.ObservedEquipmentRevision;
            Assert.That(_equipment.CanEquip(_protectionNecklace.LootId, EquipmentSlot.Necklace), Is.False);
            yield return EquipThroughAuthority(_protectionNecklace, EquipmentOperationResult.SlotOccupied);
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(revisionEquipped));
            Assert.That(_receiver.GetLootAmount(_protectionNecklace.LootId), Is.EqualTo(1));
            Assert.That(_equipment.TryGetSlotDefinition(EquipmentSlot.Necklace, out equipped), Is.True);
            Assert.That(equipped.LootId, Is.EqualTo(_vitalityNecklace.LootId));

            yield return Unequip(EquipmentSlot.Necklace, EquipmentOperationResult.Succeeded);
            Assert.That(_equipment.IsSlotOccupied(EquipmentSlot.Necklace), Is.False);
            Assert.That(_receiver.GetLootAmount(_vitalityNecklace.LootId), Is.EqualTo(1), "Unequipping returns the necklace to the backpack.");
            Assert.That(_equipment.ObservedEquipmentRevision, Is.GreaterThan(revisionEquipped));

            yield return Equip(_protectionNecklace, EquipmentOperationResult.Succeeded);
            Assert.That(_equipment.TryGetSlotDefinition(EquipmentSlot.Necklace, out equipped), Is.True);
            Assert.That(equipped.LootId, Is.EqualTo(_protectionNecklace.LootId));
        }

        [UnityTest]
        public IEnumerator Necklace_AMismatchedItemOrSlot_IsRejectedByAuthorityWithoutAnyStateChange()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[]
            {
                new LootEntry(_vitalityNecklace.LootId, 1), new LootEntry(_helmet.LootId, 1), new LootEntry(_meleeWeapon.LootId, 1)
            });
            int revision = _equipment.ObservedEquipmentRevision;
            int necklaces = _receiver.GetLootAmount(_vitalityNecklace.LootId);

            Assert.That(_equipment.TryRequestEquip(_vitalityNecklace.LootId, EquipmentSlot.Helmet), Is.False);
            Assert.That(_equipment.TryRequestEquip(_helmet.LootId, EquipmentSlot.Necklace), Is.False);
            yield return EquipThroughAuthority(_vitalityNecklace, EquipmentSlot.Helmet, EquipmentOperationResult.InvalidEquipment);
            yield return EquipThroughAuthority(_vitalityNecklace, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.InvalidEquipment);
            yield return EquipThroughAuthority(_helmet, EquipmentSlot.Necklace, EquipmentOperationResult.InvalidEquipment);
            yield return EquipThroughAuthority(_meleeWeapon, EquipmentSlot.Necklace, EquipmentOperationResult.InvalidEquipment);
            Assert.That(_catalog.TryGetIndex(_vitalityNecklace.LootId, out int necklaceIndex), Is.True);
            yield return InvokeAuthorityRequest(kind: 1, necklaceIndex, slotValue: 10, EquipmentOperationResult.InvalidEquipment);

            Assert.That(_equipment.HasAnyEquipment, Is.False);
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(revision));
            Assert.That(_receiver.GetLootAmount(_vitalityNecklace.LootId), Is.EqualTo(necklaces));

            Assert.That(_equipment.TryRequestUnequip(EquipmentSlot.Necklace), Is.False, "An empty slot is refused on the intention side.");
            yield return Unequip(EquipmentSlot.Necklace, EquipmentOperationResult.EmptySlot);
            Assert.That(_equipment.ObservedEquipmentRevision, Is.EqualTo(revision));
        }

        [UnityTest]
        public IEnumerator Necklace_EachOfTheFiveAppliesItsExactBonus_WithAnyWeaponSet_AndOnlyWhileEquipped()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[]
            {
                new LootEntry(_meleeWeapon.LootId, 1), new LootEntry(_rangedWeapon.LootId, 1),
                new LootEntry(_vitalityNecklace.LootId, 1), new LootEntry(_enduranceNecklace.LootId, 1),
                new LootEntry(_arcaneNecklace.LootId, 1), new LootEntry(_protectionNecklace.LootId, 1),
                new LootEntry(_mysticNecklace.LootId, 1)
            });
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            yield return Equip(_rangedWeapon, EquipmentOperationResult.Succeeded);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetA));
            AssertRuntimeStatistics(100, 100, 100, 0, 0);

            var cases = new (LootDefinition Necklace, int Health, int Stamina, int Mana, int Physical, int Magical)[]
            {
                (_vitalityNecklace, 115, 100, 100, 0, 0), (_enduranceNecklace, 100, 115, 100, 0, 0),
                (_arcaneNecklace, 100, 100, 115, 0, 0), (_protectionNecklace, 100, 100, 100, 10, 0),
                (_mysticNecklace, 100, 100, 100, 0, 10)
            };
            foreach (var bonus in cases)
            {
                // Only the necklace changes, so the revision cache must refresh on that alone.
                yield return Equip(bonus.Necklace, EquipmentOperationResult.Succeeded);
                AssertRuntimeStatistics(bonus.Health, bonus.Stamina, bonus.Mana, bonus.Physical, bonus.Magical);
                yield return Unequip(EquipmentSlot.Necklace, EquipmentOperationResult.Succeeded);
                AssertRuntimeStatistics(100, 100, 100, 0, 0);
            }

            // The Weapon Set does not matter: leave Set A (the active one) and the bonus stays.
            yield return Equip(_vitalityNecklace, EquipmentOperationResult.Succeeded);
            AssertRuntimeStatistics(115, 100, 100, 0, 0);
            yield return Unequip(EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetB));
            AssertRuntimeStatistics(115, 100, 100, 0, 0);
            yield return Unequip(EquipmentSlot.WeaponSetBMainHand, EquipmentOperationResult.Succeeded);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.None));
            AssertRuntimeStatistics(115, 100, 100, 0, 0);
            yield return Unequip(EquipmentSlot.Necklace, EquipmentOperationResult.Succeeded);
            AssertRuntimeStatistics(100, 100, 100, 0, 0);
        }

        [UnityTest]
        public IEnumerator Necklace_AGemInItsSocket_IsActiveWithEitherWeaponSet_AndGoneOnceTheNecklaceIsUnequipped()
        {
            yield return StartRaidPlayer();
            yield return SyncInventory(new[] { new LootEntry(_meleeWeapon.LootId, 1), new LootEntry(_rangedWeapon.LootId, 1) });
            EquipmentUnitNetworkData socketed = GemRecord(GemSocketPieceKind.Necklace, 1, 0, _fortitudePerfect);
            yield return ReceiveUnit(_vitalityNecklace, socketed);
            yield return Equip(_meleeWeapon, EquipmentOperationResult.Succeeded);
            yield return Equip(_rangedWeapon, EquipmentOperationResult.Succeeded);

            yield return EquipFromBackpack(_vitalityNecklace, EquipmentSlot.Necklace, FindUnitSlot(_vitalityNecklace, socketed));
            AssertSlotRecord(EquipmentSlot.Necklace, socketed);
            AssertRuntimeStatistics(100 + 15 + 30, 100, 100, 0, 0);

            yield return Unequip(EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            Assert.That(_equipment.ActiveWeaponSetSlot, Is.EqualTo(WeaponSetSlot.SetB));
            AssertRuntimeStatistics(145, 100, 100, 0, 0);
            yield return Unequip(EquipmentSlot.WeaponSetBMainHand, EquipmentOperationResult.Succeeded);
            AssertRuntimeStatistics(145, 100, 100, 0, 0);

            yield return Unequip(EquipmentSlot.Necklace, EquipmentOperationResult.Succeeded);
            AssertRuntimeStatistics(100, 100, 100, 0, 0);
            Assert.That(_receiver.GetLootAmount(_vitalityNecklace.LootId), Is.EqualTo(1));
            Assert.That(FindUnitSlot(_vitalityNecklace, socketed), Is.GreaterThanOrEqualTo(0), "The socketed unit came back whole.");
        }

        [UnityTest]
        public IEnumerator RaidAdmission_ASocketedNecklace_ReachesTheNinthSlotWithItsRecord_AndExtractsUnchanged()
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            LootEntry necklace = PieceUnit(_vitalityNecklace, SocketsOf(GemSocketPieceKind.Necklace, 1));
            var entries = new List<LootEntry> { new LootEntry(_meleeWeapon.LootId, 1, isEquipmentUnit: true), necklace };
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Necklace)] = 2;
            Assert.That(indices, Has.Length.EqualTo(9));
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), "necklace-admission", entries,
                CreateAttributes(strength: 10), indices);
            Assert.That(admission.IsValid, Is.True);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.True, error);

                Assert.That(_equipment.TryGetSlotLoot(EquipmentSlot.Necklace, out LootEntry placed), Is.True);
                Assert.That(placed.LootId, Is.EqualTo(_vitalityNecklace.LootId));
                Assert.That(_equipment.TryGetSlotRecord(EquipmentSlot.Necklace, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(Bound(necklace)), "The ninth slot holds the unit record of the admitted necklace.");
                Assert.That(record.IsEmpty, Is.False);
                Assert.That(_equipment.TryGetSlotRaidOrigin(EquipmentSlot.Necklace, out _), Is.True);
                Assert.That(_receiver.OccupiedSlotCount, Is.Zero, "Equipped pieces do not stay in the backpack.");

                Assert.That(PlayerExpeditionLootSnapshot.TryCapture(_receiver, _equipment, out var snapshot, out error), Is.True, error);
                Assert.That(snapshot.Necklace.HasValue, Is.True);
                Assert.That(snapshot.Necklace.Value.LootId, Is.EqualTo(_vitalityNecklace.LootId), "The expedition snapshot holds the necklace...");
                Assert.That(snapshot.NecklaceOrigin.HasValue, Is.True, "...with its origin.");
                Assert.That(snapshot.EquipmentUnits, Has.Count.EqualTo(2));
                Assert.That(snapshot.EquipmentUnits[1], Is.EqualTo(new ExpeditionEquipmentUnit(_vitalityNecklace.LootId, snapshot.NecklaceOrigin.Value, record, EquipmentSlot.Necklace)));
                Assert.That(snapshot.TryEnsureCorpseContainerCanCarry(out string carrierError), Is.True, carrierError);
                Assert.That(RaidAdmissionLoadoutMatcher.Matches(admission, snapshot, _equipment, _catalog), Is.True);

                // Extraction: the staged slot record and the rebuilt prepared equipment keep the socket and its gem.
                StageAndPair(out ExtractionPayloadBuilder.StagedHalf stage, out List<StashItem> items, out PreparedEquipmentLoadout prepared);
                int slot = Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Necklace);
                Assert.That(slot, Is.GreaterThanOrEqualTo(0));
                Assert.That(stage.SlotWords[slot * 2], Is.EqualTo(record.Word0));
                Assert.That(stage.SlotWords[slot * 2 + 1], Is.EqualTo(record.Word1));
                Assert.That(prepared.Necklace, Is.EqualTo(_vitalityNecklace.LootId), "After a successful extraction the necklace is still equipped.");
                Assert.That(prepared.GetInstance(EquipmentSlot.Necklace).GemSocketCount, Is.EqualTo(1));
                Assert.That(prepared.GetInstance(EquipmentSlot.Necklace).GemSockets.Kind, Is.EqualTo(GemSocketPieceKind.Necklace));
                Assert.That(items, Is.Empty);

                // The exact snapshot clears the ninth slot with everything else, once.
                Assert.That(snapshot.MatchesCurrent(_receiver, _equipment, out error), Is.True, error);
                Assert.That(snapshot.TryClearExact(_receiver, _equipment, out error), Is.True, error);
                Assert.That(_equipment.IsSlotOccupied(EquipmentSlot.Necklace), Is.False);
                Assert.That(_equipment.HasAnyEquipment, Is.False);
            });
        }

        // ---- US-95 / TASK-369 T7 (S14): an imbued necklace keeps its imbuing through admission, the slot, the snapshot and the extraction ----

        [UnityTest]
        public IEnumerator RaidAdmission_ASocketlessImbuedNecklace_ReachesTheNinthSlotWithItsImbuing_AndExtractsUnchanged() =>
            ImbuedNecklaceAdmissionToExtraction(sockets: 0);

        [UnityTest]
        public IEnumerator RaidAdmission_AnImbuedNecklaceWithItsSocket_ReachesTheNinthSlotWithItsImbuing_AndExtractsUnchanged() =>
            ImbuedNecklaceAdmissionToExtraction(sockets: 1);

        private IEnumerator ImbuedNecklaceAdmissionToExtraction(int sockets)
        {
            yield return StartRaidPlayer(CreateAttributes(strength: 10));
            yield return SyncInventory(Array.Empty<LootEntry>());
            var imbue = new EquipmentImbue(ImbueElement.Toxic);
            LootEntry necklace = sockets == 0
                ? new LootEntry(_vitalityNecklace.LootId, 1, imbue: imbue, pieceKind: GemSocketPieceKind.Necklace)
                : new LootEntry(_vitalityNecklace.LootId, 1, gemSockets: SocketsOf(GemSocketPieceKind.Necklace, sockets), imbue: imbue, isEquipmentUnit: true);
            var entries = new List<LootEntry> { new LootEntry(_meleeWeapon.LootId, 1, isEquipmentUnit: true), necklace };
            var indices = new int[EquipmentSlotRules.AllSlots.Length];
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = 1;
            indices[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Necklace)] = 2;
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            var admission = new RaidAdmissionData(code, new ProfileId("equipment-test-profile"), "necklace-imbue-admission", entries,
                CreateAttributes(strength: 10), indices);
            Assert.That(admission.IsValid, Is.True);

            yield return InSlotSimulation(() =>
            {
                Assert.That(NetworkSpawnManager.TryInitializeRaidAdmission(admission, _catalog,
                    CapacityParticipant(), _receiver, _equipment, out string error), Is.True, error);

                Assert.That(_equipment.TryGetSlotRecord(EquipmentSlot.Necklace, out EquipmentUnitNetworkData record), Is.True);
                Assert.That(record, Is.EqualTo(Bound(necklace)), "The ninth slot holds the unit record of the admitted necklace.");
                Assert.That(record.Imbue, Is.EqualTo(imbue));
                Assert.That(record.TryResolve(GemSocketPieceKind.Necklace, _catalog, out GemSocketSet resolved, out int level, out _, out error), Is.True, error);
                Assert.That((resolved.Count, level), Is.EqualTo((sockets, 0)));
                Assert.That(_equipment.TryGetElementalResistance(ImbueElement.Toxic, out float toxic), Is.True);
                Assert.That(toxic, Is.EqualTo(0.15f).Within(0.0001f), "The admitted necklace resists from the first tick, with no Weapon Set.");

                Assert.That(PlayerExpeditionLootSnapshot.TryCapture(_receiver, _equipment, out var snapshot, out error), Is.True, error);
                Assert.That(snapshot.EquipmentUnits[1], Is.EqualTo(new ExpeditionEquipmentUnit(_vitalityNecklace.LootId, snapshot.NecklaceOrigin.Value, record, EquipmentSlot.Necklace)),
                    "The expedition snapshot keeps the exact record, imbuing included.");
                Assert.That(snapshot.TryEnsureCorpseContainerCanCarry(out string carrierError), Is.True, carrierError);
                Assert.That(RaidAdmissionLoadoutMatcher.Matches(admission, snapshot, _equipment, _catalog), Is.True);

                // Extraction: the staged slot record and the rebuilt prepared equipment keep the imbuing.
                StageAndPair(out ExtractionPayloadBuilder.StagedHalf stage, out List<StashItem> items, out PreparedEquipmentLoadout prepared);
                int slot = Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Necklace);
                Assert.That(stage.SlotWords[slot * 2], Is.EqualTo(record.Word0));
                Assert.That(stage.SlotWords[slot * 2 + 1], Is.EqualTo(record.Word1));
                EquipmentInstance back = prepared.GetInstance(EquipmentSlot.Necklace);
                Assert.That(back.Imbue, Is.EqualTo(imbue), "After a successful extraction the necklace is still imbued.");
                Assert.That(back.GemSocketCount, Is.EqualTo(sockets));
                Assert.That(back.ArmorUpgradeLevel, Is.Zero);
                Assert.That(items, Is.Empty);

                Assert.That(snapshot.MatchesCurrent(_receiver, _equipment, out error), Is.True, error);
                Assert.That(snapshot.TryClearExact(_receiver, _equipment, out error), Is.True, error);
                Assert.That(_equipment.IsSlotOccupied(EquipmentSlot.Necklace), Is.False);
            });
        }

        // ---- fixture -------------------------------------------------------------------------

        private IEnumerator StartRaidPlayer(
            CharacterAttributeState? admittedAttributes = null,
            bool deferParticipantLink = false)
        {
            // The player prefab logs missing dependencies for systems this fixture does not host.
            LogAssert.ignoreFailingMessages = true;
            yield return StartRunner();

            CharacterAttributeState attributes = admittedAttributes ??
                ProgressionBalanceDefaults.InitialCharacterAttributeState;
            NetworkObject participantObject = SpawnParticipant(attributes);
            _participantObject = participantObject;
            _participant = participantObject.GetComponent<NetworkRaidParticipant>();
            _attributeOverride = participantObject.GetComponent<RuntimeAttributeOverrideNetworkController>();
            NetworkObject playerObject = SpawnPlayer(deferParticipantLink ? null : participantObject);
            _playerObject = playerObject;
            _equipment = playerObject.GetComponent<PlayerWeaponEquipmentNetworkController>();
            _receiver = playerObject.GetComponent<PlayerLootReceiver>();
            _combat = playerObject.GetComponent<PlayerCombatNetworkController>();
            _character = playerObject.GetComponent<PlayerCharacter>();
            _stamina = playerObject.GetComponent<PlayerStaminaNetworkController>();
            Assert.That(_equipment, Is.Not.Null);
            Assert.That(_receiver, Is.Not.Null);
            Assert.That(_combat, Is.Not.Null);
            Assert.That(_character, Is.Not.Null);
            Assert.That(_stamina, Is.Not.Null);
            Assert.That(_participant, Is.Not.Null);
            Assert.That(_attributeOverride, Is.Not.Null);
            Assert.That(_equipment.HasStateAuthority, Is.True);
            Assert.That(_equipment.HasInputAuthority, Is.True);

            BuildTestContent();
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(_receiver, "_lootCatalog", _catalog);

            yield return SyncInventory(new[]
            {
                new LootEntry(_meleeWeapon.LootId, 2),
                new LootEntry(_rangedWeapon.LootId, 1),
                new LootEntry(_greatsword.LootId, 1),
                new LootEntry(_helmet.LootId, 2),
                new LootEntry(_armor.LootId, 1),
                new LootEntry(_gloves.LootId, 1),
                new LootEntry(_boots.LootId, 1),
                new LootEntry(_trinket.LootId, 1),
                new LootEntry(_shield.LootId, 1)
            });
        }

        private IEnumerator StartReloadWeapon()
        {
            yield return StartRaidPlayer();
            EquipmentTestContent.SetField(_stamina, "_regenerationPerSecond", 0f);
            LootDefinition loot = Object.Instantiate(_rangedWeapon);
            WeaponDefinition weapon = Object.Instantiate(_rangedWeapon.WeaponDefinition);
            _ownedDefinitions.Add(loot);
            _ownedDefinitions.Add(weapon);
            EquipmentTestContent.SetField(weapon, "_usesReload", true);
            EquipmentTestContent.SetField(weapon, "_reloadSeconds", 1.2f);
            EquipmentTestContent.SetField(weapon, "_attackIntervalSeconds", 0f);
            EquipmentTestContent.SetField(weapon, "_attackReleaseSeconds", 0.15f);
            EquipmentTestContent.SetField(weapon, "_executionWindowSeconds", 0.1f);
            EquipmentTestContent.SetField(loot, "_weaponDefinition", weapon);
            _rangedWeapon = loot;
            _catalog = EquipmentTestContent.CreateCatalog(_meleeWeapon, _rangedWeapon, _greatsword,
                _helmet, _armor, _gloves, _boots, _trinket, _shield, _gem,
                _fortitudePerfect, _energyGem, _manaShard,
                _vitalityNecklace, _enduranceNecklace, _arcaneNecklace, _protectionNecklace, _mysticNecklace);
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(_receiver, "_lootCatalog", _catalog);
            yield return EquipThroughAuthority(_rangedWeapon, EquipmentSlot.WeaponSetAMainHand, EquipmentOperationResult.Succeeded);
            Assert.That(IsReloadHandAvailable(), Is.True);
        }

        private bool IsReloadHandAvailable() =>
            _combat.TryGetAttackStatus(EquipmentSlot.WeaponSetAMainHand, out PrimaryAttackStatus status) && status.IsAvailable;

        // Reload spans exceed WaitUntil's frame budget when the Editor renders many frames per tick.
        private IEnumerator WaitTicks(int ticks)
        {
            int until = _runner.Tick + ticks;
            yield return WaitUntilRealtime(() => _runner.Tick >= until, "Fusion did not advance the requested ticks.",
                ticks * _runner.DeltaTime + 5f);
        }

        private IEnumerator WaitForReload(string failureMessage) =>
            WaitUntilRealtime(IsReloadHandAvailable, failureMessage, 5f);

        private static IEnumerator WaitUntilRealtime(Func<bool> predicate, string failureMessage, float timeoutSeconds)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!predicate() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage);
        }

        private void BuildTestContent()
        {
            _meleeWeapon = AssetDatabase.LoadAssetAtPath<LootDefinition>(MeleeWeaponPath);
            _rangedWeapon = AssetDatabase.LoadAssetAtPath<LootDefinition>(RangedWeaponPath);
            _greatsword = AssetDatabase.LoadAssetAtPath<LootDefinition>(GreatswordPath);
            Assert.That(_meleeWeapon, Is.Not.Null, MeleeWeaponPath);
            Assert.That(_rangedWeapon, Is.Not.Null, RangedWeaponPath);
            Assert.That(_greatsword, Is.Not.Null, GreatswordPath);
            _shield = AssetDatabase.LoadAssetAtPath<LootDefinition>(ShieldPath);
            Assert.That(_shield, Is.Not.Null, ShieldPath);

            _helmet = EquipmentTestContent.CreateArmorDefinition(
                "test_helmet", LootCategory.Helmet, 10, 1, MaximumResourceType.Health, 20);
            _armor = EquipmentTestContent.CreateArmorDefinition(
                "test_armor", LootCategory.Armor, 20, 2, MaximumResourceType.Stamina, 30);
            _gloves = EquipmentTestContent.CreateArmorDefinition(
                "test_gloves", LootCategory.Gloves, 3, 30, MaximumResourceType.Mana, 40);
            _boots = EquipmentTestContent.CreateArmorDefinition(
                "test_boots", LootCategory.Boots, 4, 40, MaximumResourceType.Health, 5);
            _trinket = EquipmentTestContent.CreateNonEquippableDefinition("test_trinket");
            _gem = AssetDatabase.LoadAssetAtPath<LootDefinition>(GemPath);
            Assert.That(_gem, Is.Not.Null, GemPath);
            _fortitudePerfect = AssetDatabase.LoadAssetAtPath<LootDefinition>(FortitudePerfectGemPath);
            _energyGem = AssetDatabase.LoadAssetAtPath<LootDefinition>(EnergyGemPath);
            _manaShard = AssetDatabase.LoadAssetAtPath<LootDefinition>(ManaShardGemPath);
            Assert.That(_fortitudePerfect, Is.Not.Null, FortitudePerfectGemPath);
            Assert.That(_energyGem, Is.Not.Null, EnergyGemPath);
            Assert.That(_manaShard, Is.Not.Null, ManaShardGemPath);
            _vitalityNecklace = LoadNecklace("VitalityNecklace");
            _enduranceNecklace = LoadNecklace("EnduranceNecklace");
            _arcaneNecklace = LoadNecklace("ArcaneNecklace");
            _protectionNecklace = LoadNecklace("ProtectionNecklace");
            _mysticNecklace = LoadNecklace("MysticNecklace");

            _catalog = EquipmentTestContent.CreateCatalog(
                _meleeWeapon, _rangedWeapon, _greatsword,
                _helmet, _armor, _gloves, _boots, _trinket, _shield, _gem,
                _fortitudePerfect, _energyGem, _manaShard,
                _vitalityNecklace, _enduranceNecklace, _arcaneNecklace, _protectionNecklace, _mysticNecklace);
        }

        private NetworkObject SpawnParticipant(CharacterAttributeState attributes)
        {
            RaidParticipantId.TryCreate(1, out RaidParticipantId participantId);
            NetworkObject prefab = LoadPrefab(ParticipantPrefabGuid);
            return _runner.Spawn(
                prefab,
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        "equipment-test-profile",
                        participantId,
                        attributes,
                        ExperienceCurve.InitialLevel,
                        0,
                        "equipment-test-generation"));
        }

        private void LinkParticipant() =>
            _playerObject.GetComponent<RaidAvatarParticipantLink>().Initialize(_participantObject);

        /// <summary>A null participant spawns the avatar with no resolvable participant link.</summary>
        private NetworkObject SpawnPlayer(NetworkObject participantObject)
        {
            NetworkObject prefab = LoadPrefab(PlayerPrefabGuid);
            return _runner.Spawn(
                prefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObject));
        }

        private NetworkObject LoadPrefab(string prefabGuid)
        {
            NetworkPrefabId prefabId =
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(prefabGuid));
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, prefabGuid);
            return prefab;
        }

        private static CharacterAttributeState CreateAttributes(
            int strength, int vitality = 5, int resistance = 5)
        {
            Assert.That(
                CharacterAttributeState.TryCreate(
                    vitality, resistance, strength, 5, 5, 5, 0, out CharacterAttributeState attributes),
                Is.True);
            return attributes;
        }

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("PlayerEquipmentTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerEquipmentSimulationDriver>();
            _cooldownDriver = runnerObject.AddComponent<PrimaryAttackStatusSimulationDriver>();
            _slotActionDriver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();
            _runner.ProvideInput = true;

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"equipment-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });

            while (!start.IsCompleted)
            {
                yield return null;
            }

            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private NetworkObject Spawn(string prefabGuid, PlayerRef inputAuthority)
        {
            NetworkPrefabId prefabId =
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(prefabGuid));
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, prefabGuid);
            return _runner.Spawn(prefab, Vector3.zero, Quaternion.identity, inputAuthority);
        }

        private IEnumerator SyncInventory(IReadOnlyList<LootEntry> items)
        {
            int previous = _driver.CompletionSequence;
            _driver.RequestForceSyncLoadout(_receiver, items);
            yield return WaitUntil(
                () => _driver.CompletionSequence != previous,
                "The inventory setup never ran inside Fusion simulation.");
            Assert.That(_driver.LastResult, Is.True, _driver.LastError);
        }

        private IEnumerator InSlotSimulation(Action action)
        {
            _slotActionDriver.ClearException();
            _slotActionDriver.PendingAction = _ => action();
            yield return WaitUntil(() => _slotActionDriver.PendingAction == null, "The addressed test action did not execute.");
            Assert.That(_slotActionDriver.LastException, Is.Null, _slotActionDriver.LastException?.ToString());
        }

        private void GrantSlotTestLoot(LootId lootId, int playerOrigin)
        {
            Assert.That(RaidParticipantId.TryCreate(playerOrigin, out RaidParticipantId participantId), Is.True);
            Assert.That(RaidLootOriginTransfer.TryCreatePlayer(participantId, 1, out RaidLootOriginTransfer transfer), Is.True);
            var receive = new LootTransferRequest(new EntityId(int.MaxValue), _receiver.Id, lootId, 1, _runner.Tick);
            Assert.That(_receiver.ValidateReceive(receive), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(_receiver.ValidateRaidLootOriginReceive(receive, transfer), Is.EqualTo(LootTransferFailureReason.None));
            _receiver.CommitRaidLootReceive(receive, transfer);
        }

        private IEnumerator EquipInventorySlot(int sourceSlot, int expectedRevision,
            EquipmentOperationResult expected, Action afterSent = null)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;
            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                yield return InSlotSimulation(() =>
                {
                    Assert.That(_equipment.TryRequestEquip(_meleeWeapon.LootId, EquipmentSlot.WeaponSetAMainHand,
                        sourceSlot, expectedRevision), Is.True);
                    afterSent?.Invoke();
                });
                yield return WaitUntil(() => observed != EquipmentOperationResult.None,
                    "The addressed equipment intention never resolved.");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }
            Assert.That(observed, Is.EqualTo(expected));
        }

        /// <summary>Drives the full Input Authority intention and waits for the confirmation.</summary>
        private IEnumerator Equip(LootDefinition definition, EquipmentOperationResult expected)
        {
            Assert.That(
                _equipment.TryRequestEquip(definition.LootId, ResolveTestTarget(definition)),
                Is.True,
                $"The equip intention for {definition.Id} was refused before reaching authority.");
            yield return AwaitResolution(expected);
        }

        /// <summary>
        /// Bypasses the client-side guard so an authoritative rejection can be observed directly.
        /// </summary>
        private IEnumerator EquipThroughAuthority(
            LootDefinition definition,
            EquipmentOperationResult expected)
            => EquipThroughAuthority(definition, ResolveTestTarget(definition), expected);

        private IEnumerator EquipThroughAuthority(
            LootDefinition definition,
            EquipmentSlot slot,
            EquipmentOperationResult expected)
        {
            Assert.That(_catalog.TryGetIndex(definition.LootId, out int catalogIndex), Is.True);
            yield return InvokeAuthorityRequest(kind: 1, catalogIndex, (int)slot, expected);
        }

        private EquipmentSlot ResolveTestTarget(LootDefinition definition)
        {
            EquipmentSlot fixedSlot = EquipmentSlotRules.ResolveFixedSlot(definition.Category);
            if (fixedSlot != EquipmentSlot.None) return fixedSlot;
            return !_equipment.IsSlotOccupied(EquipmentSlot.WeaponSetAMainHand)
                ? EquipmentSlot.WeaponSetAMainHand
                : EquipmentSlot.WeaponSetBMainHand;
        }

        private IEnumerator Unequip(EquipmentSlot slot, EquipmentOperationResult expected)
        {
            if (expected == EquipmentOperationResult.Succeeded ||
                expected == EquipmentOperationResult.InventoryFull)
            {
                Assert.That(
                    _equipment.TryRequestUnequip(slot),
                    Is.True,
                    $"The unequip intention for {slot} was refused before reaching authority.");
                yield return AwaitResolution(expected);
                yield break;
            }

            yield return InvokeAuthorityRequest(kind: 2, -1, (int)slot, expected);
        }

        /// <summary>
        /// Sends the equipment request straight to State Authority, skipping the local guard that
        /// already refuses obviously invalid intentions, so authoritative rejections are observable.
        /// The request sequence is advanced exactly like the production sender does.
        /// </summary>
        private IEnumerator InvokeAuthorityRequest(
            int kind,
            int catalogIndex,
            int slotValue,
            EquipmentOperationResult expected)
        {
            FieldInfo sequenceField = typeof(PlayerWeaponEquipmentNetworkController)
                .GetField("_nextRequestSequence", BindingFlags.Instance | BindingFlags.NonPublic);
            int sequence = (int)sequenceField.GetValue(_equipment) + 1;
            sequenceField.SetValue(_equipment, sequence);

            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;

            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                typeof(PlayerWeaponEquipmentNetworkController)
                    .GetMethod("RPC_RequestEquipment", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(_equipment, new object[] { kind, catalogIndex, slotValue, sequence, -1, -1, default(RpcInfo) });

                yield return WaitUntil(
                    () => observed != EquipmentOperationResult.None,
                    $"The authority never resolved the request (expected {expected}).");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(expected));
        }

        private IEnumerator AwaitResolution(EquipmentOperationResult expected)
        {
            EquipmentOperationResult observed = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult result) => observed = result;

            _equipment.EquipRequestResolved += OnResolved;
            try
            {
                yield return WaitUntil(
                    () => observed != EquipmentOperationResult.None,
                    $"The authority never confirmed the request (expected {expected}).");
            }
            finally
            {
                _equipment.EquipRequestResolved -= OnResolved;
            }

            Assert.That(observed, Is.EqualTo(expected));
        }

        private LootDefinition ResolveActiveWeapon()
        {
            Assert.That(_equipment.TryGetEquippedDefinition(out LootDefinition definition), Is.True);
            return definition;
        }

        private static void AssertRuntimeParameters(
            MonoBehaviour attack,
            float damage,
            DamageType damageType,
            float cooldown,
            float range,
            float knockback)
        {
            FieldInfo field = attack.GetType().GetField(
                "_runtimeParameters",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            var actual = (AttackExecutionParameters)field.GetValue(attack);
            Assert.That(actual.Damage, Is.EqualTo(damage).Within(0.0001f));
            Assert.That(actual.DamageType, Is.EqualTo(damageType));
            Assert.That(actual.CooldownSeconds, Is.EqualTo(cooldown).Within(0.0001f));
            Assert.That(actual.Range, Is.EqualTo(range).Within(0.0001f));
            Assert.That(actual.KnockbackForce, Is.EqualTo(knockback).Within(0.0001f));
        }

        private void AssertRuntimeStatistics(
            int maximumHealth,
            int maximumStamina,
            int maximumMana,
            int physicalDefense,
            int magicalDefense)
        {
            Assert.That(_character.TryGetRuntimeStatistics(out PlayerRuntimeStatistics statistics), Is.True);
            Assert.That(statistics.MaximumHealth, Is.EqualTo(maximumHealth));
            Assert.That(statistics.MaximumStamina, Is.EqualTo(maximumStamina));
            Assert.That(statistics.MaximumMana, Is.EqualTo(maximumMana));
            Assert.That(statistics.PhysicalDefense, Is.EqualTo(physicalDefense));
            Assert.That(statistics.MagicalDefense, Is.EqualTo(magicalDefense));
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

        private bool TryGetRuntimeStatistics(out PlayerRuntimeStatistics statistics)
        {
            statistics = default;
            return _character != null && _character.TryGetRuntimeStatistics(out statistics);
        }

        private bool TryGetEffectiveStrength(out int strength)
        {
            strength = 0;
            return _participant != null &&
                _participant.TryGetCharacterAttributeState(out CharacterAttributeState attributes) &&
                attributes.TryGetValue(CharacterAttribute.Strength, out strength);
        }

        private static bool TryGetRuntimeDamage(MonoBehaviour attack, out float damage)
        {
            damage = 0f;
            if (attack == null)
            {
                return false;
            }

            FieldInfo field = attack.GetType().GetField(
                "_runtimeParameters",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null)
            {
                return false;
            }

            damage = ((AttackExecutionParameters)field.GetValue(attack)).Damage;
            return true;
        }

        private static int TotalIn(IReadOnlyList<LootEntry> entries, LootId lootId)
        {
            int total = 0;
            for (int index = 0; index < entries.Count; index++)
            {
                if (entries[index].LootId == lootId)
                {
                    total += entries[index].Amount;
                }
            }

            return total;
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

        // Sample after Movement (-10) and Combat (-7), so the assertion observes the actual accepting tick,
        // not a Render event that might arrive after another Sprint payment.
        [DefaultExecutionOrder(10)]
        private sealed class CombatTickObservationDriver : SimulationBehaviour
        {
            public Action OnTick { get; set; }
            public override void FixedUpdateNetwork()
            {
                if (Runner.IsForward) OnTick?.Invoke();
            }
        }

        private sealed class SecondaryActionInputDriver : NetworkRunnerCallbacksAdapter
        {
            public bool SecondaryHeld { get; set; }
            public bool PrimaryHeld { get; set; }
            public bool SetBHeld { get; set; }
            public bool SetAHeld { get; set; }
            public bool SprintHeld { get; set; }
            public Vector2 MoveDirection { get; set; }

            public override void OnInput(NetworkRunner runner, NetworkInput input)
            {
                PlayerNetworkInput playerInput = default;
                playerInput.MoveDirection = MoveDirection;
                playerInput.Buttons.Set(PlayerInputButton.Sprint, SprintHeld);
                playerInput.Buttons.Set(PlayerInputButton.SecondaryAction, SecondaryHeld);
                playerInput.Buttons.Set(PlayerInputButton.PrimaryAttack, PrimaryHeld);
                playerInput.Buttons.Set(PlayerInputButton.WeaponSetB, SetBHeld);
                playerInput.Buttons.Set(PlayerInputButton.WeaponSetA, SetAHeld);
                playerInput.AimWorldPosition = new Vector2(10, 10);
                input.Set(playerInput);
            }
        }
    }
}
#endif