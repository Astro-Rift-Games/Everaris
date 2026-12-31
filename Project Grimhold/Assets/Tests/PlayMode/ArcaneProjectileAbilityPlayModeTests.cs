#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using LogType = UnityEngine.LogType;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Abilities
{
    public sealed class ArcaneProjectileAbilityPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string EnemyGuid = "5deca87613df0fa409d98702aec643d4";
        private const string ProjectileGuid = "5cf65ecb3f382c147875a551556fad82";
        private const string WeaponProjectileGuid = "b68349702bdcbb84f9aed456ed6b035c";
        private const string DartProjectileGuid = "3ab712d5d6994c64aa4e888228750fc5";
        private const string DartTrapGuid = "dc7542084a06d1e408981716b3615d54";
        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private ArcaneInputDriver _input;
        private PlayerAbilityRuntimeNetworkController _runtime;
        private AbilityExecutionBehaviour _behaviour;
        private RecordingSpawner _spawner;
        private GameObject _wall;
        private PvpTestRoster _roster;
        private static readonly Vector3 Far = new Vector3(40f, 0f, 0f);

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            _roster = null;
            if (_wall != null) Object.Destroy(_wall);
            if (_runner == null) yield break;
            var shutdown = _runner.Shutdown();
            while (!shutdown.IsCompleted) yield return null;
            Object.Destroy(_runner.gameObject);
        }

        [UnityTest]
        public IEnumerator Preparing_PaysOnceCapturesFacingAndSpawnsOnceAtDeadlineEvenWithoutInput()
        {
            yield return Begin();
            // Walk left to set the facing, then stop: the cursor aim keeps pointing right.
            _input.Move = Vector2.left;
            yield return WaitTicks();
            _input.Move = Vector2.zero;
            yield return WaitTicks();
            float mana = Mana();
            yield return Press();
            Assert.That(_runtime.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var accepted), Is.True);
            Assert.That(accepted.Phase, Is.EqualTo(AbilityExecutionPhase.Preparing));
            Assert.That(accepted.AimDirection, Is.EqualTo(Vector2.left), "Arcane follows the facing, not the cursor.");
            Assert.That(mana - Mana(), Is.EqualTo(15f).Within(0.001f));
            Assert.That(_spawner.CallCount, Is.Zero);
            int deadline = (int)accepted.PhaseDeadline.TargetTick;
            Assert.That(deadline - _runner.Tick.Raw, Is.GreaterThan(0));
            _input.Move = Vector2.up;
            _input.Aim = Vector2.down * 10f;
            yield return WaitTicks();
            _input.Move = Vector2.zero;
            _input.SupplyInput = false;
            yield return WaitUntil(() => _spawner.CallCount == 1);
            Assert.That(_spawner.LastRequest.SimulationTick, Is.GreaterThanOrEqualTo(deadline));
            Assert.That(_spawner.LastRequest.Direction, Is.EqualTo(accepted.AimDirection));
            Assert.That(_spawner.LastRequest.ProjectilePrefab, Is.EqualTo(new NetworkPrefabRef(ProjectileGuid)));
            // FIX-81 (Doc 18 §5.2: every projectile has an end condition): the flight is bounded, never an unbounded request.
            Assert.That(ReadRequestFlag("IsUnbounded"), Is.False);
            Assert.That(_spawner.LastRequest.MaximumRange, Is.GreaterThan(0f));
            Assert.That(_spawner.LastRequest.LifetimeSeconds, Is.GreaterThan(0f));
            Assert.That(ReadRequestFlag("EnemyOnly"), Is.True);
            Assert.That(_spawner.LastRequest.WeaponTag.HasWeaponTag, Is.False, "Abilities must not borrow a weapon tag.");
            yield return WaitTicks();
            yield return InSimulation(() =>
            {
                _behaviour.Rebind(Context(accepted.AimDirection), accepted);
                _behaviour.Simulate(Context(accepted.AimDirection), accepted);
            });
            Assert.That(_spawner.CallCount, Is.EqualTo(1), "Resolution/rebind cannot repeat a consumed sequence.");
            Assert.That(Mana(), Is.EqualTo(mana - 15f).Within(0.001f));
            Assert.That(_runtime.IsOnCooldown(UniversalAbilitySlot.Slot1), Is.True);
        }

        [UnityTest]
        public IEnumerator Preparation_KnockbackStopsBeforeSpawnAndRetainsCostAndCooldown()
        {
            yield return AssertInterrupted(AbilityExecutionStopReason.Knockback);
        }

        [UnityTest]
        public IEnumerator Preparation_StunStopsBeforeSpawnAndRetainsCostAndCooldown()
        {
            yield return AssertInterrupted(AbilityExecutionStopReason.Stun);
        }

        [UnityTest]
        public IEnumerator Preparation_DownedStopsBeforeSpawnAndRetainsCostAndCooldown()
        {
            yield return AssertInterrupted(AbilityExecutionStopReason.Downed);
        }

        [UnityTest]
        public IEnumerator Preparation_ReducesActualVoluntaryMovementAndRestoresItAfterInterruption()
        {
            yield return Begin();
            _input.Move = Vector2.up;
            yield return WaitTicks();
            float walking = 0f;
            yield return InSimulation(() => walking = _runtime.GetComponent<PlayerMovementNetworkController>().LastAppliedDisplacement.magnitude);
            yield return Press();
            yield return WaitTicks();
            float preparing = 0f;
            yield return InSimulation(() => preparing = _runtime.GetComponent<PlayerMovementNetworkController>().LastAppliedDisplacement.magnitude);
            Assert.That(walking, Is.GreaterThan(0f));
            Assert.That(preparing, Is.GreaterThan(0f).And.LessThan(walking));
            yield return InSimulation(() => Assert.That(_runtime.TryInterrupt(
                UniversalAbilitySlot.Slot1, 1, AbilityExecutionStopReason.Stun), Is.True));
            yield return WaitTicks();
            float restored = 0f;
            yield return InSimulation(() => restored = _runtime.GetComponent<PlayerMovementNetworkController>().LastAppliedDisplacement.magnitude);
            Assert.That(restored, Is.EqualTo(walking).Within(0.0001f));
        }

        [UnityTest]
        public IEnumerator Projectile_IgnoresUnaffiliatedPlayerAndConsumesFirstEnemyWithoutPiercing()
        {
            yield return Begin(realSpawner: true);
            PlayerCharacter otherPlayer = SpawnOtherPlayer(new Vector3(1f, 0f, 0f));
            EnemyCharacter first = SpawnEnemy(new Vector3(2f, 0f, 0f));
            EnemyCharacter second = SpawnEnemy(new Vector3(4f, 0f, 0f));
            float playerHealth = otherPlayer.Health;
            float firstHealth = first.Health;
            float secondHealth = second.Health;
            CombatPresentationEvent feedback = default;
            _runtime.GetComponent<PlayerCombatNetworkController>().CombatFeedbackResolved += result => feedback = result;
            yield return Press();
            yield return WaitUntil(() => first.Health < firstHealth);
            float afterImpact = first.Health;
            yield return WaitSimulationSeconds(2.5f);
            Assert.That(otherPlayer.Health, Is.EqualTo(playerHealth), "An unresolved affiliation is never evidence of hostility.");
            Assert.That(first.Health, Is.EqualTo(afterImpact), "A consumed impact cannot apply damage twice.");
            Assert.That(second.Health, Is.EqualTo(secondHealth), "The projectile never pierces the first valid enemy.");
            Assert.That(_spawner.CallCount, Is.EqualTo(1));
            Assert.That(feedback.Sequence, Is.GreaterThan(0), "Untagged ability damage still delivers generic confirmation.");
            Assert.That(feedback.Kind, Is.EqualTo(CombatFeedbackKind.ConfirmedImpact));
            Assert.That(feedback.IsWeaponImpact, Is.False);
            Assert.That(feedback.IsMeleeImpact, Is.False);
        }

        // ---- TASK-324: a confirmed rival player is a valid enemy (Doc 11 §14.5, L2) ----

        [UnityTest]
        public IEnumerator Task324_Projectile_IsConsumedByAndDamagesTheFirstConfirmedRivalWithoutPiercing()
        {
            yield return Begin(realSpawner: true, pvp: true);
            PlayerCharacter rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector3(2f, 0f, 0f));
            EnemyCharacter creature = SpawnEnemy(new Vector3(4f, 0f, 0f));
            float rivalHealth = rival.Health;
            float creatureHealth = creature.Health;
            yield return Press();
            yield return WaitUntil(() => rival.Health < rivalHealth);
            float afterImpact = rival.Health;
            yield return WaitSimulationSeconds(2.5f);
            Assert.That(rival.Health, Is.EqualTo(afterImpact), "A consumed impact cannot apply damage twice.");
            Assert.That(creature.Health, Is.EqualTo(creatureHealth), "The projectile never pierces the first valid enemy.");
            Assert.That(_spawner.CallCount, Is.EqualTo(1));
            AssertNoFlightsLeft();
        }

        [UnityTest]
        public IEnumerator Task324_Projectile_PassesATeammateEvenWithFriendlyFireAndHitsTheCreatureBehind()
        {
            yield return Begin(realSpawner: true, pvp: true);
            PlayerCharacter teammate = SpawnRosterPlayer(PvpTestRoster.Teammate, new Vector3(1f, 0f, 0f));
            EnemyCharacter creature = SpawnEnemy(new Vector3(3f, 0f, 0f));
            EnableFriendlyFire(teammate, _runtime.GetComponent<PlayerCharacter>());
            float teammateHealth = teammate.Health;
            float creatureHealth = creature.Health;
            yield return Press();
            yield return WaitUntil(() => creature.Health < creatureHealth);
            Assert.That(teammate.Health, Is.EqualTo(teammateHealth),
                "Teammates neither block nor suffer an enemy-only projectile, FF on or off (Doc 15 §7.4).");
        }

        [UnityTest]
        public IEnumerator Task324_Projectile_PassesAnUnaffiliatedPlayerEvenWhenARosterIsInstalled()
        {
            yield return Begin(realSpawner: true, pvp: true);
            // Raid participant 9 is outside the launch roster: its affiliation cannot be resolved (fail-closed).
            PlayerCharacter stranger = SpawnPlayerWithParticipant(9, new Vector3(1f, 0f, 0f));
            EnemyCharacter creature = SpawnEnemy(new Vector3(3f, 0f, 0f));
            EnableFriendlyFire(stranger, _runtime.GetComponent<PlayerCharacter>());
            float strangerHealth = stranger.Health;
            float creatureHealth = creature.Health;
            yield return Press();
            yield return WaitUntil(() => creature.Health < creatureHealth);
            Assert.That(stranger.Health, Is.EqualTo(strangerHealth), "An unresolved affiliation is never evidence of hostility.");
        }

        [UnityTest]
        public IEnumerator Task324_Projectile_IsConsumedByADownedRivalAndNeverReachesTheCreatureBehind()
        {
            yield return Begin(realSpawner: true, pvp: true);
            PlayerCharacter rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector3(2f, 0f, 0f));
            EnemyCharacter creature = SpawnEnemy(new Vector3(4f, 0f, 0f));
            yield return DownPlayer(rival);
            float creatureHealth = creature.Health;
            yield return Press();
            yield return WaitUntil(() => _spawner.CallCount == 1);
            yield return WaitSimulationSeconds(3.5f);
            Assert.That(creature.Health, Is.EqualTo(creatureHealth), "A Downed rival stays a valid enemy that stops the projectile (L2).");
            AssertNoFlightsLeft();
        }

        [UnityTest]
        public IEnumerator Task324_Projectile_KeepsRivalryAfterTheShooterDespawnsMidFlight()
        {
            yield return Begin(realSpawner: true, pvp: true);
            PlayerCharacter rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector3(4f, 0f, 0f));
            float rivalHealth = rival.Health;
            yield return Press();
            yield return WaitUntil(() => _spawner.CallCount == 1);
            yield return InSimulation(() => _runner.Despawn(_runtime.Object));
            yield return WaitUntil(() => rival.Health < rivalHealth);
        }

        [UnityTest]
        public IEnumerator Projectile_AfterCasterDespawnStillReachesAndDamagesEnemy()
        {
            yield return Begin(realSpawner: true);
            EnemyCharacter enemy = SpawnEnemy(new Vector3(4f, 0f, 0f));
            float health = enemy.Health;
            yield return Press();
            yield return WaitUntil(() => _spawner.CallCount == 1);
            yield return InSimulation(() => _runner.Despawn(_runtime.Object));
            yield return WaitUntil(() => enemy.Health < health);
            // This tests avatar removal, not a full Extraction/defeat orchestration or attribution reward.
        }

        [UnityTest]
        public IEnumerator Task400_RestoredProjectile_WithAnAbsentShooter_KeepsItsFlightAndCreditsTheCommittedParticipant()
        {
            yield return Begin(realSpawner: true, pvp: true);
            RaidParticipantId shooter = _roster.ParticipantId(PvpTestRoster.Caster);
            PlayerCharacter teammate = SpawnRosterPlayer(PvpTestRoster.Teammate, new Vector3(3f, 0f, 0f));
            PlayerCharacter rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector3(5f, 0f, 0f));
            float teammateHealth = teammate.Health;
            float rivalHealth = rival.Health;
            yield return Press();
            yield return WaitUntil(() => _spawner.CallCount == 1);

            NetworkProjectile restored = null;
            Vector2 restoredAt = default;
            yield return RestoreFlightWithoutShooter(result => { restored = result; restoredAt = result.transform.position; });
            Assert.That(restored.GetRestoredOwnerEntityIdValue(), Is.EqualTo(NetworkTrap.GoneEntityIdValue),
                "A stale NetworkId could be reused by another entity after the migration.");

            yield return WaitUntil(() => restored.transform.position.x > restoredAt.x + 0.5f);
            Assert.That(restored.transform.position.y, Is.EqualTo(restoredAt.y).Within(0.01f), "The trajectory is unchanged.");
            yield return WaitUntil(() => rival.Health < rivalHealth);
            Assert.That(teammate.Health, Is.EqualTo(teammateHealth), "The shooter's teammate is still passed through.");
            Assert.That(rival.GetComponent<CombatContributionTracker>().TryGetLatestContribution(shooter, out _, out var kind), Is.True,
                "The damage is credited to the participant committed with the shot.");
            Assert.That(kind, Is.EqualTo(CombatContributionKind.Damage));
            yield return WaitTicks();
            AssertNoFlightsLeft();
        }

        [UnityTest]
        public IEnumerator Task400_RestoredProjectile_WithAnAbsentShooter_StillDamagesACreature()
        {
            yield return Begin(realSpawner: true);
            EnemyCharacter creature = SpawnEnemy(new Vector3(4f, 0f, 0f));
            float health = creature.Health;
            yield return Press();
            yield return WaitUntil(() => _spawner.CallCount == 1);
            yield return RestoreFlightWithoutShooter(_ => { });
            yield return WaitUntil(() => creature.Health < health);
        }

        [UnityTest]
        public IEnumerator Task400_Projectile_AfterTheShooterLeavesWithoutMigration_CreditsTheCommittedParticipant()
        {
            yield return Begin(realSpawner: true, pvp: true);
            RaidParticipantId shooter = _roster.ParticipantId(PvpTestRoster.Caster);
            PlayerCharacter rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector3(4f, 0f, 0f));
            float rivalHealth = rival.Health;
            yield return Press();
            yield return WaitUntil(() => _spawner.CallCount == 1);
            yield return InSimulation(() => _runner.Despawn(_runtime.Object));
            yield return WaitUntil(() => rival.Health < rivalHealth);
            Assert.That(rival.GetComponent<CombatContributionTracker>().TryGetLatestContribution(shooter, out _, out _), Is.True);
        }

        [UnityTest]
        public IEnumerator Task400_WeaponProjectile_WithAnAbsentShooter_ExpiresInsteadOfAbortingTheRestore()
        {
            yield return Begin();
            NetworkObject shot = null;
            yield return InSimulation(() => shot = _runner.Spawn(LoadPrefab(WeaponProjectileGuid), new Vector3(0f, 30f, 0f),
                Quaternion.identity, onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkProjectile>()
                    .InitializeNetworkState(new ProjectileSpawnRequest(new EntityId(900001), new Vector2(0f, 30f), Vector2.right, 5f,
                        DamageType.Physical, 1f, 20f, 20f, _runner.Tick.Raw), LayerMask.GetMask("Character"))));
            NetworkId shotId = shot.Id;
            LogAssert.Expect(LogType.Warning, new Regex("Expiring a restored NetworkProjectile"));
            Exception failure = null;
            yield return InSimulation(() => failure = ApplyRestorerFixups((shotId, shot)));
            Assert.That(failure, Is.Null, failure?.ToString());
            yield return WaitUntil(() => !_runner.TryFindObject(shotId, out _));
        }

        [UnityTest]
        public IEnumerator RestoredWeaponProjectile_WithItsShooterRestored_DamagesThroughTheShootersResolver()
        {
            const int oldShooterId = 900001;
            yield return Begin();
            PlayerCharacter shooter = SpawnOtherPlayer(new Vector3(0f, 34f, 0f));
            EnemyCharacter creature = SpawnEnemy(new Vector3(4f, 30f, 0f));
            float health = creature.Health;
            NetworkId restoredId = default;
            int restoredOwner = 0;
            bool? hitGeometryOnly = null;
            Exception failure = null;
            yield return InSimulation(() =>
            {
                NetworkObject original = _runner.Spawn(LoadPrefab(WeaponProjectileGuid), new Vector3(0f, 30f, 0f),
                    Quaternion.identity, onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkProjectile>()
                        .InitializeNetworkState(new ProjectileSpawnRequest(shooter.Id, new Vector2(0f, 30f), Vector2.right, 5f,
                            DamageType.Physical, 5f, 20f, 20f, _runner.Tick.Raw),
                            LayerMask.GetMask("Character", "WorldCollision", "Obstacles")));
                NetworkId oldId = original.Id;
                NetworkObject restored = SpawnRestoredCopy(original.GetComponent<NetworkProjectile>(), WeaponProjectileGuid);
                var flight = restored.GetComponent<NetworkProjectile>();
                flight.ImpactResolved += (_, geometryOnly) => hitGeometryOnly = geometryOnly;
                restoredId = restored.Id;
                _runner.Despawn(original);
                // A single runner keeps the shooter's id, so the flight carries the id of the previous runner explicitly.
                flight.SetRestoredOwnerEntityId(new EntityId(oldShooterId));
                failure = ApplyRestorerFixups((oldId, restored), (new NetworkId { Raw = oldShooterId }, shooter.Object));
                restoredOwner = flight.GetRestoredOwnerEntityIdValue();
            });
            Assert.That(failure, Is.Null, failure?.ToString());
            Assert.That(restoredOwner, Is.EqualTo(shooter.Id.Value));

            yield return WaitUntil(() => !_runner.TryFindObject(restoredId, out _));
            Assert.That(hitGeometryOnly, Is.False, "Fixture: the flight must end on the creature, not on geometry or by expiry.");
            Assert.That(creature.Health, Is.LessThan(health), "The restored shot must resolve damage through its restored shooter.");
        }

        [UnityTest]
        public IEnumerator RestoredDart_WithItsSceneTrapRestored_DamagesThroughTheTrapAndKeepsItsHazard()
        {
            const int oldTrapId = 900002;
            yield return Begin();
            NetworkObject trap = _runner.Spawn(LoadPrefab(DartTrapGuid), new Vector3(0f, 40f, 0f), Quaternion.identity);
            EnemyCharacter creature = SpawnEnemy(new Vector3(4f, 30f, 0f));
            float health = creature.Health;
            NetworkId restoredId = default;
            int restoredOwner = -1;
            int restoredHazard = 0;
            bool? hitGeometryOnly = null;
            Exception failure = null;
            yield return InSimulation(() =>
            {
                NetworkObject restored = SpawnRestoredDart(oldTrapId, out NetworkId oldId);
                var flight = restored.GetComponent<NetworkProjectile>();
                flight.ImpactResolved += (_, geometryOnly) => hitGeometryOnly = geometryOnly;
                restoredId = restored.Id;
                failure = ApplyRestorerFixups(new[] { (oldId, restored) }, (new NetworkId { Raw = oldTrapId }, trap));
                restoredOwner = flight.GetRestoredOwnerEntityIdValue();
                restoredHazard = flight.GetRestoredHazardIdValue();
            });
            Assert.That(failure, Is.Null, failure?.ToString());

            yield return WaitUntil(() => !_runner.TryFindObject(restoredId, out _));
            Assert.That(hitGeometryOnly, Is.False, "Fixture: the dart must end on the creature, not on geometry or by expiry.");
            Assert.That(creature.Health, Is.LessThan(health), "The restored dart must resolve damage through its restored trap.");
            Assert.That(restoredOwner, Is.Zero, "A dart keeps the environment as its attacker.");
            Assert.That(restoredHazard, Is.EqualTo(unchecked((int)trap.Id.Raw)), "The hazard id follows the trap to the new runner.");
        }

        [UnityTest]
        public IEnumerator RestoredDart_WithItsTrapAbsent_ExpiresInsteadOfFlyingWithoutDamage()
        {
            yield return Begin();
            LogAssert.Expect(LogType.Warning, new Regex("Expiring a restored NetworkProjectile: its trap"));
            NetworkId restoredId = default;
            bool expired = false;
            Exception failure = null;
            yield return InSimulation(() =>
            {
                NetworkObject restored = SpawnRestoredDart(900002, out NetworkId oldId);
                restored.GetComponent<NetworkProjectile>().Expired += (position, _) => expired = position.x < 1f;
                restoredId = restored.Id;
                failure = ApplyRestorerFixups((oldId, restored));
            });
            Assert.That(failure, Is.Null, failure?.ToString());
            yield return WaitUntil(() => !_runner.TryFindObject(restoredId, out _));
            Assert.That(expired, Is.True, "The dart must expire where it was restored.");
        }

        [UnityTest]
        public IEnumerator Projectile_OpenSpaceFlightIsBoundedAndDissipatesAfterItsLifetime()
        {
            // FIX-81 (HacknPlan #753): "Un Proyectil Arcano lanzado a espacio abierto se despawnea dentro del límite acordado".
            yield return Begin(realSpawner: true);
            yield return Press();
            yield return WaitUntil(() => _spawner.CallCount == 1);
            Assert.That(_spawner.LastRequest.IsUnbounded, Is.False);
            float lifetime = _spawner.LastRequest.LifetimeSeconds;
            float maximumRange = _spawner.LastRequest.MaximumRange;
            Assert.That(lifetime, Is.GreaterThan(0f));
            Assert.That(maximumRange, Is.GreaterThan(0f));
            NetworkProjectile projectile = null;
            foreach (NetworkProjectile candidate in Object.FindObjectsByType<NetworkProjectile>(FindObjectsSortMode.None))
                if (candidate.Runner == _runner) projectile = candidate;
            Assert.That(projectile, Is.Not.Null);
            NetworkObject networkObject = projectile.Object;
            Vector2 start = projectile.transform.position;
            // Observed distance, not a tick count: a slow frame can advance the runner's tick without moving the projectile as far.
            yield return WaitUntil(() => networkObject == null || !networkObject.IsValid ||
                Vector2.Distance(start, projectile.transform.position) > 1.5f);
            Assert.That(networkObject != null && networkObject.IsValid, Is.True, "The projectile is still within its lifetime and range.");
            float travelled = Vector2.Distance(start, projectile.transform.position);
            Assert.That(travelled, Is.GreaterThan(1.5f), "It keeps travelling along its fixed direction while bounded.");
            Assert.That(travelled, Is.LessThanOrEqualTo(maximumRange + 0.001f));
            yield return WaitSimulationSeconds(lifetime + 0.5f);
            Assert.That(networkObject == null || !networkObject.IsValid, Is.True,
                "Open space must not keep an Arcane projectile alive past its lifetime or maximum range.");
            AssertNoFlightsLeft();
        }

        [UnityTest]
        public IEnumerator Projectile_EnvironmentConsumesItBeforeEnemyWithoutApplyingDamage()
        {
            yield return Begin(realSpawner: true);
            _wall = new GameObject("ArcaneBlockingWall");
            _wall.layer = LayerMask.NameToLayer("WorldCollision");
            _wall.transform.position = Vector3.right;
            _wall.AddComponent<BoxCollider2D>().size = new Vector2(0.2f, 4f);
            EnemyCharacter enemy = SpawnEnemy(new Vector3(3f, 0f, 0f));
            float health = enemy.Health;
            Physics2D.SyncTransforms();
            yield return Press();
            yield return WaitUntil(() => _spawner.CallCount == 1);
            yield return WaitSimulationSeconds(2f);
            Assert.That(enemy.Health, Is.EqualTo(health));
            foreach (NetworkProjectile projectile in Object.FindObjectsByType<NetworkProjectile>(FindObjectsSortMode.None))
                Assert.That(projectile.Runner == _runner, Is.False, "A wall consumes the projectile rather than stopping it indefinitely.");
        }

        private IEnumerator AssertInterrupted(AbilityExecutionStopReason reason)
        {
            yield return Begin();
            float mana = Mana();
            yield return Press();
            _runtime.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var accepted);
            Assert.That(accepted.Phase, Is.EqualTo(AbilityExecutionPhase.Preparing));
            yield return InSimulation(() =>
            {
                if (reason == AbilityExecutionStopReason.Downed)
                {
                    _runtime.Object.AssignInputAuthority(PlayerRef.None);
                    Assert.That(_runtime.GetComponent<PlayerDownedStateNetworkController>().TryEnterDowned(), Is.True);
                }
                else if (reason == AbilityExecutionStopReason.Knockback)
                {
                    _runtime.GetComponent<PlayerMovementNetworkController>().TryApplyKnockback(Vector2.up, 1f, true);
                }
                else Assert.That(_runtime.TryInterrupt(UniversalAbilitySlot.Slot1, accepted.Sequence, reason), Is.True);
            });
            yield return WaitSimulationSeconds(0.7f);
            Assert.That(_runtime.HasActiveExecution, Is.False);
            Assert.That(_spawner.CallCount, Is.Zero);
            Assert.That(Mana(), Is.EqualTo(mana - 15f).Within(0.001f));
            Assert.That(_runtime.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var stopped), Is.True);
            Assert.That(stopped.Sequence, Is.EqualTo(accepted.Sequence));
            Assert.That(stopped.Cooldown.TargetTick, Is.EqualTo(accepted.Cooldown.TargetTick));
        }

        private IEnumerator Begin(bool realSpawner = false, bool pvp = false)
        {
            Type type = typeof(AbilityExecutionBehaviour).Assembly.GetType("ArcaneProjectileAbilityBehaviour");
            Assert.That(type, Is.Not.Null, "TASK202 requires ArcaneProjectileAbilityBehaviour.");
            var runnerObject = new GameObject("ArcaneProjectileTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerAbilityRuntimeSimulationDriver>();
            _input = runnerObject.AddComponent<ArcaneInputDriver>();
            _runner.AddCallbacks(_input);
            _runner.ProvideInput = true;
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"ability-arcane-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            if (pvp) _roster = PvpTestRoster.Install(_runner);
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
            Assert.That(RaidParticipantId.TryCreate(1, out var id), Is.True);
            if (_roster != null) id = _roster.ParticipantId(PvpTestRoster.Caster);
            var participant = _runner.Spawn(LoadPrefab(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize("ability-arcane", id, attributes,
                    ExperienceCurve.InitialLevel, 0, "ability-test",
                    preparedAbilities: new PreparedAbilityLoadout(new AbilityId("arcane_projectile"), default)))
                .GetComponent<NetworkRaidParticipant>();
            NetworkObject avatar = _runner.Spawn(LoadPrefab(PlayerGuid), Vector3.zero, Quaternion.identity,
                _runner.LocalPlayer, onBeforeSpawned: (_, instance) =>
                {
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object);
                    _runtime = instance.GetComponent<PlayerAbilityRuntimeNetworkController>();
                    var catalog = (AbilityDefinitionCatalog)typeof(PlayerAbilityRuntimeNetworkController)
                        .GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_runtime);
                    Assert.That(catalog.TryGet(new AbilityId("arcane_projectile"), out var definition), Is.True);
                    // Arcane leaves along the facing: start facing the targets placed to the right of the caster.
                    SetField(instance.GetComponent<PlayerMovementNetworkController>(), "_defaultFacingDirection", Vector2.right);
                    _behaviour = instance.GetComponent(type) as AbilityExecutionBehaviour;
                    if (_behaviour == null) _behaviour = (AbilityExecutionBehaviour)instance.gameObject.AddComponent(type);
                    _spawner = instance.gameObject.AddComponent<RecordingSpawner>();
                    _spawner.UseRealSpawner = realSpawner;
                    SetField(_behaviour, "_definition", definition, typeof(AbilityExecutionBehaviour));
                    SetField(_behaviour, "_projectileSpawnerSource", _spawner);
                    SetField(_behaviour, "_projectilePrefab", new NetworkPrefabRef(ProjectileGuid));
                    SetField(_behaviour, "_impactLayerMask", new LayerMask
                        { value = LayerMask.GetMask("Character", "WorldCollision", "Obstacles") });
                    SetField(_behaviour, "_projectileSpeed", 2f);
                    SetField(_behaviour, "_damage", 5f);
                    SetField(_behaviour, "_preparationSeconds", 0.5f);
                    SetField(_behaviour, "_preparationMovementSpeedMultiplier", 0.4f);
                    SetField(_runtime, "_executionBehaviours", new AbilityExecutionBehaviour[] { _behaviour });
                });
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            yield return WaitUntil(() => _runtime.IsInitialized && _runtime.GetComponent<PlayerManaNetworkController>().IsInitialized);
        }

        /// <summary>
        /// Replaces the flight in the air by a copy built the way the restorer builds it (CopyStateFrom before Spawned, never
        /// through the ability spawner), removes the shooter and runs the production fixup pass over the copy alone.
        /// </summary>
        private IEnumerator RestoreFlightWithoutShooter(Action<NetworkProjectile> onRestored)
        {
            Exception failure = null;
            yield return InSimulation(() =>
            {
                NetworkProjectile original = null;
                foreach (NetworkProjectile candidate in Object.FindObjectsByType<NetworkProjectile>(FindObjectsSortMode.None))
                    if (candidate.Runner == _runner) original = candidate;
                Assert.That(original, Is.Not.Null, "Fixture: the projectile must be in flight.");
                NetworkId oldId = original.Object.Id;
                NetworkObject copy = SpawnRestoredCopy(original, ProjectileGuid);
                _runner.Despawn(original.Object);
                // The new runner never has the absent shooter's body, which here would stay in the scene until the end of the frame.
                GameObject shooterBody = _runtime.gameObject;
                _runner.Despawn(_runtime.Object);
                shooterBody.SetActive(false);
                Physics2D.SyncTransforms();
                failure = ApplyRestorerFixups((oldId, copy));
                onRestored(copy.GetComponent<NetworkProjectile>());
            });
            Assert.That(failure, Is.Null, failure?.ToString());
        }

        private NetworkObject SpawnRestoredCopy(NetworkProjectile original, string prefabGuid) =>
            _runner.Spawn(LoadPrefab(prefabGuid), original.transform.position, original.transform.rotation,
                onBeforeSpawned: (_, instance) =>
                {
                    // The object-level copy of the restorer needs a snapshot object with the same id; the state copied is the same.
                    instance.GetComponent<NetworkTransform>().CopyStateFrom(original.GetComponent<NetworkTransform>());
                    instance.GetComponent<NetworkProjectile>().CopyStateFrom(original);
                });

        /// <summary>A restored copy of a dart fired as <see cref="DartTrap"/> fires it: no owner, only its trap as hazard.</summary>
        private NetworkObject SpawnRestoredDart(int oldTrapId, out NetworkId oldId)
        {
            NetworkObject original = _runner.Spawn(LoadPrefab(DartProjectileGuid), new Vector3(0f, 30f, 0f),
                Quaternion.identity, onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkProjectile>()
                    .InitializeNetworkState(new ProjectileSpawnRequest(new EntityId(0), new Vector2(0f, 30f), Vector2.right, 5f,
                        DamageType.Physical, 5f, 20f, 20f, _runner.Tick.Raw, environmentalHazardId: new EntityId(oldTrapId)),
                        LayerMask.GetMask("Character", "WorldCollision", "Obstacles")));
            oldId = original.Id;
            NetworkObject restored = SpawnRestoredCopy(original.GetComponent<NetworkProjectile>(), DartProjectileGuid);
            _runner.Despawn(original);
            return restored;
        }

        private Exception ApplyRestorerFixups(params (NetworkId OldId, NetworkObject Restored)[] objects) =>
            ApplyRestorerFixups(objects, Array.Empty<(NetworkId, NetworkObject)>());

        private Exception ApplyRestorerFixups((NetworkId OldId, NetworkObject Restored)[] objects,
            params (NetworkId OldId, NetworkObject Restored)[] sceneObjects)
        {
            const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
            var restorer = _runner.gameObject.AddComponent<HostMigrationSnapshotRestorer>();
            var restored = (Dictionary<NetworkId, NetworkObject>)typeof(HostMigrationSnapshotRestorer)
                .GetField("_restoredDynamicObjects", members).GetValue(restorer);
            foreach (var (oldId, instance) in objects) restored.Add(oldId, instance);
            var restoredScene = (Dictionary<NetworkId, NetworkObject>)typeof(HostMigrationSnapshotRestorer)
                .GetField("_restoredSceneObjects", members).GetValue(restorer);
            foreach (var (oldId, instance) in sceneObjects) restoredScene.Add(oldId, instance);
            try
            {
                typeof(HostMigrationSnapshotRestorer).GetMethod("ApplyEntityIdFixups", members).Invoke(restorer, null);
                return null;
            }
            catch (TargetInvocationException exception)
            {
                return exception.InnerException;
            }
        }

        private EnemyCharacter SpawnEnemy(Vector3 position)
        {
            NetworkObject enemy = _runner.Spawn(LoadPrefab(EnemyGuid), position, Quaternion.identity);
            foreach (NetworkBehaviour component in enemy.GetComponents<NetworkBehaviour>())
                if (component is EnemyFSM || component is EnemyMovementAIController || component is EnemyCombatAIController)
                    component.enabled = false;
            Physics2D.SyncTransforms();
            return enemy.GetComponent<EnemyCharacter>();
        }

        private PlayerCharacter SpawnOtherPlayer(Vector3 position)
        {
            NetworkObject avatar = _runner.Spawn(LoadPrefab(PlayerGuid), position, Quaternion.identity, inputAuthority: null);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            Physics2D.SyncTransforms();
            return avatar.GetComponent<PlayerCharacter>();
        }

        private PlayerCharacter SpawnRosterPlayer(int rosterIndex, Vector3 position)
        {
            PlayerCharacter player = _roster.SpawnLinkedAvatar(_runner, LoadPrefab(ParticipantGuid),
                LoadPrefab(PlayerGuid), rosterIndex, position);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, player.Object);
            return player;
        }

        private PlayerCharacter SpawnPlayerWithParticipant(int participantValue, Vector3 position)
        {
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
            Assert.That(RaidParticipantId.TryCreate(participantValue, out var id), Is.True);
            var participant = _runner.Spawn(LoadPrefab(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize($"arcane-other-{participantValue}", id,
                    attributes, ExperienceCurve.InitialLevel, 0, "ability-test")).GetComponent<NetworkRaidParticipant>();
            NetworkObject avatar = _runner.Spawn(LoadPrefab(PlayerGuid), position, Quaternion.identity,
                inputAuthority: null, onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            Physics2D.SyncTransforms();
            return avatar.GetComponent<PlayerCharacter>();
        }

        private static void EnableFriendlyFire(params PlayerCharacter[] players)
        {
            foreach (PlayerCharacter player in players) player.GetComponent<DamageResolver>().FriendlyFireEnabled = () => true;
        }

        // Lethal creature damage puts the player in Downed; the drain is frozen so it stays there.
        private IEnumerator DownPlayer(PlayerCharacter player)
        {
            EnemyCharacter attacker = SpawnEnemy(Far);
            SetField(player.GetComponent<PlayerDownedStateNetworkController>(), "_downedDrainPerSecond", 0f);
            yield return InSimulation(() => player.GetComponent<DamageResolver>().Resolve(new DamageRequest(
                attacker.Id, player.Id, 100000f, DamageType.TrueDamage, Vector2.zero, player.transform.position, _runner.Tick)));
            yield return WaitTicks();
            Assert.That(player.IsDowned, Is.True, "Fixture: the rival must be Downed.");
        }

        private void AssertNoFlightsLeft()
        {
            foreach (NetworkProjectile projectile in Object.FindObjectsByType<NetworkProjectile>(FindObjectsSortMode.None))
                Assert.That(projectile.Runner == _runner, Is.False, "The consumed projectile must be gone.");
        }

        private AbilityExecutionContext Context(Vector2 aim)
        {
            ConstructorInfo constructor = typeof(AbilityExecutionContext).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)[0];
            _runtime.TryGetSlot(UniversalAbilitySlot.Slot1, out var slot);
            return (AbilityExecutionContext)constructor.Invoke(new object[]
                { _runner, _runtime.GetComponent<PlayerCharacter>(), UniversalAbilitySlot.Slot1, slot.Definition,
                    default(CharacterAttributeState), null, aim });
        }

        private bool ReadRequestFlag(string name)
        {
            PropertyInfo property = typeof(ProjectileSpawnRequest).GetProperty(name);
            Assert.That(property, Is.Not.Null);
            return (bool)property.GetValue(_spawner.LastRequest);
        }

        private NetworkObject LoadPrefab(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private IEnumerator Press()
        {
            _input.Buttons = default;
            yield return WaitTicks();
            _input.Buttons.Set(PlayerInputButton.AbilitySlot1, true);
            yield return WaitTicks();
            _input.Buttons = default;
        }

        private IEnumerator WaitTicks()
        {
            int until = _runner.Tick.Raw + 3;
            yield return WaitUntil(() => _runner.Tick.Raw >= until);
        }

        private IEnumerator WaitSimulationSeconds(float seconds)
        {
            int until = _runner.Tick.Raw + Mathf.CeilToInt(seconds / _runner.DeltaTime);
            yield return WaitUntil(() => _runner.Tick.Raw >= until);
        }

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
            Assert.That(predicate(), Is.True, "The expected authoritative state was not reached.");
        }

        private float Mana() => _runtime.GetComponent<PlayerManaNetworkController>().CurrentMana;


        private static void SetField(object target, string name, object value, Type declaringType = null)
        {
            FieldInfo field = (declaringType ?? target.GetType()).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Required configuration field {name} was not found.");
            field.SetValue(target, value);
        }

        private sealed class RecordingSpawner : MonoBehaviour, IProjectileSpawner
        {
            public bool UseRealSpawner;
            public int CallCount;
            public ProjectileSpawnRequest LastRequest;
            public ProjectileSpawnResult Spawn(in ProjectileSpawnRequest request)
            {
                CallCount++;
                LastRequest = request;
                return UseRealSpawner ? GetComponent<FusionProjectileSpawner>().Spawn(request) : new ProjectileSpawnResult(true);
            }
        }

        private sealed class ArcaneInputDriver : NetworkRunnerCallbacksAdapter
        {
            public NetworkButtons Buttons;
            public Vector2 Aim = Vector2.right * 10f;
            public Vector2 Move;
            public bool SupplyInput = true;
            public override void OnInput(NetworkRunner runner, NetworkInput input)
            {
                if (SupplyInput) input.Set(new PlayerNetworkInput { Buttons = Buttons, AimWorldPosition = Aim, MoveDirection = Move });
            }
        }
    }
}
#endif
