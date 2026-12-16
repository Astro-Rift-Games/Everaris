using UnityEngine;

/// <summary>
/// Posts a single spatialized Wwise event at an arbitrary world position (for static world
/// geometry hits without an <see cref="AkGameObj"/>) using a temporary non-environment-aware
/// emitter that destroys itself automatically via <c>AK_EndOfEvent</c>. Replaces persistent pools.
/// </summary>
public static class WwiseEphemeralEmitter
{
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

        var emitter = new GameObject("WwiseImpactEmitter");
        emitter.transform.position = worldPosition;
        AkGameObj akObj = emitter.AddComponent<AkGameObj>();
        akObj.isEnvironmentAware = false;

        AkUnitySoundEngine.SetObjectPosition(emitter, emitter.transform);

        if (switchGroupId != WwiseIdHash.InvalidId && switchId != WwiseIdHash.InvalidId)
        {
            AkUnitySoundEngine.SetSwitch(switchGroupId, switchId, emitter);
        }

        if (secondarySwitchGroupId != WwiseIdHash.InvalidId && secondarySwitchId != WwiseIdHash.InvalidId)
        {
            AkUnitySoundEngine.SetSwitch(secondarySwitchGroupId, secondarySwitchId, emitter);
        }

        uint playingId = AkUnitySoundEngine.PostEvent(
            eventId,
            emitter,
            (uint)AkCallbackType.AK_EndOfEvent,
            OnEndOfEvent,
            emitter);

        if (playingId == WwiseIdHash.InvalidId)
        {
            Object.Destroy(emitter);
        }

        return playingId;
    }

    private static void OnEndOfEvent(object cookie, AkCallbackType type, AkCallbackInfo info)
    {
        if (type == AkCallbackType.AK_EndOfEvent && cookie is GameObject emitter && emitter != null)
        {
            Object.Destroy(emitter);
        }
    }
}
