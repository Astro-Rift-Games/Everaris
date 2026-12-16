#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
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
    /// TASK-375 on a real single-peer runner and the productive NetworkMatchController prefab: a Collapse reinforcement wave
    /// consumes the real threat cost of each planned enemy, and the population tracker discounts exactly what the plan expected.
    /// Multi-peer composition parity and real Host Migration need a multi-process run and are not covered here.
    /// </summary>
    public sealed class ReinforcementThreatCostPlayModeTests
    {
        private const string MatchControllerPrefabPath = "Assets/Prefabs/NetworkMatchController.prefab";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const string SpecterPrefabGuid = "35da693761f9d7244bac33c1559a3918";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string PressureConfigPath = "Assets/Scriptable Objects/DefaultDungeonPressureConfig.asset";
        private static readonly Vector3 ReinforcementArea = new Vector3(500f, 0f, 0f);

        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private NetworkMatchController _match;
        private DungeonPressureController _pressure;
        private EnemyReinforcementDirector _director;
        private DungeonPressureConfig _pressureConfig;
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
        public IEnumerator CollapseWave_WithCostTwoEnemies_TrackerDiscountsExactlyThePlannedThreat()
        {
            yield return Begin(injectedThreatCost: 2);
            ReinforcementPolicy policy = _pressureConfig.GetPolicy(DungeonPressurePhase.Collapse);
            Assert.That(policy.MaxSpawnsPerAttempt, Is.EqualTo(2), "Shipped Collapse policy.");

            _director.ForceAttempt();
            yield return WaitUntil(() => _director.TotalSpawnsGenerated == 2);
            yield return WaitTicks(2);

            int expectedThreat = 2 * 2;
            Assert.That(_director.LastPlan.Count, Is.EqualTo(2));
            Assert.That(_director.LastPlan.PlannedThreatCost, Is.EqualTo(expectedThreat), "The plan accounts for the real cost of each enemy.");
            Assert.That(ReinforcementThreat(), Is.EqualTo(expectedThreat), "The tracker discounts exactly the planned threat.");
            Assert.That(_manager.PopulationTracker.ActiveReinforcements, Is.EqualTo(2));
            Assert.That(
                _manager.PopulationTracker.GetAvailableCapacity(policy.PopulationBudget, EnemyPopulationOrigin.Reinforcement),
                Is.EqualTo(policy.PopulationBudget - expectedThreat));
            Assert.That(_director.LastRejection, Is.EqualTo(ReinforcementRejection.None));
            Assert.That(_director.EditorMinSpawnTimerTicks, Is.GreaterThan(0), "A spawned wave still starts the minimum interval between spawns.");
        }

        [UnityTest]
        public IEnumerator CollapseWave_WhenTheRemainingBudgetIsBelowTheEnemyCost_SpawnsNothing()
        {
            yield return Begin(injectedThreatCost: 2);
            ReinforcementPolicy policy = _pressureConfig.GetPolicy(DungeonPressurePhase.Collapse);
            const uint existingReinforcementId = 9_000_000u;
            _manager.PopulationTracker.Register(existingReinforcementId, EnemyPopulationOrigin.Reinforcement, policy.PopulationBudget - 1);

            _director.ForceAttempt();
            yield return WaitTicks(4);

            Assert.That(_director.TotalSpawnsGenerated, Is.EqualTo(0));
            Assert.That(_director.LastRejection, Is.EqualTo(ReinforcementRejection.NoAffordableCandidate));
            Assert.That(_director.LastPlan.Count, Is.EqualTo(0));
            Assert.That(ReinforcementThreat(), Is.EqualTo(policy.PopulationBudget - 1), "Nothing beyond the budget was discounted.");

            _manager.PopulationTracker.Unregister(existingReinforcementId);
        }

        // ---- Configured cost through the production resolution (no injected candidates) -------------------

        [UnityTest]
        public IEnumerator StartedRunner_ResolvesEachEnemyWithItsConfiguredThreatCost()
        {
            yield return Begin(injectedThreatCost: null);

            Assert.That(_manager.TryGetEnemyCandidates(out var candidates), Is.True);
            EnemySpawnCandidate<NetworkPrefabRef> slime = CandidateFor(candidates, GreenSlimePrefabGuid);
            EnemySpawnCandidate<NetworkPrefabRef> specter = CandidateFor(candidates, SpecterPrefabGuid);

            Assert.That(slime.HasDefinedThreatCost, Is.True);
            Assert.That(slime.ThreatCost, Is.EqualTo(EnemyThreatCost.GreenSlimeCost));
            Assert.That(specter.HasDefinedThreatCost, Is.True);
            Assert.That(specter.EnemyId, Is.EqualTo("specter"));
            Assert.That(specter.ThreatCost, Is.EqualTo(EnemyThreatCost.SpecterCost));
            Assert.That(specter.Weight, Is.EqualTo(15));
            Assert.That(specter.RequiredEnvironment, Is.EqualTo(DungeonEnvironmentResolver.Catacombs));
        }

        [UnityTest]
        public IEnumerator CollapseWave_WithConfiguredCosts_OnlyAffordableEnemiesSpawnAndTheTrackerMatchesThePlan()
        {
            yield return Begin(injectedThreatCost: null);
            ReinforcementPolicy policy = _pressureConfig.GetPolicy(DungeonPressurePhase.Collapse);
            const uint existingReinforcementId = 9_000_001u;
            int remainingForOneSlime = policy.PopulationBudget - EnemyThreatCost.GreenSlimeCost;
            _manager.PopulationTracker.Register(existingReinforcementId, EnemyPopulationOrigin.Reinforcement, remainingForOneSlime);

            _director.ForceAttempt();
            yield return WaitUntil(() => _director.TotalSpawnsGenerated == 1);
            yield return WaitTicks(2);

            Assert.That(_director.LastPlan.Count, Is.EqualTo(1), "Only one cost-4 Slime fits the remaining 4 points of budget.");
            Assert.That(_director.LastPlan.PlannedThreatCost, Is.EqualTo(EnemyThreatCost.GreenSlimeCost));
            Assert.That(ReinforcementThreat(), Is.EqualTo(policy.PopulationBudget), "The tracker discounts exactly the planned threat.");
            Assert.That(_manager.PopulationTracker.GetAvailableCapacity(policy.PopulationBudget, EnemyPopulationOrigin.Reinforcement), Is.EqualTo(0));

            _manager.PopulationTracker.Unregister(existingReinforcementId);
        }

        // ---- Fixture ------------------------------------------------------------------------------------

        private static EnemySpawnCandidate<NetworkPrefabRef> CandidateFor(IReadOnlyList<EnemySpawnCandidate<NetworkPrefabRef>> candidates, string prefabGuid)
        {
            var prefab = new NetworkPrefabRef(prefabGuid);
            foreach (var candidate in candidates)
            {
                if (candidate.Item.Equals(prefab)) return candidate;
            }

            Assert.Fail($"No candidate resolved for prefab {prefabGuid}.");
            return default;
        }

        /// <param name="injectedThreatCost">
        /// Null runs the production candidate resolution over the slime and the Specter; a value replaces the candidates
        /// with a single slime of that cost, as an authored EnemySpawnMetadata would.
        /// </param>
        private IEnumerator Begin(int? injectedThreatCost)
        {
            var runnerObject = Track(new GameObject("ReinforcementThreatCostTestRunner"));
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _runner.ProvideInput = false;
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);

            RaidCode.TryParse("123456", out var code);
            RaidTeamId.TryCreate(1, out var team);
            var profile = new ProfileId("reinforcement-cost-1");
            var roster = new[] { new RaidLaunchParticipant(profile, team) };
            Assert.That(RaidLaunchContext.TryCreate(code, profile, roster, profile, 1, out var launch), Is.True);

            var slime = new NetworkPrefabRef(GreenSlimePrefabGuid);
            NetworkPrefabRef[] enemyPrefabs = injectedThreatCost.HasValue
                ? new[] { slime }
                : new[] { slime, new NetworkPrefabRef(SpecterPrefabGuid) };
            _manager = runnerObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(
                _runner, default, default, enemyPrefabs, SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "reinforcement-cost-" + Guid.NewGuid().ToString("N"),
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            // The frozen cohort's Luck must resolve for any enemy spawn: one admitted, spawned participant.
            RaidParticipantIdAssignment.TryResolve(launch.ParticipantProfileIds, profile, out var participantId);
            NetworkObject participant = _runner.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize(profile.Value, participantId,
                    ProgressionBalanceDefaults.InitialCharacterAttributeState, ExperienceCurve.InitialLevel, 0, "reinforcement-cost-test"));
            PlayerRef player = PlayerRef.FromEncoded(1);
            _manager.Test_RegisterParticipant(player, participant);
            _manager.Test_AdmitProfile(profile, player);

            if (injectedThreatCost.HasValue)
            {
                // The enemy type's configured cost, as an authored EnemySpawnMetadata would provide it.
                _manager.SetEnemyCandidates(new[] { new EnemySpawnCandidate<NetworkPrefabRef>(slime, "slime", 10, injectedThreatCost.Value) });
            }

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

            // Large timers: the clock must neither advance the phase nor stop the Dungeon while a test runs.
            _pressure.RemainingTicks = int.MaxValue / 2;
            _pressure.CollapseRemainingTicks = int.MaxValue / 2;
            _pressure.Phase = DungeonPressurePhase.Collapse;
            _pressure.State = DungeonPressureState.Running;
            _match.Phase = NetworkMatchController.MatchPhase.InProgress;
            yield return WaitTicks(2);
        }

        private int ReinforcementThreat() => _manager.PopulationTracker.GetActiveThreatByOrigin(EnemyPopulationOrigin.Reinforcement);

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
