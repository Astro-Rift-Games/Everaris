#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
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
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Scenario
{
    /// <summary>
    /// TASK-349 S1 and S6 (HacknPlan scope 4: "Estado del Altar autoritativo, igual en todos los peers"): the Altar that the Raid
    /// bootstrap spawns on the Host is the same Altar on a Client, and its reservation, its ritual and its completion replicate.
    /// A real Host peer and a real Client peer run side by side in one process, with the harness of
    /// <c>ProtectiveOrbsAbilityPlayModeTests</c> (Photon room, <c>PeerMode.Multiple</c>, an isolated peer scene). That harness needs
    /// configured Photon connectivity, so, like its precedent, the fixture is Explicit: select it by name to run it.
    /// The Spawn Manager is composed on its own object, not on the Host runner object: on the runner object it would receive the
    /// Client's connection request and refuse it, because this fixture has no match controller or admission token. Its Altar step is
    /// the only part of the bootstrap that runs. The pure rules (cost, maximum, interruption order) are pinned elsewhere; this
    /// fixture proves what a single runner cannot: replication to a second peer, a remote request and a targeted rejection.
    /// Range physics is NOT exercised here: it is covered by the single-runner <c>SocketAltarPlayModeTests</c> and replaced in this fixture
    /// (see <c>MirrorAltarRangeIntoTheDefaultPhysicsWorld</c> for why).
    /// </summary>
    [Explicit("Requires configured Photon connectivity for a real Host + Client room; Single mode rejects connections.")]
    public sealed class SocketAltarReplicationPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string AltarPrefabPath = "Assets/Prefabs/SocketAltar.prefab";
        private const string PeerScenePath = "Assets/Settings/Scenes/URP2DSceneTemplate.unity";
        private const int PointCount = 5;
        private const int TargetSlot = 0;   // plain Chest: its next socket is the first one
        private const int FragmentSlot = 1; // 2 Rune Fragments
        private const int GemSlot = 2;      // 1 Attunement Gem
        private const float WaitSeconds = 20f;

        private static readonly LootId Chest = new("heavy_armor_breastplate");
        private static readonly LootId Fragment = new(SocketAltarRules.FragmentLootId);
        private static readonly LootId AttunementGem = new(SocketAltarRules.AttunementGemLootId);

        private NetworkRunner _host;
        private NetworkRunner _client;
        private ForwardTickDriver _hostDriver;
        private ForwardTickDriver _clientDriver;
        private PeerSceneManager _hostScenes;
        private PeerSceneManager _clientScenes;
        private NetworkSpawnManager _manager;
        private NetworkObject _hostAvatar;
        private NetworkObject _clientAvatarOnHost;
        private NetworkObject _clientAvatarOnClient;
        private NetworkSocketAltar _hostAltar;
        private NetworkSocketAltar _clientAltar;
        private Vector3 _altarPosition;
        private readonly List<SocketAltarOutcomeEvent> _clientEvents = new();
        private readonly List<GameObject> _sceneObjects = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _clientEvents.Clear();
            NetworkProjectConfig config = CloneRunnerConfig(NetworkProjectConfig.Global);
            config.PeerMode = NetworkProjectConfig.PeerModes.Multiple;
            string room = $"task-349-altar-replication-{Guid.NewGuid():N}";
            NetworkSceneInfo scene = PeerSceneInfo();

            var hostObject = new GameObject("SocketAltarReplicationHost");
            _sceneObjects.Add(hostObject);
            _host = hostObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_host);
            hostObject.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_host);
            _hostDriver = hostObject.AddComponent<ForwardTickDriver>();
            _hostScenes = hostObject.AddComponent<PeerSceneManager>();
            Task<StartGameResult> hostStart = _host.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Host,
                Config = config,
                SessionName = room,
                Scene = scene,
                SceneManager = _hostScenes,
                ObjectProvider = hostObject.AddComponent<NetworkObjectProviderDefault>()
            });
            yield return WaitForTask(hostStart, "Host startup");
            Assert.That(hostStart.Result.Ok, Is.True, hostStart.Result.ShutdownReason.ToString());
            yield return WaitUntil(() => _host.IsRunning && !_host.SceneManager.IsBusy, "the Host scene never finished loading");
            Assert.That(_host.IsServer, Is.True);

            // Composed apart from the runner object so it never answers the Client's connection request (see the class summary).
            var managerObject = new GameObject("SocketAltarReplicationSpawnManager");
            _sceneObjects.Add(managerObject);
            _manager = managerObject.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(
                _host, default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, null), Is.True);

            // The Client's proxies of the avatars log the extraction-progress dependency error (as in the Orbs proxy test, which
            // expects it once for its one proxy): the suppression is bounded to the join and the first replication of the avatars.
            LogAssert.ignoreFailingMessages = true;
            var clientObject = new GameObject("SocketAltarReplicationClient");
            _sceneObjects.Add(clientObject);
            _client = clientObject.AddComponent<NetworkRunner>();
            clientObject.AddComponent<EntityRegistry>();
            _clientDriver = clientObject.AddComponent<ForwardTickDriver>();
            _clientScenes = clientObject.AddComponent<PeerSceneManager>();
            Task<StartGameResult> clientStart = _client.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Client,
                SessionName = room,
                Config = CloneRunnerConfig(config),
                EnableClientSessionCreation = false,
                Scene = scene,
                SceneManager = _clientScenes,
                ObjectProvider = clientObject.AddComponent<NetworkObjectProviderDefault>()
            });
            yield return WaitForTask(clientStart, "Client startup");
            Assert.That(clientStart.Result.Ok, Is.True, clientStart.Result.ShutdownReason.ToString());
            yield return WaitUntil(() => _client.IsRunning && !_client.SceneManager.IsBusy, "the Client scene never finished loading");
            yield return WaitUntil(() => _host.IsPlayerValid(_client.LocalPlayer), "the Host never saw the Client join");
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            try
            {
                yield return ShutdownRunner(_client, _clientScenes);
                yield return ShutdownRunner(_host, _hostScenes);
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
                foreach (GameObject sceneObject in _sceneObjects)
                {
                    if (sceneObject != null) Object.Destroy(sceneObject);
                }

                _sceneObjects.Clear();
                _host = null;
                _client = null;
                _manager = null;
                _hostAltar = null;
                _clientAltar = null;
            }
        }

        // ---- the spawned Altar is the same Altar on every peer --------------------------------------------------------------

        [UnityTest]
        public IEnumerator PassingRoll_ClientSeesTheSameSingleAvailableAltarAtTheSamePlace()
        {
            yield return BeginRaid(altarPasses: true);

            List<NetworkSocketAltar> onHost = AltarsOf(_host);
            List<NetworkSocketAltar> onClient = AltarsOf(_client);
            Assert.That(onHost.Count, Is.EqualTo(1), "The Host holds exactly one Altar.");
            Assert.That(onClient.Count, Is.EqualTo(1), "The Client holds exactly one Altar.");
            Assert.That(_clientAltar.Object.Id, Is.EqualTo(_hostAltar.Object.Id), "Both peers name the same NetworkObject.");
            Assert.That(Vector3.Distance(_hostAltar.transform.position, _altarPosition), Is.LessThan(0.01f),
                "The Host spawned the Altar at the point the rule chose.");
            Assert.That(Vector3.Distance(_clientAltar.transform.position, _hostAltar.transform.position), Is.LessThan(0.01f),
                "The Client sees the Altar where the Host spawned it.");
            Assert.That(_hostAltar.HasStateAuthority, Is.True);
            Assert.That(_clientAltar.HasStateAuthority, Is.False, "A Client never holds State Authority over the Altar.");
            Assert.That(_clientAltar.IsSpent, Is.False, "\"activo desde el inicio\" on the Client.");
            Assert.That(_clientAltar.IsReserved, Is.False, "\"activo desde el inicio\" on the Client.");
            Assert.That(_clientAltar.PromptState, Is.EqualTo(SocketAltarPromptState.Available));
        }

        [UnityTest]
        public IEnumerator FailingRoll_NeitherPeerHasAnAltar()
        {
            yield return BeginRaid(altarPasses: false);

            // Both peers have fully replicated the Host's players by now: a missing Altar is not just a late one.
            yield return WaitTicks(_client, 30);
            Assert.That(AltarsOf(_host), Is.Empty);
            Assert.That(AltarsOf(_client), Is.Empty);
        }

        // ---- the reservation is visible remotely ---------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator HostRitual_ClientSeesTheReservation_AndItsOwnRequestIsRejectedAsReserved()
        {
            yield return BeginRaid(altarPasses: true);
            SocketAltarRitualRequest request = BackpackRequest(TargetSlot);

            yield return OnPeer(_host, _hostDriver, () => Assert.That(_hostAltar.TryRequestRitual(_hostAvatar, request), Is.True));
            yield return WaitUntil(() => _clientAltar.IsReserved, "the Client never saw the Host's reservation");

            Assert.That(_clientAltar.OccupantAvatarId, Is.EqualTo(_hostAvatar.Id), "The Client sees who holds the Altar.");
            Assert.That(_clientAltar.PromptState, Is.EqualTo(SocketAltarPromptState.Reserved));
            Assert.That(_clientAltar.PromptText, Is.EqualTo(SocketAltarText.Prompt(SocketAltarPromptState.Reserved)),
                "The Client's prompt reads \"in use\".");
            Assert.That(_clientAltar.IsSpent, Is.False);

            // The remote path: a Client request reaches State Authority by RPC and the answer comes back to that Client alone.
            _clientEvents.Clear();
            yield return OnPeer(_client, _clientDriver, () =>
                Assert.That(_clientAltar.TryRequestRitual(_clientAvatarOnClient, request), Is.True, "the request never left the Client"));
            yield return WaitUntil(() => _clientEvents.Exists(e => e.Kind == SocketAltarOutcomeKind.Rejected),
                "the Client never heard the rejection");

            SocketAltarOutcomeEvent rejected = _clientEvents.Find(e => e.Kind == SocketAltarOutcomeKind.Rejected);
            Assert.That(rejected.Reason, Is.EqualTo(SocketAltarOutcomeReason.Reserved));
            Assert.That(rejected.Player, Is.EqualTo(_client.LocalPlayer));
            Assert.That(_hostAltar.OccupantAvatarId, Is.EqualTo(_hostAvatar.Id), "The Host's ritual keeps the reservation.");
            Assert.That(_clientEvents.FindAll(e => e.Kind == SocketAltarOutcomeKind.Rejected).Count, Is.EqualTo(1),
                "One request, one rejection.");
            Assert.That(Slot(_clientAvatarOnClient, FragmentSlot).Quantity, Is.EqualTo(2), "A rejected request consumes nothing.");
        }

        // ---- completion replicates -------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator HostRitualCompletes_ClientSeesSpentAndObservesTheOutcomeOnce_AndALaterRequestIsRejectedAsSpent()
        {
            yield return BeginRaid(altarPasses: true);
            SocketAltarRitualRequest request = BackpackRequest(TargetSlot);

            yield return OnPeer(_host, _hostDriver, () => Assert.That(_hostAltar.TryRequestRitual(_hostAvatar, request), Is.True));
            yield return WaitUntil(() => _clientAltar.IsSpent, "the Client never saw the Altar spent", WaitSeconds + 10f);

            Assert.That(_clientAltar.IsReserved, Is.False, "Completion releases the reservation on the Client too.");
            Assert.That(_clientAltar.PromptState, Is.EqualTo(SocketAltarPromptState.Spent));
            yield return WaitUntil(() => _clientEvents.Exists(e => e.Kind == SocketAltarOutcomeKind.Completed),
                "the Client never observed the completed outcome");
            yield return WaitTicks(_client, 40);
            Assert.That(_clientEvents.FindAll(e => e.Kind == SocketAltarOutcomeKind.Completed).Count, Is.EqualTo(1),
                "The Client observes the completion exactly once.");
            Assert.That(_clientEvents.Find(e => e.Kind == SocketAltarOutcomeKind.Completed).Player, Is.EqualTo(_host.LocalPlayer));

            _clientEvents.Clear();
            yield return OnPeer(_client, _clientDriver, () =>
                Assert.That(_clientAltar.TryRequestRitual(_clientAvatarOnClient, request), Is.True, "the request never left the Client"));
            yield return WaitUntil(() => _clientEvents.Exists(e => e.Kind == SocketAltarOutcomeKind.Rejected),
                "the Client never heard the rejection");
            Assert.That(_clientEvents.Find(e => e.Kind == SocketAltarOutcomeKind.Rejected).Reason, Is.EqualTo(SocketAltarOutcomeReason.Spent));
            Assert.That(_hostAltar.IsReserved, Is.False, "A spent Altar is never reserved again.");
            Assert.That(Slot(_clientAvatarOnClient, FragmentSlot).Quantity, Is.EqualTo(2), "A rejected request consumes nothing.");
        }

        // ---- a ritual requested by the Client -------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator ClientRequestedRitual_IsAccepted_Completes_AndTheClientBackpackShowsTheSocketAndTheCost()
        {
            yield return BeginRaid(altarPasses: true);
            Assert.That(Socketed(_clientAvatarOnClient, TargetSlot), Is.Zero, "fixture: the Client's chest starts without sockets");

            yield return OnPeer(_client, _clientDriver, () =>
                Assert.That(_clientAltar.TryRequestRitual(_clientAvatarOnClient, BackpackRequest(TargetSlot)), Is.True,
                    "the request never left the Client"));
            yield return WaitUntil(() => _hostAltar.IsReserved, "State Authority never accepted the Client's request");

            Assert.That(_hostAltar.OccupantAvatarId, Is.EqualTo(_clientAvatarOnHost.Id), "The Client's avatar holds the reservation.");
            Assert.That(_hostAltar.OccupantPlayer, Is.EqualTo(_client.LocalPlayer));
            yield return WaitUntil(() => _clientAltar.IsReserved, "the Client never saw its own reservation");
            Assert.That(Slot(_clientAvatarOnClient, FragmentSlot).Quantity, Is.EqualTo(2), "Nothing is consumed until the ritual finishes.");

            yield return WaitUntil(() => _clientAltar.IsSpent, "the Client's ritual never completed", WaitSeconds + 10f);
            yield return WaitUntil(() => Socketed(_clientAvatarOnClient, TargetSlot) == 1, "the Client's chest never showed the new socket");

            Assert.That(Slot(_clientAvatarOnClient, FragmentSlot).IsEmpty, Is.True, "Exactly the two fragments leave the Client's backpack.");
            Assert.That(Slot(_clientAvatarOnClient, GemSlot).IsEmpty, Is.True, "Exactly the Attunement Gem leaves the Client's backpack.");
            Assert.That(Slot(_hostAvatar, FragmentSlot).Quantity, Is.EqualTo(2), "The Host's player pays nothing for the Client's ritual.");
            Assert.That(Slot(_hostAvatar, GemSlot).Quantity, Is.EqualTo(1));
            Assert.That(Socketed(_hostAvatar, TargetSlot), Is.Zero);
            yield return WaitUntil(() => _clientEvents.Exists(e => e.Kind == SocketAltarOutcomeKind.Completed),
                "the Client never observed the completed outcome");
            Assert.That(_clientEvents.Find(e => e.Kind == SocketAltarOutcomeKind.Completed).Player, Is.EqualTo(_client.LocalPlayer));
        }

        // ---- fixture ---------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Runs the Host's Altar bootstrap step with a seed whose roll passes (or fails), puts one player per peer next to the
        /// Altar's place, gives both a backpack and waits until the Client has replicated what the Host holds.
        /// </summary>
        private IEnumerator BeginRaid(bool altarPasses)
        {
            Transform[] points = CreatePoints(PointCount);
            ulong seed = SocketAltarSpawnSeeds.Find(altarPasses, PointCount, out int expectedIndex, requireNonZeroIndex: altarPasses);
            SetAltarPrefab();
            var groups = new List<SpawnGroupDefinition>
            {
                new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = points, Amount = 1 }
            };
            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, seed), Is.True, "The Raid bootstrap must succeed.");
            _altarPosition = altarPasses ? points[expectedIndex].position : Vector3.zero;

            LootDefinitionCatalog catalog = Load(PlayerGuid).GetComponent<PlayerLootReceiver>().LootCatalog;
            yield return SpawnPlayer(1, _host.LocalPlayer, _altarPosition + Vector3.left, catalog, avatar => _hostAvatar = avatar);
            yield return SpawnPlayer(2, _client.LocalPlayer, _altarPosition + Vector3.down, catalog, avatar => _clientAvatarOnHost = avatar);

            yield return WaitUntil(() => _client.TryFindObject(_hostAvatar.Id, out _) &&
                _client.TryFindObject(_clientAvatarOnHost.Id, out _), "the Client never replicated the players");
            Assert.That(_client.TryFindObject(_clientAvatarOnHost.Id, out _clientAvatarOnClient), Is.True);
            yield return WaitUntil(() => !Slot(_clientAvatarOnClient, GemSlot).IsEmpty,
                "the Client never replicated its own backpack");
            LogAssert.ignoreFailingMessages = false;

            if (!altarPasses) yield break;

            yield return WaitUntil(() => AltarsOf(_host).Count == 1 && AltarsOf(_client).Count == 1,
                "the Altar never existed on both peers");
            _hostAltar = AltarsOf(_host)[0];
            _clientAltar = AltarsOf(_client)[0];
            _clientAltar.OutcomeObserved += _clientEvents.Add;
            yield return WaitUntil(() => _clientAltar.IsReady && Vector3.Distance(_clientAltar.transform.position, _altarPosition) < 0.01f,
                "the Client's Altar never became ready at the Host's position");
            MirrorAltarRangeIntoTheDefaultPhysicsWorld();
        }

        private IEnumerator SpawnPlayer(int participantValue, PlayerRef player, Vector3 position, LootDefinitionCatalog catalog,
            Action<NetworkObject> onAvatar)
        {
            Assert.That(RaidParticipantId.TryCreate(participantValue, out RaidParticipantId participantId), Is.True);
            NetworkRaidParticipant participant = _host.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize($"altar-replication-{participantValue}", participantId,
                    ProgressionBalanceDefaults.InitialCharacterAttributeState, ExperienceCurve.InitialLevel, 0, "altar-replication-test"))
                .GetComponent<NetworkRaidParticipant>();
            NetworkObject avatar = _host.Spawn(Load(PlayerGuid), position, Quaternion.identity, player, onBeforeSpawned: (_, instance) =>
                instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            onAvatar(avatar);
            yield return null;

            PlayerLootReceiver receiver = avatar.GetComponent<PlayerLootReceiver>();
            Assert.That(receiver.HasStateAuthority, Is.True);
            var loadout = new List<LootEntry>
            {
                new(Chest, 1, isEquipmentUnit: true),
                new(Fragment, 2),
                new(AttunementGem, 1)
            };
            yield return OnPeer(_host, _hostDriver, () =>
                Assert.That(receiver.TryInitializeRaidLoadout(loadout, participantId, out string error), Is.True, error));
            Assert.That(catalog.TryGetIndex(Chest, out int chestIndex), Is.True);
            Assert.That(Slot(avatar, TargetSlot).CatalogIndex, Is.EqualTo(chestIndex), "fixture layout: the target chest");
            Assert.That(Slot(avatar, FragmentSlot).Quantity, Is.EqualTo(2), "fixture layout: two Rune Fragments");
            Assert.That(Slot(avatar, GemSlot).Quantity, Is.EqualTo(1), "fixture layout: one Attunement Gem");
        }

        private void SetAltarPrefab()
        {
            string guid = AssetDatabase.AssetPathToGUID(AltarPrefabPath);
            Assert.That(guid, Is.Not.Empty, AltarPrefabPath);
            FieldInfo field = typeof(NetworkSpawnManager).GetField("_socketAltarPrefab", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "_socketAltarPrefab");
            field.SetValue(_manager, new NetworkPrefabRef(guid));
        }

        private Transform[] CreatePoints(int count)
        {
            var holder = new GameObject("Altar points");
            _sceneObjects.Add(holder);
            var points = new Transform[count];
            for (int index = 0; index < count; index++)
            {
                points[index] = new GameObject($"Point {index}").transform;
                points[index].SetParent(holder.transform, false);
                points[index].position = new Vector3(40f * index + 5f, -25f * index - 5f, 0f);
            }

            return points;
        }

        private static List<NetworkSocketAltar> AltarsOf(NetworkRunner runner)
        {
            var altars = new List<NetworkSocketAltar>();
            foreach (NetworkSocketAltar altar in Object.FindObjectsByType<NetworkSocketAltar>(FindObjectsSortMode.None))
            {
                if (altar.Runner == runner && altar.Object != null && altar.Object.IsValid) altars.Add(altar);
            }

            return altars;
        }

        /// <summary>
        /// Range physics is deliberately replaced here. <c>Physics2DInteractionTargetQuery</c> reads the default Physics2D world, but
        /// with <c>PeerMode.Multiple</c> each runner owns an isolated physics scene (Fusion creates it with its own Physics2D), so the
        /// Host's Altar collider is invisible to the query: a probe at 1.04 units from the Altar found 0 hits. The real game runs one
        /// runner per process and is not affected. This fixture proves replication and remote requests; range physics is covered by
        /// the single-runner <c>SocketAltarPlayModeTests</c>. A trigger collider that mirrors the Altar's is placed in the default
        /// world and registered to the Altar's own entity in the Host's registry (public API, no production change), so the unchanged
        /// query reaches the Altar exactly as it would in the game.
        /// </summary>
        private void MirrorAltarRangeIntoTheDefaultPhysicsWorld()
        {
            BoxCollider2D real = null;
            foreach (BoxCollider2D candidate in _hostAltar.GetComponentsInChildren<BoxCollider2D>())
            {
                if (candidate.isTrigger) real = candidate;
            }

            Assert.That(real, Is.Not.Null, "The Altar prefab must carry its trigger collider.");
            var mirror = new GameObject("Altar range mirror");
            _sceneObjects.Add(mirror);
            mirror.layer = real.gameObject.layer;
            mirror.transform.position = real.bounds.center;
            BoxCollider2D box = mirror.AddComponent<BoxCollider2D>();
            box.isTrigger = true;
            box.size = real.bounds.size;
            Assert.That(_host.GetComponent<EntityRegistry>().TryRegisterEntity(_hostAltar.Id, _hostAltar, new Collider2D[] { box }), Is.True,
                "The Host's registry must accept the mirror collider for the Altar entity.");
            Physics2D.SyncTransforms();
        }

        private static SocketAltarRitualRequest BackpackRequest(int target)
        {
            Assert.That(SocketAltarRitualRequest.TryCreate(false, target, (int)SocketAltarPaymentKind.Materials, -1,
                out SocketAltarRitualRequest request), Is.True);
            return request;
        }

        private static LootInventorySlot Slot(NetworkObject avatar, int index)
        {
            Assert.That(avatar.GetComponent<PlayerLootReceiver>().TryGetInventorySlot(index, out LootInventorySlot slot), Is.True);
            return slot;
        }

        /// <summary>Sockets of the chest in a backpack slot, read from the replicated record.</summary>
        private static int Socketed(NetworkObject avatar, int index)
        {
            PlayerLootReceiver receiver = avatar.GetComponent<PlayerLootReceiver>();
            Assert.That(receiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData record), Is.True);
            Assert.That(record.TryResolve(GemSocketPieceKind.Chest, receiver.LootCatalog, out GemSocketSet sockets, out _, out string error),
                Is.True, error);
            return sockets.Count;
        }

        private NetworkObject Load(string guid) =>
            _host.Config.PrefabTable.Load(_host.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        /// <summary>Runs <paramref name="action"/> inside one simulation tick of <paramref name="runner"/> and rethrows what it threw.</summary>
        private static IEnumerator OnPeer(NetworkRunner runner, ForwardTickDriver driver, Action action)
        {
            driver.ClearException();
            driver.PendingAction = _ => action();
            yield return WaitUntil(() => driver.PendingAction == null, $"no simulation tick of the {runner.GameMode} ran the test action");
            Assert.That(driver.LastException, Is.Null, driver.LastException?.ToString());
        }

        private static IEnumerator WaitTicks(NetworkRunner runner, int count)
        {
            int until = runner.Tick.Raw + count;
            yield return WaitUntil(() => runner.Tick.Raw >= until, "the simulation did not advance");
        }

        private static IEnumerator WaitUntil(Func<bool> condition, string failure, float seconds = WaitSeconds)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(condition(), Is.True, $"Timed out after {seconds} seconds: {failure}.");
        }

        private static IEnumerator WaitForTask(Task task, string operation)
        {
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(task.IsCompleted, Is.True, $"Timed out after 60 seconds: {operation}.");
            task.GetAwaiter().GetResult();
        }

        private static IEnumerator ShutdownRunner(NetworkRunner runner, PeerSceneManager scenes)
        {
            if (runner == null) yield break;
            if (scenes != null) yield return WaitUntil(() => scenes == null || !scenes.HasPendingSceneWork, "scene work never settled", 60f);
            if (runner.IsRunning) yield return WaitForTask(runner.Shutdown(destroyGameObject: false), $"{runner.name} shutdown");
        }

        private static NetworkSceneInfo PeerSceneInfo()
        {
            var scene = new NetworkSceneInfo();
            scene.AddSceneRef(SceneRef.FromPath(PeerScenePath), LoadSceneMode.Additive, LocalPhysicsMode.None, true);
            return scene;
        }

        private static NetworkProjectConfig CloneRunnerConfig(NetworkProjectConfig source)
        {
            // Same shallow clone as the Orbs fixture: only PeerMode changes and the loaded prefab table is preserved.
            MethodInfo clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
            return (NetworkProjectConfig)clone.Invoke(source, null);
        }

        /// <summary>
        /// Runs one test action in the first forward tick of its runner. A Client also executes <c>FixedUpdateNetwork</c> while it
        /// resimulates, and an RPC raised there is not invokable (<see cref="RpcLocalInvokeResult.NotInvokableDuringResim"/>), so the
        /// action must wait for a forward tick, the stage in which a real peer sends.
        /// </summary>
        private sealed class ForwardTickDriver : SimulationBehaviour
        {
            public Action<NetworkRunner> PendingAction { get; set; }
            public Exception LastException { get; private set; }

            public override void FixedUpdateNetwork()
            {
                Action<NetworkRunner> action = PendingAction;
                if (action == null || !Runner.IsForward) return;
                PendingAction = null;
                try
                {
                    action(Runner);
                }
                catch (Exception exception)
                {
                    LastException = exception;
                }
            }

            public void ClearException() => LastException = null;
        }

        /// <summary>Loads the shipped peer scene into Fusion's isolated peer scene, as the Orbs fixture does.</summary>
        private sealed class PeerSceneManager : NetworkSceneManagerDefault
        {
            private int _activeSceneLoads;
            public bool HasPendingSceneWork => _activeSceneLoads != 0;

            protected override IEnumerator LoadSceneCoroutine(SceneRef sceneRef, NetworkLoadSceneParameters sceneParams)
            {
                _activeSceneLoads++;
                try
                {
                    Assert.That(sceneRef.IsPath(PeerScenePath), Is.True);
                    Runner.InvokeSceneLoadStart(sceneRef);
                    Scene loadedScene;
                    using (MakeLoadingScope())
                    {
                        yield return EditorSceneManager.LoadSceneAsyncInPlayMode(PeerScenePath,
                            new LoadSceneParameters(LoadSceneMode.Additive, LocalPhysicsMode.None));
                        loadedScene = SceneManager.GetSceneByPath(PeerScenePath);
                        Assert.That(loadedScene.IsValid() && loadedScene.isLoaded, Is.True);
                        MarkSceneAsOwned(sceneRef, loadedScene);
                        foreach (GameObject root in loadedScene.GetRootGameObjects()) root.SetActive(false);
                    }

                    yield return base.OnSceneLoaded(sceneRef, loadedScene, sceneParams);
                }
                finally
                {
                    _activeSceneLoads--;
                }
            }
        }
    }
}
#endif
