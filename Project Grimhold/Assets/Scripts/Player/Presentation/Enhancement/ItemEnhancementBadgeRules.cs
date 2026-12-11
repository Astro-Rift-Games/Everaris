using UnityEngine;

/// <summary>
/// Pure mapping from the state of an item to what its slot reads: the colors come from the shared profile, the tier and the
/// neutral tint from the badge style. Empty sockets are not read: the slot shows nothing for them.
/// </summary>
public static class ItemEnhancementBadgeRules
{
    public static ItemEnhancementBadge Evaluate(in EquipmentEnhancementState state, EquipmentEnhancementProfile profile,
        ItemEnhancementBadgeStyle style)
    {
        if (profile == null || style == null) return ItemEnhancementBadge.None;

        int count = Mathf.Min(state.SocketCount, ItemEnhancementBadge.MaxGems);
        int gems = 0;
        Color gem0 = default, gem1 = default, gem2 = default, gem3 = default, gem4 = default;
        for (int index = 0; index < count; index++)
        {
            // A gem the profile has no color for cannot be drawn as a gem: it reads as an empty socket.
            if (!profile.TryGetGemColor(state.GetGem(index), out Color gemColor)) continue;
            switch (gems)
            {
                case 0: gem0 = gemColor; break;
                case 1: gem1 = gemColor; break;
                case 2: gem2 = gemColor; break;
                case 3: gem3 = gemColor; break;
                default: gem4 = gemColor; break;
            }

            gems++;
        }

        bool imbued = profile.TryGetImbueColor(state.Imbue, out Color imbueColor);
        int armorLevel = state.ArmorUpgradeLevel >= 1 && state.ArmorUpgradeLevel <= 3 ? state.ArmorUpgradeLevel : 0;
        int tier = style.GetTier(style.GetScore(gems, state.WeaponGrade, armorLevel, imbued));
        return new ItemEnhancementBadge(tier, imbued ? imbueColor : style.NeutralFrameTint, gems, gem0, gem1, gem2, gem3, gem4,
            imbued ? state.Imbue : ImbueElement.None, imbueColor, state.WeaponGrade, armorLevel);
    }
}
