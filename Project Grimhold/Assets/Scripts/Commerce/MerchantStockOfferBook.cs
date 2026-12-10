using System;
using System.Collections.Generic;
using Grimhold.Backend;

/// <summary>
/// The General merchant offers of one backend shop state with the stock the player can still buy this week. Immutable.
/// </summary>
public sealed class MerchantStockOfferBook
{
    public static readonly MerchantStockOfferBook Empty = new(string.Empty, 0, Array.Empty<MerchantStockOffer>());

    private readonly Dictionary<LootId, MerchantStockOffer> _byLoot = new();

    public string WeekId { get; }

    /// <summary>Unix milliseconds of the next weekly reset (Monday 00:00 UTC); 0 when unknown.</summary>
    public long NextRotationTimestamp { get; }

    public MerchantStockOfferBook(string weekId, long nextRotationTimestamp, IEnumerable<MerchantStockOffer> offers)
    {
        WeekId = weekId ?? string.Empty;
        NextRotationTimestamp = nextRotationTimestamp;
        foreach (MerchantStockOffer offer in offers ?? Array.Empty<MerchantStockOffer>())
            if (offer.LootId.IsValid) _byLoot.TryAdd(offer.LootId, offer);
    }

    public bool TryGet(LootId lootId, out MerchantStockOffer offer) => _byLoot.TryGetValue(lootId, out offer);

    /// <summary>Builds the book of a General shop state: the permanent offers and the weekly rotating ones. Missing lists give no offers.</summary>
    public static MerchantStockOfferBook FromState(ShopStateData state)
    {
        var offers = new List<MerchantStockOffer>();
        Add(offers, state.offers.permanent);
        Add(offers, state.offers.rotating);
        return new MerchantStockOfferBook(state.weekId, state.nextRotationTimestamp, offers);
    }

    private static void Add(List<MerchantStockOffer> target, ShopOfferData[] source)
    {
        if (source == null) return;
        foreach (ShopOfferData row in source)
            if (!string.IsNullOrWhiteSpace(row.lootId)) target.Add(new MerchantStockOffer(new LootId(row.lootId), row.stock, row.remainingStock));
    }
}
