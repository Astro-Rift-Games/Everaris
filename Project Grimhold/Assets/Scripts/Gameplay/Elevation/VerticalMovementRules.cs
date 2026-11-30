using UnityEngine;

/// <summary>
/// Pure vertical state rules for Grounded, Climbing, Falling and Landing (Doc 24 §3, §6.2, §7, §8).
/// </summary>
public static class VerticalMovementRules
{
    public const float MinClimbInputThreshold = 0.1f;

    /// <summary>
    /// Attacks and abilities are allowed only while Grounded (including structural stairs)
    /// and strictly blocked during Climbing, Falling and Landing (Doc 24 §6.2, CA-08).
    /// </summary>
    public static bool CanPerformOffensiveActions(VerticalMovementState state)
    {
        return state == VerticalMovementState.Grounded;
    }

    /// <summary>
    /// Damage is ALWAYS received in every vertical state — no airborne immunity (Doc 24 §6.2, §11).
    /// </summary>
    public static bool CanReceiveDamage(VerticalMovementState state) => true;

    /// <summary>
    /// Sprint is forbidden during Climbing, Falling and Landing (Doc 24 §7, §8).
    /// </summary>
    public static bool CanSprint(VerticalMovementState state)
    {
        return state == VerticalMovementState.Grounded;
    }

    /// <summary>
    /// Climbing never consumes Stamina, even when pausing, resuming or reversing direction (Doc 24 §7, CA-08).
    /// </summary>
    public static float ResolveClimbStaminaCostPerSecond() => 0f;

    /// <summary>
    /// Resolves horizontal/voluntary speed multiplier for the current vertical state and post-landing phase.
    /// </summary>
    public static float ResolveMovementSpeedMultiplier(
        VerticalMovementState state,
        ElevationConnectionType connectionType,
        float fallDistanceCotas,
        bool isPostLandingSlowActive,
        ElevationConfig config)
    {
        float stairMult = config != null ? config.StructuralStairSpeedMultiplier : 1.0f;
        switch (state)
        {
            case VerticalMovementState.Grounded:
                if (isPostLandingSlowActive)
                {
                    return ResolvePostLandingSlowMultiplier(fallDistanceCotas, config);
                }
                return connectionType == ElevationConnectionType.StructuralStair ? stairMult : 1.0f;

            case VerticalMovementState.Landing:
                return ResolveLandingSpeedMultiplier(fallDistanceCotas, config);

            case VerticalMovementState.Climbing:
            case VerticalMovementState.Falling:
            default:
                return 0f;
        }
    }

    /// <summary>
    /// Resolves climbing speed relative to base movement speed (Doc 24 §7, §13):
    /// Portable Ladder: 65% ascent / 80% descent. Rope: 40% ascent / 60% descent.
    /// </summary>
    public static float ResolveClimbSpeedMultiplier(
        ElevationConnectionType connectionType,
        sbyte climbDirection,
        ElevationConfig config)
    {
        if (climbDirection == 0)
        {
            return 0f;
        }

        bool ascending = climbDirection > 0;
        if (connectionType == ElevationConnectionType.PortableLadder)
        {
            return ascending
                ? (config != null ? config.PortableLadderAscentSpeedMultiplier : 0.65f)
                : (config != null ? config.PortableLadderDescentSpeedMultiplier : 0.80f);
        }

        if (connectionType == ElevationConnectionType.Rope)
        {
            return ascending
                ? (config != null ? config.RopeAscentSpeedMultiplier : 0.40f)
                : (config != null ? config.RopeDescentSpeedMultiplier : 0.60f);
        }

        return 0f;
    }

    /// <summary>
    /// Resolves knockback scaling received while Climbing (Doc 24 §7, §13):
    /// Portable Ladder 50%, Rope 100%, Grounded/other 100%.
    /// </summary>
    public static float ResolveKnockbackReceivedMultiplier(
        VerticalMovementState state,
        ElevationConnectionType connectionType,
        ElevationConfig config)
    {
        if (state != VerticalMovementState.Climbing)
        {
            return 1f;
        }

        return connectionType switch
        {
            ElevationConnectionType.PortableLadder => config != null ? config.PortableLadderKnockbackMultiplier : 0.50f,
            ElevationConnectionType.Rope => config != null ? config.RopeKnockbackMultiplier : 1.00f,
            _ => 1f
        };
    }

