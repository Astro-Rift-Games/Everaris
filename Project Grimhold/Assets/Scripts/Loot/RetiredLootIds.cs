using System;
using System.Collections.Generic;

/// <summary>
/// Loot ids that were retired by product decision and no longer have a <see cref="LootDefinition"/>.
/// Persisted copies are deleted, never converted: <see cref="LocalProfileSaveCodec"/> drops these stacks while
/// decoding a local profile, and the backend removes them from stored data with
/// <c>backend/scripts/migrate_retired_loot_ids.js</c> (its <c>RETIRED_LOOT_IDS</c> holds <c>bone</c>). The twelve elemental
/// Fragment, Shard and Perfect gems (TASK-362: elementals have a single size) are deleted from the backend by its own migration,
/// <c>backend/scripts/migrate_elemental_single_size.js</c> (<c>REMOVED_ELEMENTAL_GEM_IDS</c>); a local cache written before that migration is
/// cleaned here. <c>backend/tests/migrate.retired.loot.ids.test.js</c> pins this list to the union of both backend lists.
/// Only the ids listed here are dropped: any other unknown id keeps the content-drift behavior.
/// </summary>
public static class RetiredLootIds
{
    // "bone" was replaced by RES_WITHERED_BONE (Game Design doc 14); user decision "Eliminar los bone guardados".
    private static readonly string[] RetiredIds =
    {
        "bone",
        "GEM_FIRE_FRAGMENT", "GEM_FIRE_SHARD", "GEM_FIRE_PERFECT",
        "GEM_ICE_FRAGMENT", "GEM_ICE_SHARD", "GEM_ICE_PERFECT",
        "GEM_LIGHTNING_FRAGMENT", "GEM_LIGHTNING_SHARD", "GEM_LIGHTNING_PERFECT",
        "GEM_TOXIC_FRAGMENT", "GEM_TOXIC_SHARD", "GEM_TOXIC_PERFECT"
    };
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
