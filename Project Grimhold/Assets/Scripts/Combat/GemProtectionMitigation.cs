/// <summary>
/// The Protección Física and Protección Mágica gem layer of incoming damage (Doc 25 section 8): "Protecciones física y
/// mágica aplican de manera independiente y multiplicativa tras la defensa de equipo; la resistencia elemental es una capa
/// distinta." Pure; the caller supplies the damage already reduced by the equipment defense.
/// </summary>
public static class GemProtectionMitigation
{
    /// <summary>
    /// Reduces physical damage by the physical protection and magical damage by the magic protection, each independently
    /// (<c>damage x (1 - protection)</c>, unrounded). True damage and every other type are not touched, and the elemental
    /// resistance layer is not part of this one.
    /// </summary>
    public static float Apply(float damage, DamageType damageType, in GemEffectTotals gems)
    {
        switch (damageType)
        {
            case DamageType.Physical:
                return GemEffectRules.ApplyReduction(damage, gems.PhysicalProtection);
            case DamageType.Magical:
                return GemEffectRules.ApplyReduction(damage, gems.MagicProtection);
            default:
                return damage;
        }
    }
}
