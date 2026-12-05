using System;
using System.Collections.Generic;
using Grimhold.Backend;

/// <summary>
/// The gem offers of one backend shop state: the permanent offers first, then the weekly rotating ones, in the server's order, plus
/// the week id of that state (sent back with a purchase so a stale view is answered with ROTATION_EXPIRED). Immutable.
/// </summary>
public sealed class MerchantGemOfferBook
{
    public static readonly MerchantGemOfferBook Empty = new(string.Empty, Array.Empty<MerchantGemOffer>());

    private readonly Dictionary<LootId, MerchantGemOffer> _byLoot = new();

    public string WeekId { get; }
    public IReadOnlyList<MerchantGemOffer> Offers { get; }

    public MerchantGemOfferBook(string weekId, IEnumerable<MerchantGemOffer> offers)
    {
        WeekId = weekId ?? string.Empty;
        var list = new List<MerchantGemOffer>();
        foreach (MerchantGemOffer offer in offers ?? Array.Empty<MerchantGemOffer>())
        {
            // An offer needs an id and a price; a repeated id keeps the first one the server sent.
            if (!offer.LootId.IsValid || offer.BuyPrice <= 0 || !_byLoot.TryAdd(offer.LootId, offer)) continue;
            list.Add(offer);
        }

        Offers = list.AsReadOnly();
    }

    public bool Contains(LootId lootId) => _byLoot.ContainsKey(lootId);
    public bool TryGet(LootId lootId, out MerchantGemOffer offer) => _byLoot.TryGetValue(lootId, out offer);

    /// <summary>Builds the book of a shop state. Missing lists (another merchant, an older backend) give no offers.</summary>
    public static MerchantGemOfferBook FromState(ShopStateData state)
    {
        var offers = new List<MerchantGemOffer>();
        Add(offers, state.offers.permanentGems, rotating: false);
        Add(offers, state.offers.rotatingGems, rotating: true);
        return new MerchantGemOfferBook(state.weekId, offers);
    }

    private static void Add(List<MerchantGemOffer> target, ShopOfferData[] source, bool rotating)
    {
        if (source == null) return;
        foreach (ShopOfferData row in source)
        {
            // A row the server sent without a loot id is dropped here: the LootId constructor rejects an empty value.
            if (string.IsNullOrWhiteSpace(row.lootId) || row.buyPrice <= 0) continue;
            target.Add(new MerchantGemOffer(new LootId(row.lootId), rotating, row.buyPrice, row.sellPrice, row.stock, row.remainingStock));
        }
    }
}
