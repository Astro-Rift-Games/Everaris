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
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Abilities
{
    /// <summary>
    /// Continuous (Toggle) cycle of TASK-400 on the real avatar prefab and its real resources. No MVP ability is
    /// continuous, so a catalog ability is configured as one in memory.
    /// </summary>
    public sealed class ContinuousAbilityPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string StaminaAbility = "charge";
        private const string ManaAbility = "arcane_projectile";
        private const UniversalAbilitySlot Slot = UniversalAbilitySlot.Slot1;
        private const int Cost = 10;
        private const int CostPerSecond = 4;
        private const float ToggleCooldown = 0.4f;

        private readonly List<ScriptableObject> _assets = new();
        private readonly List<AbilityExecutionStopReason> _interruptions = new();
        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private SlotInputDriver _input;
        private NetworkRaidParticipant _participant;
        private PlayerAbilityRuntimeNetworkController _runtime;
        private TestAbilityExecutionBehaviour _behaviour;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
                Object.Destroy(_runner.gameObject);
            }
            foreach (var asset in _assets) if (asset != null) Object.Destroy(asset);
            _assets.Clear();
            _interruptions.Clear();
        }

        [UnityTest]
        public IEnumerator Active_PaysTheActivationCostOnceAndThenTheCostPerSecondWithoutInput()
        {
            yield return Begin(StaminaAbility);
            float before = Stamina();
            yield return Press();
            Assert.That(Stamina(), Is.EqualTo(before - Cost), "Only the activation cost is paid at once.");
            _input.SupplyInput = false;
            int activated = ActivationTick();

            yield return WaitUntilTick(activated + Ticks(0.9f));
            Assert.That(Stamina(), Is.EqualTo(before - Cost), "Nothing is charged before a full second.");
            yield return WaitUntilTick(activated + Ticks(2.5f));

            Assert.That(Stamina(), Is.EqualTo(before - Cost - 2 * CostPerSecond));
            Assert.That(IsActive(), Is.True);
            Assert.That(_behaviour.Begins, Is.EqualTo(1));
            Assert.That(_behaviour.Stops, Is.Zero);
        }

        [UnityTest]
        public IEnumerator SecondPress_EndsItForFree_AndTheToggleCooldownAppliesInBothDirections()
        {
            yield return Begin(StaminaAbility);
            yield return Press();
            yield return Press();
            Assert.That(_runtime.GetLastActivationFailure(Slot), Is.EqualTo(AbilityActivationFailure.Cooldown));
            Assert.That(IsActive(), Is.True, "A press inside the toggle cooldown does not end it.");

            yield return WaitUntil(() => !_runtime.IsOnCooldown(Slot));
            float balance = Stamina();
            yield return Press();
            Assert.That(_runtime.GetLastActivationFailure(Slot), Is.EqualTo(AbilityActivationFailure.None));
            Assert.That(IsActive(), Is.False);
            Assert.That(_behaviour.LastStop, Is.EqualTo(AbilityExecutionStopReason.Deactivated));
            Assert.That(_behaviour.Stops, Is.EqualTo(1));
            Assert.That(Stamina(), Is.EqualTo(balance), "Deactivating is free.");
            Assert.That(_runtime.IsOnCooldown(Slot), Is.True, "Deactivating restarts the toggle cooldown.");

            yield return Press();
            Assert.That(_runtime.GetLastActivationFailure(Slot), Is.EqualTo(AbilityActivationFailure.Cooldown));
            Assert.That(IsActive(), Is.False);
            yield return WaitUntil(() => !_runtime.IsOnCooldown(Slot));
            yield return Press();
            Assert.That(IsActive(), Is.True);
            Assert.That(_behaviour.Begins, Is.EqualTo(2));
            Assert.That(_interruptions, Is.Empty, "A voluntary deactivation is not an interruption.");
        }

        [UnityTest]
        public IEnumerator UnpayablePeriodicCost_EndsItWithoutAPartialPayment()
        {
            yield return Begin(StaminaAbility);
            yield return SetStamina(Cost + CostPerSecond + 1f);
            yield return Press();
            int activated = ActivationTick();
            yield return WaitUntilTick(activated + Ticks(1.5f));
            Assert.That(IsActive(), Is.True);
            Assert.That(Stamina(), Is.EqualTo(1f));

            yield return WaitUntilTick(activated + Ticks(2.2f));
            Assert.That(IsActive(), Is.False);
            Assert.That(_behaviour.LastStop, Is.EqualTo(AbilityExecutionStopReason.ResourceDepleted));
            Assert.That(Stamina(), Is.EqualTo(1f), "The balance that does not cover a payment is kept.");
            Assert.That(_interruptions, Is.EqualTo(new[] { AbilityExecutionStopReason.ResourceDepleted }));
        }

        [UnityTest]
        public IEnumerator RecoveredResource_ExtendsTheExecution()
        {
            yield return Begin(StaminaAbility);
            yield return SetStamina(Cost + CostPerSecond + 1f);
            yield return Press();
            int activated = ActivationTick();
            yield return WaitUntilTick(activated + Ticks(1.3f));
            yield return SetStamina(CostPerSecond + 1f);
            yield return WaitUntilTick(activated + Ticks(2.4f));
            Assert.That(IsActive(), Is.True);
            Assert.That(Stamina(), Is.EqualTo(1f));
        }

        [UnityTest]
        public IEnumerator DeclaredCrowdControl_DoesNotEndIt_AndItKeepsPaying()
        {
            yield return Begin(StaminaAbility, toleratesStun: true, toleratesKnockback: true);
            // The behaviour-level answer belongs to ordinary abilities: the definition decides for a continuous one.
            _behaviour.Interruptible = true;
            yield return Press();
            int activated = ActivationTick();
            float balance = Stamina();
            yield return InSimulation(() => Assert.That(_runtime.GetComponent<PlayerStunNetworkEffect>().TryApply(1.5f), Is.True));
            yield return InSimulation(() => _runtime.GetComponent<PlayerMovementNetworkController>()
                .TryApplyKnockback(Vector2.right, 6f, true));
            yield return WaitUntilTick(activated + Ticks(1.2f));
            Assert.That(IsActive(), Is.True);
            Assert.That(_behaviour.Stops, Is.Zero);
            Assert.That(Stamina(), Is.EqualTo(balance - CostPerSecond));

            yield return Press();
            Assert.That(IsActive(), Is.True, "A stunned player cannot use the slot, not even to deactivate.");
            Assert.That(_runtime.GetLastActivationFailure(Slot), Is.EqualTo(AbilityActivationFailure.PlayerUnavailable));
        }

        [UnityTest]
        public IEnumerator UndeclaredStun_EndsIt()
        {
            yield return Begin(StaminaAbility, toleratesKnockback: true);
            yield return Press();
            yield return InSimulation(() => _runtime.GetComponent<PlayerStunNetworkEffect>().TryApply(1f));
            Assert.That(IsActive(), Is.False);
            Assert.That(_behaviour.LastStop, Is.EqualTo(AbilityExecutionStopReason.Stun));
        }

        [UnityTest]
        public IEnumerator UndeclaredKnockback_EndsIt_WhateverTheBehaviourAnswers()
        {
            yield return Begin(StaminaAbility, toleratesStun: true);
            _behaviour.Interruptible = false;
            yield return Press();
            yield return InSimulation(() => _runtime.GetComponent<PlayerMovementNetworkController>()
                .TryApplyKnockback(Vector2.right, 6f, true));
            Assert.That(IsActive(), Is.False);
            Assert.That(_behaviour.LastStop, Is.EqualTo(AbilityExecutionStopReason.Knockback));
        }

        [UnityTest]
        public IEnumerator Downed_EndsItEvenWithDeclaredTolerance()
        {
            yield return Begin(StaminaAbility, toleratesStun: true, toleratesKnockback: true);
            yield return Press();
            yield return InSimulation(() =>
                Assert.That(_runtime.GetComponent<PlayerDownedStateNetworkController>().TryEnterDowned(), Is.True));
            yield return WaitTicks();
            Assert.That(IsActive(), Is.False);
            Assert.That(_behaviour.LastStop, Is.EqualTo(AbilityExecutionStopReason.Downed));
        }

        [UnityTest]
        public IEnumerator Disconnection_EndsAPeriodicManaAbility()
        {
            yield return Begin(ManaAbility);
            yield return Press();
            Assert.That(IsActive(), Is.True);
            yield return InSimulation(() => _participant.GetComponent<RaidParticipantConnectivity>().IsDisconnected = true);
            yield return WaitTicks();
            Assert.That(IsActive(), Is.False);
            Assert.That(_behaviour.LastStop, Is.EqualTo(AbilityExecutionStopReason.Disconnected));

            yield return InSimulation(() => _participant.GetComponent<RaidParticipantConnectivity>().IsDisconnected = false);
            yield return WaitTicks();
            Assert.That(IsActive(), Is.False, "A reconnection never reactivates it (Doc 21 §8.2).");
        }

        [UnityTest]
        public IEnumerator Disconnection_DoesNotEndAStaminaAbility()
        {
            yield return Begin(StaminaAbility);
            yield return Press();
            yield return InSimulation(() => _participant.GetComponent<RaidParticipantConnectivity>().IsDisconnected = true);
            yield return WaitTicks();
            Assert.That(IsActive(), Is.True);
        }

        [UnityTest]
        public IEnumerator CopiedActiveState_KeepsThePaymentScheduleWithoutPayingAgain()
        {
            yield return Begin(ManaAbility);
            yield return Press();
            int activated = ActivationTick();
            float balance = Mana(_runtime);
            PlayerAbilityRuntimeNetworkController source = _runtime;

            NetworkRaidParticipant participant = SpawnParticipant("continuous-target", ManaAbility);
            PlayerAbilityRuntimeNetworkController target = SpawnAvatar(null, source);
            SetField(target, "_restoreSpawn", true);
            SetField(target.GetComponent<PlayerManaNetworkController>(), "_restoreSpawn", true);
            yield return InSimulation(() =>
            {
                target.CopyStateFrom(source);
                target.GetComponent<PlayerManaNetworkController>()
                    .CopyStateFrom(source.GetComponent<PlayerManaNetworkController>());
            });
            target.GetComponent<RaidAvatarParticipantLink>().SetRestoredParticipant(participant.Object.Id);
            Assert.That(participant.TrySetCurrentAvatar(target.Object), Is.True);
            yield return WaitUntil(() => target.IsInitialized);
            Assert.That(Mana(target), Is.EqualTo(balance), "The restored execution does not pay the activation again.");

            yield return WaitUntilTick(activated + Ticks(1.3f));
            Assert.That(Mana(target), Is.EqualTo(balance - CostPerSecond));
            Assert.That(Mana(source), Is.EqualTo(Mana(target)), "Both follow the same schedule.");
            Assert.That(target.HasActiveExecution, Is.True);
            Assert.That(target.GetComponent<TestAbilityExecutionBehaviour>().Begins, Is.Zero);
        }

        private IEnumerator Begin(string abilityId, bool toleratesStun = false, bool toleratesKnockback = false)
        {
            var owner = new GameObject("ContinuousAbilityTestRunner");
            _runner = owner.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            owner.AddComponent<EntityRegistry>();
            _driver = owner.AddComponent<PlayerAbilityRuntimeSimulationDriver>();
            _input = owner.AddComponent<SlotInputDriver>();
            _runner.AddCallbacks(_input);
            _runner.ProvideInput = true;
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"continuous-ability-{Guid.NewGuid():N}",
                SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            var prefabRuntime = LoadPrefab(PlayerGuid).GetComponent<PlayerAbilityRuntimeNetworkController>();
            var shippedCatalog = GetField<AbilityDefinitionCatalog>(prefabRuntime, "_catalog");
            Assert.That(shippedCatalog.TryGet(new AbilityId(abilityId), out var shipped), Is.True);
            AbilityDefinition definition = Object.Instantiate(shipped);
            _assets.Add(definition);
            SetField(definition, "_cost", Cost);
            SetField(definition, "_cooldownSeconds", ToggleCooldown);
            SetField(definition, "_isContinuous", true);
            SetField(definition, "_costPerSecond", CostPerSecond);
            SetField(definition, "_toleratesStun", toleratesStun);
            SetField(definition, "_toleratesKnockback", toleratesKnockback);
            var catalog = ScriptableObject.CreateInstance<AbilityDefinitionCatalog>();
            _assets.Add(catalog);
            SetField(catalog, "_definitions", new List<AbilityDefinition> { definition });
            SetField(catalog, "_isCacheDirty", true);

            _participant = SpawnParticipant("continuous-ability", abilityId);
            _runtime = SpawnAvatar(_participant, catalog, definition);
            Assert.That(_participant.TrySetCurrentAvatar(_runtime.Object), Is.True);
            _behaviour = _runtime.GetComponent<TestAbilityExecutionBehaviour>();
            _runtime.ExecutionInterrupted += (_, reason) => _interruptions.Add(reason);
            yield return WaitUntil(() => _runtime.IsInitialized &&
                _runtime.GetComponent<PlayerManaNetworkController>().IsInitialized);
        }

        private NetworkRaidParticipant SpawnParticipant(string profile, string abilityId)
        {
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
            RaidParticipantId.TryCreate(1, out var id);
            return _runner.Spawn(LoadPrefab(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize(profile, id, attributes,
                    ExperienceCurve.InitialLevel, 0, "ability-test",
                    preparedAbilities: new PreparedAbilityLoadout(new AbilityId(abilityId), default)))
                .GetComponent<NetworkRaidParticipant>();
        }

        private PlayerAbilityRuntimeNetworkController SpawnAvatar(NetworkRaidParticipant participant,
            PlayerAbilityRuntimeNetworkController configuredLike) => SpawnAvatar(participant,
            GetField<AbilityDefinitionCatalog>(configuredLike, "_catalog"),
            configuredLike.GetComponent<TestAbilityExecutionBehaviour>().Definition);

        private PlayerAbilityRuntimeNetworkController SpawnAvatar(NetworkRaidParticipant participant,
            AbilityDefinitionCatalog catalog, AbilityDefinition definition)
        {
            NetworkObject avatar = _runner.Spawn(LoadPrefab(PlayerGuid), Vector3.zero, Quaternion.identity,
                _runner.LocalPlayer, onBeforeSpawned: (_, instance) =>
                {
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant != null ? participant.Object : null);
                    SetField(instance.GetComponent<PlayerStaminaNetworkController>(), "_regenerationPerSecond", 0f);
                    var behaviour = instance.gameObject.AddComponent<TestAbilityExecutionBehaviour>();
                    SetField(behaviour, "_definition", definition, typeof(AbilityExecutionBehaviour));
                    var runtime = instance.GetComponent<PlayerAbilityRuntimeNetworkController>();
                    SetField(runtime, "_catalog", catalog);
                    SetField(runtime, "_executionBehaviours", new AbilityExecutionBehaviour[] { behaviour });
                });
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            return avatar.GetComponent<PlayerAbilityRuntimeNetworkController>();
        }

        private NetworkObject LoadPrefab(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private bool IsActive()
        {
            Assert.That(_runtime.TryGetExecutionSnapshot(Slot, out var snapshot), Is.True);
            return snapshot.IsActive;
        }

        private float Stamina() => _runtime.GetComponent<PlayerStaminaNetworkController>().CurrentStamina;

        private static float Mana(PlayerAbilityRuntimeNetworkController runtime) =>
            runtime.GetComponent<PlayerManaNetworkController>().CurrentMana;

        private IEnumerator SetStamina(float value) => InSimulation(() => typeof(PlayerStaminaNetworkController)
            .GetProperty("CurrentStamina").SetValue(_runtime.GetComponent<PlayerStaminaNetworkController>(), value));

        /// <summary>The tick of the last accepted activation, read from the toggle cooldown that starts with it.</summary>
        private int ActivationTick()
        {
            _runtime.TryGetExecutionSnapshot(Slot, out var snapshot);
            Assert.That(snapshot.IsActive && snapshot.Cooldown.TargetTick.HasValue, Is.True, "Fixture: it must be active.");
            return snapshot.Cooldown.TargetTick.Value - Ticks(ToggleCooldown);
        }

        private int Ticks(float seconds) => Mathf.CeilToInt(seconds / _runner.DeltaTime);

        private IEnumerator Press()
        {
            _input.Buttons = default;
            yield return WaitTicks();
            _input.Buttons.Set(PlayerInputButton.AbilitySlot1, true);
            yield return WaitTicks();
        }

        private IEnumerator WaitTicks() => WaitUntilTick(_runner.Tick.Raw + 3);

        private IEnumerator WaitUntilTick(int tick) => WaitUntil(() => _runner.Tick.Raw >= tick);

        private IEnumerator InSimulation(Action operation)
        {
            int previous = _driver.CompletionSequence;
            _driver.RequestOperation(operation);
            yield return WaitUntil(() => _driver.CompletionSequence != previous);
        }

        private static IEnumerator WaitUntil(Func<bool> predicate)
        {
            float deadline = Time.realtimeSinceStartup + 8f;
            while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(predicate(), Is.True, "The expected state was not reached.");
        }

        private static T GetField<T>(object target, string name) => (T)target.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

        private static void SetField(object target, string name, object value, Type declaringType = null)
        {
            FieldInfo field = (declaringType ?? target.GetType()).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Required field {name} was not found.");
            field.SetValue(target, value);
        }

        private sealed class SlotInputDriver : NetworkRunnerCallbacksAdapter
        {
            public NetworkButtons Buttons;
            public bool SupplyInput = true;

            public override void OnInput(NetworkRunner runner, NetworkInput input)
            {
                if (SupplyInput) input.Set(new PlayerNetworkInput { Buttons = Buttons });
            }
        }
    }
}
#endif
