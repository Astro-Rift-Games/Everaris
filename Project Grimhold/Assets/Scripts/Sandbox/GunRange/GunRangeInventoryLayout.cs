#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Deterministic pickup placement spec for Gun-Range QA spawning.
/// </summary>
public readonly struct GunRangePickupSpec
{
    public readonly LootId LootId;
    public readonly int Amount;
    public readonly Vector2 Position;
    public readonly ElevationBand Band;
    public readonly string Section;

    public GunRangePickupSpec(LootId lootId, int amount, Vector2 position, ElevationBand band, string section)
    {
        LootId = lootId;
        Amount = amount;
        Position = position;
        Band = band;
        Section = section;
    }
}

/// <summary>
/// Pure deterministic layout planner that places every weapon, shield, armor piece, consumable,
/// utility, representative gem, treasure, resource sample, and coins into spacious Gun-Range zones.
/// </summary>
public static class GunRangeInventoryLayout
{
    public const string SectionWeapons = "Weapons";
    public const string SectionShieldAndArmor = "ShieldAndArmor";
    public const string SectionConsumables = "Consumables";
    public const string SectionUtilities = "Utilities";
    public const string SectionGems = "Gems";
    public const string SectionValuablesAndResources = "ValuablesAndResources";

    private const int MaxRepresentativeResources = 8;

    public static IReadOnlyList<GunRangePickupSpec> BuildLayout(LootDefinitionCatalog catalog)
    {
        var specs = new List<GunRangePickupSpec>();
        if (catalog == null)
        {
            return specs;
        }

        var weapons = new List<LootDefinition>();
        var shieldAndArmor = new List<LootDefinition>();
        var consumables = new List<LootDefinition>();
        var utilities = new List<LootDefinition>();
        var gems = new List<LootDefinition>();
        var treasures = new List<LootDefinition>();
        var resources = new List<LootDefinition>();
        LootDefinition coins = null;

        int count = catalog.DefinitionCount;
        for (int i = 0; i < count; i++)
        {
            if (!catalog.TryGetByIndex(i, out LootDefinition def) || def == null || string.IsNullOrWhiteSpace(def.Id))
            {
                continue;
            }

            switch (def.Category)
            {
                case LootCategory.Weapon:
                    weapons.Add(def);
                    break;
                case LootCategory.Shield:
                case LootCategory.Helmet:
                case LootCategory.Armor:
                case LootCategory.Gloves:
                case LootCategory.Boots:
                    shieldAndArmor.Add(def);
                    break;
                case LootCategory.Consumable:
                    consumables.Add(def);
                    break;
                case LootCategory.Utility:
                    utilities.Add(def);
                    break;
                case LootCategory.Treasure:
                    treasures.Add(def);
                    break;
                case LootCategory.Resource:
                    if (string.Equals(def.Id, "coins", StringComparison.OrdinalIgnoreCase))
                    {
                        coins = def;
                    }
                    else if (def.Id.StartsWith("GEM_", StringComparison.OrdinalIgnoreCase))
                    {
                        if (ShouldIncludeRepresentativeGem(def.Id))
                        {
                            gems.Add(def);
                        }
                    }
                    else
                    {
                        resources.Add(def);
                    }
                    break;
            }
        }

        // Order gear deterministically so armor sets appear neatly together.
        weapons.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        shieldAndArmor.Sort(CompareGearByTypeAndId);
        consumables.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        utilities.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        gems.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        treasures.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        resources.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));

        // 1. NW Armory (North): All Weapons (7 columns, spacious 2.5 x 2.6 grid)
        AddGrid(specs, weapons, 1, new Vector2(-39.0f, 31.5f), cols: 7, spacingX: 2.5f, spacingY: 2.6f, ElevationBand.Base, SectionWeapons);

        // 2. NW Armory (South): Shield + 24 Armor pieces (7 columns, spacious 2.5 x 2.3 grid)
        AddGrid(specs, shieldAndArmor, 1, new Vector2(-39.0f, 21.0f), cols: 7, spacingX: 2.5f, spacingY: 2.3f, ElevationBand.Base, SectionShieldAndArmor);

        // 3. West Wing (North-West): All Consumables (1 copy each)
        AddGrid(specs, consumables, 1, new Vector2(-40.0f, 8.2f), cols: 4, spacingX: 2.4f, spacingY: 2.2f, ElevationBand.Base, SectionConsumables);

        // 4. West Wing (North-East): All Utilities (1 copy each)
        AddGrid(specs, utilities, 1, new Vector2(-29.0f, 8.2f), cols: 4, spacingX: 2.4f, spacingY: 2.2f, ElevationBand.Base, SectionUtilities);

        // 5. West Wing (Center): Representative Gems next to SocketAltar at (-21.0, 2.2)
        AddGrid(specs, gems, 1, new Vector2(-40.0f, 3.2f), cols: 8, spacingX: 2.2f, spacingY: 2.0f, ElevationBand.Base, SectionGems);

        // 6. West Wing (East-South): Treasures + Sample Resources + Coins
        var valuables = new List<LootDefinition>(treasures);
        int resLimit = Math.Min(MaxRepresentativeResources, resources.Count);
        for (int i = 0; i < resLimit; i++)
        {
            valuables.Add(resources[i]);
        }

        AddGrid(specs, valuables, 1, new Vector2(-31.5f, -1.5f), cols: 7, spacingX: 2.0f, spacingY: 2.0f, ElevationBand.Base, SectionValuablesAndResources);

        if (coins != null)
        {
            int index = valuables.Count;
            int col = index % 7;
            int row = index / 7;
            Vector2 coinsPos = new Vector2(-31.5f + col * 2.0f, -1.5f - row * 2.0f);
            specs.Add(new GunRangePickupSpec(new LootId(coins.Id), 100, coinsPos, ElevationBand.Base, SectionValuablesAndResources));
        }

        return specs;
    }

    private static bool ShouldIncludeRepresentativeGem(string id)
    {
        return id.EndsWith("_GEM", StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareGearByTypeAndId(LootDefinition left, LootDefinition right)
    {
        if (left.Category == LootCategory.Shield && right.Category != LootCategory.Shield)
        {
            return -1;
        }

        if (right.Category == LootCategory.Shield && left.Category != LootCategory.Shield)
        {
            return 1;
        }

        int nameCmp = string.CompareOrdinal(left.name, right.name);
        return nameCmp != 0 ? nameCmp : string.CompareOrdinal(left.Id, right.Id);
    }

    private static void AddGrid(
        List<GunRangePickupSpec> specs,
        IReadOnlyList<LootDefinition> definitions,
        int amount,
        Vector2 topLeft,
        int cols,
        float spacingX,
        float spacingY,
        ElevationBand band,
        string section)
    {
        for (int i = 0; i < definitions.Count; i++)
        {
            LootDefinition def = definitions[i];
            int col = i % cols;
            int row = i / cols;
            Vector2 pos = new Vector2(topLeft.x + col * spacingX, topLeft.y - row * spacingY);
            specs.Add(new GunRangePickupSpec(new LootId(def.Id), amount, pos, band, section));
        }
    }
}
#endif
