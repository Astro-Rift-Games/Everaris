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

namespace Tests.PlayMode.Gems
{
    /// <summary>
    /// TASK-345 T4 on the production Raid avatar: Agilidad scales only the sprint speed (S2) and Concentración only the Mana
    /// cost of abilities (S2), both derived from the replicated equipment so Input and State Authority agree (S3, S4).
    /// </summary>
    public sealed class GemMovementAbilityEffectsPlayModeTests
    {
        private const string FocusPerfectPath = "Assets/Scriptable Objects/Loot/Definitions/GEM_FOCUS_PERFECT.asset";
        private const string AgilityPerfectPath = "Assets/Scriptable Objects/Loot/Definitions/GEM_AGILITY_PERFECT.asset";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string AvatarPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const float FocusPerfect = 0.08f;
        private const float AgilityPerfect = 0.05f;
        private const float ArcaneProjectileCost = 15f;
        private const float ArcaneProjectileCooldown = 5f;

        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private MovementInputDriver _input;
        private LootDefinition _helmet;
        private LootDefinition _focusPerfect;
        private LootDefinition _agilityPerfect;
        private LootDefinitionCatalog _catalog;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _focusPerfect = AssetDatabase.LoadAssetAtPath<LootDefinition>(FocusPerfectPath);
            _agilityPerfect = AssetDatabase.LoadAssetAtPath<LootDefinition>(AgilityPerfectPath);
            Assert.That(_focusPerfect, Is.Not.Null, FocusPerfectPath);
            Assert.That(_agilityPerfect, Is.Not.Null, AgilityPerfectPath);
            _helmet = EquipmentTestContent.CreateArmorDefinition("t345_t4_helmet", LootCategory.Helmet);
            _catalog = EquipmentTestContent.CreateCatalog(_helmet, _focusPerfect, _agilityPerfect);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) Object.DestroyImmediate(_runner.gameObject);
            EquipmentTestContent.Cleanup();
        }

        // ---- Concentración (S2) ----------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Concentracion_ReducesTheManaPaid_AndLeavesTheCooldownUnchanged()
        {
            PlayerAbilityRuntimeNetworkController runtime = null;
            yield return SpawnCaster(r => runtime = r);
            PlayerManaNetworkController mana = runtime.GetComponent<PlayerManaNetworkController>();
            yield return EquipHelmet(runtime, _focusPerfect);

            yield return PressSlot1();

            Assert.That(runtime.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.None));
            Assert.That(runtime.GetComponent<TestAbilityExecutionBehaviour>().Begins, Is.EqualTo(1));
            Assert.That(mana.CurrentMana, Is.EqualTo(100f - ArcaneProjectileCost * (1f - FocusPerfect)).Within(0.001f),
                "The Perfect Concentración gem takes 8% off the 15 Mana cost.");
            Assert.That(runtime.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out AbilityExecutionSnapshot snapshot), Is.True);
            Assert.That(snapshot.Cooldown.IsRunning, Is.True);
            Assert.That(snapshot.Cooldown.RemainingTime(_runner).Value, Is.EqualTo(ArcaneProjectileCooldown).Within(0.2f),
                "Concentración never shortens the cooldown.");
        }

        [UnityTest]
        public IEnumerator Concentracion_ReducedCostDecidesAffordability_AndRemovalRestoresTheBaseCost()
        {
            PlayerAbilityRuntimeNetworkController runtime = null;
            yield return SpawnCaster(r => runtime = r);
            PlayerManaNetworkController mana = runtime.GetComponent<PlayerManaNetworkController>();
            var behaviour = runtime.GetComponent<TestAbilityExecutionBehaviour>();
            yield return InSimulation(() => SetNetworked(mana, nameof(PlayerManaNetworkController.CurrentMana), 14f));

            yield return PressSlot1();
            Assert.That(runtime.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.InsufficientResource),
                "Without the gem 14 Mana cannot pay the 15 Mana cost.");
            Assert.That(mana.CurrentMana, Is.EqualTo(14f));
            Assert.That(behaviour.Begins, Is.Zero);

            yield return EquipHelmet(runtime, _focusPerfect);
            yield return PressSlot1();
            Assert.That(runtime.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.None),
                "With the gem the cost is 13.8: the same reduced cost decides affordability and is the one paid.");
            Assert.That(mana.CurrentMana, Is.EqualTo(14f - ArcaneProjectileCost * (1f - FocusPerfect)).Within(0.001f));
            Assert.That(behaviour.Begins, Is.EqualTo(1));

            yield return InSimulation(() =>
            {
                behaviour.Complete = true;
                SetNetworked(mana, nameof(PlayerManaNetworkController.CurrentMana), 100f);
            });
            yield return EquipHelmet(runtime);
            yield return InSimulation(() => Assert.That(runtime.SandboxResetCooldowns(), Is.True));
            behaviour.Complete = false;
            yield return PressSlot1();
            Assert.That(behaviour.Begins, Is.EqualTo(2));
            Assert.That(mana.CurrentMana, Is.EqualTo(100f - ArcaneProjectileCost).Within(0.001f),
                "Once the piece is unequipped the effect stops applying.");
        }

        // ---- Agilidad (S2) ----------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator Agilidad_RaisesOnlyTheSprintSpeed_AndStopsWhenTheGemPieceIsRemoved()
        {
            PlayerAbilityRuntimeNetworkController runtime = null;
            yield return SpawnCaster(r => runtime = r);
            var movement = runtime.GetComponent<PlayerMovementNetworkController>();
            float walk = GetField<float>(movement, "_moveSpeed");
            float sprint = walk * GetField<float>(movement, "_sprintSpeedMultiplier");

            yield return MeasureSpeed(movement, false, speed => Assert.That(speed, Is.EqualTo(walk).Within(0.01f), "Walking baseline."));
            yield return MeasureSpeed(movement, true, speed => Assert.That(speed, Is.EqualTo(sprint).Within(0.01f), "Sprint baseline."));

            yield return EquipHelmet(runtime, _agilityPerfect);
            yield return MeasureSpeed(movement, true, speed => Assert.That(speed, Is.EqualTo(sprint * (1f + AgilityPerfect)).Within(0.01f),
                "The Perfect Agilidad gem adds 5% to the sprint speed."));
            yield return MeasureSpeed(movement, false, speed => Assert.That(speed, Is.EqualTo(walk).Within(0.01f),
                "Agilidad never changes the walking speed."));

            yield return EquipHelmet(runtime);
            yield return MeasureSpeed(movement, true, speed => Assert.That(speed, Is.EqualTo(sprint).Within(0.01f),
                "Once the piece is unequipped the effect stops applying."));
        }

        // ---- Fixture ------------------------------------------------------------------------------------------------------

        private IEnumerator MeasureSpeed(PlayerMovementNetworkController movement, bool sprinting, Action<float> assertSpeed)
        {
            _input.Move = Vector2.right;
            _input.Buttons = default;
            _input.Buttons.Set(PlayerInputButton.Sprint, sprinting);
            // Let the input reach the simulation and the first tick settle before sampling.
            yield return WaitUntil(() => (bool)movement.IsSprinting == sprinting && movement.LastAppliedDisplacement.sqrMagnitude > 0f);
            yield return WaitTicks();
            float speed = movement.LastAppliedDisplacement.magnitude / _runner.DeltaTime;
            _input.Move = Vector2.zero;
            _input.Buttons = default;
            yield return WaitTicks();
            assertSpeed(speed);
        }

        private IEnumerator SpawnCaster(Action<PlayerAbilityRuntimeNetworkController> assign)
        {
            yield return StartRunner();
            NetworkRaidParticipant participant = SpawnParticipant();
            PlayerAbilityRuntimeNetworkController runtime = SpawnAvatar(participant);
            yield return WaitUntil(() => runtime.IsInitialized && runtime.GetComponent<PlayerManaNetworkController>().IsInitialized);
            EquipmentTestContent.SetField(runtime.GetComponent<PlayerWeaponEquipmentNetworkController>(), "_lootCatalog", _catalog);
            assign(runtime);
        }

        private IEnumerator EquipHelmet(PlayerAbilityRuntimeNetworkController runtime, params LootDefinition[] gems)
        {
            var equipment = runtime.GetComponent<PlayerWeaponEquipmentNetworkController>();
            int indexPlusOne = 0;
            EquipmentUnitNetworkData record = default;
            if (gems.Length > 0)
            {
                Assert.That(_catalog.TryGetIndex(_helmet.LootId, out int index), Is.True);
                indexPlusOne = index + 1;
                var sockets = new List<WeaponGemSocket>();
                foreach (LootDefinition gem in gems)
                {
                    Assert.That(WeaponGemSocket.TryCreateOccupied(gem.LootId, out WeaponGemSocket socket, out string socketError), Is.True, socketError);
                    sockets.Add(socket);
                }

                Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Helmet, sockets, out GemSocketSet set, out string setError), Is.True, setError);
                Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Helmet, set, 0, _catalog, out record, out string error), Is.True, error);
            }

            yield return InSimulation(() =>
            {
                SetNetworked(equipment, "HelmetCatalogIndexPlusOne", indexPlusOne);
                SetNetworked(equipment, "HelmetModifiers", record);
                SetNetworked(equipment, nameof(PlayerWeaponEquipmentNetworkController.EquipmentRevision), equipment.EquipmentRevision + 1);
            });
            yield return WaitTicks();
            Assert.That(equipment.TryGetGemEffects(out GemEffectTotals _), Is.True);
        }

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("GemMovementAbilityTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerAbilityRuntimeSimulationDriver>();
            _input = runnerObject.AddComponent<MovementInputDriver>();
            _runner.AddCallbacks(_input);
            _runner.ProvideInput = true;
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"gem-movement-ability-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private NetworkRaidParticipant SpawnParticipant()
        {
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
            RaidParticipantId.TryCreate(1, out var participantId);
            var prepared = new PreparedAbilityLoadout(new AbilityId("arcane_projectile"), default);
            NetworkObject participant = _runner.Spawn(LoadPrefab(ParticipantPrefabGuid),
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    "gem-movement-ability", participantId, attributes, ExperienceCurve.InitialLevel, 0, "gem-test",
                    preparedAbilities: prepared));
            return participant.GetComponent<NetworkRaidParticipant>();
        }

        private PlayerAbilityRuntimeNetworkController SpawnAvatar(NetworkRaidParticipant participant)
        {
            NetworkObject avatar = _runner.Spawn(LoadPrefab(AvatarPrefabGuid), Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                {
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object);
                    var runtime = instance.GetComponent<PlayerAbilityRuntimeNetworkController>();
                    SetField(runtime, "_playerCharacter", instance.GetComponent<PlayerCharacter>());
                    SetField(runtime, "_staminaController", instance.GetComponent<PlayerStaminaNetworkController>());
                    SetField(instance.GetComponent<PlayerStaminaNetworkController>(), "_regenerationPerSecond", 0f);
                    var catalog = (AbilityDefinitionCatalog)typeof(PlayerAbilityRuntimeNetworkController)
                        .GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(runtime);
                    Assert.That(catalog.TryGet(new AbilityId("arcane_projectile"), out var definition), Is.True);
                    var behaviour = instance.gameObject.AddComponent<TestAbilityExecutionBehaviour>();
                    SetField(behaviour, "_definition", definition, typeof(AbilityExecutionBehaviour));
                    SetField(runtime, "_executionBehaviours", new AbilityExecutionBehaviour[] { behaviour });
                });
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            return avatar.GetComponent<PlayerAbilityRuntimeNetworkController>();
        }

        private NetworkObject LoadPrefab(string guid)
        {
            var id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            return _runner.Config.PrefabTable.Load(id, true);
        }

        private IEnumerator PressSlot1()
        {
            _input.Buttons = default;
            yield return WaitTicks();
            _input.Buttons.Set(PlayerInputButton.AbilitySlot1, true);
            yield return WaitTicks();
            _input.Buttons = default;
        }

        private IEnumerator InSimulation(Action operation)
        {
            int previous = _driver.CompletionSequence;
            _driver.RequestOperation(operation);
            yield return WaitUntil(() => _driver.CompletionSequence != previous);
        }

        private IEnumerator WaitTicks()
        {
            int until = _runner.Tick.Raw + 3;
            yield return WaitUntil(() => _runner.Tick.Raw >= until);
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, float timeoutSeconds = 5f)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(predicate(), Is.True, "The avatar did not reach the expected state.");
        }

        private static T GetField<T>(object target, string name) =>
            (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

        private static void SetField(object target, string name, object value, Type declaringType = null) =>
            (declaringType ?? target.GetType()).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);

        private static void SetNetworked(object target, string name, object value) =>
            target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(target, value);

        private sealed class MovementInputDriver : NetworkRunnerCallbacksAdapter
        {
            public NetworkButtons Buttons;
            public Vector2 Move;

            public override void OnInput(NetworkRunner runner, NetworkInput input) =>
                input.Set(new PlayerNetworkInput { Buttons = Buttons, MoveDirection = Move });
        }
    }
}
#endif
