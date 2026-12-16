using Fusion;
using UnityEngine;

/// <summary>
/// Attached to player prefabs so the single persistent <see cref="WwisePersistentAudioListener"/>
/// moves onto the local player (<see cref="NetworkObject.HasInputAuthority"/>) while active
/// and safely reparents back to <c>WwiseGlobal</c> before this player disables or destroys.
/// </summary>
[DisallowMultipleComponent]
public sealed class LocalPlayerWwiseListenerAnchor : MonoBehaviour
{
    [SerializeField] private NetworkObject _networkObject;

    private bool _isAttached;

    private void Awake()
    {
        CacheNetworkObject();
    }

    private void OnEnable()
    {
        CacheNetworkObject();
        TryAttachIfLocal();
    }

    private void LateUpdate()
    {
        TryAttachIfLocal();
    }

    private void OnDisable()
    {
        Detach();
    }

    private void OnDestroy()
    {
        Detach();
    }

    internal void SetAttachedStateForTest(bool attached) => _isAttached = attached;

    private void TryAttachIfLocal()
    {
        if (_isAttached)
        {
            return;
        }

        if (_networkObject == null)
        {
            CacheNetworkObject();
        }

        if (_networkObject != null && _networkObject.IsValid && _networkObject.HasInputAuthority)
        {
            WwisePersistentAudioListener.AttachToLocalPlayer(transform);
            _isAttached = true;
        }
    }

    private void Detach()
    {
        if (!_isAttached)
        {
            return;
        }

        _isAttached = false;
        WwisePersistentAudioListener.DetachFromPlayer(transform);
    }

    private void CacheNetworkObject()
    {
        if (_networkObject == null)
        {
            _networkObject = GetComponent<NetworkObject>() ?? GetComponentInParent<NetworkObject>();
        }
    }

#if UNITY_EDITOR
    private void OnValidate() => CacheNetworkObject();
#endif
}
