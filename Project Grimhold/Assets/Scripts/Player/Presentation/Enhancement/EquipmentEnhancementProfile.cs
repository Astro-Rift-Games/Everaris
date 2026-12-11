using System;
using UnityEngine;

/// <summary>
/// Stable shared tuning of the equipment enhancement overlay (presentation only): colors per imbuing element and gem type,
/// rim strength per armor level and imbuing, shine strength and period per weapon grade, glint rate. Never mutated at runtime.
/// </summary>
[CreateAssetMenu(fileName = "EquipmentEnhancementProfile", menuName = "Grimhold/Presentation/Equipment Enhancement Profile")]
public sealed class EquipmentEnhancementProfile : ScriptableObject
{
    [Serializable]
    public struct GemColor
    {
        public GemType Type;
        public Color Color;
    }

    [Serializable]
    public struct GradeShine
    {
        [Tooltip("Strength of the shine band, 0 disables it.")]
        public float Intensity;
        [Tooltip("Seconds between the start of two sweeps.")]
        public float PeriodSeconds;
    }

    [Header("Imbuing")]
    [SerializeField] private Color _fireColor = new(1f, 0.45f, 0.1f, 1f);
    [SerializeField] private Color _iceColor = new(0.35f, 0.85f, 1f, 1f);
    [SerializeField] private Color _lightningColor = new(1f, 0.95f, 0.55f, 1f);
    [SerializeField] private Color _toxicColor = new(0.45f, 1f, 0.25f, 1f);
    [SerializeField, Min(0f)] private float _imbueRimIntensity = 1f;

    [Header("Armor upgrade level (+1, +2, +3)")]
    [SerializeField] private Color _armorRimColor = new(1f, 0.9f, 0.6f, 1f);
    [SerializeField] private float[] _armorRimIntensities = { 0.35f, 0.65f, 1f };

    [Header("Weapon scaling grade (E, D, C, B, A, S)")]
    [SerializeField] private GradeShine[] _gradeShine =
    {
        new() { Intensity = 0.25f, PeriodSeconds = 6f },
        new() { Intensity = 0.4f, PeriodSeconds = 5f },
        new() { Intensity = 0.55f, PeriodSeconds = 4f },
        new() { Intensity = 0.75f, PeriodSeconds = 3.2f },
        new() { Intensity = 0.95f, PeriodSeconds = 2.6f },
        new() { Intensity = 1.2f, PeriodSeconds = 2f }
    };

    [Header("Socketed gems")]
    [SerializeField, Min(0f)] private float _glintRate = 1f;
    [SerializeField] private GemColor[] _gemColors =
    {
        new() { Type = GemType.Swiftness, Color = new Color(0.5f, 0.95f, 1f, 1f) },
        new() { Type = GemType.Fortitude, Color = new Color(1f, 0.3f, 0.3f, 1f) },
        new() { Type = GemType.PhysicalProtection, Color = new Color(0.7f, 0.75f, 0.85f, 1f) },
        new() { Type = GemType.MagicProtection, Color = new Color(0.75f, 0.35f, 1f, 1f) },
        new() { Type = GemType.Guardian, Color = new Color(1f, 0.85f, 0.3f, 1f) },
        new() { Type = GemType.Energy, Color = new Color(0.85f, 1f, 0.3f, 1f) },
        new() { Type = GemType.Mana, Color = new Color(0.25f, 0.5f, 1f, 1f) },
        new() { Type = GemType.Agility, Color = new Color(0.3f, 1f, 0.45f, 1f) },
        new() { Type = GemType.Focus, Color = new Color(1f, 0.3f, 0.75f, 1f) },
        new() { Type = GemType.Stability, Color = new Color(0.85f, 0.6f, 0.3f, 1f) },
        new() { Type = GemType.Healing, Color = new Color(1f, 0.8f, 0.85f, 1f) },
        new() { Type = GemType.Recovery, Color = new Color(0.2f, 0.9f, 0.8f, 1f) }
    };

    public float ImbueRimIntensity => _imbueRimIntensity;
    public Color ArmorRimColor => _armorRimColor;
    public float GlintRate => _glintRate;

    /// <summary>The color of an imbuing element; false for <see cref="ImbueElement.None"/>.</summary>
    public bool TryGetImbueColor(ImbueElement element, out Color color)
    {
        switch (element)
        {
            case ImbueElement.Fire: color = _fireColor; return true;
            case ImbueElement.Ice: color = _iceColor; return true;
            case ImbueElement.Lightning: color = _lightningColor; return true;
            case ImbueElement.Toxic: color = _toxicColor; return true;
            default: color = default; return false;
        }
    }

    /// <summary>The glint color of a socketable gem type; false for a type without an entry.</summary>
    public bool TryGetGemColor(GemType type, out Color color)
    {
        if (_gemColors != null)
        {
            for (int index = 0; index < _gemColors.Length; index++)
            {
                if (_gemColors[index].Type != type) continue;
                color = _gemColors[index].Color;
                return true;
            }
        }

        color = default;
        return false;
    }

    /// <summary>Rim strength of an armor upgrade level 1..3; 0 for level 0 or a level without an entry.</summary>
    public float GetArmorRimIntensity(int level)
    {
        if (_armorRimIntensities == null || level < 1 || level > _armorRimIntensities.Length) return 0f;
        return Mathf.Max(0f, _armorRimIntensities[level - 1]);
    }

    /// <summary>Shine of a weapon grade; zero strength for <see cref="WeaponScalingGrade.None"/> or a grade without an entry.</summary>
    public GradeShine GetGradeShine(WeaponScalingGrade grade)
    {
        int index = (int)grade - 1;
        if (_gradeShine == null || index < 0 || index >= _gradeShine.Length) return default;
        GradeShine shine = _gradeShine[index];
        shine.Intensity = Mathf.Max(0f, shine.Intensity);
        shine.PeriodSeconds = Mathf.Max(0.1f, shine.PeriodSeconds);
        return shine;
    }
}
