using UnityEngine;

/// <summary>Which layer of the slot a <see cref="ItemEnhancementGlow"/> draws (decoded by the UI effect shader).</summary>
public enum ItemEnhancementFxMode
{
    /// <summary>Recolor, patterns, outline, particles, gem twinkles and stars over the item sprite (the layer is larger than the sprite).</summary>
    Item = 0,
    /// <summary>Minimal element tint behind the item, inside the slot border.</summary>
    Aura = 1,
    /// <summary>A frame corner ornament that pulses with the armor level.</summary>
    Corner = 2,
    /// <summary>The upper half of the gem orbit: drawn behind the item icon.</summary>
    OrbitBack = 3,
    /// <summary>The one-shot socketing ring: outline, dashed magic circle and plus sparkles in the gem color.</summary>
    Apply = 4,
    /// <summary>The lower half of the gem orbit: drawn in front of the item icon.</summary>
    OrbitFront = 5
}

/// <summary>
/// Everything the UI effect shader needs for one layer of one cell, packed into the vertex data of its mesh. Presentation only.
/// </summary>
public struct ItemEnhancementFxParams
{
    /// <summary>The most gems a piece can hold.</summary>
    public const int MaxGems = 5;

    public ItemEnhancementFxMode Mode;
    /// <summary>The imbuing element (none for items without one).</summary>
    public ImbueElement Element;
    /// <summary>Element (or neutral) color from the profile; the gem color of the ring in <see cref="ItemEnhancementFxMode.Apply"/>.</summary>
    public Color Color;
    public float RimStrength;
    public float ShineStrength;
    public float ShinePeriod;
    /// <summary>Investment tier 0..3: how showy the effects are.</summary>
    public int Tier;
    /// <summary>Armor upgrade level 0..3.</summary>
    public int ArmorLevel;
    /// <summary>Weapon grade 0 (none) .. 6 (S): saturation of the recolor and how many stars twinkle.</summary>
    public int Grade;
    /// <summary>0..1, desynchronizes the cells.</summary>
    public float Seed;
    /// <summary>Canvas pixels of one effect pixel (the pixel scale of the badge layout).</summary>
    public float GridPx;
    /// <summary>Canvas pixels the layer extends beyond the item rect on each side, so particles and the orbit can spill outside the silhouette.</summary>
    public float MarginPx;
    /// <summary>The item is hovered or selected: cream outline (the gem orbit is its own pair of layers).</summary>
    public bool Highlighted;
    /// <summary>Apply ring start time on the shader clock (<c>Time.time</c>, which URP feeds to <c>_Time</c>).</summary>
    public float StartTime;
    public float Duration;
    /// <summary>Socketed gems in socket order (empty sockets are not listed).</summary>
    public int GemCount;
    public Color Gem0, Gem1, Gem2, Gem3, Gem4;

    public readonly Color GetGem(int index) => index switch
    {
        0 => Gem0,
        1 => Gem1,
        2 => Gem2,
        3 => Gem3,
        4 => Gem4,
        _ => default
    };

    public void SetGem(int index, Color color)
    {
        switch (index)
        {
            case 0: Gem0 = color; break;
            case 1: Gem1 = color; break;
            case 2: Gem2 = color; break;
            case 3: Gem3 = color; break;
            case 4: Gem4 = color; break;
        }
    }

    /// <summary>An 8-bit RGB color as one exactly representable float: r x 65536 + g x 256 + b.</summary>
    public static float PackColor(Color color)
    {
        Color32 c = color;
        return c.r * 65536f + c.g * 256f + c.b;
    }

    internal static float ElementId(ImbueElement element) => element switch
    {
        ImbueElement.Fire => 1f,
        ImbueElement.Ice => 2f,
        ImbueElement.Lightning => 3f,
        ImbueElement.Toxic => 4f,
        _ => 0f
    };
}
