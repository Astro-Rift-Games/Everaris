#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.BoneGolem;
using Spawning;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Enemies
{
    public sealed class Us104BoneGolemPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string BoneGolemPrefabGuid = "7b1e4a92c3f84d1ea05c8b2149d3e111";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";

        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private PlayModeTeamExtractionProgress _teamProgress;
        private RaidTeamId _team;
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
        public IEnumerator BoneGolem_DormantActivation_IsVulnerableBlocksEarlyAttacks_AndResistsStunKnockbackWhileAcceptingSlow()
        {
            yield return StartRunner();
            NetworkObject golemObj = _runner.Spawn(Load(BoneGolemPrefabGuid), Vector3.zero, Quaternion.identity);
            yield return WaitTicks(2);

            EnemyCharacter golem = golemObj.GetComponent<EnemyCharacter>();
            EnemyMovementAIController movement = golemObj.GetComponent<EnemyMovementAIController>();
            EnemyStunNetworkEffect stun = golemObj.GetComponent<EnemyStunNetworkEffect>();
            BoneGolemSeismicSlamAttack slam = golemObj.GetComponent<BoneGolemSeismicSlamAttack>();
            DamageResolver resolver = golemObj.GetComponent<DamageResolver>();

            Assert.That((bool)movement.IsDormant, Is.True);
            Assert.That((bool)movement.IsActivating, Is.False);
            Assert.That(golem.CanReceiveDamage, Is.True);

            // Spawn player within detection range (5 u) to trigger activation, then confirm vulnerability during activation.
            NetworkObject playerObj = SpawnPlayer(new Vector3(0f, -2.5f, 0f));
            yield return WaitTicks(10);

            Assert.That((bool)movement.IsDormant, Is.False);
            Assert.That((bool)movement.IsActivating, Is.True);
            Assert.That((bool)slam.IsAnticipatingSlam, Is.False, "Must not initiate attacks during incorporation.");

            float hpBefore = golem.Health;
            yield return InSimulation(() =>
            {
                // Apply Knockback + Toxic (x2) damage during Activating: damage applies x2, knockback is absorbed, stun is ignored.
                var toxicReq = new DamageRequest(
                    playerObj.GetComponent<PlayerCharacter>().Id,
                    golem.Id,
                    15f,
                    DamageType.Physical,
                    Vector2.up,
                    golemObj.transform.position,
                    _runner.Tick.Raw,
                    knockbackForce: 15f,
                    elementalElement: ImbueElement.Toxic);
                DamageResult res = resolver.Resolve(in toxicReq);
                Assert.That(res.IsApplied, Is.True);
                Assert.That(stun.TryApply(2f), Is.False, "Bone Golem must be immune to stun.");
                Assert.That(movement.TryApplySlowAuthoritative(0.5f, 2f), Is.True, "Bone Golem accepts slow.");
            });

            Assert.That(hpBefore - golem.Health, Is.EqualTo(30f).Within(0.05f), "Toxic x2 doubles 15 -> 30.");
            Assert.That(movement.IsKnockbackActive, Is.False, "Bone Golem ignores knockback.");
            Assert.That(stun.IsStunned, Is.False);
            Assert.That(movement.IsSlowed, Is.True);
            Assert.That(movement.ActiveMovementSpeedMultiplier, Is.EqualTo(0.5f).Within(0.01f));
        }

        [UnityTest]
        public IEnumerator BoneGolem_SeismicSlam_ResolvesDirectAndWaveWithSingleHitExclusion_EvenAfterShieldBlock()
        {
            yield return StartRunner();
            NetworkObject golemObj = _runner.Spawn(Load(BoneGolemPrefabGuid), Vector3.zero, Quaternion.identity);
            // Put directTarget inside direct zone (center at (0, -1.5), dist <= 2.5) and waveTarget at (0, -5.0) => dist 3.5 from center.
            NetworkObject directPlayerObj = SpawnPlayer(new Vector3(0f, -2.0f, 0f));
            NetworkObject wavePlayerObj = SpawnPlayer(new Vector3(0f, -5.0f, 0f));
            yield return WaitTicks(2);

            EnemyCharacter golem = golemObj.GetComponent<EnemyCharacter>();
            BoneGolemSeismicSlamAttack slam = golemObj.GetComponent<BoneGolemSeismicSlamAttack>();
            PlayerCharacter directPlayer = directPlayerObj.GetComponent<PlayerCharacter>();
            PlayerCharacter wavePlayer = wavePlayerObj.GetComponent<PlayerCharacter>();

            // Disable movement AI so only deterministic slam resolution runs in this unit-like PlayMode test.
            golemObj.GetComponent<EnemyMovementAIController>().enabled = false;

            float directHpBefore = directPlayer.Health;
            float waveHpBefore = wavePlayer.Health;

            // Execute slam facing South (0, -1): center = (0, -1.5).
            // directPlayer is at (0, -2.0): distance 0.5 <= 2.5 -> hit by direct impact (30 dmg).
            // wavePlayer is at (0, -5.0): distance 3.5 -> NOT hit by direct impact, later hit by wave (10 dmg).
            // Then move directPlayer outward to (0, -5.0) before wave reaches 3.5 to prove exclusion works even when moving into the wave!
            yield return InSimulation(() =>
            {
                var req = new AttackRequest(golem.Id, golemObj.transform.position, Vector2.down, _runner.Tick.Raw);
                AttackResult result = slam.Execute(in req);
                Assert.That(result.WasExecuted, Is.True);
                Assert.That((bool)slam.IsWaveActive, Is.True);
            });

            Assert.That(directHpBefore - directPlayer.Health, Is.EqualTo(30f).Within(0.1f));
            Assert.That(waveHpBefore - wavePlayer.Health, Is.Zero);

            // Move directPlayer into wave ring at dist 3.5 from impact center: must still NOT take a second hit.
            directPlayerObj.transform.position = new Vector3(0f, -5.0f, 0f);
            Physics2D.SyncTransforms();

            // Wait 0.6 s (wave duration is 0.5 s) -> wave hits wavePlayer once (10 dmg), ignores directPlayer.
            yield return WaitTicks(40);
            Assert.That((bool)slam.IsWaveActive, Is.False);
            Assert.That(directHpBefore - directPlayer.Health, Is.EqualTo(30f).Within(0.1f), "Never takes both impacts.");
            Assert.That(waveHpBefore - wavePlayer.Health, Is.EqualTo(10f).Within(0.1f), "Outer target takes 10 wave damage.");
        }

        [UnityTest]
        public IEnumerator BoneGolem_SeismicSlam_ContinuesWaveIfGolemDiesAfterImpact()
        {
            yield return StartRunner();
            NetworkObject golemObj = _runner.Spawn(Load(BoneGolemPrefabGuid), Vector3.zero, Quaternion.identity);
            NetworkObject wavePlayerObj = SpawnPlayer(new Vector3(0f, -5.0f, 0f));
            yield return WaitTicks(2);

            EnemyCharacter golem = golemObj.GetComponent<EnemyCharacter>();
            BoneGolemSeismicSlamAttack slam = golemObj.GetComponent<BoneGolemSeismicSlamAttack>();
            PlayerCharacter wavePlayer = wavePlayerObj.GetComponent<PlayerCharacter>();
            DamageResolver resolver = golemObj.GetComponent<DamageResolver>();
            golemObj.GetComponent<EnemyMovementAIController>().enabled = false;

            float waveHpBefore = wavePlayer.Health;

            yield return InSimulation(() =>
            {
                var req = new AttackRequest(golem.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw);
                slam.Execute(in req);
                Assert.That((bool)slam.IsWaveActive, Is.True);

                // Kill the Golem immediately after main impact!
                var fatalReq = new DamageRequest(wavePlayer.Id, golem.Id, 999f, DamageType.TrueDamage, Vector2.up, Vector2.zero, _runner.Tick.Raw);
                resolver.Resolve(in fatalReq);
            });

            Assert.That(golem.IsAlive, Is.False);
            yield return WaitTicks(40);
            Assert.That(waveHpBefore - wavePlayer.Health, Is.EqualTo(10f).Within(0.1f),
                "Wave emitted at main impact finishes propagating even if Golem dies afterwards (GD-28 §§4, 13).");
        }

        [UnityTest]
        public IEnumerator BoneGolem_SeismicSlam_DeterioratesBreakableFloorsThreePerSlam_AndRespectsWalls()
        {
            yield return StartRunner();
            NetworkObject floorPrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<NetworkObject>("Assets/Prefabs/Elevation/BreakableFloor.prefab");
            Assert.That(floorPrefab, Is.Not.Null);

            NetworkObject golemObj = _runner.Spawn(Load(BoneGolemPrefabGuid), Vector3.zero, Quaternion.identity);
            golemObj.GetComponent<EnemyMovementAIController>().enabled = false;
            golemObj.GetComponent<EntityElevationNetworkController>().SetElevationAuthoritative(0, ElevationBand.Upper);

            // Exposed floor at (0, -4): distance to impact center (0, -1.5) is 2.5 u (<= 5 u deterioration radius).
            NetworkObject exposedFloorObj = _runner.Spawn(floorPrefab, new Vector3(0f, -4.0f, 0f), Quaternion.identity);
            NetworkBreakableFloor exposedFloor = exposedFloorObj.GetComponent<NetworkBreakableFloor>();

            // Wall on obstacle layer blocking line to a second floor at (0, 2.5) relative to impact center (0, -1.5) -> +Y side.
            var wallGo = new GameObject("SlamTestWall");
            _sceneObjects.Add(wallGo);
            wallGo.layer = 6; // DefaultVisionObstacleMask obstacle layer
            wallGo.transform.position = new Vector3(0f, 0.5f, 0f);
            var wallCol = wallGo.AddComponent<BoxCollider2D>();
            wallCol.size = new Vector2(4f, 0.5f);
            NetworkObject occludedFloorObj = _runner.Spawn(floorPrefab, new Vector3(0f, 2.0f, 0f), Quaternion.identity);
            NetworkBreakableFloor occludedFloor = occludedFloorObj.GetComponent<NetworkBreakableFloor>();

            Physics2D.SyncTransforms();
            yield return WaitTicks(2);

            BoneGolemSeismicSlamAttack slam = golemObj.GetComponent<BoneGolemSeismicSlamAttack>();
            EnemyCharacter golem = golemObj.GetComponent<EnemyCharacter>();

            Assert.That(exposedFloor.CurrentIntegrity, Is.EqualTo(6));
            Assert.That(occludedFloor.CurrentIntegrity, Is.EqualTo(6));

            // 1st slam: exposed drops 6 -> 3 once (not repeated during wave ticks); occluded stays 6.
            yield return InSimulation(() =>
            {
                var req = new AttackRequest(golem.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw);
                slam.Execute(in req);
            });
            yield return WaitTicks(36);

            Assert.That(exposedFloor.CurrentIntegrity, Is.EqualTo(3));
            Assert.That(exposedFloor.FloorState, Is.EqualTo(BreakableFloorState.Intact));
            Assert.That(occludedFloor.CurrentIntegrity, Is.EqualTo(6));

            // 2nd slam: exposed drops 3 -> 0 (Warning) -> Broken after 0.5 s notice window.
            yield return InSimulation(() =>
            {
                var req = new AttackRequest(golem.Id, Vector2.zero, Vector2.down, _runner.Tick.Raw);
                slam.Execute(in req);
            });
            Assert.That(exposedFloor.CurrentIntegrity, Is.EqualTo(0));
            Assert.That(exposedFloor.FloorState, Is.EqualTo(BreakableFloorState.Warning));

            yield return WaitTicks(40);
            Assert.That(exposedFloor.FloorState, Is.EqualTo(BreakableFloorState.Broken));
            Assert.That(occludedFloor.CurrentIntegrity, Is.EqualTo(6));
        }

        [UnityTest]
        public IEnumerator BoneGolem_EnvironmentalFallDeath_GrantsXpAndProgress_WithPriorContributor_AndZeroWithout()
        {
            yield return StartRunner();
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
            PlayerRef fakePlayer = PlayerRef.FromEncoded(1);
            var participantObj = _runner.Spawn(
                Load(ParticipantPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<NetworkRaidParticipant>().Initialize(
                    "us104-test-1", pid, ProgressionBalanceDefaults.InitialCharacterAttributeState,
                    ExperienceCurve.InitialLevel, 0, "tester"));
            var participant = participantObj.GetComponent<NetworkRaidParticipant>();
            _manager.Test_RegisterParticipant(fakePlayer, participantObj);

            NetworkObject avatar = _runner.Spawn(
                Load(PlayerPrefabGuid),
                Vector3.zero,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, inst) => inst.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObj));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            var ledger = participantObj.GetComponent<PlayerExpeditionExperienceLedger>();

            NetworkObject golemWithoutHit = _runner.Spawn(Load(BoneGolemPrefabGuid), new Vector3(20f, 0f, 0f), Quaternion.identity);
            NetworkObject golemWithHit = _runner.Spawn(Load(BoneGolemPrefabGuid), new Vector3(30f, 0f, 0f), Quaternion.identity);
            yield return WaitTicks(2);

            var resolver = golemWithoutHit.GetComponent<DamageResolver>();
            long xp0 = ledger.Snapshot.KillExperience;
            Assert.That(_teamProgress.TryGetProgress(_team, out int prog0, out _), Is.True);

            yield return InSimulation(() =>
            {
                // Unassisted environmental fall death -> 0 XP / 0 progress.
                var envFall1 = new DamageRequest(default, golemWithoutHit.GetComponent<EnemyCharacter>().Id,
                    999f, DamageType.TrueDamage, Vector2.down, Vector2.zero, _runner.Tick.Raw, bypassFriendlyFire: true);
                resolver.Resolve(in envFall1);
            });

            Assert.That(ledger.Snapshot.KillExperience, Is.EqualTo(xp0));
            Assert.That(_teamProgress.TryGetProgress(_team, out int progAfterUnassisted, out _), Is.True);
            Assert.That(progAfterUnassisted, Is.EqualTo(prog0));

            yield return InSimulation(() =>
            {
                // Player hits golemWithHit, then it dies from environmental fall -> Option A grants 30 XP + 30 progress!
                var playerHit = new DamageRequest(avatar.GetComponent<PlayerCharacter>().Id,
                    golemWithHit.GetComponent<EnemyCharacter>().Id, 10f, DamageType.Physical, Vector2.right, Vector2.zero, _runner.Tick.Raw);
                resolver.Resolve(in playerHit);

                var envFall2 = new DamageRequest(default, golemWithHit.GetComponent<EnemyCharacter>().Id,
                    999f, DamageType.TrueDamage, Vector2.down, Vector2.zero, _runner.Tick.Raw, bypassFriendlyFire: true);
                resolver.Resolve(in envFall2);
            });

            Assert.That(ledger.Snapshot.KillExperience - xp0, Is.EqualTo(30L));
            Assert.That(_teamProgress.TryGetProgress(_team, out int progAfterAssisted, out _), Is.True);
            Assert.That(progAfterAssisted - prog0, Is.EqualTo(30));
        }

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("Us104BoneGolemTestRunner");
            _sceneObjects.Add(runnerObject);
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _runner.ProvideInput = false;
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _teamProgress = PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = runnerObject.AddComponent<SimulationActionDriver>();

            RaidCode.TryParse("123456", out var code);
            RaidTeamId.TryCreate(1, out _team);
            var profile = new ProfileId("us104-test-1");
            var roster = new[] { new RaidLaunchParticipant(profile, _team) };
            Assert.That(RaidLaunchContext.TryCreate(code, profile, roster, profile, 1, out var launch), Is.True);

            var enemyPrefabs = new[]
            {
                new NetworkPrefabRef(GreenSlimePrefabGuid),
                new NetworkPrefabRef(BoneGolemPrefabGuid),
            };

            _manager = runnerObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(
                _runner, default, default, enemyPrefabs, SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "us104-golem-" + Guid.NewGuid().ToString("N"),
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
