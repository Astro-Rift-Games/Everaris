using System;
using System.Collections.Generic;
using Grimhold.Backend;

/// <summary>
/// The Arcanist's offers of one backend shop state: the gem offers (the permanent ones first, then the weekly rotating ones, in the server's
/// order) and the weekly necklace offer (US-95 T5, Doc 23 section 5.4.1), plus the week id of that state (sent back with a purchase so a
/// stale view is answered with ROTATION_EXPIRED). The necklace offers are a separate list, so <see cref="Offers"/> stays the gems; the
/// lookups cover both, because a necklace is priced and limited by the server exactly like a gem. Immutable.
/// </summary>
public sealed class MerchantGemOfferBook
{
    public static readonly MerchantGemOfferBook Empty = new(string.Empty, Array.Empty<MerchantGemOffer>());

    private readonly Dictionary<LootId, MerchantGemOffer> _byLoot = new();

    public string WeekId { get; }
    public IReadOnlyList<MerchantGemOffer> Offers { get; }

    /// <summary>This week's necklace offers, always weekly (<see cref="MerchantGemOffer.IsRotating"/>); empty when the state carries none.</summary>
    public IReadOnlyList<MerchantGemOffer> NecklaceOffers { get; }

    public MerchantGemOfferBook(string weekId, IEnumerable<MerchantGemOffer> offers, IEnumerable<MerchantGemOffer> necklaceOffers = null)
    {
        WeekId = weekId ?? string.Empty;
        Offers = Collect(offers);
        NecklaceOffers = Collect(necklaceOffers);
    }

    private IReadOnlyList<MerchantGemOffer> Collect(IEnumerable<MerchantGemOffer> source)
    {
        var list = new List<MerchantGemOffer>();
        foreach (MerchantGemOffer offer in source ?? Array.Empty<MerchantGemOffer>())
        {
            // An offer needs an id and a price; a repeated id keeps the first one the server sent.
            if (!offer.LootId.IsValid || offer.BuyPrice <= 0 || !_byLoot.TryAdd(offer.LootId, offer)) continue;
            list.Add(offer);
        }

        return list.AsReadOnly();
    }

    public bool Contains(LootId lootId) => _byLoot.ContainsKey(lootId);
    public bool TryGet(LootId lootId, out MerchantGemOffer offer) => _byLoot.TryGetValue(lootId, out offer);

    /// <summary>Builds the book of a shop state. Missing lists (another merchant, an older backend) give no offers.</summary>
    public static MerchantGemOfferBook FromState(ShopStateData state)
    {
        var offers = new List<MerchantGemOffer>();
        Add(offers, state.offers.permanentGems, rotating: false);
        Add(offers, state.offers.rotatingGems, rotating: true);
        var necklaces = new List<MerchantGemOffer>();
        Add(necklaces, state.offers.necklaces, rotating: true);
        return new MerchantGemOfferBook(state.weekId, offers, necklaces);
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
