using UnityEngine;

/// <summary>
/// Runtime round-robin pool of 3D Wwise emitters (<see cref="AkGameObj"/>) so one-shot audio from
/// despawning enemies or projectiles finishes playing cleanly at the world impact/death position.
/// </summary>
public static class WwiseOneShotEmitterPool
{
    private const int DefaultPoolSize = 16;

    private static Transform _root;
    private static GameObject[] _emitters;
    private static int _cursor;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        _root = null;
        _emitters = null;
        _cursor = 0;
    }

    public static uint PostAtPosition(
        Vector3 worldPosition,
        uint eventId,
        uint switchGroupId = WwiseIdHash.InvalidId,
        uint switchId = WwiseIdHash.InvalidId,
        uint secondarySwitchGroupId = WwiseIdHash.InvalidId,
        uint secondarySwitchId = WwiseIdHash.InvalidId)
    {
        if (eventId == WwiseIdHash.InvalidId || !AkUnitySoundEngine.IsInitialized())
        {
            return WwiseIdHash.InvalidId;
        }

        GameObject emitter = AcquireEmitter();
        if (emitter == null)
        {
            return WwiseIdHash.InvalidId;
        }

        emitter.transform.position = worldPosition;
        if (switchGroupId != WwiseIdHash.InvalidId && switchId != WwiseIdHash.InvalidId)
        {
            AkUnitySoundEngine.SetSwitch(switchGroupId, switchId, emitter);
        }

        if (secondarySwitchGroupId != WwiseIdHash.InvalidId && secondarySwitchId != WwiseIdHash.InvalidId)
        {
            AkUnitySoundEngine.SetSwitch(secondarySwitchGroupId, secondarySwitchId, emitter);
        }

        return AkUnitySoundEngine.PostEvent(eventId, emitter);
    }

    private static GameObject AcquireEmitter()
    {
        EnsurePool();
        if (_emitters == null || _emitters.Length == 0)
        {
            return null;
        }

        for (int attempt = 0; attempt < _emitters.Length; attempt++)
        {
            int index = (_cursor + attempt) % _emitters.Length;
            GameObject candidate = _emitters[index];
            if (candidate != null)
            {
                _cursor = (index + 1) % _emitters.Length;
                return candidate;
            }
        }

        return CreateSingleEmitter(_cursor++ % _emitters.Length);
    }

    private static void EnsurePool()
    {
        if (_root == null)
        {
            var rootObject = new GameObject("WwiseOneShotEmitterPool");
            if (Application.isPlaying)
            {
                Object.DontDestroyOnLoad(rootObject);
            }
            _root = rootObject.transform;
            _emitters = null;
        }

        if (_emitters != null)
        {
            return;
        }

        _emitters = new GameObject[DefaultPoolSize];
        for (int i = 0; i < DefaultPoolSize; i++)
        {
            _emitters[i] = CreateSingleEmitter(i);
        }
    }

    private static GameObject CreateSingleEmitter(int index)
    {
        if (_root == null)
        {
            return null;
        }

        var emitter = new GameObject($"WwiseOneShot_{index}");
        emitter.transform.SetParent(_root, false);
        AkGameObj akObj = emitter.AddComponent<AkGameObj>();
        akObj.isEnvironmentAware = false;
        _emitters[index] = emitter;
        return emitter;
    }
}
