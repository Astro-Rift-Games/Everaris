#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Fusion;
using Fusion.Photon.Realtime;
using Fusion.Statistics;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEditor.SceneManagement;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.Tilemaps;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Performance
{
    /// <summary>
    /// TASK-409: replication traffic of a real Host and a real Client in one Photon room, both in this process
    /// (<c>PeerMode.Multiple</c>, as <c>SocketAltarReplicationPlayModeTests</c>). It owns bytes, packets and replicated words per
    /// second on each peer. Frame time is not reported: the process runs both peers, so it would describe neither.
    /// The two players stand far apart, each with its own group of enemies, projectiles and pickups, so an interest-management
    /// change shows up as less Client traffic. The peers use an empty scene with one open navigation grid: there are no walls.
    /// The players walk in circles, so their pursuers keep moving for the whole window.
    /// </summary>
    [Explicit("Benchmark. Requires configured Photon connectivity for a real Host + Client room.")]
    [Category("Performance")]
    public sealed class PerformanceTrafficPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string PickupGuid = "5d26f13a358d7894b9419465e4ba1869";
        private const string PeerScenePath = "Assets/Settings/Scenes/URP2DSceneTemplate.unity";
        private const string GridConfigPath = "Assets/Scriptable Objects/PathfindingGridConfig.asset";
        private const string Scenario = "host-client-traffic";
        private const int EnemyCount = 15;
        private const float GroupDistance = 120f;
        private const float WarmUpSeconds = 4f;
        private const float WindowSeconds = 12f;
        private const int Repetitions = 3;
        private const int FrameRate = 20;
        private const float NegligibleDamage = 0.01f;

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

        private static readonly (string Name, string Unit, FusionStatType Type)[] Rates =
        {
            ("ticks_per_second", "1/s", FusionStatType.ForwardTicks),
            ("out_bytes_per_second", "B/s", FusionStatType.OutBandwidth),
            ("in_bytes_per_second", "B/s", FusionStatType.InBandwidth),
            ("out_packets_per_second", "1/s", FusionStatType.OutPackets),
            ("in_packets_per_second", "1/s", FusionStatType.InPackets),
            ("out_object_updates_per_second", "1/s", FusionStatType.OutObjectUpdates),
            ("in_object_updates_per_second", "1/s", FusionStatType.InObjectUpdates),
            ("words_written_per_second", "1/s", FusionStatType.WordsWrittenCount),
            ("words_read_per_second", "1/s", FusionStatType.WordsReadCount)
        };

        private readonly List<GameObject> _objects = new();
        private readonly List<(EnemyCharacter Enemy, int Group, Vector2 Start)> _enemies = new();
        private readonly Queue<(int Tick, NetworkObject Pickup)> _pickups = new();
        private readonly PlayerCharacter[] _players = new PlayerCharacter[2];
        private readonly List<(int CatalogIndex, RangedAttackConfig Attack)> _rangedWeapons = new();
        private NetworkRunner _host;
        private NetworkRunner _client;
        private PeerSceneManager _hostScenes;
        private PeerSceneManager _clientScenes;
        private PerformanceTickProbe _probe;
        private int _projectilesSpawned;
        private int _previousVSync;
        private int _previousFrameRate;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = true;
            QualitySettings.vSyncCount = _previousVSync;
            Application.targetFrameRate = _previousFrameRate;
            yield return Shutdown(_client, _clientScenes);
            yield return Shutdown(_host, _hostScenes);
            foreach (GameObject created in _objects)
            {
                if (created != null) Object.Destroy(created);
            }

            _objects.Clear();
            _enemies.Clear();
            _pickups.Clear();
            _rangedWeapons.Clear();
        }

        [UnityTest, Timeout(180000)]
        public IEnumerator HostAndClient_Traffic()
        {
            LogAssert.ignoreFailingMessages = true;
            _previousVSync = QualitySettings.vSyncCount;
            _previousFrameRate = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            // Peers send more packets at a higher frame rate, so an optimization that only saves frame time would look like more
            // traffic. The cap is a rate that two peers in one Editor could already hold before TASK-410.
            Application.targetFrameRate = FrameRate;

            CreateOpenGrid();
            // Every map has one. Without it each entity searches the whole scene for it on every frame.
            var visibility = new GameObject("Traffic visibility", typeof(EntityVisibilitySystem));
            _objects.Add(visibility);
            yield return StartPeers();
            SpawnPlayer(0, _host.LocalPlayer, PlayerCenter(0));
            SpawnPlayer(1, _client.LocalPlayer, PlayerCenter(1));
            SpawnEnemies();
            // The enemies of the other group are outside the area of interest of the Client.
            NetworkId last = _enemies.FindLast(entry => entry.Group == 1).Enemy.Object.Id;
            yield return WaitUntil(() => _client.TryFindObject(last, out _) && _client.TryFindObject(_players[1].Object.Id, out _),
                "the Client never replicated the roster");

            _probe.StartLoad(Load);
            yield return RunFor(WarmUpSeconds, null);
            AssertLoadIsReal("after the warm-up");

            var runs = new List<PerformanceReport>();
            for (int repetition = 0; repetition < Repetitions; repetition++)
            {
                using var recorder = new PerformanceWindowRecorder(includeFrameCounters: false);
                yield return RunFor(WindowSeconds, recorder);
                AssertLoadIsReal($"after window {repetition + 1}");
                PerformanceReport run = recorder.ToReport(Scenario);
                run.Environment = "Editor PlayMode, Host and Client in one process";
                runs.Add(run);
            }

            _probe.StopLoad();
            PerformanceReport report = PerformanceReport.MedianOf(runs);
            PerformanceReportStore.Publish(report);
            AssertStatisticsAreComplete(report);
            AssertTraffic(report, "host_out_bytes_per_second");
            AssertTraffic(report, "client_in_bytes_per_second");
            AssertTraffic(report, "network_receive_ms_per_second");
            PerformanceReportStore.AssertBudget(report);
        }

        // ---- load ----------------------------------------------------------------------------------------------------

        private void Load(int tick)
        {
            foreach (PlayerCharacter player in _players)
            {
                float missing = player.MaxHealth - player.Health;
                if (missing > 0f) player.ApplyHealing(new HealRequest(missing));
            }

            for (int index = 0; index < _players.Length; index++)
            {
                float turn = tick * 0.02f;
                _players[index].transform.position = PlayerCenter(index) + new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)) * 3f;
            }

            if (tick % 10 == 0) FireRing(_players[tick / 10 % 2], tick / 10);
            if (tick % 15 == 0) SpawnPickup(_players[tick / 15 % 2], tick);
            while (_pickups.Count > 0 && tick - _pickups.Peek().Tick >= 60)
            {
                NetworkObject pickup = _pickups.Dequeue().Pickup;
                if (pickup != null && pickup.IsValid) _host.Despawn(pickup);
            }

            if (tick % 30 != 0) return;
            foreach ((EnemyCharacter enemy, int group, _) in _enemies)
            {
                var hit = new DamageRequest(_players[group].Id, enemy.Id, NegligibleDamage, DamageType.TrueDamage, Vector2.zero,
                    enemy.transform.position, _host.Tick.Raw);
                enemy.GetComponent<DamageResolver>().Resolve(in hit);
            }
        }

        private void FireRing(PlayerCharacter shooter, int burst)
        {
            (int catalogIndex, RangedAttackConfig attack) = _rangedWeapons[burst % _rangedWeapons.Count];
            var tag = new WeaponAttackTag(EquipmentSlot.WeaponSetAMainHand, burst + 1, catalogIndex + 1, default);
            for (int shot = 0; shot < 8; shot++)
            {
                float angle = (shot * 45f + burst * 7f) * Mathf.Deg2Rad;
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                var request = new ProjectileSpawnRequest(shooter.Id, (Vector2)shooter.transform.position + direction * 0.6f, direction,
                    NegligibleDamage, DamageType.Physical, 10f, 2f, 8f, _host.Tick.Raw,
                    projectilePrefab: attack.ProjectilePrefab, impactLayerMask: attack.ImpactLayerMask, weaponTag: tag);
                if (shooter.GetComponentInChildren<FusionProjectileSpawner>().Spawn(in request).WasSpawned) _projectilesSpawned++;
            }
        }

        private void SpawnPickup(PlayerCharacter player, int tick)
        {
            float angle = tick * 0.7f;
            Vector3 position = player.transform.position + new Vector3(Mathf.Cos(angle), Mathf.Sin(angle)) * 1.5f;
            NetworkObject pickup = _host.Spawn(Prefab(PickupGuid), position, Quaternion.identity, null, (runner, instance) =>
                instance.GetComponent<NetworkLootPickup>().TrySetSpawnContentOverride(
                    runner, instance, new LootEntry(PlayerConsumableNetworkController.ExplosiveBombId, 1)));
            _pickups.Enqueue((tick, pickup));
        }

        // ---- measurement ----------------------------------------------------------------------------------------------

        /// <summary>
        /// Fusion replaces its snapshot on every update and there is one update per frame, so every frame is accumulated and
        /// reported as a rate over about one second.
        /// </summary>
        private IEnumerator RunFor(float seconds, PerformanceWindowRecorder recorder)
        {
            var hostTotals = new double[Rates.Length];
            var clientTotals = new double[Rates.Length];
            float end = Time.realtimeSinceStartup + seconds;
            float bucketStart = Time.realtimeSinceStartup;
            int bucketFrame = Time.frameCount;
            int bucketTick = _probe.ForwardTicks;
            var markers = Array.ConvertAll(Markers, StartRecorder);
            var markerTotals = new double[markers.Length];
            while (Time.realtimeSinceStartup < end)
            {
                yield return null;
                if (_probe.LoadException != null) Assert.Fail(_probe.LoadException.ToString());
                if (recorder == null) continue;
                Accumulate(_host, hostTotals);
                Accumulate(_client, clientTotals);
                for (int index = 0; index < markers.Length; index++) markerTotals[index] += markers[index].LastValue;
                float elapsed = Time.realtimeSinceStartup - bucketStart;
                if (elapsed < 1f) continue;
                for (int index = 0; index < Rates.Length; index++)
                {
                    recorder.Add($"host_{Rates[index].Name}", Rates[index].Unit, hostTotals[index] / elapsed);
                    recorder.Add($"client_{Rates[index].Name}", Rates[index].Unit, clientTotals[index] / elapsed);
                }

                recorder.Add("frames_per_second", "1/s", (Time.frameCount - bucketFrame) / elapsed);
                recorder.Add("host_simulated_ticks_per_second", "1/s", (_probe.ForwardTicks - bucketTick) / elapsed);
                recorder.Add("network_receive_ms_per_second", "ms/s", markerTotals[2] / 1e6 / elapsed);
                recorder.Add("network_send_ms_per_second", "ms/s", (markerTotals[0] - markerTotals[1] - markerTotals[2]) / 1e6 / elapsed);
                Array.Clear(markerTotals, 0, markerTotals.Length);
                bucketFrame = Time.frameCount;
                bucketTick = _probe.ForwardTicks;
                Array.Clear(hostTotals, 0, hostTotals.Length);
                Array.Clear(clientTotals, 0, clientTotals.Length);
                bucketStart = Time.realtimeSinceStartup;
            }
        }

        /// <summary>
        /// Of both peers, which share this process. Fusion has no marker for the time that the Host needs to pack its updates: it is
        /// in the part of the update that is neither the simulation nor the reception, together with other work of the runner.
        /// </summary>
        private static readonly string[] Markers = { "Simulation.Update", "Simulation.StepSimulation", "Simulation.NetworkRecv" };

        private static ProfilerRecorder StartRecorder(string name)
        {
            var handles = new List<ProfilerRecorderHandle>();
            ProfilerRecorderHandle.GetAvailable(handles);
            var recorder = new ProfilerRecorder(handles.Find(handle => ProfilerRecorderHandle.GetDescription(handle).Name == name), 1,
                ProfilerRecorderOptions.SumAllSamplesInFrame | ProfilerRecorderOptions.Default);
            recorder.Start();
            return recorder;
        }

        private static void Accumulate(NetworkRunner runner, double[] totals)
        {
            Assert.That(runner.TryGetFusionStatistics(out FusionStatisticsManager statistics), Is.True, "Fusion statistics");
            for (int index = 0; index < Rates.Length; index++)
            {
                if (statistics.SimulationSnapshot.Stats.TryGetValue(Rates[index].Type, out var value)) totals[index] += value;
            }
        }

        private void AssertLoadIsReal(string moment)
        {
            int moved = 0;
            foreach ((EnemyCharacter enemy, _, Vector2 start) in _enemies)
            {
                Assert.That(enemy != null && enemy.IsAlive, Is.True, $"Every enemy must be alive {moment}.");
                if (((Vector2)enemy.transform.position - start).sqrMagnitude > 0.25f) moved++;
            }

            Assert.That(moved, Is.GreaterThanOrEqualTo(EnemyCount / 2), $"Enemies that moved {moment}.");
            Assert.That(_players[0].IsAlive && _players[1].IsAlive, Is.True, $"Both players must be alive {moment}.");
            Assert.That(_projectilesSpawned, Is.GreaterThan(0), $"Projectiles spawned {moment}.");
            Assert.That(_client.IsConnectedToServer, Is.True, $"The Client must stay connected {moment}.");
        }

        /// <summary>The ticks Fusion reports must be the ticks that ran: if a snapshot was missed, so was its traffic.</summary>
        private static void AssertStatisticsAreComplete(PerformanceReport report)
        {
            Assert.That(report.TryGetMetric("host_ticks_per_second", out PerformanceMetric reported) &
                report.TryGetMetric("host_simulated_ticks_per_second", out PerformanceMetric simulated), Is.True);
            // Not the packet rate: Fusion sends on every second tick only when something changed for that Client.
            Assert.That(report.TryGetMetric("frames_per_second", out PerformanceMetric frames) && frames.Mean >= FrameRate * 0.95, Is.True,
                "The peers did not hold their frame rate: a starved process merges updates and reports less traffic than the game.");
            Assert.That(reported.Mean, Is.EqualTo(simulated.Mean).Within(simulated.Mean * 0.05), "Fusion statistics were sampled incompletely.");
        }

        private static void AssertTraffic(PerformanceReport report, string metric) =>
            Assert.That(report.TryGetMetric(metric, out PerformanceMetric value) && value.P50 > 0, Is.True, $"{metric} recorded no traffic.");

        private static Vector2 PlayerCenter(int index) => Vector2.right * (index * GroupDistance);

        // ---- fixture ---------------------------------------------------------------------------------------------------

        /// <summary>One open grid over both groups: without a grid an enemy never walks.</summary>
        private void CreateOpenGrid()
        {
            var root = new GameObject("Traffic grid", typeof(Grid));
            _objects.Add(root);
            var floor = new GameObject("Floor", typeof(Tilemap));
            floor.transform.SetParent(root.transform, false);
            // The grid covers the bounds of the scene tilemaps: two opposite corners are enough to open the whole area.
            var tile = ScriptableObject.CreateInstance<Tile>();
            floor.GetComponent<Tilemap>().SetTile(new Vector3Int(-20, -20, 0), tile);
            floor.GetComponent<Tilemap>().SetTile(new Vector3Int((int)GroupDistance + 20, 20, 0), tile);
            var grid = root.AddComponent<PathfindingGrid>();
            SetField(grid, "_config", AssetDatabase.LoadAssetAtPath<PathfindingGridConfig>(GridConfigPath));
            grid.Build();
            Assert.That(grid.IsBuilt && grid.IsWalkableWorldPosition(PlayerCenter(0)) && grid.IsWalkableWorldPosition(PlayerCenter(1)), Is.True,
                "The open grid must cover both groups.");
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(target, value);
        }

        private IEnumerator StartPeers()
        {
            NetworkProjectConfig config = CloneConfig(NetworkProjectConfig.Global);
            config.PeerMode = NetworkProjectConfig.PeerModes.Multiple;
            string room = $"performance-{Guid.NewGuid():N}";

            GameObject hostObject = CreatePeer("PerformanceHost", out _host, out _hostScenes);
            PlayModeRunnerComposition.AddLocalInputContext(_host);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_host);
            _probe = hostObject.AddComponent<PerformanceTickProbe>();
            yield return StartPeer(_host, GameMode.Host, room, config, _hostScenes);

            CreatePeer("PerformanceClient", out _client, out _clientScenes);
            yield return StartPeer(_client, GameMode.Client, room, CloneConfig(config), _clientScenes);
            yield return WaitUntil(() => _host.IsPlayerValid(_client.LocalPlayer), "the Host never saw the Client join");
        }

        private GameObject CreatePeer(string name, out NetworkRunner runner, out PeerSceneManager scenes)
        {
            var peer = new GameObject(name);
            _objects.Add(peer);
            runner = peer.AddComponent<NetworkRunner>();
            peer.AddComponent<EntityRegistry>();
            peer.AddComponent<RaidInterestTicker>();
            scenes = peer.AddComponent<PeerSceneManager>();
            return peer;
        }

        private static IEnumerator StartPeer(NetworkRunner runner, GameMode mode, string room, NetworkProjectConfig config,
            PeerSceneManager scenes)
        {
            // The production arguments, so an object provider added there is measured here too. Only what two peers in one
            // process and an open room need is replaced.
            StartGameArgs arguments = FusionSessionLauncher.BuildSessionStartGameArgs(mode, room, null, scenes, runner.gameObject.AddComponent<PooledNetworkObjectProvider>(), -1,
                PhotonAppSettings.Global.AppSettings);
            var scene = new NetworkSceneInfo();
            scene.AddSceneRef(SceneRef.FromPath(PeerScenePath), LoadSceneMode.Additive, LocalPhysicsMode.None, true);
            arguments.Scene = scene;
            arguments.Config = config;
            arguments.IsOpen = true;
            Task<StartGameResult> start = runner.StartGame(arguments);
            yield return WaitUntil(() => start.IsCompleted, $"{mode} startup", 45f);
            Assert.That(start.Result.Ok, Is.True, $"{mode}: {start.Result.ShutdownReason}");
            yield return WaitUntil(() => runner.IsRunning && !runner.SceneManager.IsBusy, $"the {mode} scene never finished loading");
        }

        private void SpawnPlayer(int index, PlayerRef owner, Vector3 position)
        {
            Assert.That(RaidParticipantId.TryCreate(index + 1, out RaidParticipantId id), Is.True);
            NetworkRaidParticipant participant = _host.Spawn(Prefab(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize($"performance-{index}", id,
                    ProgressionBalanceDefaults.InitialCharacterAttributeState, ExperienceCurve.InitialLevel, 0, "benchmark"))
                .GetComponent<NetworkRaidParticipant>();
            NetworkObject avatar = _host.Spawn(Prefab(PlayerGuid), position, Quaternion.identity, owner, (_, instance) =>
                instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            _host.SetPlayerObject(owner, participant.Object);
            _players[index] = avatar.GetComponent<PlayerCharacter>();
            if (_rangedWeapons.Count > 0) return;
            LootDefinitionCatalog catalog = avatar.GetComponent<PlayerLootReceiver>().LootCatalog;
            for (int entry = 0; catalog.TryGetByIndex(entry, out LootDefinition loot); entry++)
            {
                if (loot != null && loot.WeaponDefinition != null && loot.WeaponDefinition.ProjectileVisual != null &&
                    loot.WeaponDefinition.PrimaryAttack is RangedAttackConfig attack) _rangedWeapons.Add((entry, attack));
            }

            Assert.That(_rangedWeapons, Is.Not.Empty, "Ranged weapons with a projectile visual.");
        }

        private void SpawnEnemies()
        {
            for (int index = 0; index < EnemyCount; index++)
            {
                int group = index % 2;
                float angle = index * 360f / EnemyCount * Mathf.Deg2Rad;
                Vector3 position = _players[group].transform.position +
                    new Vector3(Mathf.Cos(angle), Mathf.Sin(angle)) * (4f + index % 3 * 1.5f);
                NetworkObject enemy = _host.Spawn(
                    AssetDatabase.LoadAssetAtPath<NetworkObject>(EnemyPaths[index % EnemyPaths.Length]), position, Quaternion.identity);
                _enemies.Add((enemy.GetComponent<EnemyCharacter>(), group, position));
            }
        }

        private NetworkObject Prefab(string guid) =>
            _host.Config.PrefabTable.Load(_host.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private static IEnumerator Shutdown(NetworkRunner runner, PeerSceneManager scenes)
        {
            if (runner == null) yield break;
            yield return WaitUntil(() => scenes == null || !scenes.HasPendingSceneWork, "scene work never settled");
            if (!runner.IsRunning) yield break;
            Task shutdown = runner.Shutdown(destroyGameObject: false);
            yield return WaitUntil(() => shutdown.IsCompleted, "the runner never shut down");
        }

        private static IEnumerator WaitUntil(Func<bool> condition, string failure, float seconds = 20f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(condition(), Is.True, $"Timed out after {seconds} seconds: {failure}.");
        }

        /// <summary>Shallow clone: only the peer mode changes and the loaded prefab table is preserved.</summary>
        private static NetworkProjectConfig CloneConfig(NetworkProjectConfig source) =>
            (NetworkProjectConfig)typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(source, null);

        /// <summary>Loads the empty peer scene into Fusion's isolated scene of that peer.</summary>
        private sealed class PeerSceneManager : NetworkSceneManagerDefault
        {
            private int _activeLoads;
            public bool HasPendingSceneWork => _activeLoads != 0;

            protected override IEnumerator LoadSceneCoroutine(SceneRef sceneRef, NetworkLoadSceneParameters sceneParams)
            {
                _activeLoads++;
                try
                {
                    Runner.InvokeSceneLoadStart(sceneRef);
                    Scene loaded;
                    using (MakeLoadingScope())
                    {
                        yield return EditorSceneManager.LoadSceneAsyncInPlayMode(PeerScenePath,
                            new LoadSceneParameters(LoadSceneMode.Additive, LocalPhysicsMode.None));
                        loaded = SceneManager.GetSceneByPath(PeerScenePath);
                        MarkSceneAsOwned(sceneRef, loaded);
                        foreach (GameObject root in loaded.GetRootGameObjects()) root.SetActive(false);
                    }

                    yield return base.OnSceneLoaded(sceneRef, loaded, sceneParams);
                }
                finally
                {
                    _activeLoads--;
                }
            }
        }
    }
}
#endif
