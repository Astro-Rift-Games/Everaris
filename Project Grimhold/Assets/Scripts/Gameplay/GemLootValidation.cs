using System.Collections.Generic;

/// <summary>
/// Materializes and validates a gem loot source profile against the loot catalog into an immutable snapshot.
/// </summary>
public static class GemLootValidation
{
    /// <summary>
    /// Validates the profile values and resolves the catalog index of every gem definition of
    /// <see cref="GemCatalogRules.Entries"/>. Failure always returns a null snapshot.
    /// </summary>
    public static bool TryCreateSnapshot(
        GemLootSourceProfile profile,
        LootDefinitionCatalog catalog,
        out GemLootSnapshot snapshot,
        out string error)
    {
        snapshot = null;
        if (profile == null)
        {
            error = "Gem loot source profile is missing.";
            return false;
        }

        if (!profile.TryValidate(out error))
        {
            error = $"Gem loot profile '{profile.name}' is invalid. {error}";
            return false;
        }

        if (catalog == null)
        {
            error = "Loot catalog is missing.";
            return false;
        }

        var indices = new Dictionary<string, int>(GemCatalogRules.Entries.Count, System.StringComparer.Ordinal);
        foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
        {
            if (!catalog.TryGet(entry.Id, out LootDefinition definition) || definition.GemDefinition == null ||
                definition.GemDefinition.Type != entry.Type || definition.GemDefinition.Size != entry.Size)
            {
                error = $"Loot catalog lacks the gem definition '{entry.Id}'.";
                return false;
            }

            if (!catalog.TryGetIndex(definition.LootId, out int catalogIndex) ||
                catalogIndex < 0 || catalogIndex >= RaidLootOriginPackedBuffer.MaximumCatalogEntries)
            {
                error = $"Gem definition '{entry.Id}' is not representable by the assigned catalog.";
                return false;
            }

            indices.Add(entry.Id, catalogIndex);
        }

        snapshot = new GemLootSnapshot(profile.Values, indices);
        error = null;
        return true;
    }
}
