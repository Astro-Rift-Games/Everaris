using System;
using System.Globalization;

/// <summary>
/// Spanish words of an elemental imbuing (Doc 25 section 10, TASK-348, TASK-363, TASK-367): the element name and the effect, which on a
/// weapon is the element assigned to the whole hit with no extra damage (never a damage percent) and on a shield or an armor piece a
/// resistance percent. An imbuing has no level, so nothing here words one. One source for the Blacksmith preview and the equipment tooltip, so both read the same. The numbers come from
/// <see cref="GemImbuingRules"/>, never from literals here.
/// </summary>
public static class ImbueText
{
    /// <summary>Label of the tooltip property that carries <see cref="Line"/>.</summary>
    public const string TooltipLabel = "Imbución";

    private const string WeaponEffect = "el elemento se aplica a todo el daño del golpe, sin daño adicional";

    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Spanish element name; empty for none or an undefined element.</summary>
    public static string ElementName(ImbueElement element) => element switch
    {
        ImbueElement.Fire => "Fuego",
        ImbueElement.Ice => "Hielo",
        ImbueElement.Lightning => "Electricidad",
        ImbueElement.Toxic => "Tóxico",
        _ => string.Empty
    };

    /// <summary>"Fuego": the name of an imbuing is its element; empty unless the imbuing is present and valid.</summary>
    public static string Name(EquipmentImbue imbue) => IsWordable(imbue) ? ElementName(imbue.Element) : string.Empty;

    /// <summary>
    /// "el elemento se aplica a todo el daño del golpe, sin daño adicional" on a weapon (Doc 25 section 10: the imbuing assigns the
    /// element to the whole hit and neither raises its damage nor changes its type), "+15% de resistencia a Fuego" on a shield or an
    /// armor piece.
    /// </summary>
    public static string Effect(EquipmentImbue imbue, bool isWeapon)
    {
        if (!IsWordable(imbue)) return string.Empty;
        if (isWeapon) return WeaponEffect;
        string percent = Math.Round(GemImbuingRules.DefensiveImbueResistance * 100f, 2).ToString("0.##", SpanishCulture);
        return $"+{percent}% de resistencia a {ElementName(imbue.Element)}";
    }

    /// <summary>"Fuego (el elemento se aplica a todo el daño del golpe, sin daño adicional)"; empty unless the imbuing is present and valid.</summary>
    public static string Line(EquipmentImbue imbue, bool isWeapon) =>
        IsWordable(imbue) ? $"{Name(imbue)} ({Effect(imbue, isWeapon)})" : string.Empty;

    private static bool IsWordable(EquipmentImbue imbue) => imbue.IsPresent && imbue.TryValidate(out _);
}
