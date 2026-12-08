using System;
using UnityEngine;

/// <summary>
/// Local, visual-only simulation of the debris pieces a broken crate or jar leaves behind. Characters
/// moving through the pieces push them along their movement direction; the pieces slide and spin, lose
/// speed to friction until they stop, and a piece that has travelled far enough fades out and is removed
/// for good. Pieces nobody touches stay where they are.
/// <para>
/// This is not Unity physics: pieces never collide with each other or with walls, there are no bodies or
/// colliders, and nothing here is replicated or read by gameplay. All arrays are sized once, so stepping
/// allocates nothing. Positions are world units; the caller owns the mapping to renderers.
/// </para>
/// </summary>
public sealed class BreakableDebrisSimulation
{
    private readonly Vector2[] _positions;
    private readonly Vector2[] _velocities;
    private readonly float[] _radii;
    private readonly float[] _rotations;
    private readonly float[] _spins;
    private readonly float[] _travelled;
    private readonly float[] _fadeElapsed;
    private readonly float[] _alphas;
    private readonly bool[] _fading;
    private readonly bool[] _removed;
    private int _count;
    private int _active;

    public BreakableDebrisSimulation(int capacity)
    {
        if (capacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _positions = new Vector2[capacity];
        _velocities = new Vector2[capacity];
        _radii = new float[capacity];
        _rotations = new float[capacity];
        _spins = new float[capacity];
        _travelled = new float[capacity];
        _fadeElapsed = new float[capacity];
        _alphas = new float[capacity];
        _fading = new bool[capacity];
        _removed = new bool[capacity];
    }

    public int Count => _count;

    /// <summary>True while at least one piece has not been removed.</summary>
    public bool HasActivePieces => _active > 0;

    /// <summary>Starts a fresh set of <paramref name="count"/> pieces; place each with <see cref="SetPiece"/>.</summary>
    public void Begin(int count)
    {
        if (count < 0 || count > _positions.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        _count = count;
        _active = count;
        for (int index = 0; index < count; index++)
        {
            _positions[index] = default;
            _velocities[index] = default;
            _radii[index] = 0f;
            _rotations[index] = 0f;
            _spins[index] = 0f;
            _travelled[index] = 0f;
            _fadeElapsed[index] = 0f;
            _alphas[index] = 1f;
            _fading[index] = false;
            _removed[index] = false;
        }
    }

    /// <summary>Forgets every piece.</summary>
    public void Clear()
    {
        _count = 0;
        _active = 0;
    }

    public void SetPiece(int index, Vector2 position, float radius, float rotationDegrees)
    {
        if ((uint)index >= (uint)_count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        _positions[index] = position;
        _radii[index] = Mathf.Max(0f, radius);
        _rotations[index] = rotationDegrees;
    }

    public Vector2 GetPosition(int index) => _positions[index];
    public Vector2 GetVelocity(int index) => _velocities[index];
    public float GetRotation(int index) => _rotations[index];
    public float GetAlpha(int index) => _alphas[index];
    public float GetTravelled(int index) => _travelled[index];
    public bool IsRemoved(int index) => _removed[index];
    public bool IsFading(int index) => _fading[index];

    /// <summary>Box around the pieces that have not been removed, radii included. False when none remain.</summary>
    public bool TryGetBounds(out Vector2 min, out Vector2 max)
    {
        min = default;
        max = default;
        bool any = false;
        for (int index = 0; index < _count; index++)
        {
            if (_removed[index])
            {
                continue;
            }

            Vector2 position = _positions[index];
            float radius = _radii[index];
            if (!any)
            {
                min = new Vector2(position.x - radius, position.y - radius);
                max = new Vector2(position.x + radius, position.y + radius);
                any = true;
                continue;
            }

            min.x = Mathf.Min(min.x, position.x - radius);
            min.y = Mathf.Min(min.y, position.y - radius);
            max.x = Mathf.Max(max.x, position.x + radius);
            max.y = Mathf.Max(max.y, position.y + radius);
        }

        return any;
    }

    /// <summary>
    /// Advances every active piece by <paramref name="deltaTime"/> seconds. Only the first
    /// <paramref name="pusherCount"/> entries of <paramref name="pushers"/> are read.
    /// </summary>
    public void Step(float deltaTime, BreakableDebrisPusher[] pushers, int pusherCount, in BreakableDebrisTuning tuning)
    {
        if (!(deltaTime > 0f) || _active == 0)
        {
            return;
        }

        float blend = 1f - Mathf.Exp(-tuning.PushResponse * deltaTime);
        for (int index = 0; index < _count; index++)
        {
            if (_removed[index])
            {
                continue;
            }

            if (_fading[index])
            {
                AdvanceFade(index, deltaTime, in tuning);
                if (_removed[index])
                {
                    continue;
                }
            }

            for (int pusherIndex = 0; pusherIndex < pusherCount; pusherIndex++)
            {
                ApplyPush(index, in pushers[pusherIndex], blend, in tuning);
            }

            Move(index, deltaTime, in tuning);
        }
    }

    private void AdvanceFade(int index, float deltaTime, in BreakableDebrisTuning tuning)
    {
        _fadeElapsed[index] += deltaTime;
        if (_fadeElapsed[index] >= tuning.FadeDuration)
        {
            _alphas[index] = 0f;
            _removed[index] = true;
            _velocities[index] = default;
            _spins[index] = 0f;
            _active--;
            return;
        }

        _alphas[index] = 1f - _fadeElapsed[index] / tuning.FadeDuration;
    }

    private void ApplyPush(int index, in BreakableDebrisPusher pusher, float blend, in BreakableDebrisTuning tuning)
    {
        float speed = pusher.Velocity.magnitude;
        if (speed < tuning.MinPusherSpeed || !Overlaps(_positions[index], _radii[index], in pusher))
        {
            return;
        }

        Vector2 direction = pusher.Velocity / speed;
        Vector2 outward = _positions[index] - pusher.Position;
        float distance = outward.magnitude;
        outward = distance > 0.0001f ? outward / distance : Vector2.zero;

        // The walking direction dominates; the outward share scatters pieces instead of stacking them.
        Vector2 push = (direction + outward * tuning.OutwardFraction).normalized;
        Vector2 target = push * (speed * tuning.PushSpeedFactor);
        Vector2 velocity = _velocities[index];
        if (Vector2.Dot(velocity, push) < Vector2.Dot(target, push))
        {
            velocity += (target - velocity) * blend;
            _velocities[index] = velocity;
        }

        float side = direction.x * outward.y - direction.y * outward.x;
        float targetSpin = Mathf.Clamp((side >= 0f ? 1f : -1f) * speed * tuning.SpinPerSpeed, -tuning.MaxSpin, tuning.MaxSpin);
        _spins[index] += (targetSpin - _spins[index]) * blend;
    }

    private void Move(int index, float deltaTime, in BreakableDebrisTuning tuning)
    {
        Vector2 velocity = _velocities[index];
        float speed = velocity.magnitude;
        if (speed > tuning.MaxSpeed)
        {
            velocity *= tuning.MaxSpeed / speed;
            speed = tuning.MaxSpeed;
        }

        if (speed > 0f)
        {
            _positions[index] += velocity * deltaTime;
            _travelled[index] += speed * deltaTime;
            float remaining = speed - tuning.Deceleration * deltaTime;
            velocity = remaining > 0f ? velocity * (remaining / speed) : Vector2.zero;
        }

        _velocities[index] = velocity;

        float spin = _spins[index];
        if (spin != 0f)
        {
            _rotations[index] += spin * deltaTime;
            float remainingSpin = Mathf.Abs(spin) - tuning.SpinDeceleration * deltaTime;
            _spins[index] = remainingSpin > 0f ? Mathf.Sign(spin) * remainingSpin : 0f;
        }

        if (!_fading[index] && _travelled[index] >= tuning.TravelBeforeFade)
        {
            _fading[index] = true;
            _fadeElapsed[index] = 0f;
        }
    }

    private static bool Overlaps(Vector2 center, float radius, in BreakableDebrisPusher pusher)
    {
        float dx = Mathf.Max(Mathf.Abs(center.x - pusher.Position.x) - pusher.HalfExtents.x, 0f);
        float dy = Mathf.Max(Mathf.Abs(center.y - pusher.Position.y) - pusher.HalfExtents.y, 0f);
        return dx * dx + dy * dy < radius * radius;
    }
}
