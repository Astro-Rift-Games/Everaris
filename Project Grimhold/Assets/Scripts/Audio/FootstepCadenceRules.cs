/// <summary>
/// Pure rules that turn an observed planar speed into a footstep interval. The interval keeps the
/// authored walk cadence at the reference speed and shortens proportionally when the character
/// moves faster (sprint). Presentation-only: the speed is observed (<see cref="ObservedMotion"/>), never fed back to simulation.
/// </summary>
public static class FootstepCadenceRules
{
    /// <summary>Walk speed (units/second) at which the authored step interval applies.</summary>
    public const float DefaultReferenceSpeed = 4f;

    /// <summary>Shortest allowed interval between steps, so very fast motion never machine-guns the clip.</summary>
    public const float DefaultMinInterval = 0.15f;

    /// <summary>Observed speeds at or below this value (units/second) are standing still: no steps.</summary>
    public const float MovingSpeedThreshold = 0.1f;

    /// <summary>Speeds above this multiple of the reference speed are snaps (teleport, respawn), not walking.</summary>
    public const float MaxPlausibleSpeedMultiplier = 4f;

    /// <summary>The slowest cadence is this multiple of the base interval (creeping never stalls steps entirely).</summary>
    public const float MaxIntervalMultiplier = 2f;

    /// <summary>
    /// Resolves the step interval for the observed speed (the smoothed speed of <see cref="ObservedMotion"/>, which
    /// is measured over the time since the render position last changed, so network tick granularity and frame
    /// rate do not change it). Returns false (no steps) when the speed is not a plausible walking or running speed
    /// or when the inputs are invalid.
    /// </summary>
    public static bool TryResolveInterval(
        float baseInterval,
        float referenceSpeed,
        float observedSpeed,
        float minInterval,
        out float interval)
    {
        interval = 0f;

        if (!(baseInterval > 0f) || !(referenceSpeed > 0f) || float.IsNaN(observedSpeed))
        {
            return false;
        }

        if (observedSpeed <= MovingSpeedThreshold || observedSpeed > referenceSpeed * MaxPlausibleSpeedMultiplier)
        {
            return false;
        }

        float maxInterval = System.Math.Max(baseInterval * MaxIntervalMultiplier, minInterval);
        float scaled = baseInterval * (referenceSpeed / observedSpeed);
        interval = System.Math.Min(System.Math.Max(scaled, minInterval), maxInterval);
        return true;
    }
}
