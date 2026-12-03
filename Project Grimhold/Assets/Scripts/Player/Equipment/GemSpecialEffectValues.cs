using System;

/// <summary>
/// The per-gem magnitude of the three special gems (Doc 25 section 9), as fractions: each Estabilidad gem reduces the knockback
/// displacement by this much (composed multiplicatively), each Sanación gem adds this much received healing and each
/// Recuperación gem adds this much consumable Stamina (both summed). Special gems exist only as size Gem, so there is one value
/// per type. Tunable baselines (Doc 25 section 14) that travel with <see cref="GemEffectTable"/>.
/// </summary>
public readonly struct GemSpecialEffectValues : IEquatable<GemSpecialEffectValues>
{
    public const float DefaultPerGem = 0.25f;

    public float Stability { get; }
    public float Healing { get; }
    public float Recovery { get; }

    public GemSpecialEffectValues(float stability, float healing, float recovery)
    {
        Stability = stability;
        Healing = healing;
        Recovery = recovery;
    }

    /// <summary>The Doc 25 section 9 baseline: 25% per gem for the three of them.</summary>
    public static GemSpecialEffectValues Default => new(DefaultPerGem, DefaultPerGem, DefaultPerGem);

    /// <summary>The magnitude of one special gem, or zero for any other type.</summary>
    public float GetValue(GemType type) => type switch
    {
        GemType.Stability => Stability,
        GemType.Healing => Healing,
        GemType.Recovery => Recovery,
        _ => 0f
    };

    /// <summary>Every magnitude must be a finite fraction between 0 and 1.</summary>
    public bool TryValidate(out string error)
    {
        if (!IsFraction(Stability)) return Fail(nameof(Stability), Stability, out error);
        if (!IsFraction(Healing)) return Fail(nameof(Healing), Healing, out error);
        if (!IsFraction(Recovery)) return Fail(nameof(Recovery), Recovery, out error);
        error = null;
        return true;
    }

    public bool Equals(GemSpecialEffectValues other) =>
        Stability == other.Stability && Healing == other.Healing && Recovery == other.Recovery;

    public override bool Equals(object obj) => obj is GemSpecialEffectValues other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Stability, Healing, Recovery);

    private static bool IsFraction(float value) => !float.IsNaN(value) && value >= 0f && value <= 1f;

    private static bool Fail(string name, float value, out string error)
    {
        error = $"The {name} special gem value must be a fraction between 0 and 1, not '{value}'.";
        return false;
    }
}
