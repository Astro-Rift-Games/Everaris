using System;
using UnityEngine;

/// <summary>
/// One configured value of a conventional gem (Doc 25 section 8): the effect of <see cref="Type"/> at <see cref="Size"/>.
/// Flat effects (Fortaleza HP, Energía Stamina, Maná) are absolute amounts; every other effect is a fraction (0.04 is +4%).
/// </summary>
[Serializable]
public struct GemEffectValue
{
    [SerializeField] private GemType _type;
    [SerializeField] private GemSize _size;
    [SerializeField, Min(0f)] private float _value;

    public GemType Type => _type;
    public GemSize Size => _size;
    public float Value => _value;

    public GemEffectValue(GemType type, GemSize size, float value)
    {
        _type = type;
        _size = size;
        _value = value;
    }
}
