using UnityEngine;

/// <summary>
/// Keeps the active <see cref="AudioListener"/> and <see cref="AkAudioListener"/> on the gameplay plane
/// (world z = 0) while following this camera's X/Y. A 2D game camera sits at z = -10, so a listener on
/// the camera would measure every 3D sound (gameplay objects live at z = 0) as 10 units away. Put this
/// on the gameplay camera instead of a listener; any AudioListener or AkAudioListener left on the same
/// object is disabled so only the planar listeners stay active.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(10000)] // After camera followers have moved the camera this frame.
public sealed class PlanarAudioListener : MonoBehaviour
{
    private const string ListenerObjectName = "Planar AudioListener";

    [SerializeField, Tooltip("World z of the gameplay plane the listener is kept on.")]
    private float _gameplayPlaneZ;

    private AudioListener _listener;
    private AkAudioListener _wwiseListener;

    /// <summary>The native listener kept on the gameplay plane; null before the component first enables.</summary>
    public AudioListener Listener => _listener;

    /// <summary>The Wwise listener kept on the gameplay plane; null before the component first enables.</summary>
    public AkAudioListener WwiseListener => _wwiseListener;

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

            AkGameObj akGameObj = child.AddComponent<AkGameObj>();
            akGameObj.isEnvironmentAware = false;
            _wwiseListener = child.AddComponent<AkAudioListener>();
            _wwiseListener.isDefaultListener = true;
        }

        Align();
        _listener.enabled = true;
        if (_wwiseListener != null)
        {
            _wwiseListener.enabled = true;
        }
    }

    private void OnDisable()
    {
        if (_listener != null) _listener.enabled = false;
        if (_wwiseListener != null) _wwiseListener.enabled = false;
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
