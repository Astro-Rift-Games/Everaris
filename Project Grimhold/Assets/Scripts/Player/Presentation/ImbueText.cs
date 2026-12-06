using System;
using System.Globalization;

/// <summary>
/// Spanish words of an elemental imbuing (Doc 25 section 10, TASK-348): the element name, the level in Roman numerals and the
/// effect, which is extra damage on a weapon and resistance on a shield or an armor piece. One source for the Blacksmith preview
/// and the equipment tooltip, so both read the same. The numbers come from <see cref="GemImbuingRules"/>, never from literals here.
/// </summary>
public static class ImbueText
{
    /// <summary>Label of the tooltip property that carries <see cref="Line"/>.</summary>
    public const string TooltipLabel = "Imbución";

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

    /// <summary>Roman numeral of a level 1..4; empty for any other level.</summary>
    public static string Roman(int level) => level switch
    {
        1 => "I",
        2 => "II",
        3 => "III",
        4 => "IV",
        _ => string.Empty
    };

    /// <summary>Element and level, such as "Fuego II"; empty unless the imbuing is present and valid.</summary>
    public static string Name(EquipmentImbue imbue) => IsWordable(imbue) ? $"{ElementName(imbue.Element)} {Roman(imbue.Level)}" : string.Empty;

    /// <summary>"+9% de daño de Fuego" on a weapon, "+9% de resistencia a Fuego" on a shield or an armor piece.</summary>
    public static string Effect(EquipmentImbue imbue, bool isWeapon)
    {
        if (!IsWordable(imbue)) return string.Empty;
        string percent = Math.Round(imbue.Percent * 100f, 2).ToString("0.##", SpanishCulture);
        string element = ElementName(imbue.Element);
        return isWeapon ? $"+{percent}% de daño de {element}" : $"+{percent}% de resistencia a {element}";
    }

    /// <summary>"Fuego II (+9% de daño de Fuego)"; empty unless the imbuing is present and valid.</summary>
    public static string Line(EquipmentImbue imbue, bool isWeapon) =>
        IsWordable(imbue) ? $"{Name(imbue)} ({Effect(imbue, isWeapon)})" : string.Empty;

    private static bool IsWordable(EquipmentImbue imbue) => imbue.IsPresent && imbue.TryValidate(out _);
}
