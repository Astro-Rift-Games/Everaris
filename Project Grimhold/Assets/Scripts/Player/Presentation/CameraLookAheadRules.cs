using UnityEngine;

/// <summary>
/// Pure rules for the sprint camera look-ahead. Presentation only: the direction is observed
/// from the followed target's rendered motion (<see cref="ObservedMotion"/>) and never feeds back into simulation.
/// </summary>
public static class CameraLookAheadRules
{
    /// <summary>
    /// Offset the camera leads by: the unit movement direction times the configured distance while sprinting.
    /// Zero when not sprinting, when the distance is zero or negative (disabled), or without a direction.
    /// </summary>
    public static Vector2 ResolveTarget(bool isSprinting, Vector2 direction, float distance)
    {
        if (!isSprinting || !(distance > 0f) || direction.sqrMagnitude <= Mathf.Epsilon)
        {
            return Vector2.zero;
        }

        return direction.normalized * distance;
    }

    /// <summary>
    /// Eases the look-ahead toward its target in and out (critically damped, no overshoot).
    /// A smooth time of zero applies the target instantly.
    /// </summary>
    public static Vector2 Smooth(Vector2 current, Vector2 target, ref Vector2 velocity, float smoothTime, float deltaTime)
    {
        if (smoothTime <= 0f)
        {
            velocity = Vector2.zero;
            return target;
        }

        return Vector2.SmoothDamp(current, target, ref velocity, smoothTime, float.PositiveInfinity, deltaTime);
    }

    /// <summary>
    /// Adds the look-ahead to the cursor offset and keeps the sum within the maximum offset distance and, per axis,
    /// within the safe area (<paramref name="safeMargin"/>, fraction of the half extent), the same guarantee
    /// <see cref="GameplayCameraMath.CursorOffset"/> gives the cursor alone: sprinting never pushes the player
    /// closer to the screen edge than the cursor could. A sum that is already inside is returned unchanged.
    /// </summary>
    public static Vector2 Combine(Vector2 cursorOffset, Vector2 lookAhead, float maxDistance, Vector2 viewHalfExtents, float safeMargin)
    {
        if (!(maxDistance > 0f))
        {
            return Vector2.zero;
        }

        Vector2 combined = Vector2.ClampMagnitude(cursorOffset + lookAhead, maxDistance);

        float visibleFraction = 1f - Mathf.Clamp01(safeMargin);
        float maxX = viewHalfExtents.x * visibleFraction;
        float maxY = viewHalfExtents.y * visibleFraction;
        return new Vector2(
            Mathf.Clamp(combined.x, -maxX, maxX),
            Mathf.Clamp(combined.y, -maxY, maxY));
    }
}
