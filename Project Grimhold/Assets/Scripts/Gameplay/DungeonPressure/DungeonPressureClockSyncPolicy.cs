using UnityEngine;

/// <summary>
/// Controls when authoritative <see cref="DungeonPressureController"/> tick counters are pushed to
/// Fusion <c>[Networked]</c> state so <c>NetworkMatchController</c> does not dirty a ~6 KB snapshot every tick.
/// </summary>
public static class DungeonPressureClockSyncPolicy
{
    public static int ResolveSyncIntervalTicks(float deltaTime)
    {
        if (deltaTime <= 0f)
        {
            return 1;
        }

        return Mathf.Max(1, Mathf.RoundToInt(1f / deltaTime));
    }

    public static bool ShouldSyncReplicatedTicks(
        int ticksSinceLastSync,
        int syncIntervalTicks,
        bool stateChanged,
        bool phaseChanged,
        bool instabilityChanged,
        bool editorTimeSkipped,
        bool absoluteClosureTriggered)
    {
        return stateChanged ||
               phaseChanged ||
               instabilityChanged ||
               editorTimeSkipped ||
               absoluteClosureTriggered ||
               ticksSinceLastSync >= Mathf.Max(1, syncIntervalTicks);
    }
}
