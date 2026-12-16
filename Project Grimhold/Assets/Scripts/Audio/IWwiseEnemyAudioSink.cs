using UnityEngine;

/// <summary>
/// Presentation sink abstraction for posting unified enemy Wwise events directly on the
/// enemy's <see cref="AkGameObj"/> with the <c>EnemyType</c> switch group (zero runtime strings).
/// </summary>
public interface IWwiseEnemyAudioSink
{
    void PostEnemyEvent(uint eventId, uint switchGroupId, uint enemyTypeSwitchId, GameObject emitter);
}

public sealed class WwiseEnemyAudioSink : IWwiseEnemyAudioSink
{
    public static readonly WwiseEnemyAudioSink Instance = new();

    private WwiseEnemyAudioSink() { }

    public void PostEnemyEvent(uint eventId, uint switchGroupId, uint enemyTypeSwitchId, GameObject emitter)
    {
        if (eventId == WwiseIdHash.InvalidId || emitter == null || !AkUnitySoundEngine.IsInitialized())
        {
            return;
        }

        if (switchGroupId != WwiseIdHash.InvalidId && enemyTypeSwitchId != WwiseIdHash.InvalidId)
        {
            AkUnitySoundEngine.SetSwitch(switchGroupId, enemyTypeSwitchId, emitter);
        }

        AkUnitySoundEngine.PostEvent(eventId, emitter);
    }
}
