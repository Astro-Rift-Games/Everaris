using System.Collections.Generic;

/// <summary>
/// Immutable runtime copy of a validated gem loot source profile together with the catalog index of every one of the 55 gem
/// definitions, resolved once so the roller never consults the catalog while rolling.
/// </summary>
public sealed class GemLootSnapshot
{
    private readonly Dictionary<string, int> _catalogIndexByLootId;

    public GemLootProfileValues Values { get; }

    internal GemLootSnapshot(GemLootProfileValues values, Dictionary<string, int> catalogIndexByLootId)
    {
        Values = values;
        _catalogIndexByLootId = catalogIndexByLootId;
    }

    /// <summary>The catalog index of a gem loot id <c>GEM_TYPE_SIZE</c>, as the validated catalog holds it.</summary>
    public bool TryGetCatalogIndex(string lootId, out int catalogIndex)
    {
        catalogIndex = -1;
        return lootId != null && _catalogIndexByLootId.TryGetValue(lootId, out catalogIndex);
    }
}
