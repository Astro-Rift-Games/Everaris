using System.Collections.Generic;

/// <summary>
/// Pure gem catalog rules (Doc 25 sections 2 and 13, Doc 14): the 43 definitions, their ids and Spanish names,
/// family derivation, the socketable rule and the values per size (Doc 25 section 13: buy, sell and ObjectValue). The editor generator and the
/// tests read this single source; designers tune the generated assets afterwards.
/// </summary>
public static class GemCatalogRules
{
    public const int DefinitionCount = 43;
    public const string IdPrefix = "GEM_";

    /// <summary>
    /// The retired placeholder gems that schema 3 documents and pre-instance caches may still hold in weapon sockets.
    /// Mirrors the backend <c>LEGACY_V3_GEM_IDS</c> (<c>gem.legacy.parity.test.js</c> pins the two together); only these ids
    /// are tolerated as legacy sockets, every other id in a socket must be a socketable catalog gem.
    /// </summary>
    public static readonly IReadOnlyList<string> LegacyV3GemIds = new[] { "RES_ATTUNEMENT_GEM", "RES_RUBY_GEM", "RES_SAPPHIRE_GEM" };

    public static bool IsLegacyV3GemId(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        foreach (string legacyId in LegacyV3GemIds)
            if (string.Equals(legacyId, id, System.StringComparison.Ordinal)) return true;
        return false;
    }

    private static readonly GemType[] ConventionalTypes =
    {
        GemType.Swiftness, GemType.Fortitude, GemType.PhysicalProtection, GemType.MagicProtection,
        GemType.Guardian, GemType.Energy, GemType.Mana, GemType.Agility, GemType.Focus
    };

    private static readonly GemType[] ElementalTypes = { GemType.Fire, GemType.Ice, GemType.Lightning, GemType.Toxic };
    private static readonly GemType[] SpecialTypes = { GemType.Stability, GemType.Healing, GemType.Recovery };
    private static readonly IReadOnlyList<GemType> ConventionalView = System.Array.AsReadOnly(ConventionalTypes);
    private static readonly IReadOnlyList<GemType> ElementalView = System.Array.AsReadOnly(ElementalTypes);
    private static readonly IReadOnlyList<GemType> SpecialView = System.Array.AsReadOnly(SpecialTypes);
    private static readonly GemSize[] LadderSizes = { GemSize.Fragment, GemSize.Shard, GemSize.Gem, GemSize.Perfect };

    private static readonly IReadOnlyList<GemCatalogEntry> AllEntries = BuildEntries();
    private static readonly Dictionary<string, GemCatalogEntry> EntriesById = IndexById(AllEntries);

    /// <summary>The 43 catalog definitions in stable order: conventional ladders, then the single-size elemental and special gems.</summary>
    public static IReadOnlyList<GemCatalogEntry> Entries => AllEntries;

    /// <summary>
    /// The catalog types of a family in stable order (9 conventional, 4 elemental, 3 special), or an empty list for
    /// <see cref="GemFamily.None"/>. The one read-only view of the lists, so loot rules never keep a copy.
    /// </summary>
    public static IReadOnlyList<GemType> GetTypes(GemFamily family) => family switch
    {
        GemFamily.Conventional => ConventionalView,
        GemFamily.Elemental => ElementalView,
        GemFamily.Special => SpecialView,
        _ => System.Array.Empty<GemType>()
    };

    public static GemFamily GetFamily(GemType type)
    {
        if (System.Array.IndexOf(ConventionalTypes, type) >= 0) return GemFamily.Conventional;
        if (System.Array.IndexOf(ElementalTypes, type) >= 0) return GemFamily.Elemental;
        if (System.Array.IndexOf(SpecialTypes, type) >= 0) return GemFamily.Special;
        return GemFamily.None;
    }

    /// <summary>Conventional and special gems are socketed; elemental gems are consumed for imbuement instead.</summary>
    public static bool IsSocketable(GemType type)
    {
        GemFamily family = GetFamily(type);
        return family == GemFamily.Conventional || family == GemFamily.Special;
    }

    /// <summary>
    /// Conventional types exist in every size; elemental and special types only as <see cref="GemSize.Gem"/> (Doc 25 section 2,
    /// TASK-362: single-size gems without a size roll or a fusion ladder).
    /// </summary>
    public static bool IsValidCombination(GemType type, GemSize size)
    {
        switch (GetFamily(type))
        {
            case GemFamily.Conventional:
                return System.Array.IndexOf(LadderSizes, size) >= 0;
            case GemFamily.Elemental:
            case GemFamily.Special:
                return size == GemSize.Gem;
            default:
                return false;
        }
    }

    public static bool TryGetEntry(GemType type, GemSize size, out GemCatalogEntry entry)
    {
        if (!IsValidCombination(type, size))
        {
            entry = default;
            return false;
        }

        return EntriesById.TryGetValue(BuildId(type, size), out entry);
    }

    /// <summary>Wire token of a type (<c>SWIFTNESS</c>, <c>PHYSICAL_PROTECTION</c>...), or null for an undefined type.</summary>
    public static string GetTypeToken(GemType type) => GetFamily(type) == GemFamily.None ? null : TypeToken(type);

    public static bool TryParseTypeToken(string token, out GemType type)
    {
        type = GemType.None;
        if (string.IsNullOrEmpty(token)) return false;
        foreach (GemType[] types in new[] { ConventionalTypes, ElementalTypes, SpecialTypes })
            foreach (GemType candidate in types)
                if (string.Equals(TypeToken(candidate), token, System.StringComparison.Ordinal)) { type = candidate; return true; }
        return false;
    }

