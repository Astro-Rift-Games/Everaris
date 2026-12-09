using UnityEngine;

/// <summary>
/// Presentation sink abstraction for posting projectile impact Material switches +
/// <c>Attack_Hit_Projectile</c> in live runtime and EditMode tests.
/// </summary>
public interface IWwiseProjectileImpactAudioSink
{
    void PostProjectileImpact(uint eventId, uint switchGroupId, uint materialSwitchId, Vector3 worldPosition);
}

public sealed class WwiseProjectileImpactAudioSink : IWwiseProjectileImpactAudioSink
{
    public static readonly WwiseProjectileImpactAudioSink Instance = new();

    private WwiseProjectileImpactAudioSink() { }

    public void PostProjectileImpact(uint eventId, uint switchGroupId, uint materialSwitchId, Vector3 worldPosition)
    {
        WwiseOneShotEmitterPool.PostAtPosition(worldPosition, eventId, switchGroupId, materialSwitchId);
    }
}
