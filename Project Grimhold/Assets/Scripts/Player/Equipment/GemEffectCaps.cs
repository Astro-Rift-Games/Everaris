using System;

/// <summary>
/// Caps of the combined gem totals as fractions. Conventional (Doc 25 section 8): Rapidez +40%, Agilidad +20%, Guardián 40% and
/// Concentración 40%; Protección Física, Protección Mágica and the flat resource bonuses have no cap. Special (Doc 25 section 9):
/// Estabilidad 75% knockback displacement reduction, Sanación +50% received healing and Recuperación +50% consumable Stamina.
/// These are tunable baselines (Doc 25 section 14), so they travel with <see cref="GemEffectTable"/> instead of being scattered literals.
/// </summary>
public readonly struct GemEffectCaps : IEquatable<GemEffectCaps>
{
    public float Swiftness { get; }
    public float Agility { get; }
    public float Guardian { get; }
    public float Focus { get; }

    /// <summary>Estabilidad: maximum composed knockback displacement reduction.</summary>
    public float Stability { get; }

    /// <summary>Sanación: maximum summed received healing bonus.</summary>
    public float Healing { get; }

    /// <summary>Recuperación: maximum summed consumable Stamina bonus.</summary>
    public float Recovery { get; }

    /// <summary>Conventional caps with the Doc 25 section 9 baseline for the special ones.</summary>
    public GemEffectCaps(float swiftness, float agility, float guardian, float focus)
        : this(swiftness, agility, guardian, focus, DefaultStability, DefaultHealing, DefaultRecovery)
    {
    }

    public GemEffectCaps(float swiftness, float agility, float guardian, float focus, float stability, float healing, float recovery)
    {
        Swiftness = swiftness;
        Agility = agility;
        Guardian = guardian;
        Focus = focus;
        Stability = stability;
        Healing = healing;
        Recovery = recovery;
    }

    public const float DefaultStability = 0.75f;
    public const float DefaultHealing = 0.50f;
    public const float DefaultRecovery = 0.50f;

    /// <summary>The Doc 25 sections 8 and 9 baseline.</summary>
    public static GemEffectCaps Default => new(0.40f, 0.20f, 0.40f, 0.40f, DefaultStability, DefaultHealing, DefaultRecovery);

    /// <summary>Every cap must be a finite fraction between 0 and 1.</summary>
    public bool TryValidate(out string error)
    {
        if (!IsFraction(Swiftness)) return Fail(nameof(Swiftness), Swiftness, out error);
        if (!IsFraction(Agility)) return Fail(nameof(Agility), Agility, out error);
        if (!IsFraction(Guardian)) return Fail(nameof(Guardian), Guardian, out error);
        if (!IsFraction(Focus)) return Fail(nameof(Focus), Focus, out error);
        if (!IsFraction(Stability)) return Fail(nameof(Stability), Stability, out error);
        if (!IsFraction(Healing)) return Fail(nameof(Healing), Healing, out error);
        if (!IsFraction(Recovery)) return Fail(nameof(Recovery), Recovery, out error);
        error = null;
        return true;
    }

    public bool Equals(GemEffectCaps other) =>
        Swiftness == other.Swiftness && Agility == other.Agility && Guardian == other.Guardian && Focus == other.Focus &&
        Stability == other.Stability && Healing == other.Healing && Recovery == other.Recovery;

    public override bool Equals(object obj) => obj is GemEffectCaps other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Swiftness, Agility, Guardian, Focus, Stability, Healing, Recovery);

    private static bool IsFraction(float value) => !float.IsNaN(value) && value >= 0f && value <= 1f;

    private static bool Fail(string name, float value, out string error)
    {
        error = $"The {name} gem cap must be a fraction between 0 and 1, not '{value}'.";
        return false;
    }
}
