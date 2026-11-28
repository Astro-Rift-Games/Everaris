using UnityEngine;

/// <summary>
/// Doc 20 §5-§6: the resolved impact of a rift-compatible ability activates only the collapse rifts within its
/// own reach. It is a local effect: it never raises the global rupture wave. Compatibility is the explicit
/// <see cref="AbilityDefinition.ActivatesCollapseRifts"/> property, never the ability's damage, knockback or VFX.
/// </summary>
internal static class AbilityCollapseRiftActivation
{
    /// <returns>The number of rifts that started their cycle.</returns>
    public static int TryActivate(AbilityDefinition definition, ICollapseRiftActivationSink sink, Vector2 center,
        float radius)
    {
        if (definition == null || !definition.ActivatesCollapseRifts || sink == null) return 0;
        return sink.TryActivateRiftsInRadius(center, radius);
    }
}