    /// <summary>
    /// Advances Climbing progress deterministically on a tick. Supports pause (direction 0) and reversal (+/-1).
    /// Returns true if the climber reached either end (progress <= 0 at bottom or >= 1 at top).
    /// </summary>
    public static bool StepClimbProgress(
        float currentProgress,
        sbyte direction,
        float baseMoveSpeed,
        ElevationConnectionType connectionType,
        int spanCotas,
        float deltaTime,
        ElevationConfig config,
        out float nextProgress,
        out bool reachedTop,
        out bool reachedBottom)
    {
        reachedTop = false;
        reachedBottom = false;
        nextProgress = Mathf.Clamp01(currentProgress);

        if (direction == 0 || spanCotas <= 0 || baseMoveSpeed <= 0f || deltaTime <= 0f)
        {
            return false;
        }

        float cotaWorldUnits = config != null ? Mathf.Max(0.1f, config.CotaVerticalWorldUnits) : 3.5f;
        float totalVerticalUnits = spanCotas * cotaWorldUnits;
        float climbSpeed = baseMoveSpeed * ResolveClimbSpeedMultiplier(connectionType, direction, config);
        float deltaProgress = (climbSpeed * deltaTime) / totalVerticalUnits;

        nextProgress = currentProgress + (direction > 0 ? deltaProgress : -deltaProgress);
        if (nextProgress >= 1f)
        {
            nextProgress = 1f;
            reachedTop = true;
            return true;
        }

        if (nextProgress <= 0f)
        {
            nextProgress = 0f;
            reachedBottom = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Resolves climb direction intent (-1, 0, +1) from vertical movement input.
    /// </summary>
    public static sbyte ResolveClimbDirection(Vector2 moveInput)
    {
        if (moveInput.y >= MinClimbInputThreshold) return 1;
        if (moveInput.y <= -MinClimbInputThreshold) return -1;
        return 0;
    }

    /// <summary>
    /// Evaluates Landing duration in seconds from fall distance d in cotas (Doc 24 §8, §13):
    /// 1 cota = 0.25s, 2 cotas = 0.70s (linearly interpolated for intermediate heights).
    /// </summary>
    public static float ResolveLandingDurationSeconds(float fallDistanceCotas, ElevationConfig config)
    {
        float d = Mathf.Clamp(fallDistanceCotas, 0f, ElevationMath.MaxBandSpan);
        if (d <= 0f) return 0f;

        float d1 = config != null ? config.LandingDurationOneCotaSeconds : 0.25f;
        float d2 = config != null ? config.LandingDurationTwoCotasSeconds : 0.70f;
        return d <= 1f ? d1 * d : Mathf.Lerp(d1, d2, d - 1f);
    }

    public static float ResolveLandingSpeedMultiplier(float fallDistanceCotas, ElevationConfig config)
    {
        float d = Mathf.Clamp(fallDistanceCotas, 0f, ElevationMath.MaxBandSpan);
        float s1 = config != null ? config.LandingSpeedMultiplierOneCota : 0.60f;
        float s2 = config != null ? config.LandingSpeedMultiplierTwoCotas : 0.30f;
        if (d <= 1f) return Mathf.Lerp(1f, s1, d);
        return Mathf.Lerp(s1, s2, d - 1f);
    }

    public static float ResolvePostLandingSlowDurationSeconds(float fallDistanceCotas, ElevationConfig config)
    {
        float d = Mathf.Clamp(fallDistanceCotas, 0f, ElevationMath.MaxBandSpan);
        if (d <= 0f) return 0f;

        float t1 = config != null ? config.PostLandingSlowDurationOneCotaSeconds : 0.75f;
        float t2 = config != null ? config.PostLandingSlowDurationTwoCotasSeconds : 1.50f;
        return d <= 1f ? t1 * d : Mathf.Lerp(t1, t2, d - 1f);
    }

    public static float ResolvePostLandingSlowMultiplier(float fallDistanceCotas, ElevationConfig config)
    {
        float d = Mathf.Clamp(fallDistanceCotas, 0f, ElevationMath.MaxBandSpan);
        float s1 = config != null ? config.PostLandingSlowMultiplierOneCota : 0.70f;
        float s2 = config != null ? config.PostLandingSlowMultiplierTwoCotas : 0.50f;
        if (d <= 1f) return Mathf.Lerp(1f, s1, d);
        return Mathf.Lerp(s1, s2, d - 1f);
    }

    public static int ComputeFallDurationTicks(float fallDistanceCotas, float deltaTime, ElevationConfig config)
    {
        float d = Mathf.Clamp(fallDistanceCotas, 0.1f, ElevationMath.MaxBandSpan);
        float secondsPerCota = config != null ? Mathf.Max(0.05f, config.FallDurationPerCotaSeconds) : 0.65f;
        float dt = deltaTime > 0f ? deltaTime : (1f / 60f);
        return Mathf.Max(1, Mathf.CeilToInt((d * secondsPerCota) / dt));
    }
}
