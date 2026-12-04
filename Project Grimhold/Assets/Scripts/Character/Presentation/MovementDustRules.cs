using UnityEngine;

/// <summary>One dust emission: how many particles, their size in world units and their peak alpha.</summary>
public readonly struct DustPuff
{
    public DustPuff(int count, float size, float alpha)
    {
        Count = count;
        Size = size;
        Alpha = alpha;
    }

    public int Count { get; }
    public float Size { get; }
    public float Alpha { get; }
}

/// <summary>
/// Pure rules for local movement dust (footsteps and landing). Presentation only: the inputs are observed values
/// (render speed, confirmed fall distance) and nothing here feeds back to simulation. Puffs are deliberately small and
/// translucent so gameplay readability outranks decoration. Footstep gating reuses <see cref="FootstepCadenceRules"/>
/// so dust and footstep audio share one definition of "moving".
/// </summary>
public static class MovementDustRules
{
    public const int FootstepMinCount = 1;
    public const int FootstepMaxCount = 3;
    public const float FootstepMinSize = 0.05f;
    public const float FootstepMaxSize = 0.10f;
    public const float FootstepMinAlpha = 0.25f;
    public const float FootstepMaxAlpha = 0.40f;

    /// <summary>Speed as a multiple of the reference (walk) speed at which a footstep puff reaches its maximum (sprint).</summary>
    public const float FootstepMaxSpeedRatio = 1.5f;

    public const int LandingMinCount = 8;
    public const int LandingMaxCount = 24;
    public const float LandingMinSize = 0.10f;
    public const float LandingMaxSize = 0.20f;
    public const float LandingMinAlpha = 0.40f;
    public const float LandingMaxAlpha = 0.60f;

    /// <summary>Fall distance in cotas at which the landing puff reaches its maximum; larger falls are clamped.</summary>
    public const float LandingMaxFallHeight = 3f;

    /// <summary>
    /// Resolves the footstep puff for the observed planar speed. False when the character is standing still, the speed
    /// is not plausible walking/running motion (<see cref="FootstepCadenceRules"/>), the inputs are invalid, the
    /// character is airborne (falling, climbing), or the local viewer does not see the character
    /// (<paramref name="isVisible"/> false, so fog-hidden characters never leak their footsteps).
    /// </summary>
    public static bool TryResolveFootstep(
        float observedSpeed, float referenceSpeed, bool isAirborne, bool isVisible, out DustPuff puff)
    {
        puff = default;

        if (!isVisible || isAirborne || !(referenceSpeed > 0f) || float.IsNaN(observedSpeed))
        {
            return false;
        }

        if (observedSpeed <= FootstepCadenceRules.MovingSpeedThreshold
            || observedSpeed > referenceSpeed * FootstepCadenceRules.MaxPlausibleSpeedMultiplier)
        {
            return false;
        }

        float t = Mathf.Clamp01(observedSpeed / (referenceSpeed * FootstepMaxSpeedRatio));
        puff = new DustPuff(
            Mathf.RoundToInt(Mathf.Lerp(FootstepMinCount, FootstepMaxCount, t)),
            Mathf.Lerp(FootstepMinSize, FootstepMaxSize, t),
            Mathf.Lerp(FootstepMinAlpha, FootstepMaxAlpha, t));
        return true;
    }

    /// <summary>
    /// Resolves the landing puff for a fall distance (cotas). False for zero, negative or non-finite distances and
    /// when the local viewer does not see the character (<paramref name="isVisible"/> false).
    /// Distances beyond <see cref="LandingMaxFallHeight"/> are clamped.
    /// </summary>
    public static bool TryResolveLanding(float fallHeight, bool isVisible, out DustPuff puff)
    {
        puff = default;

        if (!isVisible || !(fallHeight > 0f) || float.IsInfinity(fallHeight))
        {
            return false;
        }

        float t = Mathf.Clamp01(fallHeight / LandingMaxFallHeight);
        puff = new DustPuff(
            Mathf.RoundToInt(Mathf.Lerp(LandingMinCount, LandingMaxCount, t)),
            Mathf.Lerp(LandingMinSize, LandingMaxSize, t),
            Mathf.Lerp(LandingMinAlpha, LandingMaxAlpha, t));
        return true;
    }

    /// <summary>
    /// Advances the footstep timer and returns true when a step is due, mirroring the audio timer: a timer armed at a
    /// slower cadence never delays the first step after speeding up. On a step the timer is re-armed to
    /// <paramref name="interval"/>.
    /// </summary>
    public static bool AdvanceStepTimer(ref float timer, float deltaTime, float interval)
    {
        timer = Mathf.Min(timer, interval) - deltaTime;
        if (timer > 0f)
        {
            return false;
        }

        timer = interval;
        return true;
    }
}
