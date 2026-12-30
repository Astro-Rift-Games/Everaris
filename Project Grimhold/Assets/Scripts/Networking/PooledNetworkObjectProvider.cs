using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>Local state that a component must restore before its pooled network object is used again.</summary>
public interface IPooledNetworkObjectState
{
    /// <summary>Runs on the inactive instance, after <c>Despawned</c> and <c>OnDisable</c>.</summary>
    void ResetForReuse();
}

/// <summary>
/// Reuses the instances of short-lived network prefabs (projectiles and world pickups) of one runner. Every other prefab
/// keeps Fusion's default instantiate and destroy. The pool never holds more instances than were alive at the same time.
/// </summary>
[DisallowMultipleComponent]
public sealed class PooledNetworkObjectProvider : NetworkObjectProviderDefault, INetworkObjectProvider
{
    private readonly Dictionary<NetworkObject, Stack<NetworkObject>> _parked = new();
    private readonly List<IPooledNetworkObjectState> _states = new();
    private bool _isShutdown;

    public static bool IsPoolable(NetworkObject prefab) =>
        prefab.TryGetComponent(out NetworkProjectile _) || prefab.TryGetComponent(out NetworkLootPickup _);

    protected override NetworkObject InstantiatePrefab(NetworkRunner runner, NetworkObject prefab)
    {
        if (_parked.TryGetValue(prefab, out Stack<NetworkObject> parked))
        {
            while (parked.Count > 0)
            {
                NetworkObject instance = parked.Pop();
                // The unload of a scene destroys the instances that were parked in it.
                if (instance == null) continue;
                Transform source = prefab.transform;
                instance.transform.SetLocalPositionAndRotation(source.localPosition, source.localRotation);
                instance.transform.localScale = source.localScale;
                instance.gameObject.SetActive(true);
                return instance;
            }
        }

        return base.InstantiatePrefab(runner, prefab);
    }

    protected override void DestroyPrefabInstance(NetworkRunner runner, NetworkPrefabId prefabId, NetworkObject instance)
    {
        NetworkObject prefab = _isShutdown || runner.IsShutdown
            ? null
            : runner.Prefabs.Load(prefabId, isSynchronous: true);
        if (prefab == null || !IsPoolable(prefab))
        {
            base.DestroyPrefabInstance(runner, prefabId, instance);
            return;
        }

        instance.gameObject.SetActive(false);
        instance.transform.SetParent(null, false);
        instance.GetComponentsInChildren(true, _states);
        foreach (IPooledNetworkObjectState state in _states) state.ResetForReuse();
        _states.Clear();
        if (!_parked.TryGetValue(prefab, out Stack<NetworkObject> parked)) _parked[prefab] = parked = new Stack<NetworkObject>();
        parked.Push(instance);
    }

    // Fusion's default implements this explicitly, so it cannot be overridden: the interface is implemented again.
    void INetworkObjectProvider.Shutdown(NetworkRunner runner)
    {
        _isShutdown = true;
        DestroyParked();
        if (runner.Prefabs?.Options.UnloadUnusedPrefabsOnShutdown == true)
            runner.Prefabs.UnloadUnreferenced(includeIncompleteLoads: true);
    }

    private void OnDestroy() => DestroyParked();

    private void DestroyParked()
    {
        foreach (Stack<NetworkObject> parked in _parked.Values)
            foreach (NetworkObject instance in parked)
                if (instance != null) Destroy(instance.gameObject);
        _parked.Clear();
    }
}
