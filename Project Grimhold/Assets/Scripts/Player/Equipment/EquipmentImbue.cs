using System;
using UnityEngine;

/// <summary>
/// The single elemental imbuing of an equipment instance (Doc 25 section 10): an element and a level 1..4. A default value
/// means "no imbuing". Equality is by value, so two instances that differ only by their imbuing are different pieces. The
/// constructor does not validate (a persisted or generated value must be rejected with a reason by <see cref="TryValidate"/>,
/// not silently corrected); <see cref="TryCreate"/> validates.
/// </summary>
[Serializable]
public struct EquipmentImbue : IEquatable<EquipmentImbue>
{
    public const int MinLevel = 1;
    public const int MaxLevel = 4;

    [SerializeField] private ImbueElement _element;
    [SerializeField] private int _level;

    public EquipmentImbue(ImbueElement element, int level)
    {
        _element = element;
        _level = level;
    }

    /// <summary>The absent imbuing.</summary>
    public static EquipmentImbue None => default;

    public ImbueElement Element => _element;
    public int Level => _level;

    /// <summary>True when any part is set; a present value may still be invalid, see <see cref="TryValidate"/>.</summary>
    public bool IsPresent => _element != ImbueElement.None || _level != 0;

    /// <summary>Elemental damage or resistance percentage of the level (Doc 25 section 10 table); 0 for an undefined level.</summary>
    public float Percent => GemImbuingRules.GetPercentForLevel(_level);

    /// <summary>ObjectValue contributed to the piece by the level (Doc 25 section 13); 0 for an undefined level.</summary>
    public int ObjectValue => GemImbuingRules.GetObjectValueForLevel(_level);

    /// <summary>Validated creation: a defined element and a level between <see cref="MinLevel"/> and <see cref="MaxLevel"/>.</summary>
    public static bool TryCreate(ImbueElement element, int level, out EquipmentImbue imbue, out string error)
    {
        imbue = new EquipmentImbue(element, level);
        if (imbue.TryValidate(out error) && imbue.IsPresent) return true;
        if (error == null) error = "An imbuing needs an element and a level.";
        imbue = default;
        return false;
    }

    /// <summary>An absent imbuing is valid; a present one needs a defined element and a level 1..4.</summary>
    public bool TryValidate(out string error)
    {
        if (!IsPresent)
        {
            error = null;
            return true;
        }

        if (GemImbuingRules.GetElementToken(_element) == null)
        {
            error = $"'{(int)_element}' is not an imbuing element.";
            return false;
        }

        if (_level < MinLevel || _level > MaxLevel)
        {
            error = $"Imbuing level must be between {MinLevel} and {MaxLevel}, not '{_level}'.";
            return false;
        }

        error = null;
        return true;
    }

    public bool Equals(EquipmentImbue other) => _element == other._element && _level == other._level;
    public override bool Equals(object obj) => obj is EquipmentImbue other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(_element, _level);
    public static bool operator ==(EquipmentImbue left, EquipmentImbue right) => left.Equals(right);
    public static bool operator !=(EquipmentImbue left, EquipmentImbue right) => !left.Equals(right);
    public override string ToString() => IsPresent ? $"{_element} {_level}" : "None";
}
