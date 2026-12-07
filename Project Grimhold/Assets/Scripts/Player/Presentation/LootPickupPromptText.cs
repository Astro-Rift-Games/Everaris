/// <summary>
/// Text of the local prompt for a ground loot pickup: the item name, followed by <c>xN</c> when the pickup holds
/// more than one unit. <see cref="InteractionPromptText.Format"/> adds the key badge. Presentation only.
/// </summary>
public static class LootPickupPromptText
{
    /// <summary>
    /// The prompt text, or null without a usable name so <see cref="InteractionPromptText.DefaultAction"/> applies.
    /// </summary>
    public static string Format(string displayName, int amount)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return null;
        }

        return amount > 1 ? $"{displayName} x{amount}" : displayName;
    }
}
