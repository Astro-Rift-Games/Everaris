using System;

/// <summary>
/// Caps of the conventional gem totals (Doc 25 section 8): Rapidez +40%, Agilidad +20%, Guardián 40% and Concentración 40%,
/// as fractions. Protección Física, Protección Mágica and the flat resource bonuses have no cap. These are tunable baselines
/// (Doc 25 section 14), so they travel with <see cref="GemEffectTable"/> instead of being scattered literals.
/// </summary>
public readonly struct GemEffectCaps : IEquatable<GemEffectCaps>
{
    public float Swiftness { get; }
    public float Agility { get; }
    public float Guardian { get; }
    public float Focus { get; }

    public GemEffectCaps(float swiftness, float agility, float guardian, float focus)
    {
        Swiftness = swiftness;
        Agility = agility;
        Guardian = guardian;
        Focus = focus;
    }

    /// <summary>The Doc 25 section 8 baseline.</summary>
    public static GemEffectCaps Default => new(0.40f, 0.20f, 0.40f, 0.40f);

    /// <summary>Every cap must be a finite fraction between 0 and 1.</summary>
    public bool TryValidate(out string error)
    {
        if (!IsFraction(Swiftness)) return Fail(nameof(Swiftness), Swiftness, out error);
        if (!IsFraction(Agility)) return Fail(nameof(Agility), Agility, out error);
        if (!IsFraction(Guardian)) return Fail(nameof(Guardian), Guardian, out error);
        if (!IsFraction(Focus)) return Fail(nameof(Focus), Focus, out error);
        error = null;
        return true;
    }

    public bool Equals(GemEffectCaps other) =>
        Swiftness == other.Swiftness && Agility == other.Agility && Guardian == other.Guardian && Focus == other.Focus;

    public override bool Equals(object obj) => obj is GemEffectCaps other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Swiftness, Agility, Guardian, Focus);

    private static bool IsFraction(float value) => !float.IsNaN(value) && value >= 0f && value <= 1f;

    private static bool Fail(string name, float value, out string error)
    {
        error = $"The {name} gem cap must be a fraction between 0 and 1, not '{value}'.";
        return false;
    }
}
