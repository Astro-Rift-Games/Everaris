#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using Spawning;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Encounters
{
    /// <summary>
    /// TASK-376 T1 (S1, S3, S4, S5; D1 and D4) characterization on a real single-peer runner and the productive
    /// NetworkMatchController prefab, with the shipped DefaultDungeonPressureConfig. It pins the spawn-time loot gate per
    /// Dungeon Pressure phase and origin (the director's wiring into <c>NetworkSpawnManager.TrySpawnReinforcement</c>) and the
    /// Dungeon instability a defeat adds through the real <c>DamageResolver</c> and <c>DungeonPressureController</c>. D1 (Game
    /// Design, 2026-12-11) restricts no reward: these tests pin the current behavior so it cannot change unnoticed. The defeat
    /// rewards (kill and assist XP, Expedition Progress) are in <c>CollapseReinforcementRewardBaselinePlayModeTests</c>.
    ///
    /// An encounter (Bootstrap) enemy is spawned through the private <c>SpawnSelectedEnemy</c>, the single funnel the encounter
    /// bootstrap and the reactivation call with <c>Bootstrap</c> and <c>disableLoot: false</c> (NetworkSpawnManager lines 1228 and
    /// 4734), by reflection: a Reactivation harness would add rooms and a registry that this baseline does not exercise.
    /// Multi-peer composition parity and real Host Migration need a multi-process run and are not covered here.
    /// </summary>
    public sealed class CollapseReinforcementSpawnBaselinePlayModeTests
    {
        private const string MatchControllerPrefabPath = "Assets/Prefabs/NetworkMatchController.prefab";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string PressureConfigPath = "Assets/Scriptable Objects/DefaultDungeonPressureConfig.asset";
        private static readonly Vector3 ReinforcementArea = new Vector3(500f, 0f, 0f);

        private static readonly MethodInfo SpawnSelectedEnemyMethod =
            typeof(NetworkSpawnManager).GetMethod("SpawnSelectedEnemy", BindingFlags.Instance | BindingFlags.NonPublic);

        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private NetworkMatchController _match;
        private DungeonPressureController _pressure;
        private EnemyReinforcementDirector _director;
        private DungeonPressureConfig _pressureConfig;
        private EnemyFatalDamageSimulationDriver _damage;
        private int _nextPointIndex;
        private readonly List<EnemyCharacter> _wave = new List<EnemyCharacter>();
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
            _wave.Clear();
        }

        // ---- A1: spawn-time loot per phase and origin ---------------------------------------------------------

        [UnityTest]
        public IEnumerator DirectorReinforcement_InReinforcementsPhase_HasRolledLoot()
        {
            yield return Begin();

            yield return DirectorWave(DungeonPressurePhase.Reinforcements);

            Assert.That(_wave, Is.Not.Empty);
            foreach (EnemyCharacter enemy in _wave)
            {
                Assert.That(enemy.PopulationOrigin, Is.EqualTo(EnemyPopulationOrigin.Reinforcement));
                AssertLoot(enemy, populated: true, "Reinforcement spawned in E1");
            }
        }

        [UnityTest]
        public IEnumerator DirectorReinforcement_InCriticalPressure_HasRolledLoot_AndKeepsItWhenCollapseStarts()
        {
            yield return Begin();

            yield return DirectorWave(DungeonPressurePhase.CriticalPressure);

            Assert.That(_wave, Is.Not.Empty);
            int occupiedAtSpawn = _wave[0].GetComponent<NetworkLootContainer>().OccupiedSlotCount;
            foreach (EnemyCharacter enemy in _wave)
            {
                Assert.That(enemy.PopulationOrigin, Is.EqualTo(EnemyPopulationOrigin.Reinforcement));
                AssertLoot(enemy, populated: true, "Reinforcement spawned in E2");
            }

            // The gate is the phase at spawn only: an E2 reinforcement alive into E3 keeps its loot (baseline evidence).
            SetPressure(DungeonPressurePhase.Collapse);
            yield return WaitTicks(3);
            foreach (EnemyCharacter enemy in _wave)
            {
                AssertLoot(enemy, populated: true, "E2 Reinforcement after the Collapse started");
            }

            Assert.That(_wave[0].GetComponent<NetworkLootContainer>().OccupiedSlotCount, Is.EqualTo(occupiedAtSpawn));
        }

        [UnityTest]
        public IEnumerator DirectorReinforcement_InCollapse_HasTheEmptyLootOverride()
        {
            yield return Begin();

            yield return DirectorWave(DungeonPressurePhase.Collapse);

            Assert.That(_wave, Is.Not.Empty);
            foreach (EnemyCharacter enemy in _wave)
            {
                Assert.That(enemy.PopulationOrigin, Is.EqualTo(EnemyPopulationOrigin.Reinforcement));
                AssertLoot(enemy, populated: false, "Reinforcement spawned in E3");
            }
        }

        [UnityTest]
        public IEnumerator EncounterEnemy_SpawnedInAnyPhase_HasRolledLoot_AndIsNotCountedAsReinforcement()
        {
            yield return Begin();

            foreach (DungeonPressurePhase phase in new[]
                     { DungeonPressurePhase.Reinforcements, DungeonPressurePhase.CriticalPressure, DungeonPressurePhase.Collapse })
            {
                SetPressure(phase);
                EnemyCharacter enemy = SpawnEncounterEnemy();
                Assert.That(enemy.PopulationOrigin, Is.EqualTo(EnemyPopulationOrigin.Bootstrap), phase.ToString());
                AssertLoot(enemy, populated: true, $"encounter enemy spawned during {phase}");
            }

            Assert.That(_manager.PopulationTracker.GetActivePopulationByOrigin(EnemyPopulationOrigin.Reinforcement), Is.Zero);
            Assert.That(_manager.PopulationTracker.GetActivePopulationByOrigin(EnemyPopulationOrigin.Bootstrap), Is.EqualTo(3));
        }

        // ---- A3: instability through the real DamageResolver and DungeonPressureController (S4) --------------

        [UnityTest]
        public IEnumerator Instability_ReinforcementDefeatAddsItsOwnValue_EncounterDefeatAddsTheTierValue()
        {
            yield return Begin();
            int reinforcementPoints = _pressureConfig.ReinforcementEnemyPoints;

            foreach (DungeonPressurePhase phase in new[] { DungeonPressurePhase.Reinforcements, DungeonPressurePhase.CriticalPressure })
            {
                SetPressure(phase);
                EnemyCharacter reinforcement = SpawnReinforcement(disableLoot: false);
                EnemyCharacter encounter = SpawnEncounterEnemy();
                int encounterPoints = _pressureConfig.GetEnemyPoints(encounter.CreatureTier, EnemyPopulationOrigin.Bootstrap);
                Assert.That(encounterPoints, Is.Not.EqualTo(reinforcementPoints),
                    "Precondition: the two origins are told apart by their instability value.");
                Assert.That(reinforcementPoints, Is.GreaterThan(0));

                int before = _pressure.CurrentInstability;
                yield return Kill(reinforcement);
                Assert.That(_pressure.CurrentInstability - before, Is.EqualTo(reinforcementPoints),
                    $"Reinforcement defeat in {phase} adds the configured reinforcement value.");

                before = _pressure.CurrentInstability;
                yield return Kill(encounter);
                Assert.That(_pressure.CurrentInstability - before, Is.EqualTo(encounterPoints),
                    $"Encounter defeat in {phase} adds the tier value.");
            }
        }

        [UnityTest]
        public IEnumerator Instability_DefeatsDuringCollapse_AddNothing()
        {
            yield return Begin();
            SetPressure(DungeonPressurePhase.Collapse);
            EnemyCharacter reinforcement = SpawnReinforcement(disableLoot: true);
            EnemyCharacter encounter = SpawnEncounterEnemy();
            Assert.That(_pressureConfig.ReinforcementEnemyPoints, Is.GreaterThan(0), "Precondition: Collapse is what rejects it.");
            int before = _pressure.CurrentInstability;

            yield return Kill(reinforcement);
            yield return Kill(encounter);

            Assert.That(_pressure.CurrentInstability, Is.EqualTo(before), "The controller rejects all instability in Collapse.");
        }

        // ---- A4: a defeat adds instability once (S5, D4) -------------------------------------------------------

        [UnityTest]
        public IEnumerator Instability_FatalHitsOnAnAlreadyDefeatedReinforcement_AddNothing()
        {
            yield return Begin();
            SetPressure(DungeonPressurePhase.Reinforcements);
            EnemyCharacter reinforcement = SpawnReinforcement(disableLoot: false);
            int before = _pressure.CurrentInstability;

            yield return Kill(reinforcement);
            int afterDefeat = _pressure.CurrentInstability;
            Assert.That(afterDefeat - before, Is.EqualTo(_pressureConfig.ReinforcementEnemyPoints));

            yield return Hit(reinforcement);
            Assert.That(_damage.LastResult.IsApplied, Is.False, "A defeated enemy takes no further damage.");
            yield return Hit(reinforcement);
            Assert.That(_damage.LastResult.IsApplied, Is.False);

            Assert.That(_pressure.CurrentInstability, Is.EqualTo(afterDefeat));
        }

        // ---- Fixture ------------------------------------------------------------------------------------------

        private static void AssertLoot(EnemyCharacter enemy, bool populated, string label)
        {
            NetworkLootContainer container = enemy.GetComponent<NetworkLootContainer>();
            Assert.That(container, Is.Not.Null, label);
            Assert.That((bool)container.IsInitialized, Is.True, $"{label}: the container is initialized.");
            Assert.That((bool)container.IsAvailable, Is.False, $"{label}: the container opens only on death.");
            if (populated)
            {
                Assert.That(container.OccupiedSlotCount, Is.GreaterThan(0), $"{label}: loot rolled at spawn.");
            }
            else
            {
                Assert.That(container.OccupiedSlotCount, Is.Zero, $"{label}: empty loot override.");
            }
        }

        private IEnumerator Begin()
        {
            Assert.That(SpawnSelectedEnemyMethod, Is.Not.Null,
                "NetworkSpawnManager.SpawnSelectedEnemy is the funnel the encounter bootstrap and reactivation use; it was renamed or removed.");
            var runnerObject = Track(new GameObject("CollapseReinforcementSpawnBaselineRunner"));
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _runner.ProvideInput = false;
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _damage = runnerObject.AddComponent<EnemyFatalDamageSimulationDriver>();

            RaidCode.TryParse("123456", out var code);
            RaidTeamId.TryCreate(1, out var team);
            var profile = new ProfileId("collapse-reinforcement-baseline-1");
            var roster = new[] { new RaidLaunchParticipant(profile, team) };
            Assert.That(RaidLaunchContext.TryCreate(code, profile, roster, profile, 1, out var launch), Is.True);

            var slime = new NetworkPrefabRef(GreenSlimePrefabGuid);
            _manager = runnerObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(
                _runner, default, default, new[] { slime }, SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "collapse-reinforcement-baseline-" + Guid.NewGuid().ToString("N"),
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            // The frozen cohort's Luck must resolve for any enemy spawn: one admitted, spawned participant.
            RaidParticipantIdAssignment.TryResolve(launch.ParticipantProfileIds, profile, out var participantId);
            NetworkObject participant = _runner.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize(profile.Value, participantId,
                    ProgressionBalanceDefaults.InitialCharacterAttributeState, ExperienceCurve.InitialLevel, 0, "collapse-reinforcement-baseline"));
            PlayerRef player = PlayerRef.FromEncoded(1);
            _manager.Test_RegisterParticipant(player, participant);
            _manager.Test_AdmitProfile(profile, player);

            var prefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(MatchControllerPrefabPath);
            Assert.That(prefab, Is.Not.Null, MatchControllerPrefabPath);
            NetworkObject match = _runner.Spawn(prefab, Vector3.zero, Quaternion.identity);
            _match = match.GetComponent<NetworkMatchController>();
            _pressure = match.GetComponent<DungeonPressureController>();
            _director = match.GetComponent<EnemyReinforcementDirector>();
            Assert.That(_director, Is.Not.Null, $"{nameof(EnemyReinforcementDirector)} must be composed on {MatchControllerPrefabPath}.");
            _pressureConfig = AssetDatabase.LoadAssetAtPath<DungeonPressureConfig>(PressureConfigPath);
            Assert.That(_pressureConfig, Is.Not.Null, PressureConfigPath);

            Assert.That(_manager.ReinforcementRegistry.Initialize(Markers(3, "Reinforcement", ReinforcementArea), null, out var diagnostics), Is.True,
                string.Join("; ", diagnostics));

            _pressure.State = DungeonPressureState.Running;
            SetPressure(DungeonPressurePhase.Reinforcements);
            yield return WaitTicks(2);
        }

        /// <summary>
        /// Sets the phase with timers that keep the clock from moving it: the remaining time sits inside the window of the phase.
        /// </summary>
        private void SetPressure(DungeonPressurePhase phase)
        {
            float remainingSeconds = phase switch
            {
                DungeonPressurePhase.Reinforcements => (_pressureConfig.ReinforcementsThresholdSeconds + _pressureConfig.CriticalPressureThresholdSeconds) / 2f,
                DungeonPressurePhase.CriticalPressure => _pressureConfig.CriticalPressureThresholdSeconds / 2f,
                _ => 0f
            };
            _pressure.RemainingTicks = phase == DungeonPressurePhase.Collapse
                ? int.MaxValue / 2
                : Mathf.CeilToInt(remainingSeconds / _runner.DeltaTime);
            _pressure.CollapseRemainingTicks = int.MaxValue / 2;
            _pressure.PhaseElapsedTicks = 0;
            _pressure.CurrentInstability = 0;
            _pressure.Phase = phase;
        }

        /// <summary>One forced director attempt in <paramref name="phase"/>; <see cref="_wave"/> holds the enemies it spawned.</summary>
        private IEnumerator DirectorWave(DungeonPressurePhase phase)
        {
            SetPressure(phase);
            _match.Phase = NetworkMatchController.MatchPhase.InProgress;
            yield return WaitTicks(2);
            var before = new HashSet<EnemyCharacter>();
            foreach (EnemyCharacter existing in Object.FindObjectsByType<EnemyCharacter>(FindObjectsSortMode.None))
            {
                before.Add(existing);
            }

            int generated = _director.TotalSpawnsGenerated;
            _director.ForceAttempt();
            yield return WaitUntil(() => _director.TotalSpawnsGenerated > generated);
            yield return WaitTicks(2);

            _wave.Clear();
            foreach (EnemyCharacter enemy in Object.FindObjectsByType<EnemyCharacter>(FindObjectsSortMode.None))
            {
                if (!before.Contains(enemy))
                {
                    _wave.Add(enemy);
                }
            }

            Assert.That(_wave.Count, Is.EqualTo(_director.TotalSpawnsGenerated - generated), "Every spawned reinforcement is accounted for.");
        }

        private EnemyCharacter SpawnReinforcement(bool disableLoot)
        {
            Transform point = NextPoint();
            Assert.That(_manager.TryGetEnemyCandidates(out var candidates), Is.True);
            Assert.That(_manager.TrySpawnReinforcement(_runner, point, disableLoot, candidates[0], out int cost), Is.True);
            Assert.That(cost, Is.GreaterThan(0));
            return EnemyAt(point.position);
        }

        private EnemyCharacter SpawnEncounterEnemy()
        {
            Transform point = NextPoint();
            Assert.That(_manager.TryGetEnemyCandidates(out var candidates), Is.True);
            object[] arguments = { _runner, point, EnemyPopulationOrigin.Bootstrap, false, candidates[0], 0, 0u, 0 };
            Assert.That((bool)SpawnSelectedEnemyMethod.Invoke(_manager, arguments), Is.True, "The encounter spawn funnel rejected the enemy.");
            return EnemyAt(point.position);
        }

        private Transform NextPoint()
        {
            var point = Track(new GameObject($"BaselineSpawnPoint_{_nextPointIndex}")).transform;
            point.position = new Vector3(800f + 20f * _nextPointIndex++, 0f, 0f);
            return point;
        }

        private static EnemyCharacter EnemyAt(Vector3 position)
        {
            foreach (EnemyCharacter enemy in Object.FindObjectsByType<EnemyCharacter>(FindObjectsSortMode.None))
            {
                if (Vector3.Distance(enemy.transform.position, position) < 0.1f)
                {
                    return enemy;
                }
            }

            Assert.Fail($"No spawned enemy at {position}.");
            return null;
        }

        private IEnumerator Kill(EnemyCharacter enemy)
        {
            yield return Hit(enemy);
            Assert.That(_damage.LastResult.IsApplied && _damage.LastResult.IsFatal, Is.True, "The hit must be fatal.");
            Assert.That(enemy.IsAlive, Is.False);
        }

        /// <summary>One fatal-sized hit resolved through the enemy's own DamageResolver inside a simulation tick.</summary>
        private IEnumerator Hit(EnemyCharacter enemy)
        {
            int tick = _runner.Tick;
            _damage.Target = enemy;
            _damage.Resolver = enemy.GetComponent<DamageResolver>();
            _damage.DamageAmount = 1000f;
            _damage.IsRequested = true;
            while (_damage.IsRequested && _runner.Tick < tick + 30) yield return null;
            Assert.That(_damage.IsRequested, Is.False, "The damage request did not run in simulation.");
        }

        private NetworkObject Load(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private IEnumerator WaitTicks(int ticks)
        {
            int until = _runner.Tick.Raw + ticks;
            float deadline = Time.realtimeSinceStartup + 8f;
            while (_runner.Tick.Raw < until && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(_runner.Tick.Raw, Is.GreaterThanOrEqualTo(until));
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, float timeoutSeconds = 10f)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(predicate(), Is.True, "The expected state was not reached.");
        }

        private Transform[] Markers(int count, string prefix, Vector3 origin)
        {
            GameObject root = Track(new GameObject(prefix + "Root"));
            var markers = new Transform[count];
            for (int i = 0; i < count; i++)
            {
                var marker = new GameObject($"{prefix}_{i + 1}");
                marker.transform.SetParent(root.transform);
                marker.transform.position = origin + new Vector3(i * 3f, 0f, 0f);
                markers[i] = marker.transform;
            }

            return markers;
        }

        private GameObject Track(GameObject go)
        {
            _sceneObjects.Add(go);
            return go;
        }
    }
}
#endif
