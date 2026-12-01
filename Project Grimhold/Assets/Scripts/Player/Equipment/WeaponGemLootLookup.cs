using System;

/// <summary>
/// Resolves the catalog loot of gems installed in a weapon instance, for presentation and validation.
/// Installed gems carry no stat effect yet (TASK-343 S8), so nothing here contributes to damage.
/// </summary>
public static class WeaponGemLootLookup
{
    /// <summary>Resolves a socketable catalog gem; elemental gems, materials and unknown ids fail.</summary>
    public static bool TryGetGemLoot(LootId gemLootId, LootDefinitionCatalog catalog, out LootDefinition loot)
    {
        loot = null;
        if (catalog == null || !catalog.TryGet(gemLootId.Value, out LootDefinition definition) ||
            definition == null || !definition.IsSocketableGem)
        {
            return false;
        }

        loot = definition;
        return true;
    }

    /// <summary>
    /// True when every installed gem is a socketable catalog gem. A weapon without installed gems is valid
    /// and does not require a catalog.
    /// </summary>
    public static bool TryValidateInstalledGems(in WeaponInstanceModifiers instance, LootDefinitionCatalog catalog) =>
        TryValidateInstalledGems(
            instance,
            gemLootId => TryGetGemLoot(gemLootId, catalog, out LootDefinition loot) ? loot : null);

    /// <summary>Same validation through an explicit template lookup owned by the caller (Town statistics).</summary>
    public static bool TryValidateInstalledGems(in WeaponInstanceModifiers instance, Func<LootId, LootDefinition> resolveLoot)
    {
        for (int index = 0; index < instance.GemSocketCount; index++)
        {
            if (!instance.TryGetGemSocket(index, out WeaponGemSocket socket) || !socket.IsOccupied)
            {
                continue;
            }

            LootDefinition loot = resolveLoot?.Invoke(socket.GemLootId);
            if (loot == null || !loot.IsSocketableGem)
            {
                return false;
            }
        }

        return true;
    }
}
