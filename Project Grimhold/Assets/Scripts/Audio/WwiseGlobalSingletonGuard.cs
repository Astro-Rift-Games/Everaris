using UnityEngine;

/// <summary>
/// Keeps a single WwiseGlobal root GameObject alive across scene transitions when
/// WwiseGlobal.prefab is placed in every entry scene. Runs before AkInitializer (-100)
/// and AkBank (-75) so duplicate instances are destroyed before loading SoundBanks a second time.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-150)]
public sealed class WwiseGlobalSingletonGuard : MonoBehaviour
{
    private static WwiseGlobalSingletonGuard _activeInstance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        _activeInstance = null;
    }

    private void Awake()
    {
        if (!Application.isPlaying)
        {
            return;
        }

        if (_activeInstance != null && _activeInstance != this)
        {
            DestroyImmediate(gameObject);
            return;
        }

        _activeInstance = this;
        WwisePersistentAudioListener.EnsureHost(transform);
    }

    private void OnDestroy()
    {
        if (_activeInstance == this)
        {
            WwisePersistentAudioListener.DetachFromPlayer(WwisePersistentAudioListener.AttachedPlayer);
            _activeInstance = null;
        }
    }
}
