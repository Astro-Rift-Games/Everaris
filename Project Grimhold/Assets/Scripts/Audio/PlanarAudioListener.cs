using UnityEngine;

/// <summary>
/// Keeps the native Unity <see cref="AudioListener"/> on the gameplay plane (world z = 0)
/// while following this camera's X/Y, and disables any <see cref="AudioListener"/> or
/// <see cref="AkAudioListener"/> left directly on the camera. The single persistent Wwise
/// listener is managed separately by <see cref="WwisePersistentAudioListener"/>.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(10000)] // After camera followers have moved the camera this frame.
public sealed class PlanarAudioListener : MonoBehaviour
{
    private const string ListenerObjectName = "Planar AudioListener";

    [SerializeField, Tooltip("World z of the gameplay plane the listener is kept on.")]
    private float _gameplayPlaneZ;

    private AudioListener _listener;

    /// <summary>The native listener kept on the gameplay plane; null before the component first enables.</summary>
    public AudioListener Listener => _listener;

    private void OnEnable()
    {
        foreach (AudioListener own in GetComponents<AudioListener>())
        {
            own.enabled = false;
        }

        foreach (AkAudioListener ownWwise in GetComponents<AkAudioListener>())
        {
            ownWwise.enabled = false;
        }

        if (_listener == null)
        {
            var child = new GameObject(ListenerObjectName);
            child.transform.SetParent(transform, false);
            _listener = child.AddComponent<AudioListener>();
        }

        Align();
        _listener.enabled = true;
    }

    private void OnDisable()
    {
        if (_listener != null) _listener.enabled = false;
    }

    private void LateUpdate()
    {
        Align();
    }

    private void Align()
    {
        if (_listener == null)
        {
            return;
        }

        Vector3 position = transform.position;
        _listener.transform.SetPositionAndRotation(
            new Vector3(position.x, position.y, _gameplayPlaneZ), transform.rotation);
    }
}
