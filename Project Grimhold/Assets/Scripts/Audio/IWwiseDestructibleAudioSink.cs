using UnityEngine;

/// <summary>
/// Presentation sink abstraction for posting destructible Wwise events
/// (<c>Destructible_Damage</c>, <c>Destructible_Warning</c>, <c>Destructible_Break</c>)
/// with the <c>DestructibleType</c> switch group (zero runtime strings).
/// </summary>
public interface IWwiseDestructibleAudioSink
{
    void PostDestructibleEvent(uint eventId, uint switchGroupId, uint destructibleSwitchId, GameObject emitter);
    void PostDestructibleDetachedEvent(uint eventId, uint switchGroupId, uint destructibleSwitchId, Vector3 worldPosition);
}

public sealed class WwiseDestructibleAudioSink : IWwiseDestructibleAudioSink
{
    public static readonly WwiseDestructibleAudioSink Instance = new();

    private WwiseDestructibleAudioSink() { }

    public void PostDestructibleEvent(uint eventId, uint switchGroupId, uint destructibleSwitchId, GameObject emitter)
    {
        if (eventId == WwiseIdHash.InvalidId || emitter == null || !AkUnitySoundEngine.IsInitialized())
        {
            return;
        }

        if (switchGroupId != WwiseIdHash.InvalidId && destructibleSwitchId != WwiseIdHash.InvalidId)
        {
            AkUnitySoundEngine.SetSwitch(switchGroupId, destructibleSwitchId, emitter);
        }

        AkUnitySoundEngine.PostEvent(eventId, emitter);
    }

    public void PostDestructibleDetachedEvent(uint eventId, uint switchGroupId, uint destructibleSwitchId, Vector3 worldPosition)
    {
        WwiseOneShotEmitterPool.PostAtPosition(worldPosition, eventId, switchGroupId, destructibleSwitchId);
    }
}
