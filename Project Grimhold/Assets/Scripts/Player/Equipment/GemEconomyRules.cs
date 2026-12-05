/// <summary>
/// Instance-level gem values (Doc 25 section 13, TASK-350 S4 and S5), the Unity mirror of the backend
/// <c>config/gemEconomy.js</c> and <c>ItemInstances.gemSellValue / gemObjectValue</c>. The values by size live once in
/// <see cref="GemCatalogRules"/> (buy, sell and ObjectValue of the 55 definitions); this class adds the only thing a definition
/// cannot know: a Perfecta that carries a secondary effect is worth more, by the category of that effect, and the total
/// the installed gems add to their piece. The category always comes from <see cref="GemCatalogRules.GetFamily"/>, never from a list
/// kept here. <c>GemEconomyWireContractTests</c> pins every number against the backend wire fixture.
/// </summary>
public static class GemEconomyRules
{
    /// <summary>A Perfecta with a conventional secondary effect: Venta 1.050, ObjectValue 675.</summary>
    public const int PerfectConventionalSecondarySellValue = 1050;
    public const int PerfectConventionalSecondaryObjectValue = 675;

    /// <summary>A Perfecta with a special secondary effect: Venta 1.300, ObjectValue 840.</summary>
    public const int PerfectSpecialSecondarySellValue = 1300;
    public const int PerfectSpecialSecondaryObjectValue = 840;

    /// <summary>
    /// What an NPC pays for one gem. <paramref name="secondaryEffect"/> is the secondary effect of the gem instance and only counts on
    /// a Perfecta whose secondary is a conventional or special type; anything else is worth its size value.
    /// </summary>
    public static int GetSellValue(in GemCatalogEntry entry, GemType secondaryEffect = GemType.None) =>
        SecondaryFamily(entry, secondaryEffect) switch
        {
            GemFamily.Conventional => PerfectConventionalSecondarySellValue,
            GemFamily.Special => PerfectSpecialSecondarySellValue,
            _ => entry.SellValuePerUnit
        };

    /// <summary>The ObjectValue of one gem; see <see cref="GetSellValue"/> for how the secondary effect counts.</summary>
    public static int GetObjectValue(in GemCatalogEntry entry, GemType secondaryEffect = GemType.None) =>
        SecondaryFamily(entry, secondaryEffect) switch
        {
            GemFamily.Conventional => PerfectConventionalSecondaryObjectValue,
            GemFamily.Special => PerfectSpecialSecondaryObjectValue,
            _ => entry.ObjectValue
        };

    /// <summary>Sell value of the gem <paramref name="gemLootId"/> for its <paramref name="instance"/>; false (and 0) when it is not a catalog gem.</summary>
    public static bool TryGetSellValue(string gemLootId, GemInstance instance, out int value)
    {
        value = 0;
        if (!GemCatalogRules.TryGetEntry(gemLootId, out GemCatalogEntry entry)) return false;
        value = GetSellValue(entry, instance.SecondaryEffect);
        return true;
    }

    /// <summary>ObjectValue of the gem <paramref name="gemLootId"/> for its <paramref name="instance"/>; false (and 0) when it is not a catalog gem.</summary>
    public static bool TryGetObjectValue(string gemLootId, GemInstance instance, out int value)
    {
        value = 0;
        if (!GemCatalogRules.TryGetEntry(gemLootId, out GemCatalogEntry entry)) return false;
        value = GetObjectValue(entry, instance.SecondaryEffect);
        return true;
    }

    /// <summary>
    /// The ObjectValue the installed gems add to their piece: each gem at 100% of its own ObjectValue, with no multiplier. A socket
    /// that knows its gem instance (the Town) values a Perfecta by its secondary effect; a socket that only knows the catalog id (a
    /// Raid record, which never carries identity) values it by its size. An empty socket, and an id that is not a catalog gem (the retired
    /// placeholder gems of old documents), add nothing.
    /// </summary>
    public static int InstalledObjectValue(in GemSocketSet sockets)
    {
        int total = 0;
        for (int index = 0; index < sockets.Count; index++)
        {
            if (!sockets.TryGetSocket(index, out WeaponGemSocket socket) || !socket.IsOccupied) continue;
            if (TryGetObjectValue(socket.GemLootId.Value, socket.Instance, out int value)) total += value;
        }

        return total;
    }

    // Only a Perfecta carries a secondary effect, and only a conventional or special type is a legal one.
    private static GemFamily SecondaryFamily(in GemCatalogEntry entry, GemType secondaryEffect)
    {
        if (entry.Size != GemSize.Perfect) return GemFamily.None;
        GemFamily family = GemCatalogRules.GetFamily(secondaryEffect);
        return family == GemFamily.Conventional || family == GemFamily.Special ? family : GemFamily.None;
    }
}
