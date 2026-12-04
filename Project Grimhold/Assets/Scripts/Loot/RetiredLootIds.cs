using System;
using System.Collections.Generic;

/// <summary>
/// Loot ids that were retired by product decision and no longer have a <see cref="LootDefinition"/>.
/// Persisted copies are deleted, never converted: <see cref="LocalProfileSaveCodec"/> drops these stacks while
/// decoding a local profile, and the backend removes them from stored data with
/// <c>backend/scripts/migrate_retired_loot_ids.js</c> (its <c>RETIRED_LOOT_IDS</c> mirrors this list).
/// Only the ids listed here are dropped: any other unknown id keeps the content-drift behavior.
/// </summary>
public static class RetiredLootIds
{
    // "bone" was replaced by RES_WITHERED_BONE (Game Design doc 14); user decision "Eliminar los bone guardados".
    private static readonly string[] RetiredIds = { "bone" };
    private static readonly IReadOnlyList<string> ReadOnlyIds = Array.AsReadOnly(RetiredIds);

    /// <summary>Every retired id, in the stored (exact, case-sensitive) spelling.</summary>
    public static IReadOnlyList<string> Ids => ReadOnlyIds;

    /// <summary>True when the stored id is retired. Matching is exact, never normalized or trimmed.</summary>
    public static bool IsRetired(string lootId)
    {
        if (string.IsNullOrEmpty(lootId)) return false;
        for (int i = 0; i < RetiredIds.Length; i++)
        {
            if (string.Equals(RetiredIds[i], lootId, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
