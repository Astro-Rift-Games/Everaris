using UnityEngine;

/// <summary>
/// Observes the planar motion (direction and speed) of a transform from its rendered position. Presentation only.
///
/// Render positions often change only on some frames (network tick granularity: a proxy or a predicted object is
/// stepped at the tick rate while frames run faster). Dividing every frame's displacement by that frame's delta time
/// would read a tick frame as a burst of speed and the frames in between as standing still, so the speed is measured
/// over the time elapsed since the previous position change instead: displacement divided by the seconds accumulated
/// across the frames where the position repeated. Consecutive samples are folded in as time-weighted sums
/// (smoothed distance over smoothed time), not as an average of per-sample speeds: the time between changes is
/// quantized to whole frames, and averaging the quotients would bias the speed upward. A repeated position is not a
/// stop until <see cref="HoldSeconds"/> have passed without any change.
///
/// Snaps (teleport, respawn) read as a speed above <see cref="MaxSpeed"/> and are ignored. The first position change
/// after a stop is only a new baseline, because the time the object actually spent moving is unknown (it would divide
/// by the whole stop and report a bogus slow speed); the next change yields the first sample.
/// </summary>
public struct ObservedMotion
{
    /// <summary>How long a repeated render position keeps the last motion before it counts as standing still.</summary>
    public const float HoldSeconds = 0.2f;

    /// <summary>Planar speeds (units/second) at or below this are standing still: no motion and no direction.</summary>
    public const float MinSpeed = 0.1f;

    /// <summary>Planar speeds above this (units/second) are snaps (teleport, respawn), not motion.</summary>
    public const float MaxSpeed = 30f;

    /// <summary>Rate (1/second) of the exponential smoothing that folds consecutive samples together.</summary>
    public const float SpeedSmoothingRate = 12f;

    // Squared distance below which the render position counts as repeated (not changed).
    private const float RepeatedPositionSqrDistance = 1e-10f;

    private bool _hasPosition;
    private Vector2 _lastPosition;
    private float _secondsSinceChange;
    private float _smoothedDistance;
    private float _smoothedSeconds;

    /// <summary>Unit direction of the last observed motion; zero until a sample exists.</summary>
    public Vector2 Direction { get; private set; }

    /// <summary>Smoothed planar speed (units/second); zero when standing still.</summary>
    public float Speed { get; private set; }

    /// <summary>True while the object moved within the last <see cref="HoldSeconds"/> faster than <see cref="MinSpeed"/>.</summary>
    public bool HasRecentMotion => Direction.sqrMagnitude > 0f && Speed > MinSpeed && _secondsSinceChange <= HoldSeconds;

    /// <summary>Folds the rendered position of one frame in. The first call is only a baseline; a non-positive delta time is ignored.</summary>
    public void Observe(Vector2 position, float deltaTime)
    {
        if (!_hasPosition)
        {
            _lastPosition = position;
            _hasPosition = true;
            _secondsSinceChange = 0f;
            return;
        }

        if (!(deltaTime > 0f))
        {
            return;
        }

        float secondsBefore = _secondsSinceChange;
        _secondsSinceChange += deltaTime;

        Vector2 delta = position - _lastPosition;
        float sqrDistance = delta.sqrMagnitude;
        if (!(sqrDistance > RepeatedPositionSqrDistance))
        {
            if (_secondsSinceChange > HoldSeconds)
            {
                ClearSpeed();
            }

            return;
        }

        _lastPosition = position;
        _secondsSinceChange = 0f;
        if (secondsBefore > HoldSeconds)
        {
            ClearSpeed();
            return;
        }

        float elapsed = secondsBefore + deltaTime;
        float distance = Mathf.Sqrt(sqrDistance);
        float sample = distance / elapsed;
        if (!(sample <= MaxSpeed))
        {
            return;
        }

        float keep = Mathf.Exp(-SpeedSmoothingRate * elapsed);
        _smoothedDistance = _smoothedDistance * keep + distance;
        _smoothedSeconds = _smoothedSeconds * keep + elapsed;
        Speed = _smoothedDistance / _smoothedSeconds;

        if (sample > MinSpeed)
        {
            Direction = delta / distance;
        }
    }

    public void Reset()
    {
        _hasPosition = false;
        _lastPosition = Vector2.zero;
        _secondsSinceChange = 0f;
        Direction = Vector2.zero;
        ClearSpeed();
    }

    private void ClearSpeed()
    {
        Speed = 0f;
        _smoothedDistance = 0f;
        _smoothedSeconds = 0f;
    }
}
