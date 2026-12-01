using System;
using UnityEngine;

/// <summary>Where <see cref="GemCatalogGenerator"/> writes: asset folders, the catalogs to register in and placeholder art.</summary>
public sealed class GemCatalogGenerationTargets
{
    public string LootDefinitionsFolder { get; }
    public string GemDefinitionsFolder { get; }
    public LootDefinitionCatalog Catalog { get; }
    public RaidLootValueCatalog ValueCatalog { get; }

    /// <summary>Applied to newly created loot definitions only; designers replace it with real art.</summary>
    public Sprite Icon { get; }

    /// <summary>Applied to newly created loot definitions only; designers replace it with real art.</summary>
    public Sprite WorldSprite { get; }

    public GemCatalogGenerationTargets(
        string lootDefinitionsFolder,
        string gemDefinitionsFolder,
        LootDefinitionCatalog catalog,
        RaidLootValueCatalog valueCatalog,
        Sprite icon,
        Sprite worldSprite)
    {
        LootDefinitionsFolder = lootDefinitionsFolder ?? throw new ArgumentNullException(nameof(lootDefinitionsFolder));
        GemDefinitionsFolder = gemDefinitionsFolder ?? throw new ArgumentNullException(nameof(gemDefinitionsFolder));
        Catalog = catalog != null ? catalog : throw new ArgumentNullException(nameof(catalog));
        ValueCatalog = valueCatalog != null ? valueCatalog : throw new ArgumentNullException(nameof(valueCatalog));
        Icon = icon;
        WorldSprite = worldSprite;
    }
}
