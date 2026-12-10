using System;
using UnityEngine;

/// <summary>
/// The single elemental imbuing of an equipment instance (Doc 25 section 10): an element and nothing else, since imbuings have
/// no levels. A default value means "no imbuing". Equality is by value, so two instances that differ only by their imbuing are
/// different pieces. The constructor does not validate (a persisted or generated value must be rejected with a reason by
/// <see cref="TryValidate"/>, not silently corrected); <see cref="TryCreate"/> validates.
/// </summary>
[Serializable]
public struct EquipmentImbue : IEquatable<EquipmentImbue>
{
    [SerializeField] private ImbueElement _element;

    public EquipmentImbue(ImbueElement element)
    {
        _element = element;
    }

    /// <summary>The absent imbuing.</summary>
    public static EquipmentImbue None => default;

    public ImbueElement Element => _element;

    /// <summary>True when an element is set; a present value may still be invalid, see <see cref="TryValidate"/>.</summary>
    public bool IsPresent => _element != ImbueElement.None;

    /// <summary>
    /// ObjectValue contributed to the piece by an imbuing (Doc 25 section 13): the same for every element, and replacing an
    /// imbuing never accumulates. Zero for an absent or invalid imbuing.
    /// </summary>
    public int ObjectValue => IsPresent && TryValidate(out _) ? GemImbuingRules.ImbueObjectValue : 0;

    /// <summary>Validated creation: a defined element.</summary>
    public static bool TryCreate(ImbueElement element, out EquipmentImbue imbue, out string error)
    {
        imbue = new EquipmentImbue(element);
        if (imbue.TryValidate(out error) && imbue.IsPresent) return true;
        if (error == null) error = "An imbuing needs an element.";
        imbue = default;
        return false;
    }

    /// <summary>An absent imbuing is valid; a present one needs a defined element.</summary>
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

        error = null;
        return true;
    }

    public bool Equals(EquipmentImbue other) => _element == other._element;
    public override bool Equals(object obj) => obj is EquipmentImbue other && Equals(other);
    public override int GetHashCode() => _element.GetHashCode();
    public static bool operator ==(EquipmentImbue left, EquipmentImbue right) => left.Equals(right);
    public static bool operator !=(EquipmentImbue left, EquipmentImbue right) => !left.Equals(right);
    public override string ToString() => IsPresent ? _element.ToString() : "None";
}
