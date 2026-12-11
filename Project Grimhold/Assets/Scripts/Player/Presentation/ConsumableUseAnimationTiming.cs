using UnityEngine;

/// <summary>
/// Maps the replicated consumption timer to the authored Drink clip: raise, a sip loop held at the mouth, then
/// lower, so the hand reaches rest exactly when the authoritative timer ends. Pure presentation math.
/// </summary>
public static class ConsumableUseAnimationTiming
{
    public const float ClipLengthSeconds = 1f;
    public const float RaiseEndSeconds = 0.25f;
    public const float LowerStartSeconds = 0.75f;
    private const float LowerSeconds = ClipLengthSeconds - LowerStartSeconds;
    private const float SipSeconds = LowerStartSeconds - RaiseEndSeconds;

    /// <summary>
    /// Clip time for a consumption with <paramref name="remainingSeconds"/> left out of
    /// <paramref name="durationSeconds"/>. Raise and lower keep their authored speed and the sip segment loops
    /// in between; a consumption too short for both is compressed so it still starts and ends at rest.
    /// </summary>
    public static bool TryGetClipSeconds(float remainingSeconds, float durationSeconds, out float clipSeconds)
    {
        clipSeconds = 0f;
        if (!AttackTiming.IsFinite(remainingSeconds) || !AttackTiming.IsFinite(durationSeconds) || durationSeconds <= 0f)
            return false;

        float remaining = Mathf.Clamp(remainingSeconds, 0f, durationSeconds);
        float elapsed = durationSeconds - remaining;
        if (durationSeconds < RaiseEndSeconds + LowerSeconds)
            clipSeconds = elapsed / durationSeconds * ClipLengthSeconds;
        else if (elapsed <= RaiseEndSeconds)
            clipSeconds = elapsed;
        else if (remaining <= LowerSeconds)
            clipSeconds = ClipLengthSeconds - remaining;
        else
            clipSeconds = RaiseEndSeconds + Mathf.Repeat(elapsed - RaiseEndSeconds, SipSeconds);
        return true;
    }
}
