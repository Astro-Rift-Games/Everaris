using System;
using System.Collections.Generic;

/// <summary>
/// Combines the installed conventional and special gems of the active equipment pieces into <see cref="GemEffectTotals"/> (Doc 25
/// sections 8 and 9): flat and percentage bonuses add up, reductions compose multiplicatively (<c>1 - product(1 - p)</c>), and
/// Rapidez, Agilidad, Guardián, Concentración and the three special gems respect the caps of the <see cref="GemEffectTable"/>.
/// Protecciones and flat resources have no cap. A special gem socketed as a Perfect gem's secondary effect counts at 100% as one
/// more special gem (Doc 25 section 5). Pure and allocation-light: callers cache the result by equipment revision and active set.
/// </summary>
public static class GemEffectAggregator
{
    /// <param name="equipped">
    /// The gem sockets of every equipped piece by slot; a slot that is absent is unequipped and contributes nothing.
    /// </param>
    /// <param name="activeSet">The active Weapon Set; weapon and shield sockets of the other set do not count.</param>
    /// <param name="resolveLoot">
    /// Resolves the loot definition of an installed gem (the catalog lookup); unknown or non-gem ids contribute nothing.
    /// </param>
    /// <param name="table">The configured gem values and caps.</param>
    public static GemEffectTotals Aggregate(IReadOnlyDictionary<EquipmentSlot, GemSocketSet> equipped, WeaponSetSlot activeSet,
        Func<LootId, LootDefinition> resolveLoot, GemEffectTable table)
    {
        if (resolveLoot == null) throw new ArgumentNullException(nameof(resolveLoot));
        if (table == null) throw new ArgumentNullException(nameof(table));
        if (equipped == null) return GemEffectTotals.None;

        var sum = new Sums { PhysicalRemaining = 1.0, MagicRemaining = 1.0, GuardianRemaining = 1.0, FocusRemaining = 1.0, StabilityRemaining = 1.0 };
        foreach (KeyValuePair<EquipmentSlot, GemSocketSet> piece in equipped)
        {
            if (!GemEffectRules.IsSlotActive(piece.Key, activeSet)) continue;
            AddPiece(ref sum, piece.Value, resolveLoot, table);
        }

        GemEffectCaps caps = table.Caps;
        return new GemEffectTotals(
            (float)sum.Health, (float)sum.Stamina, (float)sum.Mana,
            Math.Min((float)sum.AttackSpeed, caps.Swiftness),
            Math.Min((float)sum.Sprint, caps.Agility),
            (float)(1.0 - sum.PhysicalRemaining),
            (float)(1.0 - sum.MagicRemaining),
            Math.Min((float)(1.0 - sum.GuardianRemaining), caps.Guardian),
            Math.Min((float)(1.0 - sum.FocusRemaining), caps.Focus),
            Math.Min((float)(1.0 - sum.StabilityRemaining), caps.Stability),
            Math.Min((float)sum.Healing, caps.Healing),
            Math.Min((float)sum.Recovery, caps.Recovery));
    }

    private static void AddPiece(ref Sums sum, in GemSocketSet sockets, Func<LootId, LootDefinition> resolveLoot, GemEffectTable table)
    {
        for (int index = 0; index < sockets.Count; index++)
        {
            if (!sockets.TryGetSocket(index, out WeaponGemSocket socket) || !socket.IsOccupied) continue;
            GemDefinition gem = resolveLoot(socket.GemLootId)?.GemDefinition;
            if (gem == null) continue;
            AddGem(ref sum, gem.Type, table.GetValue(gem.Type, gem.Size));
            AddSpecial(ref sum, PrimarySpecial(gem), table.SpecialValues);
            AddSpecial(ref sum, SecondarySpecial(gem, socket), table.SpecialValues);
        }
    }

    // A special gem only exists as size Gem; any other combination is not a valid catalog gem and counts for nothing.
    private static GemType PrimarySpecial(GemDefinition gem) =>
        GemCatalogRules.GetFamily(gem.Type) == GemFamily.Special && GemCatalogRules.IsValidCombination(gem.Type, gem.Size)
            ? gem.Type
            : GemType.None;

    // Only a Perfect gem carries a secondary effect (Doc 25 section 3) and only a special one counts here, at 100% (section 5).
    // A conventional secondary effect is not aggregated by this unit.
    private static GemType SecondarySpecial(GemDefinition gem, in WeaponGemSocket socket)
    {
        if (gem.Size != GemSize.Perfect) return GemType.None;
        GemType secondary = socket.Instance.SecondaryEffect;
        return GemCatalogRules.GetFamily(secondary) == GemFamily.Special ? secondary : GemType.None;
    }

    private static void AddSpecial(ref Sums sum, GemType type, in GemSpecialEffectValues values)
    {
        switch (type)
        {
            case GemType.Stability: sum.StabilityRemaining *= 1.0 - values.Stability; break;
            case GemType.Healing: sum.Healing += values.Healing; break;
            case GemType.Recovery: sum.Recovery += values.Recovery; break;
        }
    }

    private static void AddGem(ref Sums sum, GemType type, double value)
    {
        switch (type)
        {
            case GemType.Fortitude: sum.Health += value; break;
            case GemType.Energy: sum.Stamina += value; break;
            case GemType.Mana: sum.Mana += value; break;
            case GemType.Swiftness: sum.AttackSpeed += value; break;
            case GemType.Agility: sum.Sprint += value; break;
            case GemType.PhysicalProtection: sum.PhysicalRemaining *= 1.0 - value; break;
            case GemType.MagicProtection: sum.MagicRemaining *= 1.0 - value; break;
            case GemType.Guardian: sum.GuardianRemaining *= 1.0 - value; break;
            case GemType.Focus: sum.FocusRemaining *= 1.0 - value; break;
        }
    }

    private struct Sums
    {
        public double Health;
        public double Stamina;
        public double Mana;
        public double AttackSpeed;
        public double Sprint;
        public double PhysicalRemaining;
        public double MagicRemaining;
        public double GuardianRemaining;
        public double FocusRemaining;
        public double StabilityRemaining;
        public double Healing;
        public double Recovery;
    }
}
