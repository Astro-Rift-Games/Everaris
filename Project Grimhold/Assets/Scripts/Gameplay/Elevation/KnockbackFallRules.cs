using UnityEngine;

/// <summary>
/// Pure knockback-induced fall rules: edge drop validation and climbing detachment
/// (Doc 24 §3, §7, §8, TASK-354).
/// </summary>
public static class KnockbackFallRules
{
    // Calibrated against weapon KnockbackForce scale (Light swords = 5, LongSword/Zweihander = 10, GreatHammer = 15):
    // 5 * 0.5 (Portable Ladder) = 2.5 < 5.0 (stays attached); 5 * 1.0 (Rope) = 5.0 >= 5.0 (detaches);
    // 10 * 0.5 = 5.0 >= 5.0 (heavy weapons detach both).
    public const float DefaultClimbDetachThreshold = 5.0f;

    /// <summary>
    /// Evaluates whether a knockback impulse applied while Climbing detaches the climber
    /// into a Falling state after applying the connection's knockback multiplier
    /// (50% portable ladder, 100% rope).
    /// </summary>
    public static bool ShouldDetachFromClimb(
        VerticalMovementState currentState,
        ElevationConnectionType connectionType,
        float effectiveKnockbackPower,
        ElevationConfig config,
        out float scaledPower)
    {
        scaledPower = effectiveKnockbackPower;
        if (currentState != VerticalMovementState.Climbing || effectiveKnockbackPower <= 0f)
        {
            return false;
        }

        float multiplier = VerticalMovementRules.ResolveKnockbackReceivedMultiplier(currentState, connectionType, config);
        scaledPower = effectiveKnockbackPower * multiplier;
        float threshold = config != null ? config.ClimbDetachKnockbackThreshold : DefaultClimbDetachThreshold;
        return scaledPower >= threshold;
    }

    /// <summary>
    /// Returns true if an active knockback pushing an entity onto/over an open edge with a validated
    /// lower receptor triggers a forced fall (Doc 24 §3: borders without a valid receptor NEVER trigger falls).
    /// </summary>
    public static bool ShouldTriggerEdgeFall(
        bool isKnockbackActive,
        ElevationBand currentBand,
        bool hasValidReceptor,
        ElevationBand receptorBand)
    {
        if (!isKnockbackActive || !hasValidReceptor)
        {
            return false;
        }

        return ElevationMath.IsValidDropSpan(currentBand, receptorBand);
    }
}
