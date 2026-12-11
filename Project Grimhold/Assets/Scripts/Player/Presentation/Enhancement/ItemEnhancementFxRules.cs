using UnityEngine;

/// <summary>
/// The parameters of every effect layer of a slot, derived from the item (presentation only). Colors come only from the shared
/// profile (through <see cref="ItemEnhancementBadge"/> and <see cref="EquipmentEnhancementRules"/>); each layer carries the tier,
/// grade and armor level the shader scales its effects with.
/// </summary>
public static class ItemEnhancementFxRules
{
    /// <summary>Recolor, patterns, outline, particles, gem twinkles and grade stars over the item sprite. False for a plain item.</summary>
    public static bool TryItem(in EquipmentEnhancementState state, in ItemEnhancementBadge badge, EquipmentEnhancementProfile profile,
        float gridPx, float marginPx, float seed, bool highlighted, out ItemEnhancementFxParams fx)
    {
        fx = default;
        if (badge.IsNone || profile == null) return false;

        EquipmentEnhancementLook look = EquipmentEnhancementRules.Evaluate(in state, profile);
        fx.Mode = ItemEnhancementFxMode.Item;
        fx.Element = badge.Imbue;
        fx.Color = badge.HasImbue ? badge.ImbueColor : profile.ArmorRimColor;
        fx.RimStrength = look.RimIntensity;
        fx.ShineStrength = look.ShineIntensity;
        fx.ShinePeriod = look.ShinePeriodSeconds;
        fx.Tier = badge.Tier;
        fx.ArmorLevel = badge.HasArmorLevel ? badge.ArmorLevel : 0;
        fx.Grade = (int)badge.Grade;
        fx.Seed = seed;
        fx.GridPx = gridPx;
        fx.MarginPx = marginPx;
        fx.Highlighted = highlighted;
        CopyGems(in badge, ref fx);
        return true;
    }

    /// <summary>The faint element tint behind the item: only for an imbued item with a tier.</summary>
    public static bool TryAura(in ItemEnhancementBadge badge, float gridPx, float seed, out ItemEnhancementFxParams fx)
    {
        fx = default;
        if (!badge.HasImbue || badge.Tier <= 0) return false;

        fx.Mode = ItemEnhancementFxMode.Aura;
        fx.Element = badge.Imbue;
        fx.Color = badge.ImbueColor;
        fx.Tier = badge.Tier;
        fx.Seed = seed;
        fx.GridPx = gridPx;
        return true;
    }

    /// <summary>A frame corner ornament: needs a tier; it pulses with the armor level.</summary>
    public static bool TryCorner(in ItemEnhancementBadge badge, float gridPx, float seed, out ItemEnhancementFxParams fx)
    {
        fx = default;
        if (badge.Tier <= 0) return false;

        fx.Mode = ItemEnhancementFxMode.Corner;
        fx.Tier = badge.Tier;
        fx.ArmorLevel = badge.HasArmorLevel ? badge.ArmorLevel : 0;
        fx.Seed = seed;
        fx.GridPx = gridPx;
        return true;
    }

    /// <summary>One half of the gem orbit (hover or selected): needs socketed gems and an orbit mode.</summary>
    public static bool TryOrbit(ItemEnhancementFxMode mode, in ItemEnhancementBadge badge, float gridPx, float marginPx, float seed,
        out ItemEnhancementFxParams fx)
    {
        fx = default;
        if ((mode != ItemEnhancementFxMode.OrbitBack && mode != ItemEnhancementFxMode.OrbitFront) || badge.GemCount <= 0) return false;

        fx.Mode = mode;
        fx.Seed = seed;
        fx.GridPx = gridPx;
        fx.MarginPx = marginPx;
        CopyGems(in badge, ref fx);
        return true;
    }

    /// <summary>The one-shot socketing ring, tinted with the color of the gem just installed.</summary>
    public static ItemEnhancementFxParams Apply(Color gemColor, float startTime, float duration, float gridPx, float marginPx, float seed) => new()
    {
        Mode = ItemEnhancementFxMode.Apply,
        Color = gemColor,
        StartTime = startTime,
        Duration = duration,
        GridPx = gridPx,
        MarginPx = marginPx,
        Seed = seed
    };

    /// <summary>
    /// Whether the item layers can draw over <paramref name="sprite"/>. The effect shader samples the item icon by texel through the
    /// sprite's own UVs, so the icon must be a whole, unpacked texture: its rect covers the texture and it is not packed into an
    /// atlas. A sliced or atlased icon would sample the wrong texels, so it gets no item-layer effects (the cell keeps the plain icon).
    /// <paramref name="problem"/> names why a sprite is refused.
    /// </summary>
    public static bool IsWholeUnpackedSprite(Sprite sprite, out string problem)
    {
        problem = null;
        if (sprite == null)
        {
            problem = "missing";
            return false;
        }

        Texture2D texture = sprite.texture;
        if (sprite.packed) problem = "packed into an atlas";
        else if (texture == null) problem = "without a texture";
        else
        {
            Rect rect = sprite.rect;
            if (rect.x != 0f || rect.y != 0f || rect.width != texture.width || rect.height != texture.height)
                problem = $"a sub-rectangle ({rect.x}, {rect.y}, {rect.width}x{rect.height}) of a {texture.width}x{texture.height} texture";
        }

        return problem == null;
    }

    private static void CopyGems(in ItemEnhancementBadge badge, ref ItemEnhancementFxParams fx)
    {
        fx.GemCount = badge.GemCount;
        for (int index = 0; index < badge.GemCount; index++) fx.SetGem(index, badge.GetGemColor(index));
    }
}
