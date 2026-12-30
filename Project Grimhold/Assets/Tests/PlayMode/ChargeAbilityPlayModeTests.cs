#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Utils;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Abilities
{
    /// <summary>End-to-end proof of the charge on the real avatar, the real motor and real creatures.</summary>
    public sealed class ChargeAbilityPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string SpecterPrefabGuid = "35da693761f9d7244bac33c1559a3918";
        private const float Damage = 5f;
        private const float KnockbackForce = 8f;

        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private ChargeInputDriver _input;
        private PlayerAbilityRuntimeNetworkController _avatar;
        private PlayerMovementNetworkController _movement;
        private readonly List<GameObject> _scenery = new();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (var item in _scenery) if (item != null) Object.Destroy(item);
            _scenery.Clear();
            if (_runner != null)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
                Object.Destroy(_runner.gameObject);
            }
        }

        [UnityTest]
        public IEnumerator Charge_WithoutObstacle_RunsTheFullDistanceInTheAimDirection()
        {
            yield return Begin(distance: 4f, speed: 12f);
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();

            float tolerance = StepLength(12f) * 2f + 0.05f;
            Assert.That(Position.x, Is.EqualTo(4f).Within(tolerance));
            Assert.That(Position.y, Is.EqualTo(0f).Within(0.05f));
            Assert.That(_movement.IsForcedDisplacementActive, Is.False, "The displacement is released at the end.");
            Assert.That(_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.None));
        }

        [UnityTest]
        public IEnumerator Charge_AimChangedAfterStart_KeepsTheCapturedDirection()
        {
            yield return Begin(distance: 8f, speed: 8f);
            yield return SetAim(Vector2.right);

            yield return Press();
            Assert.That(_avatar.HasActiveExecution, Is.True, "The charge must still be running when the aim changes.");
            yield return SetAim(Vector2.up);
            yield return WaitForCompletion();

            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var snapshot);
            Assert.That(snapshot.AimDirection, Is.EqualTo(Vector2.zero), "The capture is cleared with the execution.");
            Assert.That(Position.x, Is.GreaterThan(7f));
            Assert.That(Position.y, Is.EqualTo(0f).Within(0.05f), "The path never bends toward the new aim.");
        }

        [UnityTest]
        public IEnumerator Charge_EnvironmentCollider_StopsItImmediately()
        {
            yield return Begin(distance: 8f, speed: 8f);
            AddWall(new Vector2(2.5f, 0f));
            yield return SetAim(Vector2.right);

            yield return Press();
            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var accepted);
            int deadlineTick = (int)accepted.PhaseDeadline.TargetTick;
            yield return WaitForCompletion();

            Assert.That(Position.x, Is.LessThan(2.5f), "It never passes through a structure.");
            Assert.That(Position.x, Is.GreaterThan(1f));
            Assert.That(_endTick, Is.LessThan(deadlineTick - 10), "The wall ends the charge before the planned duration.");
            Assert.That(_movement.IsForcedDisplacementActive, Is.False);
        }

        [UnityTest]
        public IEnumerator Charge_StartingAgainstAWall_IsStillAcceptedAndPaid()
        {
            yield return Begin(distance: 4f, speed: 12f);
            AddWall(new Vector2(0.7f, 0f));
            yield return SetAim(Vector2.right);
            float stamina = Stamina();

            yield return Press();
            yield return WaitForCompletion();

            Assert.That(_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.None));
            Assert.That(Stamina(), Is.LessThan(stamina), "A blocked trajectory does not invalidate the start.");
            Assert.That(Position.x, Is.LessThan(0.7f));
        }

        [UnityTest]
        public IEnumerator Charge_FirstValidEnemy_StopsTheCasterAndTakesDamageAndKnockbackOnce()
        {
            yield return Begin(distance: 8f, speed: 8f);
            var first = SpawnEnemy(new Vector2(2f, 0f));
            var second = SpawnEnemy(new Vector2(3.5f, 0f));
            float firstHealth = first.Health;
            float secondHealth = second.Health;
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(Position.x, Is.LessThan(2f), "It stops at the first enemy and does not pass through it.");
            Assert.That(Position.x, Is.GreaterThan(0.3f));
            Assert.That(first.Health, Is.EqualTo(firstHealth - Damage).Within(0.001f), "Damage is applied exactly once.");
            Assert.That(second.Health, Is.EqualTo(secondHealth), "Only the first enemy is hit.");
            Assert.That(Knockback(first), Is.EqualTo(new Vector2(KnockbackForce, 0f)).Using(new Vector2EqualityComparer(0.01f)),
                "Knockback is applied exactly once, along the charge direction.");
            Assert.That(Knockback(second), Is.EqualTo(Vector2.zero));
            var stun = first.GetComponent("EnemyStunNetworkEffect");
            Assert.That(stun, Is.Not.Null, "Enemy prefabs must compose Stun.");
            Assert.That((bool)stun.GetType().GetProperty("IsActive").GetValue(stun), Is.True);
            Assert.That((float)stun.GetType().GetProperty("RemainingSeconds").GetValue(stun), Is.InRange(0.8f, 1f));
            var secondStun = second.GetComponent("EnemyStunNetworkEffect");
            Assert.That((bool)secondStun.GetType().GetProperty("IsActive").GetValue(secondStun), Is.False);
            Assert.That(_endTick, Is.LessThan(_avatarDeadlineTick - 10), "The enemy ends the charge before the planned duration.");
        }

        [UnityTest]
        public IEnumerator Charge_WithZeroDamage_StillPushesTheEnemyWithoutHurtingIt()
        {
            yield return Begin(distance: 8f, speed: 8f, damage: 0f);
            var enemy = SpawnEnemy(new Vector2(2f, 0f));
            float health = enemy.Health;
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(Position.x, Is.LessThan(2f));
            Assert.That(enemy.Health, Is.EqualTo(health));
            Assert.That(Knockback(enemy), Is.EqualTo(new Vector2(KnockbackForce, 0f)).Using(new Vector2EqualityComparer(0.01f)));
        }

        [UnityTest]
        public IEnumerator Charge_ZeroDamagePush_StillStunsTheEnemy()
        {
            yield return Begin(distance: 8f, speed: 8f, damage: 0f);
            var enemy = SpawnEnemy(new Vector2(2f, 0f));
            float health = enemy.Health;
            var stun = enemy.GetComponent<EnemyStunNetworkEffect>();
            Assert.That(stun, Is.Not.Null, "Enemy prefabs must compose Stun.");
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(health));
            Assert.That(Knockback(enemy), Is.EqualTo(new Vector2(KnockbackForce, 0f)).Using(new Vector2EqualityComparer(0.01f)),
                "The push itself is still applied.");
            Assert.That(stun.IsActive, Is.True, "Doc 11 §14.1 & Doc 18 §4.2: zero-damage charge still stuns a valid enemy.");
            Assert.That(stun.RemainingSeconds, Is.InRange(0.75f, 1f));
        }

        [UnityTest]
        public IEnumerator Charge_PhysicalDamageMitigatedToZero_StillStunsTheEnemy()
        {
            yield return Begin(distance: 8f, speed: 8f);
            var specter = SpawnIncorporealSpecter(new Vector2(2f, 0f));
            var stun = specter.GetComponent<EnemyStunNetworkEffect>();
            Assert.That(stun, Is.Not.Null, "Enemy prefabs must compose Stun.");
            Assert.That(specter.CanReceiveDamage, Is.True, "The target is not immune: only its damage is mitigated.");
            float health = specter.Health;
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(Position.x, Is.LessThan(2f), "The charge still stops at the specter.");
            Assert.That(specter.Health, Is.EqualTo(health), "Incorporeal states mitigate physical damage to zero.");
            Assert.That(stun.IsActive, Is.True, "Doc 18 §4.2: impact mitigated to zero still applies Stun when not individually blocked.");
            Assert.That(stun.RemainingSeconds, Is.InRange(0.75f, 1f));
        }

        [UnityTest]
        public IEnumerator Charge_ZeroDamageAndZeroKnockback_StillStunsValidEnemy()
        {
            yield return Begin(distance: 8f, speed: 8f, damage: 0f);
            SetField(_avatar.GetComponent<ChargeAbilityBehaviour>(), "_knockbackForce", 0f);
            var enemy = SpawnEnemy(new Vector2(2f, 0f));
            float health = enemy.Health;
            var stun = enemy.GetComponent<EnemyStunNetworkEffect>();
            Assert.That(stun, Is.Not.Null);
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(health));
            Assert.That(Knockback(enemy), Is.EqualTo(Vector2.zero));
            Assert.That(stun.IsActive, Is.True, "Zero-damage zero-knockback charge must still route through resolver and apply Stun.");
        }

        [UnityTest]
        public IEnumerator Charge_CustomStunDuration_IsCopiedToTheFirstEnemyAndExpires()
        {
            yield return Begin(distance: 8f, speed: 8f);
            SetField(_avatar.GetComponent<ChargeAbilityBehaviour>(), "_stunSeconds", 0.75f);
            var enemy = SpawnEnemy(new Vector2(2f, 0f));
            yield return SetAim(Vector2.right);
            yield return Press();
            yield return WaitForCompletion();
            var stun = enemy.GetComponent<EnemyStunNetworkEffect>();
            Assert.That(stun.IsActive, Is.True);
            Assert.That(stun.RemainingSeconds, Is.InRange(0.6f, 0.75f));
            yield return WaitUntil(() => !stun.IsActive);
            Assert.That(stun.RemainingSeconds, Is.Zero);
        }

        [UnityTest]
        public IEnumerator Charge_ZeroStun_StillDamagesWithoutStunning()
        {
            yield return Begin(distance: 8f, speed: 8f);
            var behaviour = _avatar.GetComponent<ChargeAbilityBehaviour>();
            var duration = typeof(ChargeAbilityBehaviour).GetField("_stunSeconds", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(duration, Is.Not.Null);
            duration.SetValue(behaviour, 0f);
            var enemy = SpawnEnemy(new Vector2(2f, 0f));
            float health = enemy.Health;
            yield return SetAim(Vector2.right);
            yield return Press();
            yield return WaitForCompletion();
            Assert.That(enemy.Health, Is.EqualTo(health - Damage).Within(0.001f));
            var stun = enemy.GetComponent("EnemyStunNetworkEffect");
            Assert.That(stun, Is.Not.Null);
            Assert.That((bool)stun.GetType().GetProperty("IsActive").GetValue(stun), Is.False);
        }

        [UnityTest]
        public IEnumerator Charge_UnaffiliatedPlayerCollider_DoesNotStopIt()
        {
            yield return Begin(distance: 4f, speed: 12f);
            // A player with no confirmed affiliation is never a valid enemy (fail-closed).
            NetworkObject spawnedAvatar = _runner.Spawn(LoadPrefab(PlayerPrefabGuid), new Vector3(2f, 0f, 0f), Quaternion.identity, inputAuthority: null);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, spawnedAvatar);
            Physics2D.SyncTransforms();
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();

            Assert.That(Position.x, Is.GreaterThan(3f), "Only valid enemies stop the charge.");
            Assert.That(spawnedAvatar.GetComponent<PlayerStunNetworkEffect>().IsActive, Is.False,
                "Player/party targeting is not broadened by Charge Stun.");
        }

        // ---- TASK-324: confirmed rival players are valid enemies (Doc 11 §14.1, Doc 15 §7.4) ----

        [UnityTest]
        public IEnumerator Task324_Charge_ConfirmedRival_StopsTheCasterTakesDamageIsPushedAndStunned()
        {
            yield return Begin(distance: 8f, speed: 8f, pvp: true);
            var rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector2(2f, 0f));
            float health = rival.Health;
            var rivalMovement = rival.GetComponent<PlayerMovementNetworkController>();
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(Position.x, Is.LessThan(2f), "The charge stops at the first confirmed rival.");
            Assert.That(Position.x, Is.GreaterThan(0.3f));
            Assert.That(rival.Health, Is.EqualTo(health - Damage).Within(0.001f), "Damage is applied exactly once.");
            Assert.That(rivalMovement.KnockbackSequence, Is.EqualTo(1), "The rival is pushed exactly once.");
            Assert.That(rival.IsStunned, Is.True, "The surviving rival is Stunned.");
            Assert.That(rival.GetComponent<PlayerStunNetworkEffect>().RemainingSeconds, Is.InRange(0.8f, 1f));
            Assert.That(_endTick, Is.LessThan(_avatarDeadlineTick - 10), "The rival ends the charge before the planned duration.");
        }

        [UnityTest]
        public IEnumerator Task324_Charge_ConfirmedRival_ZeroStunStillDamagesWithoutStunning()
        {
            yield return Begin(distance: 8f, speed: 8f, pvp: true);
            SetField(_avatar.GetComponent<ChargeAbilityBehaviour>(), "_stunSeconds", 0f);
            var rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector2(2f, 0f));
            float health = rival.Health;
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(rival.Health, Is.EqualTo(health - Damage).Within(0.001f));
            Assert.That(rival.IsStunned, Is.False, "Zero disables Stun for players too.");
        }

        [UnityTest]
        public IEnumerator Task324_Charge_TeammateWithFriendlyFire_DoesNotStopItNorTakesDamageOrStun()
        {
            yield return Begin(distance: 4f, speed: 12f, pvp: true);
            var caster = _avatar.GetComponent<PlayerCharacter>();
            var teammate = SpawnRosterPlayer(PvpTestRoster.Teammate, new Vector2(2f, 0f));
            EnableFriendlyFire(caster, teammate);
            float health = teammate.Health;
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(Position.x, Is.GreaterThan(3f), "A teammate never stops the charge, Friendly Fire or not.");
            Assert.That(teammate.Health, Is.EqualTo(health));
            Assert.That(teammate.GetComponent<PlayerMovementNetworkController>().KnockbackSequence, Is.Zero);
            Assert.That(teammate.IsStunned, Is.False);
        }

        [UnityTest]
        public IEnumerator Task324_Charge_TeammateWithoutFriendlyFire_DoesNotStopItNorTakesDamageOrStun()
        {
            yield return Begin(distance: 4f, speed: 12f, pvp: true);
            var teammate = SpawnRosterPlayer(PvpTestRoster.Teammate, new Vector2(2f, 0f));
            float health = teammate.Health;
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(Position.x, Is.GreaterThan(3f));
            Assert.That(teammate.Health, Is.EqualTo(health));
            Assert.That(teammate.IsStunned, Is.False);
        }

        [UnityTest]
        public IEnumerator Task324_Charge_DownedRival_StopsItWithoutForcingStun()
        {
            yield return Begin(distance: 8f, speed: 8f, pvp: true);
            var rival = SpawnRosterPlayer(PvpTestRoster.Rival, new Vector2(2f, 0f));
            yield return DownPlayer(rival);
            yield return SetAim(Vector2.right);

            yield return Press();
            yield return WaitForCompletion();
            yield return WaitTicks();

            Assert.That(Position.x, Is.LessThan(2f), "A Downed rival is still a valid enemy that stops the charge (L2).");
            Assert.That(rival.IsDowned, Is.True);
            Assert.That(rival.IsStunned, Is.False, "A Downed player cannot receive status effects.");
        }

        [UnityTest]
        public IEnumerator Charge_PaysOnceAndKeepsCooldownAfterCompletion()
        {
            yield return Begin(distance: 4f, speed: 12f);
            yield return SetAim(Vector2.right);
            float stamina = Stamina();
            _avatar.TryGetSlot(UniversalAbilitySlot.Slot1, out var slot);

            yield return Press();
            yield return WaitForCompletion();

            Assert.That(stamina - Stamina(), Is.EqualTo(slot.Definition.Cost).Within(0.001f), "Cost is paid once and not refunded.");
            Assert.That(_avatar.IsOnCooldown(UniversalAbilitySlot.Slot1), Is.True);
            yield return WaitTicks();
            float afterFirst = Position.x;

            yield return Press();

            Assert.That(_avatar.GetLastActivationFailure(UniversalAbilitySlot.Slot1), Is.EqualTo(AbilityActivationFailure.Cooldown));
            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var snapshot);
            Assert.That(snapshot.Sequence, Is.EqualTo(1));
            Assert.That(Position.x, Is.EqualTo(afterFirst).Within(0.05f), "A rejected second start does not move the caster.");
        }

        [UnityTest]
        public IEnumerator Charge_Downed_ReleasesTheDisplacement()
        {
            yield return Begin(distance: 8f, speed: 8f);
            yield return SetAim(Vector2.right);

            yield return Press();
            Assert.That(_movement.IsForcedDisplacementActive, Is.True);
            yield return InSimulation(() =>
            {
                _avatar.Object.AssignInputAuthority(PlayerRef.None);
                Assert.That(_avatar.GetComponent<PlayerDownedStateNetworkController>().TryEnterDowned(), Is.True);
            });
            yield return WaitTicks();

            Assert.That(_movement.IsForcedDisplacementActive, Is.False);
            Assert.That(_avatar.HasActiveExecution, Is.False);
            float stopped = Position.x;
            yield return WaitTicks();
            Assert.That(Position.x, Is.EqualTo(stopped).Within(0.05f), "The caster keeps no residual charge.");
            Assert.That(stopped, Is.LessThan(7f));
        }

        [UnityTest]
        public IEnumerator Stun_CancelsQueuedEnemyHit_AndCombatRecoversAfterExpiry()
        {
            yield return Begin(distance: 8f, speed: 8f);
            var enemy = SpawnEnemy(new Vector2(0.7f, 0f));
            var movement = enemy.GetComponent<EnemyMovementAIController>();
            var combat = enemy.GetComponent<EnemyCombatAIController>();
            var stun = enemy.GetComponent<EnemyStunNetworkEffect>();
            enemy.GetComponent<EnemyPathfindingNavigator>().enabled = false;
            SetField(movement, "_pathfindingNavigator", null);
            movement.enabled = true;
            combat.enabled = true;
            int attacks = 0;
            combat.AttackPerformed += _ => attacks++;
            yield return InSimulation(() =>
            {
                movement.ReceiveAggroAlert(_avatar.GetComponent<PlayerCharacter>().Id, _avatar.transform);
                combat.TrySetAttackEnabled(true);
            });
            // Authoritative anticipation (TASK-41 / TASK-316, EnemyCombatArchitecture): the creature winds up on the
            // simulation clock and only releases damage when the wind-up expires; animation events no longer drive it.
            yield return WaitUntil(() => combat.IsPreparingAttack);
            float health = _avatar.GetComponent<PlayerCharacter>().Health;
            Assert.That(attacks, Is.Zero, "The hit is still queued behind the wind-up.");
            yield return InSimulation(() => Assert.That(stun.TryApply(2.5f), Is.True));
            yield return WaitTicks();
            Assert.That((bool)combat.IsPreparingAttack, Is.False, "Stun discards the wind-up of the queued hit.");
            // Stay stunned for longer than the whole wind-up: the cancelled hit must never be released.
            yield return WaitSimulationSeconds(combat.AnticipationDurationSeconds * 2f);
            Assert.That(stun.IsActive, Is.True, "Fixture: the Stun must outlast the wind-up it cancelled.");
            Assert.That(attacks, Is.Zero);
            Assert.That(_avatar.GetComponent<PlayerCharacter>().Health, Is.EqualTo(health));
            Assert.That((bool)movement.IsAttacking, Is.False);
            Assert.That((bool)combat.IsPreparingAttack, Is.False);
            yield return WaitUntil(() => !stun.IsActive);
            yield return WaitUntil(() => attacks > 0, timeoutSeconds: 4f);
            Assert.That(attacks, Is.GreaterThan(0), "Expired Stun permits a fresh attack.");
        }

        // ---- Fixture ---------------------------------------------------------------------

        private int _endTick;
        private int _avatarDeadlineTick;

        private PvpTestRoster _roster;

        private IEnumerator Begin(float distance, float speed, float damage = Damage, bool pvp = false)
        {
            var runnerObject = new GameObject("ChargeTestRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<PlayerAbilityRuntimeSimulationDriver>();
            _input = runnerObject.AddComponent<ChargeInputDriver>();
            _runner.AddCallbacks(_input);
            _runner.ProvideInput = true;
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"ability-charge-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            _roster = pvp ? PvpTestRoster.Install(_runner) : null;

            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
            RaidParticipantId.TryCreate(1, out var participantId);
            if (_roster != null) participantId = _roster.ParticipantId(PvpTestRoster.Caster);
            var participant = _runner.Spawn(LoadPrefab(ParticipantPrefabGuid),
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    "ability-charge", participantId, attributes, ExperienceCurve.InitialLevel, 0, "ability-test",
                    preparedAbilities: new PreparedAbilityLoadout(new AbilityId("charge"), default)))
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
                    Assert.That(catalog.TryGet(new AbilityId("charge"), out var definition), Is.True);
                    var behaviour = instance.GetComponent<ChargeAbilityBehaviour>(); // The prefab composes it; the tuning is overridden per test.
                    SetField(behaviour, "_definition", definition, typeof(AbilityExecutionBehaviour));
                    SetField(behaviour, "_distance", distance);
                    SetField(behaviour, "_speed", speed);
                    SetField(behaviour, "_damage", damage);
                    SetField(behaviour, "_knockbackForce", KnockbackForce);
                    SetField(behaviour, "_targetLayerMask", (LayerMask)LayerMask.GetMask("Character"));
                    SetField(runtime, "_executionBehaviours", new AbilityExecutionBehaviour[] { behaviour });
                });
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            _avatar = avatar.GetComponent<PlayerAbilityRuntimeNetworkController>();
            _movement = avatar.GetComponent<PlayerMovementNetworkController>();
            yield return WaitUntil(() => _avatar.IsInitialized);
        }

        private Vector2 Position => _avatar.transform.position;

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

        // Lethal creature damage puts the player in Downed; the drain is frozen so it stays there.
        private IEnumerator DownPlayer(PlayerCharacter player)
        {
            var attacker = SpawnEnemy(new Vector2(40f, 0f));
            SetField(player.GetComponent<PlayerDownedStateNetworkController>(), "_downedDrainPerSecond", 0f);
            yield return InSimulation(() => player.GetComponent<DamageResolver>().Resolve(new DamageRequest(
                attacker.Id, player.Id, 100000f, DamageType.TrueDamage, Vector2.zero, player.transform.position, _runner.Tick)));
            yield return WaitTicks();
            Assert.That(player.IsDowned, Is.True, "Fixture: the rival must be Downed.");
        }

        private float StepLength(float speed) => speed * _runner.DeltaTime;

        private EnemyCharacter SpawnEnemy(Vector2 position)
        {
            var enemy = _runner.Spawn(LoadPrefab(GreenSlimePrefabGuid), position, Quaternion.identity);
            // Keep the creature still: only the charge may act on it.
            foreach (var behaviour in enemy.GetComponents<NetworkBehaviour>())
            {
                if (behaviour is EnemyFSM || behaviour is EnemyMovementAIController || behaviour is EnemyCombatAIController)
                    behaviour.enabled = false;
            }
            Physics2D.SyncTransforms();
            return enemy.GetComponent<EnemyCharacter>();
        }

        /// <summary>
        /// Spawns a still Specter in its incorporeal spawn state: it can receive damage, but physical damage is
        /// mitigated to zero (the resolver reports it applied with zero amount).
        /// </summary>
        private EnemyCharacter SpawnIncorporealSpecter(Vector2 position)
        {
            var enemy = _runner.Spawn(LoadPrefab(SpecterPrefabGuid), position, Quaternion.identity);
            // Keep the creature and its state still: only the charge may act on it.
            foreach (var behaviour in enemy.GetComponents<NetworkBehaviour>())
            {
                if (behaviour is EnemyFSM || behaviour is EnemyMovementAIController || behaviour is EnemyCombatAIController ||
                    behaviour is ProjectGrimhold.Gameplay.Enemies.Specter.SpecterAIController)
                    behaviour.enabled = false;
            }
            var specter = enemy.GetComponent<ProjectGrimhold.Gameplay.Enemies.Specter.SpecterAIController>();
            Assert.That(specter, Is.Not.Null);
            Assert.That(ProjectGrimhold.Gameplay.Enemies.Specter.SpecterRules.IsIncorporeal(specter.CurrentState), Is.True,
                $"Expected an incorporeal spawn state, got {specter.CurrentState}.");
            Physics2D.SyncTransforms();
            return enemy.GetComponent<EnemyCharacter>();
        }

        private void AddWall(Vector2 position)
        {
            var wall = new GameObject("ChargeTestWall") { layer = LayerMask.NameToLayer("WorldCollision") };
            wall.transform.position = position;
            wall.AddComponent<BoxCollider2D>().size = new Vector2(0.2f, 6f);
            _scenery.Add(wall);
            Physics2D.SyncTransforms();
        }

        private static Vector2 Knockback(Component enemy)
        {
            var movement = enemy.GetComponent<EnemyMovementAIController>();
            return (Vector2)typeof(EnemyMovementAIController)
                .GetProperty("KnockbackDirection", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(movement) * movement.ActiveKnockbackEffectivePower;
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
            _avatar.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var snapshot);
            if (snapshot.IsActive) _avatarDeadlineTick = (int)snapshot.PhaseDeadline.TargetTick;
        }

        /// <summary>Waits for the accepted sequence to finish and records the tick at which it did.</summary>
        private IEnumerator WaitForCompletion()
        {
            float deadline = Time.realtimeSinceStartup + 8f;
            while (_avatar.HasActiveExecution && Time.realtimeSinceStartup < deadline) yield return null;
            _endTick = _runner.Tick.Raw;
            Assert.That(_avatar.HasActiveExecution, Is.False, "The charge did not finish.");
        }

        private IEnumerator SetAim(Vector2 aim)
        {
            yield return InSimulation(() =>
            {
                SetNetworked(_movement, nameof(PlayerMovementNetworkController.AimDirection), aim);
                SetNetworked(_movement, nameof(PlayerMovementNetworkController.FacingDirection), aim);
            });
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

        private static void SetNetworked(object target, string name, object value) =>
            target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .SetValue(target, value);

        private sealed class ChargeInputDriver : NetworkRunnerCallbacksAdapter
        {
            public NetworkButtons Buttons;

            public override void OnInput(NetworkRunner runner, NetworkInput input) =>
                input.Set(new PlayerNetworkInput { Buttons = Buttons });
        }
    }
}
#endif
