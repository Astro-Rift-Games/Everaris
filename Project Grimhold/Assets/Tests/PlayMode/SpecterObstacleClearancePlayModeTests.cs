#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using LogType = UnityEngine.LogType;
using Object = UnityEngine.Object;

namespace Tests.PlayMode
{
    /// <summary>
    /// TASK-377 on the spawned production Specter: the configured clearance radius of its Spectral Displacement reaches the
    /// State Authority, and an invalid radius is reported once at spawn and replaced by the default instead of disabling the check.
    /// </summary>
    public sealed class SpecterObstacleClearancePlayModeTests
    {
        private const string SpecterPrefabPath = "Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab";
        private const string RadiusField = "_obstacleClearanceRadius";
        private NetworkRunner _runner;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null)
            {
                var task = _runner.Shutdown();
                while (!task.IsCompleted) yield return null;
                Object.Destroy(_runner.gameObject);
                _runner = null;
            }
        }

        private IEnumerator StartRunner()
        {
            var runnerObj = new GameObject("SpecterClearanceTestRunner");
            _runner = runnerObj.AddComponent<NetworkRunner>();
            runnerObj.AddComponent<EntityRegistry>();
            runnerObj.AddComponent<NetworkSceneManagerDefault>();

            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = "SpecterClearanceTest_" + System.Guid.NewGuid().ToString("N")
            });
            while (!startTask.IsCompleted) yield return null;
            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ErrorMessage);
        }

        private SpecterAIController SpawnSpecterWithRadius(float configuredRadius)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SpecterPrefabPath);
            Assert.That(prefab, Is.Not.Null, SpecterPrefabPath);
            FieldInfo field = typeof(SpecterAIController).GetField(RadiusField, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, RadiusField);

            NetworkObject spawned = _runner.Spawn(prefab, Vector3.zero, Quaternion.identity,
                onBeforeSpawned: (_, instance) => field.SetValue(instance.GetComponent<SpecterAIController>(), configuredRadius));
            Assert.That(spawned, Is.Not.Null);
            return spawned.GetComponent<SpecterAIController>();
        }

        [UnityTest]
        public IEnumerator ConfiguredRadius_IsTheOneTheSpawnedSpecterUses()
        {
            yield return StartRunner();

            SpecterAIController specter = SpawnSpecterWithRadius(0.75f);
            for (int i = 0; i < 3; i++) yield return new WaitForFixedUpdate();

            Assert.That(specter.ObstacleClearanceRadius, Is.EqualTo(0.75f));
        }

        [UnityTest]
        public IEnumerator InvalidRadius_IsLoggedAtSpawn_AndTheSpecterKeepsTheDefaultRadius()
        {
            yield return StartRunner();
            LogAssert.Expect(LogType.Error, new Regex(@"\[SpecterAIController\].*obstacle clearance radius", RegexOptions.IgnoreCase));

            SpecterAIController specter = SpawnSpecterWithRadius(-1f);
            for (int i = 0; i < 3; i++) yield return new WaitForFixedUpdate();

            Assert.That(specter.ObstacleClearanceRadius, Is.EqualTo(SpecterRules.DefaultObstacleClearanceRadius),
                "an invalid radius never leaves the Specter without its obstacle check");
        }
    }
}
#endif
