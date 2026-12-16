#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using Spawning;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Enemies
{
    public sealed class Us105EnemyParityPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string RedSlimePrefabGuid = "e67f9247cfa1c6948b390f8306c1a8af";
        private const string SkeletonRangedPrefabGuid = "6f7ab2fe6d6193a4ea17a843ff58f94b";
        private const string SpecterPrefabGuid = "35da693761f9d7244bac33c1559a3918";

        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private SimulationActionDriver _driver;
        private readonly List<GameObject> _sceneObjects = new List<GameObject>();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) Object.DestroyImmediate(_runner.gameObject);
            foreach (GameObject go in _sceneObjects)
            {
                if (go != null) Object.DestroyImmediate(go);
            }
            _sceneObjects.Clear();
        }

        [UnityTest]
        public IEnumerator GreenSlime_ContactDamage_DealsTwentyPercentWithOneSecondCooldown_AndZeroKnockback()
        {
            yield return StartRunner();
            NetworkObject player = SpawnPlayer(Vector3.zero);
            yield return WaitTicks(1);

            PlayerCharacter pc = player.GetComponent<PlayerCharacter>();
            float initialHealth = pc.Health;
            Vector3 initialPos = player.transform.position;

            // Spawning Green Slime overlapping the player triggers real FixedUpdateNetwork contact damage automatically.
            NetworkObject slime = _runner.Spawn(Load(GreenSlimePrefabGuid), Vector3.zero, Quaternion.identity);
            slime.GetComponent<EnemyMovementAIController>().enabled = false;
            Physics2D.SyncTransforms();
            yield return WaitTicks(2);

            float afterFirstHit = pc.Health;
            Assert.That(initialHealth - afterFirstHit, Is.EqualTo(2.0f).Within(0.05f), "20% of 10 = 2.0 contact damage.");
            Assert.That(Vector3.Distance(player.transform.position, initialPos), Is.LessThan(0.01f), "Zero knockback.");

            // Additional ticks inside the 1s cooldown must not apply another contact hit.
            yield return WaitTicks(10);
            Assert.That(pc.Health, Is.EqualTo(afterFirstHit).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator DamageResolver_BlocksPvEEnemyDamagingAnotherPvEEnemy()
        {
            yield return StartRunner();
            NetworkObject attacker = _runner.Spawn(Load(GreenSlimePrefabGuid), new Vector3(10f, 0f, 0f), Quaternion.identity);
            NetworkObject victim = _runner.Spawn(Load(RedSlimePrefabGuid), new Vector3(11f, 0f, 0f), Quaternion.identity);
            yield return WaitTicks(2);

            EnemyCharacter attackerChar = attacker.GetComponent<EnemyCharacter>();
            EnemyCharacter victimChar = victim.GetComponent<EnemyCharacter>();
            float hpBefore = victimChar.Health;

            var resolver = attacker.GetComponent<DamageResolver>();
            var request = new DamageRequest(
                attackerChar.Id,
                victimChar.Id,
                25f,
                DamageType.Physical,
                Vector2.right,
                victim.transform.position,
                _runner.Tick.Raw);
            DamageResult result = resolver.Resolve(in request);

            Assert.That(result.IsApplied, Is.False);
            Assert.That(result.FailureReason, Is.EqualTo(DamageFailureReason.FriendlyFireBlocked));
            Assert.That(victimChar.Health, Is.EqualTo(hpBefore).Within(0.001f));
        }

        [UnityTest]
        public IEnumerator Specter_StunDuringChannel_StartsAttackCooldown()
        {
            yield return StartRunner();
            NetworkObject specterObj = _runner.Spawn(Load(SpecterPrefabGuid), new Vector3(20f, 0f, 0f), Quaternion.identity);
            yield return WaitTicks(2);

            var specter = specterObj.GetComponent<SpecterAIController>();
            var stun = specterObj.GetComponent<EnemyStunNetworkEffect>();
            specter.TransitionTo(SpecterStateType.Canalizacion);
            Assert.That(specter.CurrentState, Is.EqualTo(SpecterStateType.Canalizacion));

            Assert.That(stun.TryApply(1f), Is.False, "Outside simulation, Stun ignores non-simulation calls.");
            yield return InSimulation(() => Assert.That(stun.TryApply(1f), Is.True));
            yield return WaitTicks(2);

            Assert.That(specter.CurrentState, Is.EqualTo(SpecterStateType.Persecucion));
            Assert.That(specter.AttackCooldownTimer.ExpiredOrNotRunning(_runner), Is.False);
        }

        [UnityTest]
        public IEnumerator RedSlime_Reinforcement_GrantsQuarterRoundedKillXp_VsBootstrap()
        {
            yield return StartRunner();
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
            var participantObj = _runner.Spawn(
                Load(ParticipantPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<NetworkRaidParticipant>().Initialize(
                    "us105-red-xp", pid, ProgressionBalanceDefaults.InitialCharacterAttributeState,
                    ExperienceCurve.InitialLevel, 0, "tester"));
            var ledger = participantObj.GetComponent<PlayerExpeditionExperienceLedger>();

            NetworkObject bootstrapRed = _runner.Spawn(
                Load(RedSlimePrefabGuid),
                new Vector3(30f, 0f, 0f),
                Quaternion.identity,
                onBeforeSpawned: (_, inst) => inst.GetComponent<EnemyCharacter>().PopulationOrigin = EnemyPopulationOrigin.Bootstrap);

            NetworkObject reinforcementRed = _runner.Spawn(
                Load(RedSlimePrefabGuid),
                new Vector3(32f, 0f, 0f),
                Quaternion.identity,
                onBeforeSpawned: (_, inst) => inst.GetComponent<EnemyCharacter>().PopulationOrigin = EnemyPopulationOrigin.Reinforcement);

            yield return WaitTicks(2);

            Assert.That(bootstrapRed.GetComponent<KillExperienceSource>().KillExperience, Is.EqualTo(13L));
            Assert.That(reinforcementRed.GetComponent<KillExperienceSource>().KillExperience, Is.EqualTo(3L));

            long before = ledger.Snapshot.KillExperience;
            Assert.That(reinforcementRed.GetComponent<KillExperienceSource>().TryGrantTo(ledger), Is.True);
            Assert.That(ledger.Snapshot.KillExperience - before, Is.EqualTo(3L));
        }

        [UnityTest]
        public IEnumerator SkeletonRanged_BoneProjectile_LocksSameElevationSlope_AndPassesThroughAllyEnemy()
        {
            yield return StartRunner();
            NetworkObject skeleton = _runner.Spawn(Load(SkeletonRangedPrefabGuid), new Vector3(40f, 0f, 0f), Quaternion.identity);
            NetworkObject blockerSlime = _runner.Spawn(Load(GreenSlimePrefabGuid), new Vector3(42f, 0f, 0f), Quaternion.identity);
            yield return WaitTicks(2);

            float slimeHealthBefore = blockerSlime.GetComponent<EnemyCharacter>().Health;
            RangedAttack ranged = skeleton.GetComponent<RangedAttack>();
            EnemyCharacter skeletonChar = skeleton.GetComponent<EnemyCharacter>();

            var req = new AttackRequest(skeletonChar.Id, skeleton.transform.position, Vector2.right, _runner.Tick.Raw);
            AttackResult attackResult = ranged.Execute(in req);
            Assert.That(attackResult.WasExecuted, Is.True);

            yield return WaitTicks(2);
            NetworkProjectile projectile = Object.FindFirstObjectByType<NetworkProjectile>();
            Assert.That(projectile, Is.Not.Null);
            Assert.That(projectile.VerticalSlopePerUnit, Is.EqualTo(0f).Within(0.0001f));

            // Let projectile pass across blockerSlime (~0.4s at 8 u/s) and verify blockerSlime took zero damage.
            yield return WaitTicks(30);
            Assert.That(blockerSlime.GetComponent<EnemyCharacter>().Health, Is.EqualTo(slimeHealthBefore).Within(0.001f));
        }

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("Us105ParityTestRunner");
            _sceneObjects.Add(runnerObject);
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _runner.ProvideInput = false;
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = runnerObject.AddComponent<SimulationActionDriver>();

            RaidCode.TryParse("123456", out var code);
            RaidTeamId.TryCreate(1, out var team);
            var profile = new ProfileId("us105-test-1");
            var roster = new[] { new RaidLaunchParticipant(profile, team) };
            Assert.That(RaidLaunchContext.TryCreate(code, profile, roster, profile, 1, out var launch), Is.True);

            var enemyPrefabs = new[]
            {
                new NetworkPrefabRef(GreenSlimePrefabGuid),
                new NetworkPrefabRef(RedSlimePrefabGuid),
                new NetworkPrefabRef(SkeletonRangedPrefabGuid),
                new NetworkPrefabRef(SpecterPrefabGuid),
            };

            _manager = runnerObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(
                _runner, default, default, enemyPrefabs, SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "us105-parity-" + Guid.NewGuid().ToString("N"),
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private NetworkObject SpawnPlayer(Vector3 pos) =>
            _runner.Spawn(Load(PlayerPrefabGuid), pos, Quaternion.identity);

        private NetworkObject Load(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private IEnumerator InSimulation(Action operation)
        {
            int previous = _driver.CompletionSequence;
            _driver.Pending = operation;
            float deadline = Time.realtimeSinceStartup + 8f;
            while (_driver.CompletionSequence == previous && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(_driver.CompletionSequence, Is.Not.EqualTo(previous));
        }

        private sealed class SimulationActionDriver : SimulationBehaviour
        {
            public Action Pending;
            public int CompletionSequence;

            public override void FixedUpdateNetwork()
            {
                if (!Runner.IsForward || Pending == null) return;
                Action op = Pending;
                Pending = null;
                op();
                CompletionSequence++;
            }
        }

        private IEnumerator WaitTicks(int ticks)
        {
            int until = _runner.Tick.Raw + ticks;
            float deadline = Time.realtimeSinceStartup + 8f;
            while (_runner.Tick.Raw < until && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(_runner.Tick.Raw, Is.GreaterThanOrEqualTo(until));
        }
    }
}
#endif
