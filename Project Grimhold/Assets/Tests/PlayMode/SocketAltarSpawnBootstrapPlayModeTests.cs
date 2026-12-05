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
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Scenario
{
    /// <summary>
    /// TASK-349 S1 (Doc 25 section 7: "Probabilidad de aparición: 15% por Dungeon, máximo uno, ubicación válida aleatoria; activo
    /// desde el inicio."): the Altar step is part of the real initial Raid bootstrap. These tests run
    /// <see cref="NetworkSpawnManager.TryExecuteInitialRaidBootstrap"/> itself, not the step through a seam, so deleting the step's call
    /// from the bootstrap fails them. The state the bootstrap requires is composed by the manager's own public pipeline: a Fresh
    /// session manager bound to a real <c>NetworkMatchController</c> in Starting, and a scene prepared by
    /// <c>OnSceneLoadStart</c> and <c>OnSceneLoadDone</c> from a real <see cref="NetworkSpawnSceneConfiguration"/> (a Solo launch,
    /// one player spawn point and one Altar group). The only seam is <c>Test_SetLootSessionSeed</c>, which fixes the seed the
    /// bootstrap would draw from the system RNG, before the bootstrap runs. One single-peer runner: it does not prove Host Migration.
    /// </summary>
    public sealed class SocketAltarSpawnBootstrapPlayModeTests
    {
        private const string AltarPrefabPath = "Assets/Prefabs/SocketAltar.prefab";
        private const string MatchControllerPrefabPath = "Assets/Prefabs/NetworkMatchController.prefab";
        private const int PointCount = 5;

        // OnSceneLoadStart raises the manager's generation from 0 to 1, and the bootstrap derives the Altar seed with it.
        private const int SceneGenerationOfTheFirstLoad = 1;

        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private NetworkMatchController _match;
        private Transform[] _altarPoints;
        private readonly List<GameObject> _sceneObjects = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var runnerObject = new GameObject(nameof(SocketAltarSpawnBootstrapPlayModeTests));
            _sceneObjects.Add(runnerObject);
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _runner.ProvideInput = false;
            runnerObject.AddComponent<EntityRegistry>();
            _manager = runnerObject.AddComponent<NetworkSpawnManager>();

            Assert.That(RaidCode.TryParse("123456", out RaidCode code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out RaidTeamId team), Is.True);
            var profile = new ProfileId("59595959595959595959595959595959");
            Assert.That(RaidLaunchContext.TryCreate(code, profile, new[] { new RaidLaunchParticipant(profile, team) }, profile, 1,
                out RaidLaunchContext launch), Is.True);
            Assert.That(_manager.InitializeForRunner(
                _runner, default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-349-altar-bootstrap-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            Assert.That(_runner.IsServer, Is.True);
            // Let any scene callback of the runner's own start settle before the scene pipeline below runs by hand.
            for (int frame = 0; frame < 3; frame++) yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            foreach (GameObject sceneObject in _sceneObjects)
            {
                if (sceneObject != null) Object.DestroyImmediate(sceneObject);
            }

            _sceneObjects.Clear();
            _runner = null;
            _manager = null;
            _match = null;
            _altarPoints = null;
        }

        [UnityTest]
        public IEnumerator Bootstrap_WithAPassingSeed_SpawnsExactlyOneAltarAtTheDecidedPoint()
        {
            // A point other than the first proves the position comes from the decision and not from "the first marker".
            ulong seed = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out int expectedIndex, requireNonZeroIndex: true,
                sceneGeneration: SceneGenerationOfTheFirstLoad);
            PrepareStartingRaid(seed);

            Assert.That(_manager.TryExecuteInitialRaidBootstrap(out string failure), Is.True, failure);
            yield return null;

            Assert.That(_manager.HasCompletedInitialRaidBootstrap, Is.True);
            NetworkSocketAltar altar = ExactlyOneAltar();
            Assert.That(Vector3.Distance(altar.transform.position, _altarPoints[expectedIndex].position), Is.LessThan(0.01f),
                $"The bootstrap's Altar belongs at point {expectedIndex} ({_altarPoints[expectedIndex].position}) but is at {altar.transform.position}.");
            Assert.That(altar.HasStateAuthority, Is.True);
            Assert.That(altar.IsReady, Is.True, "The Altar must be registered with the runner.");
            Assert.That(altar.IsSpent, Is.False, "\"activo desde el inicio\".");
            Assert.That(altar.IsReserved, Is.False, "\"activo desde el inicio\".");
        }

        [UnityTest]
        public IEnumerator Bootstrap_WithAFailingSeed_CompletesWithoutAnAltar_AndASeedThatWouldPassLaterChangesNothing()
        {
            ulong failing = SocketAltarSpawnSeeds.Find(passes: false, PointCount, out _, sceneGeneration: SceneGenerationOfTheFirstLoad);
            PrepareStartingRaid(failing);

            Assert.That(_manager.TryExecuteInitialRaidBootstrap(out string failure), Is.True, failure);
            yield return null;
            Assert.That(_manager.HasCompletedInitialRaidBootstrap, Is.True, "A roll that fails is not a bootstrap failure.");
            Assert.That(CountAltars(), Is.Zero);

            // The Raid already rolled: another seed, and another attempt, never roll again.
            ulong passing = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out _, sceneGeneration: SceneGenerationOfTheFirstLoad);
            _manager.Test_SetLootSessionSeed(passing);
            Assert.That(_manager.TryExecuteInitialRaidBootstrap(out _), Is.False);
            yield return null;
            Assert.That(CountAltars(), Is.Zero);
        }

        [UnityTest]
        public IEnumerator SecondBootstrapAttempt_InTheSameRaid_AddsNothing()
        {
            ulong seed = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out _, sceneGeneration: SceneGenerationOfTheFirstLoad);
            PrepareStartingRaid(seed);
            Assert.That(_manager.TryExecuteInitialRaidBootstrap(out string failure), Is.True, failure);
            yield return null;
            NetworkSocketAltar first = ExactlyOneAltar();
            Vector3 firstPosition = first.transform.position;

            Assert.That(_manager.TryExecuteInitialRaidBootstrap(out string second), Is.False, "The bootstrap runs once per Raid.");
            Assert.That(second, Does.Contain("already"));
            // A different passing seed would choose its own point if the second attempt rolled again.
            ulong otherSeed = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out _, skipSeed: seed,
                sceneGeneration: SceneGenerationOfTheFirstLoad);
            _manager.Test_SetLootSessionSeed(otherSeed);
            Assert.That(_manager.TryExecuteInitialRaidBootstrap(out _), Is.False);
            yield return null;

            NetworkSocketAltar still = ExactlyOneAltar();
            Assert.That(still, Is.SameAs(first), "The Altar of the Raid is never replaced.");
            Assert.That(Vector3.Distance(still.transform.position, firstPosition), Is.LessThan(0.01f));
        }

        // ---- fixture ---------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Brings the manager to the state the bootstrap requires: scene prepared, match controller bound and in Starting, and the
        /// Raid's loot session seed fixed to <paramref name="lootSessionSeed"/>.
        /// </summary>
        private void PrepareStartingRaid(ulong lootSessionSeed)
        {
            string guid = AssetDatabase.AssetPathToGUID(AltarPrefabPath);
            Assert.That(guid, Is.Not.Empty, AltarPrefabPath);
            FieldInfo prefabField = typeof(NetworkSpawnManager).GetField("_socketAltarPrefab", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(prefabField, Is.Not.Null, "_socketAltarPrefab");
            prefabField.SetValue(_manager, new NetworkPrefabRef(guid));

            NetworkSpawnSceneConfiguration config = CreateSceneConfiguration();
            _manager.OnSceneLoadStart(_runner);
            _manager.OnSceneLoadDone(_runner);
            Assert.That(_manager.IsScenePrepared, Is.True, "The scene pipeline must accept the test configuration.");
            Assert.That(config.gameObject.scene, Is.EqualTo(SceneManager.GetActiveScene()));

            var prefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(MatchControllerPrefabPath);
            Assert.That(prefab, Is.Not.Null, MatchControllerPrefabPath);
            _match = _runner.Spawn(prefab, Vector3.zero, Quaternion.identity).GetComponent<NetworkMatchController>();
            Assert.That(_match, Is.Not.Null);
            Assert.That(_manager.MatchController, Is.SameAs(_match), "Spawning the match controller binds it to the manager.");
            Assert.That(_match.Phase, Is.EqualTo(NetworkMatchController.MatchPhase.WaitingForPlayers));
            _match.Phase = NetworkMatchController.MatchPhase.Starting;

            _manager.Test_SetLootSessionSeed(lootSessionSeed);
        }

        /// <summary>A Required configuration with one player spawn point (a Solo launch) and one Altar group of several points.</summary>
        private NetworkSpawnSceneConfiguration CreateSceneConfiguration()
        {
            var root = new GameObject("Altar bootstrap scene configuration");
            _sceneObjects.Add(root);
            Transform playerPoint = new GameObject("Player spawn point").transform;
            playerPoint.SetParent(root.transform, false);
            playerPoint.position = new Vector3(-50f, -50f, 0f);

            _altarPoints = new Transform[PointCount];
            for (int index = 0; index < PointCount; index++)
            {
                _altarPoints[index] = new GameObject($"Altar point {index}").transform;
                _altarPoints[index].SetParent(root.transform, false);
                _altarPoints[index].position = new Vector3(30f * index + 5f, -17f * index - 5f, 0f);
            }

            var config = root.AddComponent<NetworkSpawnSceneConfiguration>();
            SetField(config, "_playerSpawnAreas", new[] { new PlayerSpawnAreaDefinition(new[] { playerPoint }) });
            SetField(config, "_spawnGroups", new[]
            {
                new SpawnGroupDefinition { Group = SpawnGroupType.SocketAltar, SpawnPoints = _altarPoints, Amount = 1 }
            });
            Assert.That(config.Validate(out string error), Is.True, error);
            return config;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }

        private static int CountAltars() =>
            Object.FindObjectsByType<NetworkSocketAltar>(FindObjectsSortMode.None).Length;

        private static NetworkSocketAltar ExactlyOneAltar()
        {
            NetworkSocketAltar[] altars = Object.FindObjectsByType<NetworkSocketAltar>(FindObjectsSortMode.None);
            Assert.That(altars.Length, Is.EqualTo(1), "A Raid holds at most one Altar and this roll passed.");
            return altars[0];
        }
    }
}
#endif
