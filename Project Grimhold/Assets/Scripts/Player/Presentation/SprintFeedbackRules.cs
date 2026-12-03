using UnityEngine;

/// <summary>
/// Pure rules for the sprint start/stop feedback (dust puff, squash, lean). Presentation only: every
/// input is observed render state and nothing here feeds back into simulation.
/// </summary>
public static class SprintFeedbackRules
{
    /// <summary>Horizontal growth of a squash relative to its vertical compression (keeps the volume roughly constant).</summary>
    public const float SquashWidthRatio = 0.75f;

    /// <summary>
    /// Decay of a one-shot pulse: 1 at its start, 0 at or after <paramref name="duration"/>, easing out
    /// (quadratic). A non-positive duration disables the pulse.
    /// </summary>
    public static float PulseWeight(float elapsed, float duration)
    {
        if (!(duration > 0f))
        {
            return 0f;
        }

        float remaining = 1f - Mathf.Clamp01(elapsed / duration);
        return remaining * remaining;
    }

    /// <summary>
    /// Local scale of the visual root for a squash: compressed vertically by <paramref name="amount"/> and widened by
    /// <see cref="SquashWidthRatio"/> of it, scaled by the pulse weight. A non-positive amount is the rest scale.
    /// </summary>
    public static Vector2 SquashScale(float amount, float weight)
    {
        if (!(amount > 0f) || !(weight > 0f))
        {
            return Vector2.one;
        }

        float applied = amount * Mathf.Clamp01(weight);
        return new Vector2(1f + applied * SquashWidthRatio, 1f - applied);
    }

    /// <summary>
    /// Target roll (degrees around Z) while sprinting: leans toward the horizontal movement direction (clockwise when
    /// moving right) and scales with its horizontal component, so vertical movement stays upright. Zero when not
    /// sprinting or when <paramref name="maxDegrees"/> is not positive.
    /// </summary>
    public static float LeanTarget(bool active, float directionX, float maxDegrees)
    {
        if (!active || !(maxDegrees > 0f))
        {
            return 0f;
        }

        return -Mathf.Clamp(directionX, -1f, 1f) * maxDegrees;
    }

    /// <summary>Eases the lean toward its target (critically damped, no overshoot); a smooth time of zero snaps.</summary>
    public static float SmoothLean(float current, float target, ref float velocity, float smoothTime, float deltaTime)
    {
        if (smoothTime <= 0f)
        {
            velocity = 0f;
            return target;
        }

        return Mathf.SmoothDamp(current, target, ref velocity, smoothTime, float.PositiveInfinity, deltaTime);
    }

    /// <summary>
    /// Whether a new dust burst may be emitted. Sprint can drop and resume within a moment (an attack gate, a stamina
    /// edge), so bursts closer than <paramref name="minInterval"/> are suppressed; a non-positive interval never suppresses.
    /// </summary>
    public static bool CanEmitDust(float now, float lastEmit, float minInterval)
    {
        return minInterval <= 0f || now - lastEmit >= minInterval;
    }
}
