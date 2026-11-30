/// <summary>
/// Canonical item IDs and inventory contract validation for Doc 24 §3.2 deployable traversal
/// utilities: Portable Ladder (1 cota) and Rope (1–2 cotas).
/// Each unit occupies 1 inventory slot and is strictly non-stackable (StackMax == 1).
/// </summary>
public static class ElevationUtilityItemIds
{
    public const string PortableLadder = "UTIL_PORTABLE_LADDER";
    public const string Rope = "UTIL_ROPE";

    public static bool TryResolveConnectionType(string lootId, out ElevationConnectionType connectionType)
    {
        if (lootId == PortableLadder)
        {
            connectionType = ElevationConnectionType.PortableLadder;
            return true;
        }

        if (lootId == Rope)
        {
            connectionType = ElevationConnectionType.Rope;
            return true;
        }

        connectionType = ElevationConnectionType.None;
        return false;
    }

    public static bool ValidateDeployableLootDefinition(LootDefinition definition, out string error)
    {
        if (definition == null)
        {
            error = "LootDefinition is null.";
            return false;
        }

        if (!TryResolveConnectionType(definition.Id, out _))
        {
            error = $"LootDefinition '{definition.Id}' is not a deployable elevation utility.";
            return false;
        }

        if (definition.StackMax != 1)
        {
            error = $"Deployable utility '{definition.Id}' must be non-stackable (StackMax == 1, got {definition.StackMax}).";
            return false;
        }

        if (definition.Category != LootCategory.Utility)
        {
            error = $"Deployable utility '{definition.Id}' must have LootCategory.Utility.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
