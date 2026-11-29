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
using UnityEngine.TestTools.Utils;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Abilities
{
    /// <summary>End-to-end proof of Seismic Strike on the real avatar, the real area finder and real creatures.</summary>
    public sealed class SeismicStrikeAbilityPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const float Radius = 3f;
        private const float Damage = 5f;
        private const float KnockbackForce = 8f;
        private const string MatchControllerPrefabPath = "Assets/Prefabs/NetworkMatchController.prefab";
        private const float RiftEruptionDamage = 1f;
        private static readonly Vector3 Far = new Vector3(40f, 0f, 0f);

        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private SeismicInputDriver _input;
        private PlayerAbilityRuntimeNetworkController _avatar;
        private CollapseHazardDirector _director;
        private DungeonPressureController _pressure;
        private CollapseHazardConfig _hazardConfig;
        private RecordingDamageResolver _eruptionDamage;
        private AbilityDefinition _riftCompatibilityOverride;
        private bool _originalRiftCompatibility;
        private PvpTestRoster _roster;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            _roster = null;
            if (_runner != null)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
                Object.Destroy(_runner.gameObject);
            }

            if (_hazardConfig != null) Object.Destroy(_hazardConfig);
            if (_riftCompatibilityOverride != null) // Restore the canonical definition shared by the catalog.
            {
                SetField(_riftCompatibilityOverride, "_activatesCollapseRifts", _originalRiftCompatibility);
                _riftCompatibilityOverride = null;
            }
        }

        [UnityTest]
        public IEnumerator Start_WithoutAValidEnemy_IsRejectedWithoutPaymentSequenceOrCooldown()
        {
            yield return Begin();
            SpawnEnemy(new Vector3(8f, 0f, 0f)); // Out of range.
            float stamina = Stamina();

            yield return Press();

            Assert.That(_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.BehaviourRejected));
            Assert.That(Stamina(), Is.EqualTo(stamina));
            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var snapshot);
            Assert.That(snapshot.Sequence, Is.Zero);
            Assert.That(snapshot.Cooldown.IsRunning, Is.False);
            Assert.That(_avatar.HasActiveExecution, Is.False);
        }

        [UnityTest]
        public IEnumerator Start_WithOnlyAnUnaffiliatedPlayerInTheArea_IsRejectedWithoutPayment()
        {
            yield return Begin();
            SpawnPlayerAvatar(new Vector3(1f, 0f, 0f));
            float stamina = Stamina();

            yield return Press();

            Assert.That(_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.BehaviourRejected));
            Assert.That(Stamina(), Is.EqualTo(stamina));
            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var snapshot);
            Assert.That(snapshot.Cooldown.IsRunning, Is.False);
        }

        [UnityTest]
        public IEnumerator Start_WithAValidEnemy_ResolvesAfterThePreparationHurtingAndPushingItAwayFromTheCasterOnce()
        {
            yield return Begin(preparationSeconds: 0.75f);
            var enemy = SpawnEnemy(new Vector3(-1.5f, 0f, 0f));
            float health = enemy.Health;
            float stamina = Stamina();
            _avatar.TryGetSlot(UniversalAbilitySlot.Slot1, out var slot);

            yield return Press();

            Assert.That(_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.None));
            Assert.That(stamina - Stamina(), Is.EqualTo(slot.Definition.Cost).Within(0.001f), "Cost is paid once.");
            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var snapshot);
            Assert.That(snapshot.Sequence, Is.EqualTo(1));
            Assert.That(snapshot.Phase, Is.EqualTo(AbilityExecutionPhase.Preparing));
            Assert.That(snapshot.Cooldown.IsRunning, Is.True);
            Assert.That(enemy.Health, Is.EqualTo(health), "Nothing is applied while preparing.");

            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(health - Damage).Within(0.001f), "Damage is applied exactly once.");
            Assert.That(Knockback(enemy), Is.EqualTo(new Vector2(-KnockbackForce, 0f)).Using(new Vector2EqualityComparer(0.01f)),
                "The push is radial, away from the caster.");
            Assert.That(_avatar.IsOnCooldown(UniversalAbilitySlot.Slot1), Is.True);
        }

        [UnityTest]
        public IEnumerator Resolution_HitsEveryEnemyInTheAreaOnceInTheSameResolution()
        {
            yield return Begin();
            var left = SpawnEnemy(new Vector3(-1.5f, 0f, 0f));
            var up = SpawnEnemy(new Vector3(0f, 1.5f, 0f));
            var right = SpawnEnemy(new Vector3(2f, 0f, 0f));
            var outside = SpawnEnemy(new Vector3(0f, -6f, 0f));
            float leftHealth = left.Health;
            float upHealth = up.Health;
            float rightHealth = right.Health;
            float outsideHealth = outside.Health;

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(left.Health, Is.EqualTo(leftHealth - Damage).Within(0.001f));
            Assert.That(up.Health, Is.EqualTo(upHealth - Damage).Within(0.001f));
            Assert.That(right.Health, Is.EqualTo(rightHealth - Damage).Within(0.001f));
            Assert.That(outside.Health, Is.EqualTo(outsideHealth), "An enemy outside the radius is not affected.");
            Assert.That(Knockback(left), Is.EqualTo(new Vector2(-KnockbackForce, 0f)).Using(new Vector2EqualityComparer(0.01f)));
            Assert.That(Knockback(up), Is.EqualTo(new Vector2(0f, KnockbackForce)).Using(new Vector2EqualityComparer(0.01f)));
            Assert.That(Knockback(right), Is.EqualTo(new Vector2(KnockbackForce, 0f)).Using(new Vector2EqualityComparer(0.01f)));
            Assert.That(Knockback(outside), Is.EqualTo(Vector2.zero));
        }

        [UnityTest]
        public IEnumerator Resolution_AnEnemyThatEntersDuringThePreparationIsAffected()
        {
            yield return Begin(preparationSeconds: 1.5f);
            var initial = SpawnEnemy(new Vector3(1f, 0f, 0f));
            var entering = SpawnEnemy(Far);
            float enteringHealth = entering.Health;
            float initialHealth = initial.Health;

            yield return Press();
            yield return Teleport(entering, new Vector3(0f, 1.5f, 0f));
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(entering.Health, Is.EqualTo(enteringHealth - Damage).Within(0.001f));
            Assert.That(Knockback(entering), Is.EqualTo(new Vector2(0f, KnockbackForce)).Using(new Vector2EqualityComparer(0.01f)));
            Assert.That(initial.Health, Is.EqualTo(initialHealth - Damage).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator Resolution_AnEnemyThatLeavesBeforeResolutionIsNotAffected()
        {
            yield return Begin(preparationSeconds: 1.5f);
            var staying = SpawnEnemy(new Vector3(1f, 0f, 0f));
            var leaving = SpawnEnemy(new Vector3(-1f, 0f, 0f));
            float leavingHealth = leaving.Health;
            float stayingHealth = staying.Health;

            yield return Press();
            yield return Teleport(leaving, Far);
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(leaving.Health, Is.EqualTo(leavingHealth));
            Assert.That(Knockback(leaving), Is.EqualTo(Vector2.zero));
            Assert.That(staying.Health, Is.EqualTo(stayingHealth - Damage).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator Resolution_WhenTheOnlyTargetLeaves_FinishesNormallyKeepingCostAndCooldown()
        {
            yield return Begin(preparationSeconds: 1.5f);
            var enemy = SpawnEnemy(new Vector3(1f, 0f, 0f));
            float health = enemy.Health;

            yield return Press();
            float afterPayment = Stamina();
            yield return Teleport(enemy, Far);
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(health));
            Assert.That(Knockback(enemy), Is.EqualTo(Vector2.zero));
            Assert.That(Stamina(), Is.EqualTo(afterPayment), "Cost is not refunded.");
            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var snapshot);
            Assert.That(snapshot.Sequence, Is.EqualTo(1));
            Assert.That(snapshot.Cooldown.IsRunning, Is.True, "Cooldown is not refunded.");
            Assert.That(_avatar.HasActiveExecution, Is.False);
        }

        [UnityTest]
        public IEnumerator Preparation_InterruptedByKnockback_AppliesNothingAndKeepsCostAndCooldown()
        {
            yield return Begin(preparationSeconds: 1.5f);
            var enemy = SpawnEnemy(new Vector3(1f, 0f, 0f));
            float health = enemy.Health;

            yield return Press();
            float afterPayment = Stamina();
            bool interrupted = false;
            yield return InSimulation(() => interrupted =
                _avatar.TryInterrupt(UniversalAbilitySlot.Slot1, 1, AbilityExecutionStopReason.Knockback));
            Assert.That(interrupted, Is.True, "The preparation accepts Knockback interruptions.");
            yield return WaitSeconds(2f);

            Assert.That(_avatar.HasActiveExecution, Is.False);
            Assert.That(enemy.Health, Is.EqualTo(health));
            Assert.That(Knockback(enemy), Is.EqualTo(Vector2.zero));
            Assert.That(Stamina(), Is.EqualTo(afterPayment), "Cost is not refunded.");
            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var snapshot);
            Assert.That(snapshot.Cooldown.IsRunning, Is.True, "Cooldown is not refunded.");
        }

        [UnityTest]
        public IEnumerator Preparation_InterruptedByDowned_AppliesNothingAndKeepsCostAndCooldown()
        {
            yield return Begin(preparationSeconds: 1.5f);
            var enemy = SpawnEnemy(new Vector3(1f, 0f, 0f));
            float health = enemy.Health;

            yield return Press();
            float afterPayment = Stamina();
            yield return InSimulation(() =>
            {
                _avatar.Object.AssignInputAuthority(PlayerRef.None);
                Assert.That(_avatar.GetComponent<PlayerDownedStateNetworkController>().TryEnterDowned(), Is.True);
            });
            yield return WaitSeconds(2f);

            Assert.That(_avatar.HasActiveExecution, Is.False);
            Assert.That(enemy.Health, Is.EqualTo(health));
            Assert.That(Knockback(enemy), Is.EqualTo(Vector2.zero));
            Assert.That(Stamina(), Is.EqualTo(afterPayment));
            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var snapshot);
            Assert.That(snapshot.Cooldown.IsRunning, Is.True);
        }

        [UnityTest]
        public IEnumerator Resolution_WithZeroDamage_StillPushesWithoutHurting()
        {
            yield return Begin(damage: 0f);
            var enemy = SpawnEnemy(new Vector3(-1.5f, 0f, 0f));
            float health = enemy.Health;

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(health));
            Assert.That(Knockback(enemy), Is.EqualTo(new Vector2(-KnockbackForce, 0f)).Using(new Vector2EqualityComparer(0.01f)));
        }

        [UnityTest]
        public IEnumerator Resolution_IgnoresAnUnaffiliatedPlayerInTheAreaAndStillHitsTheEnemy()
        {
            yield return Begin();
            var enemy = SpawnEnemy(new Vector3(-1.5f, 0f, 0f));
            var other = SpawnPlayerAvatar(new Vector3(1.5f, 0f, 0f));
            float enemyHealth = enemy.Health;
            float playerHealth = other.Health;

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(enemyHealth - Damage).Within(0.001f));
            Assert.That(other.Health, Is.EqualTo(playerHealth), "An unresolved affiliation is never evidence of hostility.");
        }

        // ---- TASK-324: confirmed rival players are valid enemies (Docs 11 §14.2, 15 §6.2, 19 §7.4) ----

        [UnityTest]
        public IEnumerator Task324_Start_WithOnlyAConfirmedRivalInTheArea_ResolvesAndHurtsTheRivalOnce()
        {
            yield return Begin(pvp: true);
            var rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector3(1.5f, 0f, 0f));
            float health = rival.Health;
            float stamina = Stamina();
            _avatar.TryGetSlot(UniversalAbilitySlot.Slot1, out var slot);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.None));
            Assert.That(stamina - Stamina(), Is.EqualTo(slot.Definition.Cost).Within(0.001f), "Cost is paid once.");
            Assert.That(rival.Health, Is.EqualTo(health - Damage).Within(0.001f), "A confirmed rival is a valid enemy.");
        }

        [UnityTest]
        public IEnumerator Task324_Start_WithOnlyATeammateInTheArea_IsRejectedEvenWithFriendlyFireEnabled()
        {
            yield return Begin(pvp: true);
            var teammate = SpawnRosterPlayer(PvpTestRoster.Teammate, new Vector3(1.5f, 0f, 0f));
            EnableFriendlyFire(teammate, _avatar.GetComponent<PlayerCharacter>());
            float health = teammate.Health;
            float stamina = Stamina();

            yield return Press();
            yield return WaitTicks();

            Assert.That(_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.BehaviourRejected));
            Assert.That(Stamina(), Is.EqualTo(stamina));
            Assert.That(teammate.Health, Is.EqualTo(health));
        }

        [UnityTest]
        public IEnumerator Task324_Resolution_HitsTheRivalAndTheCreatureButNeverTheTeammateOrTheCaster()
        {
            yield return Begin(pvp: true);
            var caster = _avatar.GetComponent<PlayerCharacter>();
            var enemy = SpawnEnemy(new Vector3(-1.5f, 0f, 0f));
            var rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector3(1.5f, 0f, 0f));
            var teammate = SpawnRosterPlayer(PvpTestRoster.Teammate, new Vector3(0f, 1.5f, 0f));
            EnableFriendlyFire(caster, teammate, rival);
            float enemyHealth = enemy.Health;
            float rivalHealth = rival.Health;
            float teammateHealth = teammate.Health;
            float casterHealth = caster.Health;

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(enemyHealth - Damage).Within(0.001f), "The creature effect is unchanged.");
            Assert.That(Knockback(enemy), Is.EqualTo(new Vector2(-KnockbackForce, 0f)).Using(new Vector2EqualityComparer(0.01f)));
            Assert.That(rival.Health, Is.EqualTo(rivalHealth - Damage).Within(0.001f));
            Assert.That(teammate.Health, Is.EqualTo(teammateHealth), "Enemy-only abilities never hurt teammates, FF or not.");
            Assert.That(caster.Health, Is.EqualTo(casterHealth));
        }

        [UnityTest]
        public IEnumerator Task324_Start_WithOnlyADownedRivalInTheArea_IsAccepted()
        {
            yield return Begin(pvp: true);
            var rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector3(1.5f, 0f, 0f));
            yield return DownPlayer(rival);
            float stamina = Stamina();

            yield return Press();
            yield return WaitTicks();

            Assert.That(_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.None),
                "A Downed rival stays a valid enemy (TASK-324 L2).");
            Assert.That(Stamina(), Is.LessThan(stamina));
        }

        // ---- TASK-337: Golpe Sísmico activates nearby collapse rifts (Docs 20 §5-§6, 11 §14.2) ----

        [UnityTest]
        public IEnumerator Task337_Resolution_StartsTheFullWarningOfADormantActiveRiftInReachThenItErupts_LocallyOnly()
        {
            const float telegraphSeconds = 1f;
            yield return Begin(rifts: new RiftField(telegraphSeconds,
                FloorRift(0, new Vector2(2f, 0f)), FloorRift(1, new Vector2(6f, 0f))));
            SpawnEnemy(new Vector3(1.5f, 0f, 0f));
            AssertRift(0, CollapseRiftAuthoritativeStage.Dormant, activatable: true);
            AssertRift(1, CollapseRiftAuthoritativeStage.Dormant, activatable: true);
            int waveSequence = _director.WaveSequence;

            yield return PressAccepted();
            Assert.That(RiftStage(0), Is.EqualTo(CollapseRiftAuthoritativeStage.Dormant),
                "Rifts react to the resolved impact, not to the start of the preparation.");

            yield return WaitUntil(() => RiftStage(0) == CollapseRiftAuthoritativeStage.Telegraph);
            Assert.That(_director.TryGetFloorRiftState(0, out CollapseRiftNetState telegraph), Is.True);
            Assert.That(telegraph.PhaseEndTick - telegraph.StateStartTick,
                Is.EqualTo(Mathf.RoundToInt(telegraphSeconds / _runner.DeltaTime)).Within(1), "The full local warning.");
            Assert.That(RiftStage(1), Is.EqualTo(CollapseRiftAuthoritativeStage.Dormant), "A rift beyond the reach does not react.");
            Assert.That(_director.WaveSequence, Is.EqualTo(waveSequence), "A compatible ability never raises the global wave.");
            Assert.That((bool)_director.WaveWarningActive, Is.False);

            yield return WaitUntil(() => RiftStage(0) == CollapseRiftAuthoritativeStage.Erupting);
            Assert.That(RiftStage(1), Is.EqualTo(CollapseRiftAuthoritativeStage.Dormant));
        }

        [UnityTest]
        public IEnumerator Task337_Resolution_LeavesOccupiedAndHarmlessRiftsInReachUntouched()
        {
            yield return Begin(rifts: new RiftField(telegraphSeconds: 4f,
                FloorRift(0, new Vector2(2f, 0f)),
                FloorRift(1, new Vector2(-2f, 0f), CollapseRiftBatch.Stage3Secondary)));
            var enemy = SpawnEnemy(new Vector3(1.5f, 0f, 0f));
            float enemyHealth = enemy.Health;
            Assert.That(_director.TryActivateFloorRift(0), Is.True);
            Assert.That(_director.TryGetFloorRiftState(0, out CollapseRiftNetState occupied), Is.True);
            Assert.That(_director.TryGetFloorRiftState(1, out CollapseRiftNetState harmless), Is.True);
            Assert.That(occupied.Stage, Is.EqualTo(CollapseRiftAuthoritativeStage.Telegraph));
            Assert.That(harmless.IsActivatable, Is.False, "The secondary batch is harmless in CriticalPressure.");

            yield return PressAccepted();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(enemyHealth - Damage).Within(0.001f), "The shockwave resolved.");
            Assert.That(_director.TryGetFloorRiftState(0, out CollapseRiftNetState occupiedAfter), Is.True);
            Assert.That(occupiedAfter.Stage, Is.EqualTo(CollapseRiftAuthoritativeStage.Telegraph));
            Assert.That(occupiedAfter.StateStartTick, Is.EqualTo(occupied.StateStartTick), "An occupied rift does not restart its cycle.");
            Assert.That(occupiedAfter.PhaseEndTick, Is.EqualTo(occupied.PhaseEndTick));
            Assert.That(_director.TryGetFloorRiftState(1, out CollapseRiftNetState harmlessAfter), Is.True);
            Assert.That(harmlessAfter.Stage, Is.EqualTo(harmless.Stage), "A harmless rift does not react.");
            Assert.That(harmlessAfter.IsActivatable, Is.False);
        }

        [UnityTest]
        public IEnumerator Task337_AbilityWithoutTheRiftProperty_HurtsAndPushesButNeverActivatesRifts()
        {
            const float telegraphSeconds = 0.5f;
            yield return Begin(rifts: new RiftField(telegraphSeconds, FloorRift(0, new Vector2(2f, 0f)))
            {
                AbilityIsRiftCompatible = false
            });
            var enemy = SpawnEnemy(new Vector3(1.5f, 0f, 0f));
            float enemyHealth = enemy.Health;

            yield return PressAccepted();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(enemyHealth - Damage).Within(0.001f));
            Assert.That(Knockback(enemy).sqrMagnitude, Is.GreaterThan(0f));
            yield return WaitSeconds(telegraphSeconds + 0.25f);
            AssertRift(0, CollapseRiftAuthoritativeStage.Dormant, activatable: true);
        }

        [UnityTest]
        public IEnumerator Task337_EruptionCausedByTheAbility_KeepsTheEnvironmentalAttributionOfTask335()
        {
            yield return Begin(rifts: new RiftField(telegraphSeconds: 0.25f, FloorRift(0, new Vector2(2f, 0f)))
            {
                EruptionRadius = 3f
            });
            var enemy = SpawnEnemy(new Vector3(1.5f, 0f, 0f));

            yield return PressAccepted();
            yield return WaitUntil(() => RiftStage(0) == CollapseRiftAuthoritativeStage.Erupting);
            yield return WaitTicks();

            EntityId riftHazardId = CollapseHazardIdUtility.ForFloorRift(_director.Object.Id.Raw, 0);
            List<DamageRequest> eruptionHits = _eruptionDamage.Requests.FindAll(r => r.EnvironmentalHazardId == riftHazardId);
            Assert.That(eruptionHits.Exists(r => r.TargetId == enemy.Id), Is.True, "The eruption hit the enemy in its area.");
            foreach (DamageRequest hit in eruptionHits)
            {
                Assert.That(hit.AttackerId, Is.EqualTo(default(EntityId)),
                    "The eruption stays the direct environmental source; the caster is never its direct attacker.");
                Assert.That(hit.Amount, Is.EqualTo(RiftEruptionDamage), "The ability adds no damage to the eruption.");
            }
        }

        // ---- Fixture ---------------------------------------------------------------------

        private IEnumerator Begin(float preparationSeconds = 0.75f, float damage = Damage, RiftField rifts = null,
            bool pvp = false)
        {
            var runnerObject = new GameObject("SeismicStrikeTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerAbilityRuntimeSimulationDriver>();
            _input = runnerObject.AddComponent<SeismicInputDriver>();
            _runner.AddCallbacks(_input);
            _runner.ProvideInput = true;
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"ability-seismic-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            if (pvp) _roster = PvpTestRoster.Install(_runner);
            else if (rifts != null)
            {
                Assert.That(runnerObject.AddComponent<NetworkSpawnManager>().InitializeForRunner(
                    _runner, default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, null), Is.True);
            }

            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
            RaidParticipantId.TryCreate(1, out var participantId);
            if (_roster != null) participantId = _roster.ParticipantId(PvpTestRoster.Caster);
            var participant = _runner.Spawn(LoadPrefab(ParticipantPrefabGuid),
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    "ability-seismic", participantId, attributes, ExperienceCurve.InitialLevel, 0, "ability-test",
                    preparedAbilities: new PreparedAbilityLoadout(new AbilityId("seismic_strike"), default)))
                .GetComponent<NetworkRaidParticipant>();
            var avatar = _runner.Spawn(LoadPrefab(PlayerPrefabGuid), Vector3.zero, Quaternion.identity,
                _runner.LocalPlayer, onBeforeSpawned: (_, instance) =>
                {
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object);
                    var runtime = instance.GetComponent<PlayerAbilityRuntimeNetworkController>();
                    SetField(runtime, "_playerCharacter", instance.GetComponent<PlayerCharacter>());
                    SetField(runtime, "_staminaController", instance.GetComponent<PlayerStaminaNetworkController>());
                    SetField(instance.GetComponent<PlayerStaminaNetworkController>(), "_regenerationPerSecond", 0f);
                    var catalog = (AbilityDefinitionCatalog)typeof(PlayerAbilityRuntimeNetworkController)
                        .GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(runtime);
                    Assert.That(catalog.TryGet(new AbilityId("seismic_strike"), out var definition), Is.True);
                    if (rifts != null && !rifts.AbilityIsRiftCompatible) WithoutRiftCompatibility(definition);
                    var behaviour = instance.GetComponent<SeismicStrikeAbilityBehaviour>(); // The prefab composes it; the tuning is overridden per test.
                    SetField(behaviour, "_definition", definition, typeof(AbilityExecutionBehaviour));
                    SetField(behaviour, "_radius", Radius);
                    SetField(behaviour, "_damage", damage);
                    SetField(behaviour, "_knockbackForce", KnockbackForce);
                    SetField(behaviour, "_preparationSeconds", preparationSeconds);
                    SetField(runtime, "_executionBehaviours", new AbilityExecutionBehaviour[] { behaviour });
                });
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            _avatar = avatar.GetComponent<PlayerAbilityRuntimeNetworkController>();
            yield return WaitUntil(() => _avatar.IsInitialized);
            if (rifts != null) yield return BeginCollapseRifts(rifts);
        }

        /// <summary>The real collapse director on the match controller, advanced to CriticalPressure.</summary>
        private IEnumerator BeginCollapseRifts(RiftField rifts)
        {
            _hazardConfig = ScriptableObject.CreateInstance<CollapseHazardConfig>();
            _hazardConfig.ConfigureForTests(
                riftConfig: null,
                eruptionRadius: rifts.EruptionRadius,
                eruptionDamage: RiftEruptionDamage,
                damageType: DamageType.Magical,
                eruptionKnockbackForce: 0f,
                environmentalKnockbackProtectionSeconds: 0f,
                telegraphDurationSeconds: rifts.TelegraphSeconds,
                eruptionDurationSeconds: 0.25f,
                cooldownDurationSeconds: 1f,
                globalWaveWarningSeconds: 0.25f,
                criticalWaveRange: new Vector2(20f, 25f), // No ambient wave during a test.
                collapseWaveRange: new Vector2(10f, 12f),
                maxConcurrentActiveRifts: 0,
                minSimultaneousRiftSpacing: 0f,
                targetLayerMask: LayerMask.GetMask("Character"));

            var matchPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(MatchControllerPrefabPath);
            Assert.That(matchPrefab, Is.Not.Null, $"Missing prefab at {MatchControllerPrefabPath}");
            NetworkObject match = _runner.Spawn(matchPrefab, Vector3.zero, Quaternion.identity);
            _pressure = match.GetComponent<DungeonPressureController>();
            _director = match.GetComponent<CollapseHazardDirector>();
            Assert.That(_pressure, Is.Not.Null);
            Assert.That(_director, Is.Not.Null);
            // With a match controller present, abilities only start while the raid is in progress.
            var matchController = match.GetComponent<NetworkMatchController>();
            yield return InSimulation(() => matchController.Phase = NetworkMatchController.MatchPhase.InProgress);
            Assert.That(matchController.Phase, Is.EqualTo(NetworkMatchController.MatchPhase.InProgress));
            IDamageResolver realResolver = match.GetComponent<IDamageResolver>() ??
                                           _runner.GetComponent<IDamageResolver>() ??
                                           Object.FindAnyObjectByType<DamageResolver>();
            Assert.That(realResolver, Is.Not.Null, "The eruption needs the real damage pipeline.");
            _eruptionDamage = new RecordingDamageResolver(realResolver);
            _director.ConfigureForTests(_hazardConfig, _eruptionDamage, rifts.Placements, pressureController: _pressure);
            yield return WaitTicks();

            while (_pressure.Phase < DungeonPressurePhase.CriticalPressure) // Batch 1 active, batch 2 harmless.
            {
                _pressure.AdvancePhase();
                yield return WaitTicks();
            }
            yield return WaitUntil(() => _director.LastAppliedPhase == DungeonPressurePhase.CriticalPressure);
            yield return WaitUntil(() =>
            {
                for (int i = 0; i < _director.FloorRiftCount; i++)
                {
                    if (RiftStage(i) == CollapseRiftAuthoritativeStage.Spawning) return false;
                }
                return true;
            });
        }

        private static CollapseRiftPlacement FloorRift(int cell, Vector2 position,
            CollapseRiftBatch batch = CollapseRiftBatch.Stage2Initial) =>
            new CollapseRiftPlacement(position, new Vector2Int(cell, 0), CollapseRiftSurfaceType.Floor, batch, 0f);

        private CollapseRiftAuthoritativeStage RiftStage(int index)
        {
            Assert.That(_director.TryGetFloorRiftState(index, out CollapseRiftNetState state), Is.True);
            return state.Stage;
        }

        private void AssertRift(int index, CollapseRiftAuthoritativeStage stage, bool activatable)
        {
            Assert.That(_director.TryGetFloorRiftState(index, out CollapseRiftNetState state), Is.True);
            Assert.That(state.Stage, Is.EqualTo(stage), $"Rift {index}");
            Assert.That(state.IsActivatable, Is.EqualTo(activatable), $"Rift {index}");
        }

        /// <summary>
        /// The runtime only accepts the canonical catalog definition, so the flag is cleared in memory on it and
        /// restored in TearDown. It is never saved.
        /// </summary>
        private void WithoutRiftCompatibility(AbilityDefinition definition)
        {
            _riftCompatibilityOverride = definition;
            _originalRiftCompatibility = definition.ActivatesCollapseRifts;
            SetField(definition, "_activatesCollapseRifts", false);
        }

        private IEnumerator PressAccepted()
        {
            yield return Press();
            Assert.That(_avatar.HasActiveExecution, Is.True,
                $"The start was not accepted: {_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1)}");
        }

        private EnemyCharacter SpawnEnemy(Vector3 position)
        {
            var enemy = _runner.Spawn(LoadPrefab(GreenSlimePrefabGuid), position, Quaternion.identity);
            // Keep the creature still: only the ability may act on it.
            foreach (var behaviour in enemy.GetComponents<NetworkBehaviour>())
            {
                if (behaviour is EnemyFSM || behaviour is EnemyMovementAIController || behaviour is EnemyCombatAIController)
                    behaviour.enabled = false;
            }
            Physics2D.SyncTransforms();
            return enemy.GetComponent<EnemyCharacter>();
        }

        private PlayerCharacter SpawnRosterPlayer(int rosterIndex, Vector3 position)
        {
            var player = _roster.SpawnLinkedAvatar(_runner, LoadPrefab(ParticipantPrefabGuid),
                LoadPrefab(PlayerPrefabGuid), rosterIndex, position);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, player.Object);
            return player;
        }

        private static void EnableFriendlyFire(params PlayerCharacter[] players)
        {
            foreach (var player in players) player.GetComponent<DamageResolver>().FriendlyFireEnabled = () => true;
        }

        // Lethal damage from a creature puts the player in Downed; the drain is frozen so it stays there.
        private IEnumerator DownPlayer(PlayerCharacter player)
        {
            var attacker = SpawnEnemy(Far);
            SetField(player.GetComponent<PlayerDownedStateNetworkController>(), "_downedDrainPerSecond", 0f);
            yield return InSimulation(() => player.GetComponent<DamageResolver>().Resolve(new DamageRequest(
                attacker.Id, player.Id, 100000f, DamageType.TrueDamage, Vector2.zero, player.transform.position, _runner.Tick)));
            yield return WaitTicks();
            Assert.That(player.IsDowned, Is.True, "Fixture: the rival must be Downed.");
        }

        private PlayerCharacter SpawnPlayerAvatar(Vector3 position)
        {
            var spawned = _runner.Spawn(LoadPrefab(PlayerPrefabGuid), position, Quaternion.identity, inputAuthority: null);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, spawned);
            Physics2D.SyncTransforms();
            return spawned.GetComponent<PlayerCharacter>();
        }


        private static Vector2 Knockback(Component enemy)
        {
            var movement = enemy.GetComponent<EnemyMovementAIController>();
            return (Vector2)typeof(EnemyMovementAIController)
                .GetProperty("KnockbackDirection", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(movement) * movement.ActiveKnockbackEffectivePower;
        }

        // Networked objects overwrite plain transform writes on the next Render; teleport inside simulation.
        private IEnumerator Teleport(Component target, Vector3 position)
        {
            yield return InSimulation(() =>
            {
                var networkTransform = target.GetComponent<NetworkTransform>();
                if (networkTransform != null) networkTransform.Teleport(position);
                target.transform.position = position;
                Physics2D.SyncTransforms();
            });
        }

        private NetworkObject LoadPrefab(string guid)
        {
            var id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            return _runner.Config.PrefabTable.Load(id, true);
        }

        private IEnumerator Press()
        {
            _input.Buttons = default;
            yield return WaitTicks();
            _input.Buttons.Set(PlayerInputButton.AbilitySlot1, true);
            yield return WaitTicks();
            _input.Buttons = default;
        }

        /// <summary>Waits for the accepted sequence to finish.</summary>
        private IEnumerator WaitForCompletion()
        {
            float deadline = Time.realtimeSinceStartup + 8f;
            while (_avatar.HasActiveExecution && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(_avatar.HasActiveExecution, Is.False, "The ability did not finish.");
        }

        private IEnumerator WaitSeconds(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        private IEnumerator WaitTicks()
        {
            int until = _runner.Tick.Raw + 3;
            yield return WaitUntil(() => _runner.Tick.Raw >= until);
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, float timeoutSeconds = 8f)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(predicate(), Is.True, "The expected state was not reached.");
        }

        private IEnumerator InSimulation(Action operation)
        {
            int previous = _driver.CompletionSequence;
            _driver.RequestOperation(operation);
            yield return WaitUntil(() => _driver.CompletionSequence != previous);
        }

        private float Stamina() => _avatar.GetComponent<PlayerStaminaNetworkController>().CurrentStamina;

        private static void SetField(object target, string name, object value, Type declaringType = null) =>
            (declaringType ?? target.GetType()).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(target, value);

        private sealed class RiftField
        {
            public RiftField(float telegraphSeconds, params CollapseRiftPlacement[] placements)
            {
                TelegraphSeconds = telegraphSeconds;
                Placements = placements;
            }

            public float TelegraphSeconds { get; }
            public IReadOnlyList<CollapseRiftPlacement> Placements { get; }
            public float EruptionRadius { get; set; } = 1f;
            public bool AbilityIsRiftCompatible { get; set; } = true;
        }

        /// <summary>Forwards to the real damage pipeline and records what the eruption asked for.</summary>
        private sealed class RecordingDamageResolver : IDamageResolver
        {
            private readonly IDamageResolver _inner;

            public RecordingDamageResolver(IDamageResolver inner) => _inner = inner;

            public List<DamageRequest> Requests { get; } = new List<DamageRequest>();

            public DamageResult Resolve(in DamageRequest request)
            {
                Requests.Add(request);
                return _inner.Resolve(request);
            }
        }

        private sealed class SeismicInputDriver : NetworkRunnerCallbacksAdapter
        {
            public NetworkButtons Buttons;

            public override void OnInput(NetworkRunner runner, NetworkInput input) =>
                input.Set(new PlayerNetworkInput { Buttons = Buttons });
        }
    }
}
#endif
