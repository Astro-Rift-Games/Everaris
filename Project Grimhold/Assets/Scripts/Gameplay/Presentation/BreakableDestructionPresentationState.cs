using System;

/// <summary>
/// Local breakable presentation state; never writes authoritative breakable state. It tracks
/// whether the breakable looks cracked (alive and damaged, a state rather than a one-shot) and the
/// explosion playback with per-frame durations. Playback starts only on a false-to-true destroyed
/// edge observed after initialization, so a breakable that is already destroyed when it spawns
/// (late join, restore) shows the last frame.
/// </summary>
public sealed class BreakableDestructionPresentationState
{
    private bool _initialized;
    private bool _destroyed;
    private bool _damaged;
    private float _elapsed;

    public bool IsPlaying { get; private set; }

    /// <summary>
    /// True once a live explosion has run through all of its frames. Unlike <see cref="IsPlaying"/> turning
    /// false it is never set by <see cref="Complete"/> (despawn, disable) or by a breakable that spawned
    /// already destroyed, so it marks the one moment the explosion image is the remains this peer watched form.
    /// </summary>
    public bool PlayedToEnd { get; private set; }

    /// <summary>True while the breakable is alive and damaged.</summary>
    public bool IsCracked => !_destroyed && _damaged;

    public void Initialize(bool destroyed, bool damaged)
    {
        _initialized = true;
        _destroyed = destroyed;
        _damaged = damaged;
        _elapsed = 0f;
        IsPlaying = false;
        PlayedToEnd = false;
    }

    /// <summary>Returns true only on the destroyed edge that starts the explosion.</summary>
    public bool Observe(bool destroyed, bool damaged)
    {
        if (!_initialized)
        {
            Initialize(destroyed, damaged);
            return false;
        }

        if (_destroyed)
        {
            return false;
        }

        _damaged = damaged;
        if (!destroyed)
        {
            return false;
        }

        _destroyed = true;
        _elapsed = 0f;
        IsPlaying = true;
        PlayedToEnd = false;
        return true;
    }

    /// <summary>
    /// Advances the explosion by <paramref name="deltaTime"/> and returns the frame to show, holding
    /// the last frame once the cumulative <paramref name="frameDurations"/> have elapsed. Before
    /// destruction it returns the first frame.
    /// </summary>
    public int Advance(float deltaTime, float[] frameDurations)
    {
        int lastFrame = frameDurations.Length - 1;
        if (lastFrame < 0)
        {
            return 0;
        }

        if (!IsPlaying)
        {
            return _destroyed ? lastFrame : 0;
        }

        _elapsed += Math.Max(0f, deltaTime);
        float frameEnd = 0f;
        for (int frame = 0; frame < frameDurations.Length; frame++)
        {
            frameEnd += frameDurations[frame];
            if (_elapsed < frameEnd)
            {
                return frame;
            }
        }

        IsPlaying = false;
        PlayedToEnd = true;
        return lastFrame;
    }

    /// <summary>Ends playback early; a destroyed breakable then holds the last frame.</summary>
    public void Complete()
    {
        IsPlaying = false;
    }
}
