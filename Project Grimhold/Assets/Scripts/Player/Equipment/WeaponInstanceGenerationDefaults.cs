using System.Collections.Generic;

/// <summary>
/// Provisional Dungeon weapon-variant generation values (TASK-283 T8) until Balance owns them
/// (Doc 09 section 8.1). One deterministic variant per weapon unit, derived from the chest seed.
/// </summary>
public static class WeaponInstanceGenerationDefaults
{
    // Placeholder pool until Balance defines Dungeon gem generation (Doc 09 section 8.1): the nine conventional
    // Fragment gems of the Doc 25 catalog.
    private static readonly string[] GemPool =
    {
        "GEM_SWIFTNESS_FRAGMENT", "GEM_FORTITUDE_FRAGMENT", "GEM_PHYSICAL_PROTECTION_FRAGMENT",
        "GEM_MAGIC_PROTECTION_FRAGMENT", "GEM_GUARDIAN_FRAGMENT", "GEM_ENERGY_FRAGMENT",
        "GEM_MANA_FRAGMENT", "GEM_AGILITY_FRAGMENT", "GEM_FOCUS_FRAGMENT"
    };

    /// <summary>
    /// Builds the provisional rules. Variants require every gem of the pool in the catalog; a catalog
    /// without them (for example a reduced test catalog) simply generates plain units.
    /// </summary>
    public static bool TryGetRules(LootDefinitionCatalog catalog, out WeaponInstanceGenerationRules rules)
    {
        rules = default;
        if (catalog == null)
        {
            return false;
        }

        var pool = new List<LootId>(GemPool.Length);
        foreach (string gemId in GemPool)
        {
            if (!catalog.TryGet(gemId, out LootDefinition gem) || gem == null || !gem.IsSocketableGem)
            {
                return false;
            }

            pool.Add(gem.LootId);
        }

        return WeaponInstanceGenerationRules.TryCreate(
            primaryScalingChanceBasisPoints: 4000,
            secondaryScalingChanceBasisPoints: 1000,
            gradeWeights: new[] { 40, 30, 18, 8, 3, 1 },
            gemSocketCountWeights: new[] { 80, 17, 3 },
            gemInstallChanceBasisPoints: 2500,
            gemPool: pool.ToArray(),
            out rules,
            out _);
    }

    /// <summary>Independent seed per unit so every weapon of a stack rolls its own variant.</summary>
    public static ulong UnitSeed(ulong containerSeed, int catalogIndex, int unitIndex)
    {
        unchecked
        {
            ulong value = containerSeed ^ ((ulong)(catalogIndex + 1) * 0x9E3779B97F4A7C15UL) ^
                          ((ulong)(unitIndex + 1) * 0xC2B2AE3D27D4EB4FUL);
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    /// <summary>
    /// Rolls the variant of a single-unit weapon drop. Non-weapons, stacks and catalogs without the gem
    /// pool need no variant and succeed with empty modifiers; only a generation failure returns false.
    /// </summary>
    public static bool TryRollPickupModifiers(
        LootDefinitionCatalog catalog,
        in LootEntry entry,
        ulong seed,
        int unitIndex,
        out WeaponInstanceModifiersNetworkData modifiers,
        out string error)
    {
        modifiers = default;
        error = null;
        if (entry.Amount != 1 || catalog == null || !catalog.TryGetIndex(entry.LootId, out int catalogIndex) ||
            !catalog.TryGetByIndex(catalogIndex, out LootDefinition definition) ||
            definition == null || definition.Category != LootCategory.Weapon ||
            !TryGetRules(catalog, out WeaponInstanceGenerationRules rules))
        {
            return true;
        }

        return TryGenerateUnit(catalog, rules, catalogIndex, seed, unitIndex, out modifiers, out error);
    }

    public static bool TryGenerateUnit(
        LootDefinitionCatalog catalog,
        in WeaponInstanceGenerationRules rules,
        int catalogIndex,
        ulong containerSeed,
        int unitIndex,
        out WeaponInstanceModifiersNetworkData modifiers,
        out string error)
    {
        modifiers = default;
        error = null;
        if (!catalog.TryGetByIndex(catalogIndex, out LootDefinition definition) ||
            !WeaponInstanceGenerator.TryGenerate(
                definition, UnitSeed(containerSeed, catalogIndex, unitIndex), rules,
                out WeaponInstanceModifiers variant, out error))
        {
            error ??= "The weapon template is not in the catalog.";
            return false;
        }

        return WeaponInstanceModifiersNetworkData.TryCreate(
            variant, definition.WeaponDefinition.NaturalScalingAttribute, catalog, out modifiers, out error);
    }
}
