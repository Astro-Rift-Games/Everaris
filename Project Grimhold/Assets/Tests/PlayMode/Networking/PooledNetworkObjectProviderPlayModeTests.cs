#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Networking
{
    /// <summary>TASK-410: projectiles and world pickups are reused, and a reused instance is equal to a new one.</summary>
    public sealed class PooledNetworkObjectProviderPlayModeTests
    {
        private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private const string ProjectilePath = "Assets/Prefabs/MagicProjectile.prefab";
        private const string PickupPath = "Assets/Prefabs/LootPickup.prefab";
        private const string PlayerPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private static readonly Vector3 CleanPosition = new(3f, 4f, 0f);

        private NetworkRunner _runner;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // Pickups without authored loot report it, and Wwise has no banks here; neither is what this fixture checks.
            LogAssert.ignoreFailingMessages = true;
            var holder = new GameObject(nameof(PooledNetworkObjectProviderPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-410-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<PooledNetworkObjectProvider>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = true;
            yield return Shutdown();
            if (_runner != null) Object.DestroyImmediate(_runner.gameObject);
        }

        [UnityTest]
        public IEnumerator SpawnDespawnCycles_ReuseTheInstances([Values(ProjectilePath, PickupPath)] string path)
        {
            LogAssert.ignoreFailingMessages = true;
            var used = new HashSet<NetworkObject>();
            for (int cycle = 0; cycle < 10; cycle++)
            {
                NetworkObject first = SpawnClean(Prefab(path));
                NetworkObject second = SpawnClean(Prefab(path));
                Assert.That(first, Is.Not.SameAs(second), "An instance in use was handed out again.");
                used.Add(first);
                used.Add(second);
                yield return null;
                if (first.IsValid) _runner.Despawn(first);
                if (second.IsValid) _runner.Despawn(second);
                yield return null;
            }

            Assert.That(used, Has.Count.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator RecycledInstance_EqualsAFreshOne_ForEveryPoolablePrefab()
        {
            LogAssert.ignoreFailingMessages = true;
            var leaks = new List<string>();
            int prefabs = 0;
            foreach (NetworkObject prefab in PoolablePrefabs())
            {
                prefabs++;
                NetworkObject instance = SpawnClean(prefab);
                Dictionary<string, object> fresh = Capture(instance);
                _runner.Despawn(instance);

                NetworkObject dirty = SpawnDirty(prefab);
                Assert.That(dirty, Is.SameAs(instance), $"{prefab.name} was not reused.");
                Pollute(dirty);
                _runner.Despawn(dirty);

                NetworkObject recycled = SpawnClean(prefab);
                Assert.That(recycled, Is.SameAs(instance), $"{prefab.name} was not reused.");
                Dictionary<string, object> actual = Capture(recycled);
                leaks.AddRange(fresh.Keys.Union(actual.Keys)
                    .Where(key => !Same(fresh.GetValueOrDefault(key), actual.GetValueOrDefault(key)))
                    .Select(key => $"{prefab.name}: {key} was {fresh.GetValueOrDefault(key) ?? "null"}, is {actual.GetValueOrDefault(key) ?? "null"}"));
                _runner.Despawn(recycled);
                yield return null;
            }

            Assert.That(prefabs, Is.GreaterThan(20), "Poolable prefabs in the Fusion prefab table.");
            Assert.That(leaks, Is.Empty, string.Join("\n", leaks));
        }

        [UnityTest]
        public IEnumerator DestroyedParkedInstance_IsReplaced()
        {
            LogAssert.ignoreFailingMessages = true;
            NetworkObject first = SpawnClean(Prefab(PickupPath));
            _runner.Despawn(first);
            yield return null;
            Object.DestroyImmediate(first.gameObject);
            NetworkObject second = SpawnClean(Prefab(PickupPath));
            Assert.That(second != null && second.IsValid, Is.True);
        }

        [UnityTest]
        public IEnumerator Shutdown_LeavesNoInstances_ParkedOrInUse()
        {
            LogAssert.ignoreFailingMessages = true;
            NetworkObject parked = SpawnClean(Prefab(ProjectilePath));
            NetworkObject used = SpawnClean(Prefab(PickupPath));
            _runner.Despawn(parked);
            yield return null;
            yield return Shutdown();
            yield return null;
            Assert.That(parked == null, Is.True, "The parked instance outlived its runner.");
            Assert.That(used == null, Is.True, "The instance in use outlived its runner.");
        }

        [Test]
        public void PoolableTrailDetachers_OwnNoAuthoredVisuals()
        {
            // The detacher gives its authored visuals away on despawn, so a reused instance would come back without them.
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" }))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (!prefab.TryGetComponent(out NetworkObject network) || !PooledNetworkObjectProvider.IsPoolable(network) ||
                    !prefab.TryGetComponent(out ProjectileTrailDetacher detacher)) continue;
                var serialized = new SerializedObject(detacher);
                Assert.That(serialized.FindProperty("_trails").arraySize, Is.Zero, prefab.name);
                Assert.That(serialized.FindProperty("_particles").arraySize, Is.Zero, prefab.name);
            }
        }

        // ---- uses ------------------------------------------------------------------------------------------------------

        private NetworkObject SpawnClean(NetworkObject prefab) => _runner.Spawn(prefab, CleanPosition, Quaternion.identity,
            onBeforeSpawned: (_, instance) =>
            {
                if (instance.TryGetComponent(out NetworkProjectile projectile))
                    projectile.InitializeNetworkState(new ProjectileSpawnRequest(new EntityId(901), CleanPosition, Vector2.right,
                        1f, DamageType.Physical, 1f, 5f, 50f, 0), 1);
            });

        /// <summary>Another loot, cota, weapon and caster than the clean use, through the production entry points.</summary>
        private NetworkObject SpawnDirty(NetworkObject prefab)
        {
            LootDefinitionCatalog catalog = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPath).GetComponent<PlayerLootReceiver>().LootCatalog;
            return _runner.Spawn(prefab, new Vector3(-20f, 15f, 0f), Quaternion.Euler(0f, 0f, 70f), onBeforeSpawned: (runner, instance) =>
            {
                if (instance.TryGetComponent(out WorldObjectElevation elevation)) elevation.SetElevationAuthoritative(1, ElevationBand.Upper);
                if (instance.TryGetComponent(out NetworkLootPickup pickup))
                {
                    LootId other = default;
                    for (int index = 0; catalog.TryGetByIndex(index, out LootDefinition loot); index++)
                    {
                        if (loot == null || EquipmentInstance.IsEquipment(loot) || loot == pickup.LootDefinition) continue;
                        other = loot.LootId;
                        if (loot.WorldSprite != instance.GetComponentInChildren<SpriteRenderer>(true).sprite) break;
                    }

                    Assert.That(pickup.TrySetSpawnContentOverride(runner, instance, new LootEntry(other, 3), false, 1,
                        RaidLootOriginTransfer.Dungeon(3), TickTimer.CreateFromTicks(runner, 500)), Is.True, prefab.name);
                }

                if (!instance.TryGetComponent(out NetworkProjectile projectile)) return;
                WeaponAttackTag tag = default;
                for (int index = 0; catalog.TryGetByIndex(index, out LootDefinition loot); index++)
                    if (loot != null && loot.WeaponDefinition != null && loot.WeaponDefinition.ProjectileVisual != null)
                        tag = new WeaponAttackTag(EquipmentSlot.WeaponSetAMainHand, 9, index + 1, default);
                projectile.InitializeNetworkState(new ProjectileSpawnRequest(new EntityId(902), new Vector2(-20f, 15f), Vector2.up,
                    44f, DamageType.Magical, 30f, 9f, 90f, 77, weaponTag: tag), 5);
                projectile.SetRuntimeDependencies(new StubResolver());
            });
        }

        /// <summary>Leaves every replicated property and local presentation in an unusual state.</summary>
        private static void Pollute(NetworkObject instance)
        {
            foreach (NetworkBehaviour behaviour in instance.GetComponentsInChildren<NetworkBehaviour>(true))
            {
                foreach (PropertyInfo property in NetworkedProperties(behaviour))
                {
                    Type type = property.PropertyType;
                    if (type == typeof(NetworkArray<int>))
                    {
                        var array = (NetworkArray<int>)property.GetValue(behaviour);
                        for (int index = 0; index < array.Length; index++) array.Set(index, 7);
                        continue;
                    }

                    if (!property.CanWrite) continue;
                    if (type == typeof(int)) property.SetValue(behaviour, 7);
                    else if (type == typeof(byte)) property.SetValue(behaviour, (byte)7);
                    else if (type == typeof(sbyte)) property.SetValue(behaviour, (sbyte)1);
                    else if (type == typeof(float)) property.SetValue(behaviour, 7.5f);
                    else if (type == typeof(Vector2)) property.SetValue(behaviour, new Vector2(7f, 8f));
                    else if (type == typeof(NetworkBool)) property.SetValue(behaviour, (NetworkBool)true);
                }
            }

            if (instance.TryGetComponent(out NetworkLootPickup pickup)) pickup.SetLocallySelected(true);
            if (instance.TryGetComponent(out LootPickupRejectionPresenter rejection)) rejection.PlayRejectedPickup();
            if (instance.TryGetComponent(out EntityVisibilityPresenter visibility)) visibility.ApplyVisibility(0.5f);
            instance.transform.localScale = Vector3.one * 2f;
        }

        private sealed class StubResolver : IDamageResolver
        {
            public DamageResult Resolve(in DamageRequest request) => default;
        }

        // ---- capture -----------------------------------------------------------------------------------------------------

        /// <summary>Replicated and local state of an instance. Values tied to the tick or to the object id are left out.</summary>
        private static Dictionary<string, object> Capture(NetworkObject instance)
        {
            var state = new Dictionary<string, object> { ["children"] = instance.transform.childCount, ["active"] = instance.gameObject.activeInHierarchy,
                ["parent"] = instance.transform.parent, ["name"] = instance.name };
            foreach (Component component in instance.GetComponentsInChildren<Component>(true))
            {
                string owner = $"{component.gameObject.name}.{component.GetType().Name}";
                switch (component)
                {
                    case Transform transform:
                        state[owner] = $"{transform.localPosition:F3} {transform.localRotation.eulerAngles:F3} {transform.localScale:F3}";
                        break;
                    case SpriteRenderer sprite:
                        state[owner] = $"{sprite.sprite} {sprite.color} {sprite.enabled} {sprite.forceRenderingOff} {sprite.sortingLayerName} {sprite.sortingOrder} {sprite.flipX}";
                        break;
                    case Animator animator:
                        state[owner] = $"{animator.enabled} {animator.runtimeAnimatorController}";
                        break;
                    case Renderer renderer:
                        state[owner] = $"{renderer.enabled} {renderer.forceRenderingOff}";
                        break;
                    case Collider2D collider:
                        state[owner] = $"{collider.enabled} {collider.isTrigger} {collider.offset}";
                        break;
                    case Rigidbody2D body:
                        state[owner] = $"{body.linearVelocity} {body.angularVelocity} {body.simulated}";
                        break;
                }

                if (component is not MonoBehaviour || component is NetworkObject) continue;
                state[owner + ".enabled"] = ((MonoBehaviour)component).enabled;
                if (component is NetworkBehaviour behaviour)
                {
                    foreach (PropertyInfo property in NetworkedProperties(behaviour))
                    {
                        if (IsTickBound(property.Name)) continue;
                        object value = property.GetValue(behaviour);
                        state[$"{owner}.{property.Name}"] = value is NetworkArray<int> array ? string.Join(",", array) : value;
                    }
                }

                for (Type type = component.GetType(); type != null && type.Assembly == typeof(NetworkProjectile).Assembly; type = type.BaseType)
                {
                    foreach (FieldInfo field in type.GetFields(InstanceMembers))
                    {
                        if (IsTickBound(field.Name) || field.FieldType.IsArray || typeof(Delegate).IsAssignableFrom(field.FieldType) ||
                            field.FieldType.IsGenericType) continue;
                        state[$"{owner}.{field.Name}"] = field.GetValue(component);
                    }
                }
            }

            return state;
        }

        private static IEnumerable<PropertyInfo> NetworkedProperties(NetworkBehaviour behaviour)
        {
            for (Type type = behaviour.GetType(); type != null && type.Assembly == typeof(NetworkProjectile).Assembly; type = type.BaseType)
                foreach (PropertyInfo property in type.GetProperties(InstanceMembers))
                    if (property.IsDefined(typeof(NetworkedAttribute), false) || property.IsDefined(typeof(NetworkedWeavedAttribute), false))
                        yield return property;
        }

        private static bool IsTickBound(string name) =>
            name.Contains("LifetimeTimer") || name.Contains("NextPulseTick") || name is "_registeredId" or "_registeredEntityId";

        private static bool Same(object left, object right)
        {
            if (left is Object || right is Object) return (left as Object) == (right as Object);
            return Equals(left, right);
        }

        // ---- fixture -----------------------------------------------------------------------------------------------------

        private IEnumerable<NetworkObject> PoolablePrefabs()
        {
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" }))
            {
                NetworkPrefabId id = _runner.Prefabs.GetId(NetworkObjectGuid.Parse(guid));
                if (!id.IsValid) continue;
                NetworkObject prefab = _runner.Prefabs.Load(id, true);
                if (prefab != null && PooledNetworkObjectProvider.IsPoolable(prefab)) yield return prefab;
            }
        }

        private NetworkObject Prefab(string path) =>
            _runner.Prefabs.Load(_runner.Prefabs.GetId(NetworkObjectGuid.Parse(AssetDatabase.AssetPathToGUID(path))), true);

        private IEnumerator Shutdown()
        {
            if (_runner == null || !_runner.IsRunning) yield break;
            var shutdown = _runner.Shutdown(destroyGameObject: false);
            while (!shutdown.IsCompleted) yield return null;
        }
    }
}
#endif
