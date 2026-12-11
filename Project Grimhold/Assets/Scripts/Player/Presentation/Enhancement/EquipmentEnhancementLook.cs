using UnityEngine;

/// <summary>The resolved overlay of one piece: rim, shine, glints and aura, ready to be written to a material property block.</summary>
public readonly struct EquipmentEnhancementLook
{
    private readonly Color _glint0;
    private readonly Color _glint1;
    private readonly Color _glint2;
    private readonly Color _glint3;
    private readonly Color _glint4;

    internal EquipmentEnhancementLook(Color rimColor, float rimIntensity, float shineIntensity, float shinePeriodSeconds,
        int glintCount, float glintRate, Color glint0, Color glint1, Color glint2, Color glint3, Color glint4,
        bool auraEnabled, Color auraColor)
    {
        RimColor = rimColor;
        RimIntensity = rimIntensity;
        ShineIntensity = shineIntensity;
        ShinePeriodSeconds = shinePeriodSeconds;
        GlintCount = glintCount;
        GlintRate = glintRate;
        _glint0 = glint0;
        _glint1 = glint1;
        _glint2 = glint2;
        _glint3 = glint3;
        _glint4 = glint4;
        AuraEnabled = auraEnabled;
        AuraColor = auraColor;
    }

    public static EquipmentEnhancementLook None => default;

    public Color RimColor { get; }
    public float RimIntensity { get; }
    public float ShineIntensity { get; }
    public float ShinePeriodSeconds { get; }
    public int GlintCount { get; }
    public float GlintRate { get; }
    public bool AuraEnabled { get; }
    public Color AuraColor { get; }

    /// <summary>True when the overlay would draw nothing, so its renderer stays disabled.</summary>
    public bool IsNone => RimIntensity <= 0f && ShineIntensity <= 0f && GlintCount <= 0 && !AuraEnabled;

    /// <summary>The color of the n-th glint in socket order; transparent black outside <see cref="GlintCount"/>.</summary>
    public Color GetGlintColor(int index)
    {
        if (index < 0 || index >= GlintCount) return default;
        return index switch
        {
            0 => _glint0,
            1 => _glint1,
            2 => _glint2,
            3 => _glint3,
            4 => _glint4,
            _ => default
        };
    }
}
