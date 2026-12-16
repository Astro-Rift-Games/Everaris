using UnityEngine;

/// <summary>
/// Presentation sink abstraction for posting projectile impact Material switches +
/// <c>Attack_Hit_Projectile</c> directly on the projectile's <see cref="AkGameObj"/>
/// (falling back to <see cref="WwiseEphemeralEmitter"/> if absent).
/// </summary>
public interface IWwiseProjectileImpactAudioSink
{
    void PostProjectileImpact(uint eventId, uint switchGroupId, uint materialSwitchId, GameObject emitter, Vector3 worldPosition);
}

public sealed class WwiseProjectileImpactAudioSink : IWwiseProjectileImpactAudioSink
{
    public static readonly WwiseProjectileImpactAudioSink Instance = new();

    private WwiseProjectileImpactAudioSink() { }

    public void PostProjectileImpact(uint eventId, uint switchGroupId, uint materialSwitchId, GameObject emitter, Vector3 worldPosition)
    {
        if (eventId == WwiseIdHash.InvalidId || !AkUnitySoundEngine.IsInitialized())
        {
            return;
        }

        if (emitter != null && emitter.GetComponent<AkGameObj>() != null)
        {
            emitter.transform.position = worldPosition;
            AkUnitySoundEngine.SetObjectPosition(emitter, emitter.transform);

            if (switchGroupId != WwiseIdHash.InvalidId && materialSwitchId != WwiseIdHash.InvalidId)
            {
                AkUnitySoundEngine.SetSwitch(switchGroupId, materialSwitchId, emitter);
            }

            AkUnitySoundEngine.PostEvent(eventId, emitter);
            return;
        }

        WwiseEphemeralEmitter.PostAtPosition(worldPosition, eventId, switchGroupId, materialSwitchId);
    }
}
