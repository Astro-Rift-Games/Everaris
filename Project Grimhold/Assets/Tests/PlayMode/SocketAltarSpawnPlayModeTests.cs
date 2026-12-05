#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using Fusion;
using NUnit.Framework;
using Spawning;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Scenario
{
    /// <summary>
    /// TASK-349 S1 (Doc 25 section 7: "Probabilidad de aparición: 15% por Dungeon, máximo uno, ubicación válida aleatoria; activo
    /// desde el inicio."): the Raid bootstrap really spawns the Altar. The pure decision is pinned in
    /// <c>SocketAltarSpawnRulesTests</c>; these tests run the Altar step of <see cref="NetworkSpawnManager"/>'s initial bootstrap
    /// (the method the bootstrap itself calls, through its one testing seam) on a real single-peer runner, so a step that spawns
    /// nothing, spawns at the wrong point, spawns twice or fails the bootstrap is caught. They do NOT run the whole bootstrap
    /// (match phase, scene preparation and participants) nor prove that a resumed Host Migration manager never rolls: that guard is
    /// the bootstrap's own state check, pinned in <c>SocketAltarSpawnRulesTests</c>.
    /// </summary>
    public sealed class SocketAltarSpawnPlayModeTests
    {
        private const string AltarPrefabPath = "Assets/Prefabs/SocketAltar.prefab";
        private const string ManagerAltarPrefabField = "_socketAltarPrefab";
        private const int PointCount = 5;

        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private readonly List<GameObject> _sceneObjects = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(SocketAltarSpawnPlayModeTests));
            _sceneObjects.Add(holder);
            _runner = holder.AddComponent<NetworkRunner>();
            _runner.ProvideInput = false;
            holder.AddComponent<EntityRegistry>();
            _manager = holder.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(
                _runner, default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, null), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-349-altar-spawn-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            Assert.That(_runner.IsServer, Is.True);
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
        }

        // ---- the roll passes ----------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator PassingRoll_SpawnsExactlyOneUsableAltarAtTheChosenPoint()
        {
            SetAltarPrefab();
            Transform[] points = CreatePoints(PointCount);
            List<SpawnGroupDefinition> groups = AltarGroups(points);
            // A point other than the first proves the position comes from the rule and not from "the first marker".
            ulong seed = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out int expectedIndex, requireNonZeroIndex: true);

            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, seed), Is.True, "The Raid bootstrap must succeed.");
            yield return null;

            NetworkSocketAltar altar = ExactlyOneAltar();
            Assert.That(Vector3.Distance(altar.transform.position, points[expectedIndex].position), Is.LessThan(0.01f),
                $"The Altar belongs at point {expectedIndex} ({points[expectedIndex].position}) but is at {altar.transform.position}.");
            Assert.That(altar.HasStateAuthority, Is.True);
            Assert.That(altar.IsReady, Is.True, "The Altar must be registered with the runner once it spawned.");
            Assert.That(altar.IsSpent, Is.False, "\"activo desde el inicio\": the Altar is not spent.");
            Assert.That(altar.IsReserved, Is.False, "\"activo desde el inicio\": nobody holds the Altar.");
        }

        [UnityTest]
        public IEnumerator PassingRoll_AltarGroupsAmongOtherGroups_PoolsOnlyTheAltarPoints()
        {
            SetAltarPrefab();
            Transform[] altarPoints = CreatePoints(PointCount);
            Transform[] lootPoints = CreatePoints(3, originX: 500f);
            var groups = new List<SpawnGroupDefinition>
            {
                null,
                new() { Group = SpawnGroupType.Loot, SpawnPoints = lootPoints, Amount = 3 },
                new() { Group = SpawnGroupType.SocketAltar, SpawnPoints = altarPoints, Amount = 1 },
                new() { Group = SpawnGroupType.Enemies, SpawnPoints = lootPoints, Amount = 2 }
            };
            ulong seed = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out int expectedIndex);

            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, seed), Is.True);
            yield return null;

            NetworkSocketAltar altar = ExactlyOneAltar();
            Assert.That(Vector3.Distance(altar.transform.position, altarPoints[expectedIndex].position), Is.LessThan(0.01f));
        }

        [UnityTest]
        public IEnumerator PassingRoll_RunningTheStepAgainInTheSameRaid_AddsNothing()
        {
            SetAltarPrefab();
            Transform[] points = CreatePoints(PointCount);
            List<SpawnGroupDefinition> groups = AltarGroups(points);
            ulong seed = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out _);
            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, seed), Is.True);
            yield return null;
            NetworkSocketAltar first = ExactlyOneAltar();
            Vector3 firstPosition = first.transform.position;

            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, seed), Is.True);
            // Another passing session seed would choose its own point if the step rolled again.
            ulong otherSeed = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out _, skipSeed: seed);
            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, otherSeed), Is.True);
            yield return null;

            NetworkSocketAltar still = ExactlyOneAltar();
            Assert.That(still, Is.SameAs(first), "The Altar of the Raid is never replaced.");
            Assert.That(Vector3.Distance(still.transform.position, firstPosition), Is.LessThan(0.01f));
        }

        // ---- the roll fails -----------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator FailingRoll_SpawnsNoAltarAndTheBootstrapSucceeds()
        {
            SetAltarPrefab();
            List<SpawnGroupDefinition> groups = AltarGroups(CreatePoints(PointCount));
            ulong seed = SocketAltarSpawnSeeds.Find(passes: false, PointCount, out _);

            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, seed), Is.True, "A roll that fails is not a bootstrap failure.");
            yield return null;

            Assert.That(CountAltars(), Is.Zero);
        }

        [UnityTest]
        public IEnumerator FailingRoll_RunningTheStepAgainInTheSameRaid_NeverRollsAgain()
        {
            SetAltarPrefab();
            List<SpawnGroupDefinition> groups = AltarGroups(CreatePoints(PointCount));
            ulong failing = SocketAltarSpawnSeeds.Find(passes: false, PointCount, out _);
            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, failing), Is.True);

            // The same Raid, now with a seed that would have passed: "rolled and got nothing" stays nothing.
            ulong passing = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out _);
            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, passing), Is.True);
            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, failing), Is.True);
            yield return null;

            Assert.That(CountAltars(), Is.Zero);
        }

        // ---- missing configuration ----------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator AltarPointsWithoutAPrefabReference_SpawnNothingAndTheBootstrapStillSucceeds()
        {
            // No SetAltarPrefab: the scene has markers but its manager has no Altar prefab reference.
            Assert.That(_manager.SocketAltarPrefab.IsValid, Is.False);
            List<SpawnGroupDefinition> groups = AltarGroups(CreatePoints(PointCount));
            ulong seed = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out _);
            LogAssert.Expect(UnityEngine.LogType.Warning, new Regex("no Altar prefab"));

            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, seed), Is.True, "A missing prefab reference must not fail the Raid bootstrap.");
            yield return null;

            Assert.That(CountAltars(), Is.Zero);
        }

        [UnityTest]
        public IEnumerator NoAltarGroup_SpawnsNothingAndTheBootstrapStillSucceeds()
        {
            SetAltarPrefab();
            Transform[] points = CreatePoints(PointCount);
            var groups = new List<SpawnGroupDefinition>
            {
                new() { Group = SpawnGroupType.Loot, SpawnPoints = points, Amount = PointCount },
                new() { Group = SpawnGroupType.Breakables, SpawnPoints = points, Amount = 2 }
            };
            ulong seed = SocketAltarSpawnSeeds.Find(passes: true, PointCount, out _);

            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(groups, seed), Is.True);
            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(new List<SpawnGroupDefinition>(), seed), Is.True);
            Assert.That(_manager.Test_RunSocketAltarBootstrapStep(null, seed), Is.True);
            yield return null;

            Assert.That(CountAltars(), Is.Zero);
        }

        // ---- helpers ------------------------------------------------------------------------------------------------------

        private void SetAltarPrefab()
        {
            string guid = AssetDatabase.AssetPathToGUID(AltarPrefabPath);
            Assert.That(guid, Is.Not.Empty, AltarPrefabPath);
            Assert.That(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)).IsValid, Is.True,
                "The Altar prefab must be registered in Fusion's prefab table.");
            FieldInfo field = typeof(NetworkSpawnManager).GetField(ManagerAltarPrefabField, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, ManagerAltarPrefabField);
            field.SetValue(_manager, new NetworkPrefabRef(guid));
            Assert.That(_manager.SocketAltarPrefab.IsValid, Is.True);
        }

        private Transform[] CreatePoints(int count, float originX = 0f)
        {
            var holder = new GameObject("Altar points");
            _sceneObjects.Add(holder);
            var points = new Transform[count];
            for (int index = 0; index < count; index++)
            {
                var point = new GameObject($"Point {index}").transform;
                point.SetParent(holder.transform, false);
                point.position = new Vector3(originX + 12f * index + 3f, -9f * index - 4f, 0f);
                points[index] = point;
            }

            return points;
        }

        private static List<SpawnGroupDefinition> AltarGroups(Transform[] points) => new()
        {
            new SpawnGroupDefinition { Group = SpawnGroupType.SocketAltar, SpawnPoints = points, Amount = 1 }
        };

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
