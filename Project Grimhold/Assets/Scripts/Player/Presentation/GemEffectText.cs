using System.Globalization;

/// <summary>
/// Spanish description of what one conventional gem does (Doc 25 section 8), for equipment tooltips. The numbers come from the
/// configured <see cref="GemEffectTable"/>, never from literals here.
/// </summary>
public static class GemEffectText
{
    private const string Minus = "\u2212";
    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>
    /// The effect of an installed gem, such as "+25 HP" or "−8% costo de Maná". False for a gem without a conventional effect
    /// (elemental, special or undefined) or without a table, so callers print nothing for it.
    /// </summary>
    public static bool TryDescribe(GemDefinition gem, GemEffectTable table, out string description)
    {
        description = null;
        if (gem == null || table == null || GemCatalogRules.GetFamily(gem.Type) != GemFamily.Conventional) return false;

        float value = table.GetValue(gem.Type, gem.Size);
        description = gem.Type switch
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
        return description != null;
    }

    private static string Percent(float fraction) => Number(fraction * 100f) + "%";

    private static string Number(float value) => value.ToString("0.##", SpanishCulture);
}
