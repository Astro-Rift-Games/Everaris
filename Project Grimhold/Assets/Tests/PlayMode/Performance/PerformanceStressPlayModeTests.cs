#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using Fusion.Photon.Realtime;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using Spawning;
using Unity.Profiling;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using LogType = UnityEngine.LogType;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Performance
{
    /// <summary>
    /// TASK-409: reproducible stress benchmark on the shipped Catacombs scenes with one local runner (<c>GameMode.Single</c>).
    /// It owns frame time, tick time, GC, draw calls and object churn; traffic belongs to the Host + Client fixture.
    /// The load is a fixed roster and a script indexed by simulation tick, not the random Raid bootstrap. The player is healed and
    /// its hits are negligible, so the population stays constant for the whole window. Explicit: select it by name to run it.
    /// </summary>
    [Explicit("Benchmark: run on demand, with the Game view visible.")]
    [Category("Performance")]
    public sealed class PerformanceStressPlayModeTests
    {
        private const string CatacombsPath = "Assets/Scenes/CatacombsMap.unity";
        private const string ElevationPath = "Assets/Scenes/CatacombsElevationTest.unity";
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string PickupGuid = "5d26f13a358d7894b9419465e4ba1869";
        private const string BombPath = "Assets/Prefabs/Consumables/ExplosiveBomb.prefab";
        private const string MatchControllerPath = "Assets/Prefabs/NetworkMatchController.prefab";
        private const int EnemyCount = 15;
        private const int WarmUpTicks = 180;
        private const int WindowTicks = 900;
        private const int SettleTicks = 30;
        private const int Repetitions = 3;
        private const int RepathBurstInterval = 60;
        private const int RepathObservedTicks = 10;
        /// <summary>Shots and a pickup without repaths: every path is renewed at phase 0 and then 32 ticks (0.5 s) later.</summary>
        private const int ControlPhase = 15;
        /// <summary>The cota of the player completes one cycle per window. Off the burst and control phases.</summary>
        private const int CotaChangeInterval = WindowTicks / 3;
        private const int CotaChangePhase = 45;
        private const float WalkRadius = 2f;
        private const float WalkSpeed = 3f;
        private const float NegligibleDamage = 0.01f;

        /// <summary>The seven MVP profiles of Doc 10 section 9.1; the post-MVP Bat and Goblin are left out.</summary>
        private static readonly string[] EnemyPaths =
        {
            "Assets/Prefabs/Enemies/Slimes/GreenSlime.prefab",
            "Assets/Prefabs/Enemies/Slimes/RedSlime.prefab",
            "Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab",
            "Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab",
            "Assets/Prefabs/Enemies/BoneGolem.prefab",
            "Assets/Prefabs/Enemies/SkeletonWarriorDefensive.prefab",
            "Assets/Prefabs/Enemies/SkeletonWarriorOffensive.prefab"
        };

        private readonly List<EnemyCharacter> _enemies = new();
        private readonly List<EnemyPathfindingNavigator> _navigators = new();
        private readonly Queue<(int Tick, NetworkObject Pickup)> _pickups = new();
        private readonly List<(int CatalogIndex, RangedAttackConfig Attack)> _rangedWeapons = new();
        private readonly HashSet<string> _errors = new();
        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private PerformanceTickProbe _probe;
        private PlayerCharacter _player;
        private FusionProjectileSpawner _projectiles;
        private CollapseHazardDirector _hazards;
        private DungeonPressureController _pressure;
        private PathfindingGrid _grid;
        private LootId _pickupLoot;
        private PerformanceWindowRecorder _recorder;
        private Vector2 _walkCenter;
        private ElevationBand _playerBand = ElevationBand.Base;
        private string _lastHit = "none";
        private int _projectilesSpawned;
        private int _pickupsSpawned;
        private int _previousVSync;
        private int _previousFrameRate;
        private UnityEngine.Random.State _previousRandom;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _previousVSync = QualitySettings.vSyncCount;
            _previousFrameRate = Application.targetFrameRate;
            _previousRandom = UnityEngine.Random.state;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            UnityEngine.Random.InitState(409);
            Application.logMessageReceived += CaptureError;
            yield break;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived -= CaptureError;
            QualitySettings.vSyncCount = _previousVSync;
            Application.targetFrameRate = _previousFrameRate;
            UnityEngine.Random.state = _previousRandom;
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) Object.Destroy(_runner.gameObject);
            Scene benchmark = SceneManager.GetActiveScene();
            SceneManager.SetActiveScene(SceneManager.CreateScene($"PerformanceRestored{Guid.NewGuid():N}"));
            if (benchmark.path == CatacombsPath || benchmark.path == ElevationPath) yield return SceneManager.UnloadSceneAsync(benchmark);
            _enemies.Clear();
            _navigators.Clear();
            _pickups.Clear();
            _rangedWeapons.Clear();
        }

        [UnityTest, Timeout(180000)]
        public IEnumerator DenseCombat_Catacombs()
        {
            yield return Begin(CatacombsPath, usesBands: false);
            yield return Measure("dense-combat", tick =>
            {
                CommonLoad(tick);
                if (tick % 120 == 0) _hazards.ForceTriggerGlobalWave();
            }, repathBursts: false);
        }

        [UnityTest, Timeout(180000)]
        public IEnumerator MultilayerPursuit_ElevationMap()
        {
            yield return Begin(ElevationPath, usesBands: true);
            Assert.That(_grid.IsMultiBand, Is.True, "The multilayer scenario needs a multi-cota grid.");
            yield return Measure("multilayer-pursuit", tick =>
            {
                if (tick % CotaChangeInterval == CotaChangePhase)
                {
                    _playerBand = (ElevationBand)(tick / CotaChangeInterval % 3 - 1);
                    _player.GetComponent<EntityElevationNetworkController>().SetElevationAuthoritative(0, _playerBand);
                }

                CommonLoad(tick);
                if (tick % RepathBurstInterval != 0) return;
                foreach (EnemyPathfindingNavigator navigator in _navigators) navigator.InvalidatePath();
            }, repathBursts: true);
        }

        /// <summary>
        /// FIX-108 residual sites, measured alone: one bomb detonation and one arcane detector pulse among the fixed roster.
        /// Both entry points are private and normally wait for a fuse or a consumed item, so they are called directly.
        /// </summary>
        [UnityTest, Timeout(180000)]
        public IEnumerator IsolatedAllocations_BombAndDetector()
        {
            const int calls = 30;
            yield return Begin(CatacombsPath, usesBands: false);
            using var recorder = new PerformanceWindowRecorder(includeFrameCounters: false);
            using var allocated = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            MethodInfo detonate = typeof(NetworkExplosiveBomb).GetMethod("Detonate", flags);
            MethodInfo detect = typeof(PlayerConsumableNetworkController).GetMethod("ExecuteArcaneDetector", flags);
            Assert.That(detonate, Is.Not.Null, "NetworkExplosiveBomb.Detonate");
            Assert.That(detect, Is.Not.Null, "PlayerConsumableNetworkController.ExecuteArcaneDetector");
            var pulse = (Action<float>)detect.CreateDelegate(typeof(Action<float>), _player.GetComponent<PlayerConsumableNetworkController>());
            var bombPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(BombPath);

            _probe.StartLoad(tick =>
            {
                // The first call of each site pays for its own compilation and is not a sample.
                if (tick % 5 != 0 || tick / 5 > calls) return;
                Vector2 position = _player.transform.position;
                NetworkObject bomb = _runner.Spawn(bombPrefab, position, onBeforeSpawned: (_, instance) =>
                {
                    var explosive = instance.GetComponent<NetworkExplosiveBomb>();
                    explosive.Configure(NegligibleDamage, 8f, 60f);
                    explosive.InitializeNetworkState(_player.Id, position, position, _player.GetComponent<IDamageResolver>());
                });
                var explode = (Action)detonate.CreateDelegate(typeof(Action), bomb.GetComponent<NetworkExplosiveBomb>());
                long before = allocated.CurrentValue;
                explode();
                long afterBomb = allocated.CurrentValue;
                pulse(0f);
                long afterPulse = allocated.CurrentValue;
                _runner.Despawn(bomb);
                if (tick == 0) return;
                recorder.Add("bomb_detonation_alloc_bytes", "B", afterBomb - before);
                recorder.Add("arcane_detector_alloc_bytes", "B", afterPulse - afterBomb);
            });
            yield return AdvanceTo((calls + 1) * 5 + 1, null);
            _probe.StopLoad();
            PerformanceReport report = recorder.ToReport("isolated-allocations");
            Assert.That(report.TryGetMetric("bomb_detonation_alloc_bytes", out PerformanceMetric samples) && samples.Count == calls, Is.True);
            PerformanceReportStore.Publish(report);
            PerformanceReportStore.AssertBudget(report);
        }

        // ---- load ----------------------------------------------------------------------------------------------------

        private void CommonLoad(int tick)
        {
            float missing = _player.MaxHealth - _player.Health;
            if (missing > 0f) _player.ApplyHealing(new HealRequest(missing));

            WalkPlayer(tick);
            if (tick % 10 == 0) MeasureLoad("projectile_burst", () => FireRing(tick / 10));
            if (tick % 15 == 0) MeasureLoad("pickup_spawn", () => SpawnPickup(tick));
            while (_pickups.Count > 0 && tick - _pickups.Peek().Tick >= 60)
            {
                NetworkObject pickup = _pickups.Dequeue().Pickup;
                if (pickup != null && pickup.IsValid) _runner.Despawn(pickup);
            }

            if (tick % 30 != 0) return;
            // A negligible hit keeps every enemy aware of the player, whatever the line of sight between cotas.
            foreach (EnemyCharacter enemy in _enemies)
            {
                var hit = new DamageRequest(_player.Id, enemy.Id, NegligibleDamage, DamageType.TrueDamage, Vector2.zero,
                    enemy.transform.position, _runner.Tick.Raw);
                DamageResult result = enemy.GetComponent<DamageResolver>().Resolve(in hit);
                _lastHit = $"applied {result.IsApplied} damage {result.AppliedDamage} reason {result.FailureReason}";
            }
        }

        /// <summary>A small circle over walkable nodes, so the pursuers keep seeing a target that moves.</summary>
        private void WalkPlayer(int tick)
        {
            float turn = tick * _runner.DeltaTime * WalkSpeed / WalkRadius;
            Vector2 position = _walkCenter + new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)) * WalkRadius;
            if (_grid.IsWalkableWorldPosition(position, _playerBand)) _player.transform.position = position;
        }

        /// <summary>The scripted spawns run outside the measured tick, so they have their own metrics.</summary>
        private void MeasureLoad(string name, Action load)
        {
            long before = _probe.AllocatedBytes;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            load();
            double milliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            long bytes = _probe.AllocatedBytes - before;
            _recorder?.Add($"{name}_ms", "ms", milliseconds);
            _recorder?.Add($"{name}_alloc_bytes", "B", bytes);
        }

        /// <summary>Eight shots around the player with each ranged weapon in turn, so shots stick, burst and fizzle.</summary>
        private void FireRing(int burst)
        {
            (int catalogIndex, RangedAttackConfig attack) = _rangedWeapons[burst % _rangedWeapons.Count];
            var tag = new WeaponAttackTag(EquipmentSlot.WeaponSetAMainHand, burst + 1, catalogIndex + 1, default);
            for (int shot = 0; shot < 8; shot++)
            {
                float angle = (shot * 45f + burst * 7f) * Mathf.Deg2Rad;
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                var request = new ProjectileSpawnRequest(_player.Id, (Vector2)_player.transform.position + direction * 0.6f, direction,
                    NegligibleDamage, DamageType.Physical, 10f, 2f, 8f, _runner.Tick.Raw,
                    projectilePrefab: attack.ProjectilePrefab, impactLayerMask: attack.ImpactLayerMask, weaponTag: tag);
                if (_projectiles.Spawn(in request).WasSpawned) _projectilesSpawned++;
            }
        }

        private void SpawnPickup(int tick)
        {
            float angle = tick * 0.7f;
            Vector3 position = _player.transform.position + new Vector3(Mathf.Cos(angle), Mathf.Sin(angle)) * 1.5f;
            bool initialized = false;
            NetworkObject pickup = _runner.Spawn(Load(PickupGuid), position, Quaternion.identity, null, (runner, instance) =>
                initialized = instance.GetComponent<NetworkLootPickup>().TrySetSpawnContentOverride(
                    runner, instance, new LootEntry(_pickupLoot, 1)));
            Assert.That(initialized, Is.True, "The pickup rejected its content.");
            _pickups.Enqueue((tick, pickup));
            _pickupsSpawned++;
        }

        // ---- measurement ----------------------------------------------------------------------------------------------

        private IEnumerator Measure(string scenario, Action<int> load, bool repathBursts)
        {
            using var recorder = new PerformanceWindowRecorder(includeFrameCounters: true);
            _recorder = recorder;
            int windowStart = 0;
            double burstPeak = 0;
            double controlPeak = 0;
            bool isBurstServed = true;
            recorder.AddSource("ticks_per_frame", "count", TicksSinceLastFrame());
            _probe.TickMeasured = (milliseconds, bytes) =>
            {
                recorder.Add("tick_ms", "ms", milliseconds);
                recorder.Add("gc_alloc_tick_bytes", "B", bytes);
                if (!repathBursts) return;
                int phase = (_probe.ForwardTicks - 1) % RepathBurstInterval;
                if (phase == 0)
                {
                    burstPeak = 0;
                    isBurstServed = false;
                }

                // Without this, a budget that never serves the burst would look like an improvement.
                if (!isBurstServed && phase > 0 && _grid.RequestScheduler.WaitingCount == 0)
                {
                    isBurstServed = true;
                    recorder.Add("repath_burst_wait_ticks", "count", phase);
                }

                if (phase == RepathObservedTicks - 1)
                    recorder.Add("repath_burst_unserved", "count", isBurstServed ? 0 : _grid.RequestScheduler.WaitingCount);
                if (phase < RepathObservedTicks) burstPeak = Math.Max(burstPeak, milliseconds);
                if (phase == RepathObservedTicks - 1) recorder.Add("repath_burst_peak_tick_ms", "ms", burstPeak);
                if (phase == ControlPhase) controlPeak = 0;
                if (phase >= ControlPhase && phase < ControlPhase + RepathObservedTicks) controlPeak = Math.Max(controlPeak, milliseconds);
                if (phase == ControlPhase + RepathObservedTicks - 1) recorder.Add("repath_control_peak_tick_ms", "ms", controlPeak);
                recorder.Add("cross_cota_enemies", "count", CountCrossCota());
            };
            _probe.StartLoad(load);
            yield return AdvanceTo(WarmUpTicks, null);
            AssertLoadIsReal("after the warm-up");

            var runs = new List<PerformanceReport>();
            for (int repetition = 0; repetition < Repetitions; repetition++)
            {
                GC.Collect();
                yield return AdvanceTo(_probe.ForwardTicks + SettleTicks, recorder);
                recorder.Clear();
                windowStart = _probe.ForwardTicks;
                _projectilesSpawned = 0;
                _pickupsSpawned = 0;
                yield return AdvanceTo(windowStart + WindowTicks, recorder);
                int ticks = _probe.ForwardTicks - windowStart;
                recorder.Add("instantiate_per_tick", "count", recorder.Total("instantiate_frame_count") / ticks);
                recorder.Add("destroy_per_tick", "count", recorder.Total("destroy_frame_count") / ticks);
                AssertLoadIsReal($"after window {repetition + 1}");
                Assert.That(Object.FindAnyObjectByType<StuckProjectileVisual>(), Is.Not.Null, $"Stuck shots after window {repetition + 1}.");
                runs.Add(recorder.ToReport(scenario));
            }

            _probe.StopLoad();
            _probe.TickMeasured = null;
            // With every object pooled the load records none, so a zero needs proof that the counters still count.
            recorder.Clear();
            Object.Destroy(Object.Instantiate(new GameObject("ChurnProbe")));
            Object.Destroy(GameObject.Find("ChurnProbe"));
            yield return AdvanceTo(_probe.ForwardTicks + 10, recorder);
            Assert.That(recorder.Total("instantiate_frame_count"), Is.GreaterThan(0), "The instantiate counter does not count.");
            Assert.That(recorder.Total("destroy_frame_count"), Is.GreaterThan(0), "The destroy counter does not count.");
            _recorder = null;
            PerformanceReport report = PerformanceReport.MedianOf(runs);
            PerformanceReportStore.Publish(report);
            if (_errors.Count > 0) Debug.LogWarning($"[Performance] {scenario} logged errors:\n{string.Join("\n", _errors)}");
            Assert.That(report.TryGetMetric("draw_calls", out PerformanceMetric draws) && draws.P50 > 0, Is.True,
                "The Game view did not render, so the draw calls are not a measurement.");
            if (repathBursts)
                Assert.That(report.TryGetMetric("cross_cota_enemies", out PerformanceMetric cross) && cross.Mean >= EnemyCount / 3, Is.True,
                    "Too few enemies pursued from another cota.");
            PerformanceReportStore.AssertBudget(report);
        }

        private int CountCrossCota()
        {
            int count = 0;
            foreach (EnemyCharacter enemy in _enemies)
            {
                if (enemy != null && enemy.TryGetComponent(out EnemyMovementAIController movement) &&
                    movement.ElevationEffectiveBand != _playerBand) count++;
            }

            return count;
        }

        private string DescribeEnemies()
        {
            var lines = new List<string> { $"player {(Vector2)_player.transform.position} can be hit {_player.CanReceiveDamage}; last hit: {_lastHit}" };
            foreach (EnemyCharacter enemy in _enemies)
            {
                if (enemy == null)
                {
                    lines.Add("destroyed");
                    continue;
                }

                var movement = enemy.GetComponent<EnemyMovementAIController>();
                lines.Add($"{enemy.name} {(Vector2)enemy.transform.position} home {movement.HomeAreaPosition} band {movement.ElevationEffectiveBand} " +
                    $"alive {enemy.IsAlive} target {movement.TryGetCurrentTarget(out _, out _)} returning {movement.IsReturningHome} dormant {movement.IsDormant} activating {movement.IsActivating}");
            }

            return string.Join("\n", lines);
        }

        private Func<double> TicksSinceLastFrame()
        {
            int previous = _probe.ForwardTicks;
            return () =>
            {
                int ticks = _probe.ForwardTicks - previous;
                previous = _probe.ForwardTicks;
                return ticks;
            };
        }

        private IEnumerator AdvanceTo(int forwardTick, PerformanceWindowRecorder recorder)
        {
            float deadline = Time.realtimeSinceStartup + 50f;
            while (_probe.ForwardTicks < forwardTick && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                recorder?.SampleFrame();
                if (_probe.LoadException != null) Assert.Fail(_probe.LoadException.ToString());
            }

            Assert.That(_probe.ForwardTicks, Is.GreaterThanOrEqualTo(forwardTick), "The simulation did not advance.");
        }

        private void AssertLoadIsReal(string moment)
        {
            int alive = 0;
            int engaged = 0;
            foreach (EnemyCharacter enemy in _enemies)
            {
                if (enemy == null || !enemy.IsAlive) continue;
                alive++;
                if (enemy.TryGetComponent(out EnemyMovementAIController movement) && movement.TryGetCurrentTarget(out _, out _)) engaged++;
            }

            Assert.That(alive, Is.EqualTo(EnemyCount), $"Enemies alive {moment}.\n{DescribeEnemies()}");
            Assert.That(engaged, Is.GreaterThanOrEqualTo(EnemyCount / 2), $"Enemies pursuing the player {moment}.\n{DescribeEnemies()}");
            Assert.That(_player.IsAlive && !PlayerDownedGate.IsDowned(_player), Is.True, $"The player must be standing {moment}.");
            Assert.That(_projectilesSpawned, Is.GreaterThan(0), $"Projectiles spawned {moment}.");
            Assert.That(_pickupsSpawned, Is.GreaterThan(0), $"Pickups spawned {moment}.");
            Assert.That(Object.FindAnyObjectByType<EntityVisibilitySystem>().TryBuildActiveQuery(out _), Is.True, $"Fog viewer {moment}.");
            Assert.That(_pressure.Phase, Is.EqualTo(DungeonPressurePhase.Collapse), $"Collapse {moment}.");
        }

        // ---- fixture ---------------------------------------------------------------------------------------------------

        private IEnumerator Begin(string scenePath, bool usesBands)
        {
            // The benchmark is not a log contract: errors are collected and reported, and its own load checks decide.
            // The flag only lasts for the current phase (set up, body or tear down), so each phase that runs the game sets it.
            LogAssert.ignoreFailingMessages = true;
            int buildIndex = SceneUtility.GetBuildIndexByScenePath(scenePath);
            Assert.That(buildIndex, Is.GreaterThanOrEqualTo(0), scenePath);
            var runnerObject = new GameObject("PerformanceRunner");
            Object.DontDestroyOnLoad(runnerObject);
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _runner.ProvideInput = true;
            runnerObject.AddComponent<EntityRegistry>();
            var sanctuaries = runnerObject.AddComponent<ExtractionSanctuaryAssignmentService>();
            Assert.That(sanctuaries.Initialize(_runner, GameMode.Host), Is.True);
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            _probe = runnerObject.AddComponent<PerformanceTickProbe>();

            Assert.That(RaidCode.TryParse("123456", out RaidCode code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out RaidTeamId team), Is.True);
            var profile = new ProfileId("performance-benchmark");
            Assert.That(RaidLaunchContext.TryCreate(code, profile, new[] { new RaidLaunchParticipant(profile, team) }, profile, 1,
                out RaidLaunchContext launch), Is.True);
            _manager = runnerObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(_runner, default, default,
                new[] { new NetworkPrefabRef(AssetDatabase.AssetPathToGUID(EnemyPaths[0])) }, SessionStartupContext.FreshSession, launch), Is.True);

            // The production arguments, so an object provider or a config change made there is measured here too.
            StartGameArgs arguments = FusionSessionLauncher.BuildSessionStartGameArgs(GameMode.Single, $"performance-{Guid.NewGuid():N}",
                null, runnerObject.AddComponent<NetworkSceneManagerDefault>(), runnerObject.AddComponent<PooledNetworkObjectProvider>(), buildIndex, PhotonAppSettings.Global.AppSettings);
            var start = _runner.StartGame(arguments);
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            while (_runner.SceneManager.IsBusy) yield return null;
            yield return null;

            _grid = Object.FindFirstObjectByType<PathfindingGrid>();
            Assert.That(_grid, Is.Not.Null, "PathfindingGrid");
            Physics2D.SyncTransforms();
            if (!_grid.IsBuilt) _grid.Build();

            SpawnMatch();
            SpawnPlayer(profile, launch);
            yield return null;
            SpawnEnemies(usesBands);
            yield return null;
        }

        private void SpawnMatch()
        {
            NetworkObject match = _runner.Spawn(AssetDatabase.LoadAssetAtPath<NetworkObject>(MatchControllerPath));
            var controller = match.GetComponent<NetworkMatchController>();
            Assert.That(_manager.BindMatchController(controller), Is.True);
            // The reinforcement director would add enemies at random points; the roster of the benchmark is fixed.
            match.GetComponent<EnemyReinforcementDirector>().enabled = false;
            _hazards = match.GetComponent<CollapseHazardDirector>();
            _pressure = match.GetComponent<DungeonPressureController>();
            _pressure.State = DungeonPressureState.Running;
            _pressure.RemainingTicks = int.MaxValue / 2;
            _pressure.CollapseRemainingTicks = int.MaxValue / 2;
            _pressure.PhaseElapsedTicks = 0;
            _pressure.Phase = DungeonPressurePhase.Collapse;
            controller.Phase = NetworkMatchController.MatchPhase.InProgress;
        }

        private void SpawnPlayer(ProfileId profile, RaidLaunchContext launch)
        {
            RaidParticipantIdAssignment.TryResolve(launch.ParticipantProfileIds, profile, out RaidParticipantId id);
            NetworkObject participant = _runner.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize(profile.Value, id,
                    ProgressionBalanceDefaults.InitialCharacterAttributeState, ExperienceCurve.InitialLevel, 0, "benchmark"));
            _manager.Test_RegisterParticipant(_runner.LocalPlayer, participant);
            _manager.Test_AdmitProfile(profile, _runner.LocalPlayer);

            var configuration = Object.FindFirstObjectByType<NetworkSpawnSceneConfiguration>();
            Vector3 position = configuration.PlayerSpawnAreas[0].SpawnPoints[0].position;
            NetworkObject avatar = _runner.Spawn(Load(PlayerGuid), position, Quaternion.identity, _runner.LocalPlayer,
                (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant));
            Assert.That(participant.GetComponent<NetworkRaidParticipant>().TrySetCurrentAvatar(avatar), Is.True);
            _manager.Test_RegisterAvatar(_runner.LocalPlayer, avatar);
            _player = avatar.GetComponent<PlayerCharacter>();
            _walkCenter = position;
            _projectiles = avatar.GetComponentInChildren<FusionProjectileSpawner>();
            Assert.That(_projectiles, Is.Not.Null, nameof(FusionProjectileSpawner));

            LootDefinitionCatalog catalog = avatar.GetComponent<PlayerLootReceiver>().LootCatalog;
            for (int index = 0; catalog.TryGetByIndex(index, out LootDefinition loot); index++)
            {
                if (loot == null) continue;
                if (loot.WeaponDefinition != null && loot.WeaponDefinition.ProjectileVisual != null &&
                    loot.WeaponDefinition.PrimaryAttack is RangedAttackConfig attack) _rangedWeapons.Add((index, attack));
                if (loot.LootId.Equals(PlayerConsumableNetworkController.ExplosiveBombId)) _pickupLoot = loot.LootId;
            }

            Assert.That(_rangedWeapons, Is.Not.Empty, "Ranged weapons with a projectile visual.");
            Assert.That(_pickupLoot.Value, Is.Not.Null.And.Not.Empty, "Pickup content.");
        }

        private void SpawnEnemies(bool usesBands)
        {
            Vector2 center = _player.transform.position;
            for (int index = 0; index < EnemyCount; index++)
            {
                float angle = index * 360f / EnemyCount * Mathf.Deg2Rad;
                float radius = 4f + index % 3 * 1.5f;
                Vector2 wanted = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                ElevationBand band = usesBands ? (ElevationBand)(index % 3 - 1) : ElevationBand.Base;
                Assert.That(_grid.TryGetNearestWalkableNode(wanted, band, out int x, out int y), Is.True, $"No walkable node near {wanted}.");
                NetworkObject enemy = _runner.Spawn(AssetDatabase.LoadAssetAtPath<NetworkObject>(EnemyPaths[index % EnemyPaths.Length]),
                    _grid.GetWorldPosition(x, y), Quaternion.identity);
                if (usesBands) enemy.GetComponent<EntityElevationNetworkController>().SetElevationAuthoritative(0, band);
                _enemies.Add(enemy.GetComponent<EnemyCharacter>());
                if (enemy.TryGetComponent(out EnemyPathfindingNavigator navigator)) _navigators.Add(navigator);
            }
        }

        private NetworkObject Load(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private void CaptureError(string message, string stack, LogType type)
        {
            if (type is LogType.Error or LogType.Exception or LogType.Assert && _errors.Count < 20) _errors.Add(message);
        }
    }
}
#endif