    public static bool TryGetEntry(string id, out GemCatalogEntry entry)
    {
        entry = default;
        return !string.IsNullOrEmpty(id) && EntriesById.TryGetValue(id, out entry);
    }

    /// <summary>
    /// The NPC buy price of a gem by size (Doc 25 section 13 Compra column): Fragmento 50, Esquirla 200, Gema 750 for conventional
    /// types and Gema 750 for elemental types. False (and 0) when the gem is never bought from a Merchant: Perfecta, special gems and anything that is
    /// not a valid catalog combination. A price is not an offer: which gems a Merchant offers is the backend catalog (TASK-350).
    /// </summary>
    public static bool TryGetBuyPrice(GemType type, GemSize size, out int price)
    {
        price = 0;
        if (!IsValidCombination(type, size) || GetFamily(type) == GemFamily.Special) return false;
        price = size switch
        {
            GemSize.Fragment => 50,
            GemSize.Shard => 200,
            GemSize.Gem => 750,
            _ => 0
        };
        return price > 0;
    }

    public static bool TryGetBuyPrice(string id, out int price)
    {
        price = 0;
        return TryGetEntry(id, out GemCatalogEntry entry) && TryGetBuyPrice(entry.Type, entry.Size, out price);
    }

    private static IReadOnlyList<GemCatalogEntry> BuildEntries()
    {
        var entries = new List<GemCatalogEntry>(DefinitionCount);
        foreach (GemType type in ConventionalTypes) AddLadder(entries, type);
        foreach (GemType type in ElementalTypes) entries.Add(CreateEntry(type, GemSize.Gem));
        foreach (GemType type in SpecialTypes) entries.Add(CreateEntry(type, GemSize.Gem));
        return entries.AsReadOnly();
    }

    private static void AddLadder(List<GemCatalogEntry> entries, GemType type)
    {
        foreach (GemSize size in LadderSizes) entries.Add(CreateEntry(type, size));
    }

    private static Dictionary<string, GemCatalogEntry> IndexById(IReadOnlyList<GemCatalogEntry> entries)
    {
        var index = new Dictionary<string, GemCatalogEntry>(entries.Count, System.StringComparer.Ordinal);
        foreach (GemCatalogEntry entry in entries) index.Add(entry.Id, entry);
        return index;
    }

    private static GemCatalogEntry CreateEntry(GemType type, GemSize size) =>
        new(type, size, BuildId(type, size), BuildDisplayName(type, size), GetObjectValue(type, size), GetSellValue(type, size));

    private static string BuildId(GemType type, GemSize size) => $"{IdPrefix}{TypeToken(type)}_{SizeToken(size)}";

    private static string BuildDisplayName(GemType type, GemSize size) => size switch
    {
        GemSize.Fragment => $"Fragmento de {TypeName(type)}",
        GemSize.Shard => $"Esquirla de {TypeName(type)}",
        GemSize.Perfect => $"Gema Perfecta de {TypeName(type)}",
        _ => $"Gema de {TypeName(type)}"
    };

    // Doc 25 section 13 ObjectValue column: elementals (Gem size only) take the fixed Gem row whatever the element; special gems use their own row. A Perfecta that carries a secondary effect
    // is valued apart (GemEconomyRules), because the secondary lives on the gem instance, not on the definition.
    private static int GetObjectValue(GemType type, GemSize size)
    {
        if (GetFamily(type) == GemFamily.Special) return 300;
        return size switch
        {
            GemSize.Fragment => 20,
            GemSize.Shard => 60,
            GemSize.Gem => 180,
            _ => 540
        };
    }

    // Doc 25 section 13 Venta column; the Compra column is TryGetBuyPrice.
    private static int GetSellValue(GemType type, GemSize size)
    {
        if (GetFamily(type) == GemFamily.Special) return 450;
        return size switch
        {
            GemSize.Fragment => 15,
            GemSize.Shard => 60,
            GemSize.Gem => 225,
            _ => 825
        };
    }

    private static string TypeToken(GemType type) => type switch
    {
        GemType.Swiftness => "SWIFTNESS",
        GemType.Fortitude => "FORTITUDE",
        GemType.PhysicalProtection => "PHYSICAL_PROTECTION",
        GemType.MagicProtection => "MAGIC_PROTECTION",
        GemType.Guardian => "GUARDIAN",
        GemType.Energy => "ENERGY",
        GemType.Mana => "MANA",
        GemType.Agility => "AGILITY",
        GemType.Focus => "FOCUS",
        GemType.Fire => "FIRE",
        GemType.Ice => "ICE",
        GemType.Lightning => "LIGHTNING",
        GemType.Toxic => "TOXIC",
        GemType.Stability => "STABILITY",
        GemType.Healing => "HEALING",
        _ => "RECOVERY"
    };

    private static string SizeToken(GemSize size) => size switch
    {
        GemSize.Fragment => "FRAGMENT",
        GemSize.Shard => "SHARD",
        GemSize.Gem => "GEM",
        _ => "PERFECT"
    };

    private static string TypeName(GemType type) => type switch
    {
        GemType.Swiftness => "Rapidez",
        GemType.Fortitude => "Fortaleza",
        GemType.PhysicalProtection => "Protección Física",
        GemType.MagicProtection => "Protección Mágica",
        GemType.Guardian => "Guardián",
        GemType.Energy => "Energía",
        GemType.Mana => "Maná",
        GemType.Agility => "Agilidad",
        GemType.Focus => "Concentración",
        GemType.Fire => "Fuego",
        GemType.Ice => "Hielo",
        GemType.Lightning => "Electricidad",
        GemType.Toxic => "Tóxico",
        GemType.Stability => "Estabilidad",
        GemType.Healing => "Sanación",
        _ => "Recuperación"
    };
}
