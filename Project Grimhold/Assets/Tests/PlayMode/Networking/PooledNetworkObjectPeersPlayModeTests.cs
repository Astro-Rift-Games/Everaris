#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Fusion;
using NUnit.Framework;
using Spawning;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using LogType = UnityEngine.LogType;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Networking
{
    /// <summary>
    /// TASK-410 on two real peers in one process (Photon room, <c>PeerMode.Multiple</c>), with the harness of
    /// <c>SocketAltarReplicationPlayModeTests</c>: recycled proxies on the Client, and a Host Migration with projectiles in flight
    /// and pickups on the ground, restored by the production <see cref="HostMigrationSnapshotRestorer"/>.
    /// </summary>
    [Explicit("Requires configured Photon connectivity for a real Host + Client room.")]
    public sealed class PooledNetworkObjectPeersPlayModeTests
    {
        private const string PeerScenePath = "Assets/Settings/Scenes/URP2DSceneTemplate.unity";
        private const string ProjectilePath = "Assets/Prefabs/MagicProjectile.prefab";
        private const string PickupPath = "Assets/Prefabs/LootPickup.prefab";
        private const string MatchPath = "Assets/Prefabs/NetworkMatchController.prefab";

        private readonly List<GameObject> _objects = new();
        private readonly List<(NetworkRunner Runner, PeerSceneManager Scenes)> _peers = new();
        private readonly List<string> _exceptions = new();
        private NetworkProjectConfig _config;
        private NetworkRunner _host;
        private NetworkRunner _client;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += Capture;
            _config = Clone(NetworkProjectConfig.Global);
            _config.PeerMode = NetworkProjectConfig.PeerModes.Multiple;
            // This room has no avatars, so nobody owns the areas of interest. RaidInterestPeersPlayModeTests covers them.
            _config.Simulation.ReplicationFeatures = NetworkProjectConfig.ReplicationFeatures.None;
            string room = $"task-410-{Guid.NewGuid():N}";
            _host = CreatePeer("PoolHost", out PeerSceneManager hostScenes);
            yield return Start(_host, hostScenes, new StartGameArgs { GameMode = GameMode.Host, SessionName = room });
            _client = CreatePeer("PoolClient", out PeerSceneManager clientScenes);
            yield return Start(_client, clientScenes,
                new StartGameArgs { GameMode = GameMode.Client, SessionName = room, EnableClientSessionCreation = false });
            yield return Until(() => _host.IsPlayerValid(_client.LocalPlayer), "The Host never saw the Client.");
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived -= Capture;
            for (int index = _peers.Count - 1; index >= 0; index--)
            {
                (NetworkRunner runner, PeerSceneManager scenes) = _peers[index];
                if (runner == null) continue;
                yield return Until(() => scenes == null || !scenes.HasPendingSceneWork, "Scene work never settled.");
                if (runner.IsRunning) yield return Finish(runner.Shutdown(destroyGameObject: false), "Shutdown");
            }

            foreach (GameObject created in _objects)
                if (created != null) Object.Destroy(created);
            _objects.Clear();
            _peers.Clear();
            _exceptions.Clear();
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator RecycledProxies_ShowOnlyTheirCurrentUse()
        {
            LogAssert.ignoreFailingMessages = true;
            LootId[] loots = StackableLoots(2);
            NetworkObject firstShot = Shoot(_host, new Vector2(1f, 1f), Vector2.right, default);
            NetworkObject firstPickup = Drop(_host, new Vector2(-5f, 2f), loots[0], 3);
            NetworkObject shotProxy = null;
            NetworkObject pickupProxy = null;
            yield return Until(() => _client.TryFindObject(firstShot.Id, out shotProxy) &&
                _client.TryFindObject(firstPickup.Id, out pickupProxy), "The first use never reached the Client.");
            NetworkId staleShot = firstShot.Id;
            _host.Despawn(firstShot);
            _host.Despawn(firstPickup);
            yield return Until(() => !shotProxy.gameObject.activeSelf && !pickupProxy.gameObject.activeSelf, "The proxies were not parked.");

            NetworkObject secondShot = Shoot(_host, new Vector2(20f, -9f), Vector2.up, default);
            NetworkObject secondPickup = Drop(_host, new Vector2(8f, 8f), loots[1], 7);
            Assert.That(secondShot, Is.SameAs(firstShot), "The Host did not reuse its projectile.");
            NetworkObject secondShotProxy = null;
            NetworkObject secondPickupProxy = null;
            yield return Until(() => _client.TryFindObject(secondShot.Id, out secondShotProxy) &&
                _client.TryFindObject(secondPickup.Id, out secondPickupProxy), "The second use never reached the Client.");
            Assert.That(secondShotProxy, Is.SameAs(shotProxy), "The Client did not reuse its projectile.");
            Assert.That(secondPickupProxy, Is.SameAs(pickupProxy), "The Client did not reuse its pickup.");
            Assert.That(_client.TryFindObject(staleShot, out _), Is.False);
            // The slow shot moves less than a unit in the time that this check can take.
            Assert.That(Vector2.Distance(secondShotProxy.transform.position, new Vector2(20f, -9f)), Is.LessThan(1f));
            yield return null;
            var pickup = secondPickupProxy.GetComponent<NetworkLootPickup>();
            Assert.That(pickup.LootDefinition.LootId, Is.EqualTo(loots[1]));
            Assert.That(pickup.Amount, Is.EqualTo(7));
            Assert.That(pickup.IsAvailable, Is.True);
            Assert.That(Vector2.Distance(pickup.transform.position, new Vector2(8f, 8f)), Is.LessThan(0.01f));
            Assert.That(_exceptions, Is.Empty, string.Join("\n", _exceptions));
        }

        [UnityTest, Timeout(170000)]
        public IEnumerator HostMigration_RestoresProjectilesAndPickups_OnceEach_AndKeepsPooling()
        {
            LogAssert.ignoreFailingMessages = true;
            LootId[] loots = StackableLoots(2);
            LootId loot = loots[0];
            // Both peers start the migration with instances that were already recycled.
            for (int cycle = 0; cycle < 3; cycle++)
            {
                NetworkObject shot = Shoot(_host, Vector2.zero, Vector2.right, default);
                NetworkObject drop = Drop(_host, Vector2.zero, loot, 1);
                yield return Until(() => _client.TryFindObject(shot.Id, out _) && _client.TryFindObject(drop.Id, out _), "Warm-up cycle.");
                _host.Despawn(shot);
                _host.Despawn(drop);
                yield return null;
            }

            _host.Spawn(AssetDatabase.LoadAssetAtPath<NetworkObject>(MatchPath)).GetComponent<NetworkMatchController>().Phase =
                NetworkMatchController.MatchPhase.InProgress;
            for (int index = 0; index < 3; index++)
            {
                NetworkObject drop = Drop(_host, new Vector2(index * 4f, 6f), loot, index + 2);
                Shoot(_host, new Vector2(index * 4f, -6f), Vector2.up, new EntityId(unchecked((int)drop.Id.Raw)));
            }

            yield return Until(() => Alive<NetworkProjectile>(_client).Count == 3 && Alive<NetworkLootPickup>(_client).Count == 3,
                "The Client never saw the objects.");

            HostMigrationToken token = null;
            var events = _client.gameObject.AddComponent<NetworkEvents>();
            events.OnHostMigration = new NetworkEvents.HostMigrationEvent();
            events.OnHostMigration.AddListener((_, received) => token = received);
            _client.AddCallbacks(events);
            Task<bool> push = _host.PushHostMigrationSnapshot();
            yield return Finish(push, "Snapshot push");
            Assert.That(push.Result, Is.True, "Photon rejected the snapshot.");
            yield return Finish(_host.Shutdown(destroyGameObject: false), "Host shutdown");
            yield return Until(() => token != null, "The Client never received the migration token.", 40f);
            Assert.That(token.GameMode, Is.EqualTo(GameMode.Host));
            yield return Finish(_client.Shutdown(destroyGameObject: false, shutdownReason: ShutdownReason.HostMigration), "Client shutdown");
            yield return null;
            Assert.That(Object.FindObjectsByType<NetworkProjectile>(FindObjectsInactive.Include), Is.Empty, "Projectiles of the closed runners.");
            Assert.That(Object.FindObjectsByType<NetworkLootPickup>(FindObjectsInactive.Include), Is.Empty, "Pickups of the closed runners.");

            NetworkRunner resumed = CreatePeer("PoolResumedHost", out PeerSceneManager scenes);
            var manager = resumed.gameObject.AddComponent<NetworkSpawnManager>();
            Assert.That(manager.InitializeForRunner(resumed, default, default, Array.Empty<NetworkPrefabRef>(),
                SessionStartupContext.HostMigrationResume, null), Is.True);
            var restorer = resumed.gameObject.AddComponent<HostMigrationSnapshotRestorer>();
            restorer.Initialize(resumed, SessionStartupContext.HostMigrationResume, manager);
            yield return Start(resumed, scenes, new StartGameArgs
            {
                GameMode = GameMode.Host,
                HostMigrationToken = token,
                HostMigrationResume = restorer.HostMigrationResumeCallback
            });

            // Fusion keeps the snapshot copies that it handed to the restorer for a moment and destroys them itself. They must not
            // reach the pool, so afterwards the seven restored objects are the only instances, active or parked.
            yield return Until(() => Object.FindObjectsByType<NetworkObject>(FindObjectsInactive.Include).Length <= 7, "Snapshot copies remain.");
            List<NetworkLootPickup> pickups = Alive<NetworkLootPickup>(resumed);
            List<NetworkProjectile> shots = Alive<NetworkProjectile>(resumed);
            Assert.That(pickups.Select(pickup => pickup.Amount).OrderBy(amount => amount), Is.EqualTo(new[] { 2, 3, 4 }), string.Join("\n", _exceptions));
            Assert.That(shots, Has.Count.EqualTo(3), string.Join("\n", _exceptions));
            foreach (NetworkLootPickup pickup in pickups)
            {
                Assert.That(pickup.LootDefinition.LootId, Is.EqualTo(loot));
                Assert.That(pickup.IsAvailable, Is.True);
                Assert.That(Vector2.Distance(pickup.transform.position, new Vector2((pickup.Amount - 2) * 4f, 6f)), Is.LessThan(0.01f));
                Assert.That(shots.Count(shot => shot.GetRestoredOwnerEntityIdValue() == pickup.Id.Value), Is.EqualTo(1), "Shot owner.");
            }

            var restored = new HashSet<NetworkObject>(shots.Select(shot => shot.Object));
            foreach (NetworkProjectile shot in shots) resumed.Despawn(shot.Object);
            for (int index = 0; index < 3; index++)
            {
                var origin = new Vector2(30f + index, 9f);
                NetworkObject shot = Shoot(resumed, origin, Vector2.left, new EntityId(77));
                Assert.That(restored.Remove(shot), Is.True, "The new Host does not reuse instances.");
                var projectile = shot.GetComponent<NetworkProjectile>();
                Assert.That(projectile.GetRestoredOwnerEntityIdValue(), Is.EqualTo(77));
                Assert.That(Vector2.Distance(shot.transform.right, Vector2.left), Is.LessThan(0.01f), "Direction.");
                Assert.That(Vector2.Distance(shot.transform.position, origin), Is.LessThan(0.01f));
            }

            // An instance that was restored must initialize as a new spawn when the pool uses it again.
            NetworkObject restoredPickup = pickups[0].Object;
            resumed.Despawn(restoredPickup);
            NetworkObject reused = Drop(resumed, new Vector2(-12f, 3f), loots[1], 9);
            Assert.That(reused, Is.SameAs(restoredPickup), "The new Host does not reuse its restored pickup.");
            yield return null;
            Assert.That(pickups[0].LootDefinition.LootId, Is.EqualTo(loots[1]));
            Assert.That(pickups[0].Amount, Is.EqualTo(9));
            Assert.That(pickups[0].IsAvailable, Is.True);
            Assert.That(Vector2.Distance(reused.transform.position, new Vector2(-12f, 3f)), Is.LessThan(0.01f));
            Assert.That(Alive<NetworkProjectile>(resumed), Has.Count.EqualTo(3));
            Assert.That(_exceptions, Is.Empty, string.Join("\n", _exceptions));
        }

        // ---- load -----------------------------------------------------------------------------------------------------------

        private static NetworkObject Shoot(NetworkRunner runner, Vector2 origin, Vector2 direction, EntityId owner) =>
            runner.Spawn(Prefab(runner, ProjectilePath), origin, Quaternion.identity, onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkProjectile>().InitializeNetworkState(
                    new ProjectileSpawnRequest(owner, origin, direction, 1f, DamageType.Physical, 0.01f, 600f, 500f, 0), 1 << 30));

        private static NetworkObject Drop(NetworkRunner runner, Vector2 position, LootId loot, int amount)
        {
            bool accepted = false;
            NetworkObject pickup = runner.Spawn(Prefab(runner, PickupPath), position, Quaternion.identity, onBeforeSpawned: (_, instance) =>
                accepted = instance.GetComponent<NetworkLootPickup>().TrySetSpawnContentOverride(runner, instance, new LootEntry(loot, amount)));
            Assert.That(accepted, Is.True, "The pickup rejected its content.");
            return pickup;
        }

        private static LootId[] StackableLoots(int count)
        {
            LootDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<GameObject>(PickupPath).GetComponent<NetworkLootPickup>().LootCatalog;
            var loots = new List<LootId>();
            for (int index = 0; loots.Count < count && catalog.TryGetByIndex(index, out LootDefinition loot); index++)
                if (loot != null && !EquipmentInstance.IsEquipment(loot)) loots.Add(loot.LootId);
            Assert.That(loots, Has.Count.EqualTo(count));
            return loots.ToArray();
        }

        private static NetworkObject Prefab(NetworkRunner runner, string path) =>
            runner.Prefabs.Load(runner.Prefabs.GetId(NetworkObjectGuid.Parse(AssetDatabase.AssetPathToGUID(path))), true);

        private static List<T> Alive<T>(NetworkRunner runner) where T : NetworkBehaviour =>
            Object.FindObjectsByType<T>(FindObjectsInactive.Exclude).Where(item => item.Object != null && item.Runner == runner && item.Object.IsValid).ToList();

        // ---- peers ----------------------------------------------------------------------------------------------------------

        private NetworkRunner CreatePeer(string name, out PeerSceneManager scenes)
        {
            var peer = new GameObject(name);
            _objects.Add(peer);
            var runner = peer.AddComponent<NetworkRunner>();
            peer.AddComponent<EntityRegistry>();
            scenes = peer.AddComponent<PeerSceneManager>();
            _peers.Add((runner, scenes));
            return runner;
        }

        private IEnumerator Start(NetworkRunner runner, PeerSceneManager scenes, StartGameArgs arguments)
        {
            var scene = new NetworkSceneInfo();
            scene.AddSceneRef(SceneRef.FromPath(PeerScenePath), LoadSceneMode.Additive, LocalPhysicsMode.None, true);
            arguments.Scene = scene;
            arguments.SceneManager = scenes;
            arguments.ObjectProvider = runner.gameObject.AddComponent<PooledNetworkObjectProvider>();
            arguments.Config = Clone(_config);
            Task<StartGameResult> start = runner.StartGame(arguments);
            yield return Finish(start, runner.name + " start");
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            yield return Until(() => runner.IsRunning && !runner.SceneManager.IsBusy, runner.name + " scene");
        }

        private void Capture(string message, string stack, LogType type)
        {
            if (type == LogType.Exception) _exceptions.Add(message + "\n" + stack);
        }

        private static NetworkProjectConfig Clone(NetworkProjectConfig source) => (NetworkProjectConfig)typeof(object)
            .GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(source, null);

        private static IEnumerator Finish(Task task, string operation)
        {
            yield return Until(() => task.IsCompleted, operation, 45f);
            Assert.That(task.IsFaulted, Is.False, task.Exception?.ToString());
        }

        private static IEnumerator Until(Func<bool> condition, string failure, float seconds = 20f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(condition(), Is.True, failure);
        }

        /// <summary>Loads the shipped peer scene into Fusion's isolated peer scene, as the Orbs and Altar fixtures do.</summary>
        private sealed class PeerSceneManager : NetworkSceneManagerDefault
        {
            private int _loads;
            public bool HasPendingSceneWork => _loads != 0;

            protected override IEnumerator LoadSceneCoroutine(SceneRef sceneRef, NetworkLoadSceneParameters sceneParams)
            {
                _loads++;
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
                    _loads--;
                }
            }
        }
    }
}
#endif
