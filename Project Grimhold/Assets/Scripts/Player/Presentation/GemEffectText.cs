using System.Globalization;

/// <summary>
/// Spanish description of what one conventional (Doc 25 section 8) or special (Doc 25 section 9) gem does, for equipment tooltips.
/// The numbers come from the configured <see cref="GemEffectTable"/>, never from literals here.
/// </summary>
public static class GemEffectText
{
    private const string Minus = "\u2212";
    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>
    /// The effect of an installed gem, such as "+25 HP", "−8% costo de Maná" or "+25% curación recibida". False for a gem without
    /// a socketed effect (elemental or undefined) or without a table, so callers print nothing for it.
    /// </summary>
    public static bool TryDescribe(GemDefinition gem, GemEffectTable table, out string description)
    {
        description = null;
        if (gem == null || table == null) return false;

        GemFamily family = GemCatalogRules.GetFamily(gem.Type);
        if (family == GemFamily.Special) description = DescribeSpecial(gem.Type, table.SpecialValues.GetValue(gem.Type));
        else if (family == GemFamily.Conventional) description = DescribeConventional(gem, table.GetValue(gem.Type, gem.Size));
        return description != null;
    }

    /// <summary>
    /// <see cref="TryDescribe"/> plus the cap of the combined total when the effect has one ("+4% velocidad de ataque (máx. 40% en total)"),
    /// read from the table's caps: stacking gems past the cap adds nothing, and the tooltip says so (Doc 25 sections 8 and 9).
    /// </summary>
    public static bool TryDescribeWithCap(GemDefinition gem, GemEffectTable table, out string description)
    {
        if (!TryDescribe(gem, table, out description)) return false;
        if (TryGetCap(gem.Type, table.Caps, out float cap)) description += $" (máx. {Percent(cap)} en total)";
        return true;
    }

    private static bool TryGetCap(GemType type, GemEffectCaps caps, out float cap)
    {
        switch (type)
        {
            case GemType.Swiftness: cap = caps.Swiftness; return true;
            case GemType.Agility: cap = caps.Agility; return true;
            case GemType.Guardian: cap = caps.Guardian; return true;
            case GemType.Focus: cap = caps.Focus; return true;
            case GemType.Stability: cap = caps.Stability; return true;
            case GemType.Healing: cap = caps.Healing; return true;
            case GemType.Recovery: cap = caps.Recovery; return true;
            default: cap = 0f; return false;
        }
    }

    /// <summary>
    /// The Spanish name of a gem type as the catalog display names use it ("Rapidez" in "Esquirla de Rapidez"), for lines that name an
    /// effect without a magnitude. Empty for <see cref="GemType.None"/>.
    /// </summary>
    public static string TypeName(GemType type) => type switch
    {
        GemType.Swiftness => "Rapidez",
        GemType.Fortitude => "Fortaleza",
        GemType.PhysicalProtection => "Protección Física",
        GemType.MagicProtection => "Protección Mágica",
        GemType.Guardian => "Guardián",
        GemType.Energy => "Energía",
        GemType.Mana => "Maná",
        GemType.Agility => "Agilidad",
        GemType.Focus => "Concentración",
        GemType.Fire => "Fuego",
        GemType.Ice => "Hielo",
        GemType.Lightning => "Electricidad",
        GemType.Toxic => "Tóxico",
        GemType.Stability => "Estabilidad",
        GemType.Healing => "Sanación",
        GemType.Recovery => "Recuperación",
        _ => string.Empty
    };

    private static string DescribeSpecial(GemType type, float value) => type switch
    {
        GemType.Stability => $"{Minus}{Percent(value)} desplazamiento por empuje",
        GemType.Healing => $"+{Percent(value)} curación recibida",
        GemType.Recovery => $"+{Percent(value)} Stamina de consumibles",
        _ => null
    };

    private static string DescribeConventional(GemDefinition gem, float value)
    {
        return gem.Type switch
        {
            GemType.Fortitude => $"+{Number(value)} HP",
            GemType.Energy => $"+{Number(value)} Stamina",
            GemType.Mana => $"+{Number(value)} Maná",
            GemType.Swiftness => $"+{Percent(value)} velocidad de ataque",
            GemType.Agility => $"+{Percent(value)} velocidad de sprint",
            GemType.PhysicalProtection => $"+{Percent(value)} protección física",
            GemType.MagicProtection => $"+{Percent(value)} protección mágica",
            GemType.Guardian => $"{Minus}{Percent(value)} costo de Stamina al bloquear",
            GemType.Focus => $"{Minus}{Percent(value)} costo de Maná",
            _ => null
        };
    }

    private static string Percent(float fraction) => Number(fraction * 100f) + "%";

    private static string Number(float value) => value.ToString("0.##", SpanishCulture);
}
