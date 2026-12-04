using UnityEngine;

/// <summary>
/// Pure presentation rules for the interactable glow. The glow only communicates that a direct interaction
/// is available; it never reads or advances authoritative state.
/// </summary>
public static class InteractableGlowRules
{
    /// <summary>Lowest pulse intensity: a visible glow never fades to zero.</summary>
    public const float MinimumIntensityFloor = 0.01f;

    private const float MinimumPeriod = 0.05f;

    /// <summary>
    /// Whether the glow is visible. Disabled configuration (vases, barrels) or an unavailable interaction never
    /// glow. In a lit context the glow shows within <paramref name="litRevealRadius"/>; in darkness only within
    /// <paramref name="darkRevealRadius"/>. An unknown local player distance (NaN or negative) hides the glow.
    /// </summary>
    public static bool IsGlowVisible(
        bool glowEnabled,
        bool isInteractionAvailable,
        bool isLit,
        float distanceToLocalPlayer,
        float litRevealRadius,
        float darkRevealRadius)
    {
        if (!glowEnabled || !isInteractionAvailable)
        {
            return false;
        }

        if (float.IsNaN(distanceToLocalPlayer) || distanceToLocalPlayer < 0f)
        {
            return false;
        }

        float radius = isLit ? litRevealRadius : darkRevealRadius;
        return distanceToLocalPlayer <= radius;
    }

    /// <summary>
    /// Smooth cosine pulse between min and max (min at time 0). The result is always above zero so the glow
    /// is communicated by intensity change, not by colour alone.
    /// </summary>
    public static float EvaluatePulse(float time, float minIntensity, float maxIntensity, float periodSeconds)
    {
        float min = Mathf.Max(MinimumIntensityFloor, minIntensity);
        float max = Mathf.Max(min, maxIntensity);
        float period = Mathf.Max(MinimumPeriod, periodSeconds);

        float phase = (time / period) * (Mathf.PI * 2f);
        float wave = 0.5f - (0.5f * Mathf.Cos(phase));
        return Mathf.Lerp(min, max, wave);
    }
}
