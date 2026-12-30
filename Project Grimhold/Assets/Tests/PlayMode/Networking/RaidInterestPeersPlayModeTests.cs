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
    /// TASK-413 on two real peers in one process (Photon room, <c>PeerMode.Multiple</c>), with the production configuration and
    /// <see cref="RaidInterestController"/>: what leaves the area stops replicating and hides, and returns without false effects.
    /// </summary>
    [Explicit("Requires configured Photon connectivity for a real Host + Client room.")]
    public sealed class RaidInterestPeersPlayModeTests
    {
        private const string PeerScenePath = "Assets/Settings/Scenes/URP2DSceneTemplate.unity";
        private const string EnemyPath = "Assets/Prefabs/Enemies/NetworkEnemy.prefab";
        private const string BreakablePath = "Assets/Prefabs/BreakableObject.prefab";
        private const string PlayerPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string ParticipantPath = "Assets/Prefabs/NetworkRaidParticipant.prefab";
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
            PeerSceneManager.ScenePrefabs = TestContext.CurrentContext.Test.Name.StartsWith("SceneObjects") ? AreaPrefabs() : Array.Empty<string>();
            _config = Clone(NetworkProjectConfig.Global);
            _config.PeerMode = NetworkProjectConfig.PeerModes.Multiple;
            string room = $"task-413-{Guid.NewGuid():N}";
            _host = CreatePeer("InterestHost", out PeerSceneManager hostScenes);
            yield return Start(_host, hostScenes, new StartGameArgs { GameMode = GameMode.Host, SessionName = room });
            _client = CreatePeer("InterestClient", out PeerSceneManager clientScenes);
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
        public IEnumerator FarObjects_StopReplicating_AndReturnWithoutFalseCues()
        {
            LogAssert.ignoreFailingMessages = true;
            NetworkObject hostAvatar = SpawnPlayer(0, _host.LocalPlayer, new Vector2(300f, 0f));
            NetworkObject clientAvatar = SpawnPlayer(1, _client.LocalPlayer, Vector2.zero);
            NetworkObject enemy = _host.Spawn(Prefab(_host, EnemyPath), new Vector3(5f, 0f), Quaternion.identity);
            NetworkObject doomed = _host.Spawn(Prefab(_host, EnemyPath), new Vector3(-5f, 0f), Quaternion.identity);
            NetworkObject jar = _host.Spawn(Prefab(_host, BreakablePath), new Vector3(0f, 5f), Quaternion.identity, onBeforeSpawned: (_, instance) =>
                Assert.That(instance.GetComponent<BreakableObject>().TrySetInitialDropsOverride(_host, instance, new[] { new LootEntry(StackableLoot(), 1) }), Is.True));
            NetworkObject match = _host.Spawn(Prefab(_host, MatchPath));
            NetworkObject enemyProxy = null, jarProxy = null, doomedProxy = null, matchProxy = null, hostAvatarProxy = null;
            yield return Until(() => _client.TryFindObject(enemy.Id, out enemyProxy) && _client.TryFindObject(jar.Id, out jarProxy) &&
                _client.TryFindObject(doomed.Id, out doomedProxy) && _client.TryFindObject(match.Id, out matchProxy) &&
                _client.TryFindObject(hostAvatar.Id, out hostAvatarProxy), "The Client never saw the objects near its avatar.");
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.That(enemyProxy.gameObject.activeSelf && jarProxy.gameObject.activeSelf, Is.True);
            float seenHealth = enemyProxy.GetComponent<EnemyCharacter>().Health;

            Teleport(clientAvatar, new Vector2(-300f, 0f));
            yield return Until(() => !enemyProxy.gameObject.activeSelf && !jarProxy.gameObject.activeSelf, "Far objects still show on the Client.");
            // Fusion may still deliver one change after the exit.
            yield return new WaitForSecondsRealtime(0.5f);
            for (int hit = 0; hit < 3; hit++)
            {
                Hurt(enemy.GetComponent<EnemyCharacter>(), 5f);
                Set(enemy.GetComponent<EnemyCombatAIController>(), "AttackSequence", hit + 1);
                yield return new WaitForSecondsRealtime(0.2f);
            }

            var brokenJar = jar.GetComponent<BreakableObject>();
            brokenJar.ApplyDamage(new DamageRequest(new EntityId(987654), brokenJar.Id, 10000f, DamageType.TrueDamage, Vector2.zero, Vector2.zero,
                _host.Tick.Raw));
            Assert.That((bool)brokenJar.IsDestroyed, Is.True);
            _host.Despawn(doomed);
            NetworkObject late = _host.Spawn(Prefab(_host, EnemyPath), new Vector3(0f, -5f), Quaternion.identity);
            Teleport(hostAvatar, new Vector2(310f, 7f));
            match.GetComponent<NetworkMatchController>().Phase = NetworkMatchController.MatchPhase.InProgress;
            yield return Until(() => matchProxy.GetComponent<NetworkMatchController>().Phase == NetworkMatchController.MatchPhase.InProgress &&
                Vector2.Distance(hostAvatarProxy.transform.position, new Vector2(310f, 7f)) < 1f, "Global state must arrive at any distance.");
            float hostHealth = enemy.GetComponent<EnemyCharacter>().Health;
            Assert.That(hostHealth, Is.LessThan(seenHealth - 10f), "The Host enemy took no damage.");
            Assert.That(enemyProxy.GetComponent<EnemyCharacter>().Health, Is.GreaterThan(hostHealth), "The far enemy still replicates.");
            Assert.That(doomedProxy == null, Is.True, "An enemy that despawned far away left a ghost.");
            Assert.That(_client.TryFindObject(late.Id, out _), Is.False, "A far spawn reached the Client.");

            int attacks = 0;
            enemyProxy.GetComponent<EnemyCombatAIController>().AttackPerformed += _ => attacks++;
            var feedback = enemyProxy.GetComponentInChildren<DamageFeedbackPresenter>(true);
            var damageParticles = enemyProxy.GetComponentInChildren<CharacterDamageParticlePresenter>(true);
            var jarLook = jarProxy.GetComponentInChildren<BreakableDestructionPresenter>(true);
            Teleport(clientAvatar, Vector2.zero);
            yield return Until(() => enemyProxy.gameObject.activeSelf && jarProxy.gameObject.activeSelf, "The objects never returned.");
            for (int frame = 0; frame < 20; frame++)
            {
                Assert.That(enemyProxy.GetComponent<EnemyCharacter>().Health, Is.EqualTo(hostHealth), "It returned with an old state.");
                Assert.That(Get<bool>(feedback, "_isFeedbackActive"), Is.False, "A false hit reaction.");
                Assert.That(Vector2.Angle(enemyProxy.GetComponent<EnemyMovementAIController>().FacingDirection,
                    enemy.GetComponent<EnemyMovementAIController>().FacingDirection), Is.LessThan(ReplicationThrottle.FacingToleranceDegrees + 15f));
                Assert.That(Get<ParticleSystem>(damageParticles, "_damageParticles").particleCount, Is.Zero, "False damage particles.");
                Assert.That((bool)jarProxy.GetComponent<BreakableObject>().IsDestroyed, Is.True);
                if (jarLook != null) Assert.That(Get<BreakableDestructionPresentationState>(jarLook, "_state").IsPlaying, Is.False, "A false explosion.");
                yield return null;
            }

            Assert.That(attacks, Is.Zero, "A false attack.");
            yield return Until(() => _client.TryFindObject(late.Id, out _), "The enemy that spawned far away never arrived.");
            // A reaction shorter than a slow frame starts and ends without being seen.
            typeof(DamageFeedbackPresenter).GetField("_duration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(feedback, 2f);
            bool reacted = false;
            for (int hit = 0; hit < 10 && !reacted; hit++)
            {
                Hurt(enemy.GetComponent<EnemyCharacter>(), 1f);
                for (int frame = 0; frame < 10 && !reacted; frame++)
                {
                    yield return new WaitForEndOfFrame();
                    reacted = Get<bool>(feedback, "_isFeedbackActive");
                }
            }

            Assert.That(reacted, Is.True, "A real hit after the return shows nothing.");
            Assert.That(_exceptions, Is.Empty, string.Join("\n", _exceptions));
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator Spectator_SeesTheSurroundingsOfTheOthers()
        {
            LogAssert.ignoreFailingMessages = true;
            SpawnPlayer(0, _host.LocalPlayer, new Vector2(300f, 0f));
            NetworkObject clientAvatar = SpawnPlayer(1, _client.LocalPlayer, Vector2.zero);
            NetworkObject enemy = _host.Spawn(Prefab(_host, EnemyPath), new Vector3(305f, 0f), Quaternion.identity);
            yield return Until(() => _client.TryFindObject(clientAvatar.Id, out _), "The Client never saw its avatar.");
            yield return new WaitForSecondsRealtime(1f);
            Assert.That(_client.TryFindObject(enemy.Id, out _), Is.False, "A raiding player receives the surroundings of another one.");

            Set(_host.GetPlayerObject(_client.LocalPlayer).GetComponent<NetworkRaidParticipant>(), "State", RaidParticipantState.Defeated);
            yield return Until(() => _client.TryFindObject(enemy.Id, out NetworkObject proxy) && proxy.gameObject.activeSelf,
                "A spectator does not see the enemies around the others.");
            Assert.That(_exceptions, Is.Empty, string.Join("\n", _exceptions));
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator SceneObjects_ThatStartFarAway_AreHiddenUntilTheirStateArrives()
        {
            LogAssert.ignoreFailingMessages = true;
            SpawnPlayer(0, _host.LocalPlayer, new Vector2(300f, 0f));
            NetworkObject clientAvatar = SpawnPlayer(1, _client.LocalPlayer, Vector2.zero);
            yield return Until(() => _client.TryFindObject(clientAvatar.Id, out _), "The Client never saw its avatar.");
            yield return new WaitForSecondsRealtime(0.5f);
            NetworkObject[] all = Object.FindObjectsByType<NetworkObject>(FindObjectsInactive.Include)
                .Where(item => Vector2.Distance(item.transform.position, ScenePosition) < 9f).ToArray();
            Dictionary<string, NetworkObject> onHost = all.Where(item => item.Runner == _host).ToDictionary(item => item.name);
            Dictionary<string, NetworkObject> onClient = all.Where(item => item.Runner != _host).ToDictionary(item => item.name);
            Assert.That(onHost.Count, Is.EqualTo(PeerSceneManager.ScenePrefabs.Length));
            Assert.That(onClient.Keys, Is.EquivalentTo(onHost.Keys));
            Assert.That(onClient.Values.Where(item => item.gameObject.activeInHierarchy).Select(item => item.name), Is.Empty,
                "A scene object without state is visible.");
            foreach (NetworkObject item in onHost.Values)
                if (item.TryGetComponent(out EnemyCharacter enemy)) Hurt(enemy, 5f);

            Teleport(clientAvatar, ScenePosition + new Vector2(0f, 12f));
            yield return Until(() => onClient.Values.All(item => item.gameObject.activeInHierarchy && item.IsValid), "A scene object never appeared.");
            for (int frame = 0; frame < 20; frame++)
            {
                foreach (NetworkObject item in onClient.Values)
                {
                    if (!item.TryGetComponent(out EnemyCharacter enemy)) continue;
                    Assert.That(enemy.Health, Is.EqualTo(onHost[item.name].GetComponent<EnemyCharacter>().Health), item.name);
                    foreach (DamageFeedbackPresenter feedback in item.GetComponentsInChildren<DamageFeedbackPresenter>(true))
                        Assert.That(Get<bool>(feedback, "_isFeedbackActive"), Is.False, $"{item.name}: a false hit reaction.");
                }

                yield return null;
            }

            Assert.That(_exceptions, Is.Empty, string.Join("\n", _exceptions));
        }

        [UnityTest, Timeout(170000)]
        public IEnumerator HostMigration_RestoresWhatWasOutsideTheAreaOfTheNewHost()
        {
            LogAssert.ignoreFailingMessages = true;
            SpawnPlayer(0, _host.LocalPlayer, new Vector2(300f, 0f));
            NetworkObject clientAvatar = SpawnPlayer(1, _client.LocalPlayer, Vector2.zero);
            _host.Spawn(Prefab(_host, MatchPath)).GetComponent<NetworkMatchController>().Phase = NetworkMatchController.MatchPhase.InProgress;
            LootId loot = StackableLoot();
            Drop(_host, new Vector2(4f, 0f), loot, 2);
            NetworkObject far = Drop(_host, new Vector2(300f, 4f), loot, 3);
            yield return Until(() => _client.TryFindObject(clientAvatar.Id, out _), "The Client never saw its avatar.");
            yield return new WaitForSecondsRealtime(1f);
            Assert.That(_client.TryFindObject(far.Id, out _), Is.False, "The far pickup is not outside the area.");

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
            yield return Finish(_client.Shutdown(destroyGameObject: false, shutdownReason: ShutdownReason.HostMigration), "Client shutdown");
            yield return null;

            NetworkRunner resumed = CreatePeer("InterestResumedHost", out PeerSceneManager scenes);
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
            // Fusion keeps the snapshot copies that it handed to the restorer for a moment.
            yield return Until(() => Object.FindObjectsByType<NetworkLootPickup>(FindObjectsInactive.Include).Length == 2, "Two pickups expected.");
            Dictionary<int, Vector2> pickups = Object.FindObjectsByType<NetworkLootPickup>(FindObjectsInactive.Exclude)
                .Where(pickup => pickup.Runner == resumed)
                .ToDictionary(pickup => pickup.Amount, pickup => (Vector2)pickup.transform.position);
            Assert.That(pickups.Keys, Is.EquivalentTo(new[] { 2, 3 }), string.Join("\n", _exceptions));
            Assert.That(Vector2.Distance(pickups[3], new Vector2(300f, 4f)), Is.LessThan(0.01f));
        }

        // Far enough from both avatars.
        private static readonly Vector2 ScenePosition = new(-200f, 0f);
        // Next to the enemies, a trap can kill the weakest one and the Goblin Raider takes the pickup before the test looks.
        private static readonly Vector2 TrapOffset = new(8f, 0f);
        private static readonly Vector2 PickupOffset = new(-8f, 0f);

        /// <summary>Every enemy, container, breakable, trap and pickup prefab in area mode.</summary>
        private static string[] AreaPrefabs() => AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(path => AssetDatabase.LoadAssetAtPath<NetworkObject>(path) is { } prefab &&
                prefab.ObjectInterest == NetworkObjectInterestModes.AreaOfInterest && !prefab.TryGetComponent(out NetworkProjectile _) &&
                !prefab.TryGetComponent(out NetworkLootPickup _))
            .Append("Assets/Prefabs/Loot/LootPickup_HealthPotion.prefab").ToArray();

        // ---- load -----------------------------------------------------------------------------------------------------------

        private NetworkObject SpawnPlayer(int index, PlayerRef owner, Vector2 position)
        {
            Assert.That(RaidParticipantId.TryCreate(index + 1, out RaidParticipantId id), Is.True);
            NetworkRaidParticipant participant = _host.Spawn(Prefab(_host, ParticipantPath), inputAuthority: owner, onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize($"interest-{index}", id,
                    ProgressionBalanceDefaults.InitialCharacterAttributeState, ExperienceCurve.InitialLevel, 0, "interest"))
                .GetComponent<NetworkRaidParticipant>();
            NetworkObject avatar = _host.Spawn(Prefab(_host, PlayerPath), position, Quaternion.identity, owner, (_, instance) =>
                instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            _host.SetPlayerObject(owner, participant.Object);
            return avatar;
        }

        private static void Teleport(NetworkObject target, Vector2 position)
        {
            target.GetComponent<Rigidbody2D>().position = position;
            target.GetComponent<NetworkTransform>().Teleport(position);
        }

        private void Hurt(EnemyCharacter target, float amount) => target.GetComponent<DamageResolver>().Resolve(
            new DamageRequest(new EntityId(987654), target.Id, amount, DamageType.TrueDamage, Vector2.zero, Vector2.zero, _host.Tick.Raw));

        private static NetworkObject Drop(NetworkRunner runner, Vector2 position, LootId loot, int amount) =>
            runner.Spawn(Prefab(runner, PickupPath), position, Quaternion.identity, onBeforeSpawned: (_, instance) =>
                Assert.That(instance.GetComponent<NetworkLootPickup>().TrySetSpawnContentOverride(runner, instance, new LootEntry(loot, amount)), Is.True));

        private static LootId StackableLoot()
        {
            LootDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<GameObject>(PickupPath).GetComponent<NetworkLootPickup>().LootCatalog;
            for (int index = 0; catalog.TryGetByIndex(index, out LootDefinition loot); index++)
                if (loot != null && !EquipmentInstance.IsEquipment(loot)) return loot.LootId;
            throw new AssertionException("No stackable loot.");
        }

        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static T Get<T>(object target, string field) => (T)target.GetType().GetField(field, Any).GetValue(target);

        private static void Set(object target, string property, object value) => target.GetType().GetProperty(property, Any).SetValue(target, value);

        private static NetworkObject Prefab(NetworkRunner runner, string path) =>
            runner.Prefabs.Load(runner.Prefabs.GetId(NetworkObjectGuid.Parse(AssetDatabase.AssetPathToGUID(path))), true);

        // ---- peers ----------------------------------------------------------------------------------------------------------

        private NetworkRunner CreatePeer(string name, out PeerSceneManager scenes)
        {
            var peer = new GameObject(name);
            _objects.Add(peer);
            var runner = peer.AddComponent<NetworkRunner>();
            peer.AddComponent<EntityRegistry>();
            peer.AddComponent<RaidInterestTicker>();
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
            /// <summary>What every peer finds in the scene.</summary>
            public static string[] ScenePrefabs = Array.Empty<string>();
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

                    foreach (string path in ScenePrefabs)
                    {
                        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                        Vector2 position = ScenePosition;
                        if (prefab.TryGetComponent(out BaseTrap _)) position += TrapOffset;
                        if (prefab.TryGetComponent(out NetworkLootPickup _)) position += PickupOffset;
                        SceneManager.MoveGameObjectToScene(Object.Instantiate(prefab, position, Quaternion.identity), loaded);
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
