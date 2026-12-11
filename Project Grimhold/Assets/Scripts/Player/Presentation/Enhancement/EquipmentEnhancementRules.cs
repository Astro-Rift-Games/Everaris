using UnityEngine;

/// <summary>
/// Pure mapping from the state of a piece to the overlay look, driven only by the shared profile. Imbuing draws its element
/// as rim and aura, the armor level adds rim strength, the weapon grade adds the shine and each socketed gem adds a glint in
/// its own color.
/// </summary>
public static class EquipmentEnhancementRules
{
    public static EquipmentEnhancementLook Evaluate(in EquipmentEnhancementState state, EquipmentEnhancementProfile profile)
    {
        if (profile == null || !state.HasEnhancement) return EquipmentEnhancementLook.None;

        Color rimColor = default;
        float rimIntensity = 0f;
        bool aura = false;
        Color auraColor = default;
        float armorRim = profile.GetArmorRimIntensity(state.ArmorUpgradeLevel);
        if (profile.TryGetImbueColor(state.Imbue, out Color elementColor))
        {
            rimColor = elementColor;
            rimIntensity = Mathf.Max(profile.ImbueRimIntensity, armorRim);
            aura = true;
            auraColor = elementColor;
        }
        else if (armorRim > 0f)
        {
            rimColor = profile.ArmorRimColor;
            rimIntensity = armorRim;
        }

        EquipmentEnhancementProfile.GradeShine shine = profile.GetGradeShine(state.WeaponGrade);

        int glints = 0;
        Color glint0 = default, glint1 = default, glint2 = default, glint3 = default, glint4 = default;
        for (int socket = 0; socket < state.SocketCount; socket++)
        {
            if (!profile.TryGetGemColor(state.GetGem(socket), out Color gemColor)) continue;
            switch (glints)
            {
                case 0: glint0 = gemColor; break;
                case 1: glint1 = gemColor; break;
                case 2: glint2 = gemColor; break;
                case 3: glint3 = gemColor; break;
                default: glint4 = gemColor; break;
            }

            glints++;
        }

        return new EquipmentEnhancementLook(rimColor, rimIntensity, shine.Intensity, shine.Intensity > 0f ? shine.PeriodSeconds : 0f,
            glints, glints > 0 ? profile.GlintRate : 0f, glint0, glint1, glint2, glint3, glint4, aura, auraColor);
    }
}
