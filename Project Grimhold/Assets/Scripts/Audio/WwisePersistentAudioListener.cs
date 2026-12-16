using UnityEngine;

/// <summary>
/// Manages the single persistent <see cref="AkAudioListener"/> in the game so it is never
/// destroyed on player respawn or scene transitions. It lives under <see cref="WwiseGlobalSingletonGuard"/>
/// (<c>DontDestroyOnLoad</c>) when no local player is present, reparents onto the local player at
/// world <c>z = 0</c> while active, and returns to <c>WwiseGlobal</c> before the player is destroyed.
/// </summary>
public static class WwisePersistentAudioListener
{
    private const string ListenerObjectName = "WwiseAudioListener";

    private static Transform _hostTransform;
    private static Transform _attachedPlayer;
    private static GameObject _listenerObject;
    private static AkAudioListener _listener;

    public static AkAudioListener ActiveListener => _listener;
    public static Transform ListenerTransform => _listenerObject != null ? _listenerObject.transform : null;
    public static Transform AttachedPlayer => _attachedPlayer;
    public static Transform HostTransform => _hostTransform;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        _hostTransform = null;
        _attachedPlayer = null;
        _listenerObject = null;
        _listener = null;
    }

    internal static void ResetForTests()
    {
        if (_listenerObject != null)
        {
            Object.DestroyImmediate(_listenerObject);
        }

        ResetStaticState();
    }

    public static AkAudioListener EnsureHost(Transform wwiseGlobalTransform)
    {
        if (wwiseGlobalTransform == null)
        {
            return _listener;
        }

        _hostTransform = wwiseGlobalTransform;
        EnsureListenerCreated();

        if (_attachedPlayer == null && _listenerObject != null && _listenerObject.transform.parent != _hostTransform)
        {
            ReparentTo(_hostTransform);
        }

        return _listener;
    }

    public static AkAudioListener AttachToLocalPlayer(Transform playerTransform)
    {
        if (playerTransform == null)
        {
            return _listener;
        }

        if (_listenerObject == null)
        {
            EnsureListenerCreated(fallbackParent: playerTransform);
        }

        if (_listenerObject == null)
        {
            return null;
        }

        _attachedPlayer = playerTransform;
        ReparentTo(playerTransform);
        EnsureEnabled();
        return _listener;
    }

    public static void DetachFromPlayer(Transform playerTransform)
    {
        if (_listenerObject == null)
        {
            if (_attachedPlayer == playerTransform)
            {
                _attachedPlayer = null;
            }
            return;
        }

        if (_attachedPlayer != playerTransform && _listenerObject.transform.parent != playerTransform)
        {
            return;
        }

        _attachedPlayer = null;
        if (_hostTransform != null)
        {
            ReparentTo(_hostTransform);
        }
        else
        {
            _listenerObject.transform.SetParent(null, worldPositionStays: true);
            if (Application.isPlaying)
            {
                Object.DontDestroyOnLoad(_listenerObject);
            }
        }

        EnsureEnabled();
    }

    private static void EnsureListenerCreated(Transform fallbackParent = null)
    {
        if (_listenerObject != null)
        {
            return;
        }

        Transform initialParent = _hostTransform != null ? _hostTransform : fallbackParent;
        _listenerObject = new GameObject(ListenerObjectName);
        if (initialParent != null)
        {
            _listenerObject.transform.SetParent(initialParent, false);
            _listenerObject.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        }
        else if (Application.isPlaying)
        {
            Object.DontDestroyOnLoad(_listenerObject);
        }

        AkGameObj akGameObj = _listenerObject.AddComponent<AkGameObj>();
        akGameObj.isEnvironmentAware = false;
        _listener = _listenerObject.AddComponent<AkAudioListener>();
        _listener.isDefaultListener = true;
    }

    private static void ReparentTo(Transform parent)
    {
        if (_listenerObject == null || parent == null)
        {
            return;
        }

        _listenerObject.transform.SetParent(parent, worldPositionStays: false);
        _listenerObject.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
    }

    private static void EnsureEnabled()
    {
        if (_listener != null)
        {
            _listener.enabled = true;
            _listener.isDefaultListener = true;
        }
    }
}
