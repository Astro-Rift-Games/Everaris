using System;

/// <summary>
/// Pure combination of elemental resistances (Doc 25 section 10): "Resistencias se combinan multiplicativamente, acotadas entre
/// 0% y 75%, sin duplicar reducción de defensa mágica." Every piece that gives resistance to the same element keeps its own
/// share of what the previous ones left, so the combined resistance is <c>1 - product(1 - r_i)</c>, capped at
/// <see cref="GemImbuingRules.ElementalResistanceCap"/> (TASK-348 assumption A2). The function takes raw fractions, so the cap
/// is a rule of the combination and not an accident of the level table (five level IV pieces only reach about 53%).
/// </summary>
public static class ElementalResistanceRules
{
    /// <summary>The resistance bounded to 0 to <see cref="GemImbuingRules.ElementalResistanceCap"/>; a non-numeric value counts as none.</summary>
    public static float Cap(float resistance)
    {
        if (float.IsNaN(resistance) || resistance <= 0f) return 0f;
        return Math.Min(resistance, GemImbuingRules.ElementalResistanceCap);
    }

    /// <summary>
    /// The combined, capped resistance of the given fractions. A fraction is clamped to 0 to 1 and a non-numeric one counts as zero;
    /// no fractions give no resistance.
    /// </summary>
    public static float Combine(ReadOnlySpan<float> fractions)
    {
        double kept = 1d;
        for (int index = 0; index < fractions.Length; index++)
        {
            kept *= 1d - Clamp01(fractions[index]);
        }

        return Cap((float)(1d - kept));
    }

    /// <summary>One more fraction stacked on a combined resistance that is not capped yet: <c>a + b - a x b</c>.</summary>
    internal static float Stack(float combined, float fraction)
    {
        double current = Clamp01(combined);
        double added = Clamp01(fraction);
        return (float)(current + added - current * added);
    }

    private static double Clamp01(float value) => float.IsNaN(value) ? 0d : Math.Min(1d, Math.Max(0d, value));
}
