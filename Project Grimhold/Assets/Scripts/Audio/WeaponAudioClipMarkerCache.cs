using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Reads authored audio marker timestamps from <see cref="AnimationClip.events"/> once per clip
/// and caches them for zero-allocation runtime lookup. Falls back to the weapon's authored
/// release time when a clip carries no audio marker.
/// </summary>
public sealed class WeaponAudioClipMarkerCache
{
    private const string AudioMarkerPrefix = "Audio_";

    private readonly Dictionary<AnimationClip, float> _markerSecondsByClip = new();

    public float ResolveTriggerSeconds(AnimationClip clip, float fallbackSeconds)
    {
        if (clip == null)
        {
            return fallbackSeconds;
        }

        if (_markerSecondsByClip.TryGetValue(clip, out float cached))
        {
            return cached >= 0f ? cached : fallbackSeconds;
        }

        float resolved = -1f;
        AnimationEvent[] events = clip.events;
        for (int i = 0; i < events.Length; i++)
        {
            string functionName = events[i].functionName;
            if (!string.IsNullOrEmpty(functionName) &&
                functionName.StartsWith(AudioMarkerPrefix, StringComparison.Ordinal))
            {
                resolved = events[i].time;
                break;
            }
        }

        _markerSecondsByClip[clip] = resolved;
        return resolved >= 0f ? resolved : fallbackSeconds;
    }
}
