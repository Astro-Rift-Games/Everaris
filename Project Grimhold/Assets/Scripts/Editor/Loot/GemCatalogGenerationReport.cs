/// <summary>What one <see cref="GemCatalogGenerator"/> run changed. A second run over the same targets reports no changes.</summary>
public readonly struct GemCatalogGenerationReport
{
    public int CreatedGemDefinitions { get; }
    public int CreatedLootDefinitions { get; }

    /// <summary>Existing gem entries whose structural contract (id, category, StackMax, gem link, type, size) was corrected.</summary>
    public int RepairedLootDefinitions { get; }

    public int RegisteredInCatalog { get; }
    public int RegisteredInValueCatalog { get; }

    public bool HasChanges =>
        CreatedGemDefinitions + CreatedLootDefinitions + RepairedLootDefinitions +
        RegisteredInCatalog + RegisteredInValueCatalog > 0;

    public GemCatalogGenerationReport(
        int createdGemDefinitions,
        int createdLootDefinitions,
        int repairedLootDefinitions,
        int registeredInCatalog,
        int registeredInValueCatalog)
    {
        CreatedGemDefinitions = createdGemDefinitions;
        CreatedLootDefinitions = createdLootDefinitions;
        RepairedLootDefinitions = repairedLootDefinitions;
        RegisteredInCatalog = registeredInCatalog;
        RegisteredInValueCatalog = registeredInValueCatalog;
    }

    public override string ToString() =>
        $"created {CreatedGemDefinitions} GemDefinition and {CreatedLootDefinitions} LootDefinition assets, " +
        $"repaired {RepairedLootDefinitions}, registered {RegisteredInCatalog} in the loot catalog and " +
        $"{RegisteredInValueCatalog} in the Raid loot Value catalog";
}
