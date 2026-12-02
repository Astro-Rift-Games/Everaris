using UnityEngine;

/// <summary>
/// No-op AnimationEvent receiver for legacy/authored weapon attack clip audio markers.
/// Clips still carry visual markers placed by Audio Design, while <see cref="PlayerAudio"/>
/// reads their timestamps through <see cref="WeaponAudioClipMarkerCache"/> against the confirmed
/// combat timeline so Main Hand, Off Hand (OneHandPoseSampler), hitstop and late join all stay
/// synchronized without duplicate triggers or missing-receiver warnings.
/// </summary>
public sealed class PlayerAudioAnimEvents : MonoBehaviour
{
    public void Audio_SwingMain() { }

    public void Audio_SwingOff() { }

    public void Audio_Swing() { }
}
