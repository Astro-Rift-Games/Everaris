using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

/// <summary>
/// US-95 T5 (S6, P4, P5): the Arcanist's weekly necklace in the merchant session. The offer is the backend's: the row shows its price and
/// remaining stock, the purchase goes straight to the transaction service with the week of the state (never through the Fusion merchant
/// authority), the shop reloads the stock the server now reports, and no other merchant, and no shop without a backend state, can sell one.
/// </summary>
public sealed class NecklaceOfferSessionTests
{
    private const string WeekId = "2026-11-16";
    private const string Vitality = "vitality_necklace";
    private const string Endurance = "endurance_necklace";
    private const string Swiftness = "GEM_SWIFTNESS_FRAGMENT";
    private const string Wand = "magic_wand";
    private static readonly ProfileId Profile = new("profile-a");

    private StubEndpoint _endpoint;
    private FakeProfile _profile;
    private FakeSource _source;
    private TownMerchantTradeSession _session;
    private List<MerchantTransactionResult> _results;
    private int _requests;

    private static MerchantGemOffer Offer(string id, bool rotating, int price, int stock, int remaining) =>
        new(new LootId(id), rotating, price, 15, stock, remaining);

    private static MerchantGemOfferBook Book(int necklaceRemaining = 1) => new(WeekId,
        new[] { Offer(Swiftness, false, 50, 6, 6) },
        necklaceOffers: new[] { Offer(Vitality, true, 120, 1, necklaceRemaining) });

    [SetUp]
    public void SetUp()
    {
        LootDefinition wand = MerchantTestContent.CreateDefinition(Wand, 140, 70);
        LootDefinitionCatalog catalog = MerchantTestContent.CreateCatalog(
            MerchantTestContent.CreateDefinition(Swiftness, 0, 15),
            MerchantTestContent.CreateDefinition(Vitality, 120, 60, category: LootCategory.Necklace),
            MerchantTestContent.CreateDefinition(Endurance, 120, 60, category: LootCategory.Necklace),
            wand);
        _endpoint = new StubEndpoint(catalog, new List<MerchantStockItem> { MerchantTestContent.Offer(wand, 2) })
        {
            MerchantType = TownMerchantType.Arcanist
        };
        _profile = new FakeProfile(currency: 500);
        _source = new FakeSource(Book());
        _results = new List<MerchantTransactionResult>();
        _requests = 0;
        Open();
    }

    private void Open(IMerchantGemOfferSource source = null)
    {
        _session?.Dispose();
        _session = new TownMerchantTradeSession(Profile, _endpoint, _profile, _profile, () => _profile.Currency, _ => { }, () => 0, 35,
            () => new Guid(++_requests, 0, 0, new byte[8]), gemOffers: source ?? _source);
        _session.TradeCompleted += _results.Add;
    }

    [TearDown]
    public void TearDown() => _session.Dispose();

    private MerchantShopViewModel View => _session.Current;
    private MerchantShopRowViewModel Row(string id) => View.MerchantRows.Single(r => r.LootId.Value == id);

    // ---- P4: the shop list ------------------------------------------------------------------------------------------------------

    [Test]
    public void TheArcanist_ListsExactlyTheBackendsNecklace_WithPriceWeeklyStockAndRemainingStock()
    {
        string[] necklaces = View.MerchantRows.Select(r => r.LootId.Value).Where(id => id.EndsWith("_necklace", StringComparison.Ordinal)).ToArray();

        Assert.That(necklaces, Is.EqualTo(new[] { Vitality }), "this week's offer only, not the other four of the pool");
        MerchantShopRowViewModel row = Row(Vitality);
        Assert.That(row.UnitPrice, Is.EqualTo(120));
        Assert.That(row.Available, Is.EqualTo(1));
        Assert.That(row.IsWeekly, Is.True);
        Assert.That(row.IsMerchantStock, Is.True);
        Assert.That(row.IsExhausted, Is.False);
        Assert.That(row.CanAdd, Is.True);
        Assert.That(row.MaxDraftAmount, Is.EqualTo(1));
        Assert.That(Book().NecklaceOffers.Single().Stock, Is.EqualTo(1), "weekly stock 1 per player");
        Assert.That(View.MerchantRows.Any(r => r.LootId.Value == Wand), Is.True, "the Fusion offering is untouched");
        Assert.That(View.MerchantRows.Any(r => r.LootId.Value == Swiftness), Is.True, "so are the gem offers");
    }

    [Test]
    public void TheWeeklyStockText_OfTheNecklaceRow_SaysWhatRemainsAndWhenItResets()
    {
        string text = MerchantTradeFeedback.DescribeWeeklyStock(Row(Vitality), "5d 1h 2m");

        Assert.That(text, Is.EqualTo("Stock semanal: quedan 1. Se renueva el lunes a las 00:00 UTC (en 5d 1h 2m)."));
    }

    [Test]
    public void ABoughtNecklace_IsListedAsSoldOut_AndCannotBeAddedToTheCart()
    {
        Open(new FakeSource(Book(necklaceRemaining: 0)));

        Assert.That(Row(Vitality).Available, Is.EqualTo(0));
        Assert.That(Row(Vitality).IsExhausted, Is.True);
        Assert.That(Row(Vitality).CanAdd, Is.False);
        Assert.That(MerchantTradeFeedback.DescribeWeeklyStock(Row(Vitality), null), Does.StartWith("Stock semanal agotado."));

        _session.AddPurchase(new LootId(Vitality), 1);
        Assert.That(View.CanConfirm, Is.False, "the preview blocks it as well");
        Assert.That(View.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.InsufficientStock), Is.True);
    }

    [Test]
    public void TheGeneralAndTheBlacksmith_NeverListTheNecklace_AndNeverFetchTheBook()
    {
        foreach (TownMerchantType other in new[] { TownMerchantType.General, TownMerchantType.Blacksmith })
        {
            var source = new FakeSource(Book());
            _endpoint.MerchantType = other;
            Open(source);

            Assert.That(View.MerchantRows.Any(r => r.LootId.Value.EndsWith("_necklace", StringComparison.Ordinal)), Is.False, other.ToString());
            Assert.That(source.Calls, Is.EqualTo(0), other.ToString());
            Assert.That(_session.AddPurchase(new LootId(Vitality), 1) && View.CanConfirm, Is.False, other + ": not purchasable either");
        }
    }

    [Test]
    public void WithoutABackendState_NoNecklaceIsListed_AndTheRestOfTheShopKeepsWorking()
    {
        Open(new FakeSource(null));

        Assert.That(View.MerchantRows.Any(r => r.LootId.Value == Vitality), Is.False);
        Assert.That(View.Notice, Is.Not.Empty);
        Assert.That(_session.AddPurchase(new LootId(Wand), 1), Is.True);
        Assert.That(View.CanConfirm, Is.True);
    }

    [Test]
    public void ANecklaceTheStateDoesNotOffer_CannotBeConfirmed_NotEvenAtThePriceOfTheCatalog()
    {
        // Endurance is a necklace of the pool, but this week's offer is the vitality one: it has no row and no purchase.
        Assert.That(View.MerchantRows.Any(r => r.LootId.Value == Endurance), Is.False);

        _session.AddPurchase(new LootId(Endurance), 1);

        Assert.That(View.CanConfirm, Is.False);
        Assert.That(View.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.NotPurchasable), Is.True);
        Assert.That(_session.ConfirmTrade(), Is.False);
        Assert.That(_profile.ExecuteCalls, Is.EqualTo(0));
        Assert.That(_endpoint.Submissions, Is.Empty);
    }

    // ---- P5: the purchase ---------------------------------------------------------------------------------------------------------

    [Test]
    public void ANecklaceOnlyCart_GoesStraightToTheTransactionService_At120_WithTheWeekOfTheState_WithoutAFusionRequest()
    {
        _session.AddPurchase(new LootId(Vitality), 1);
        Assert.That(View.CanConfirm, Is.True);
        Assert.That(View.PurchaseTotal, Is.EqualTo(120));

        Assert.That(_session.ConfirmTrade(), Is.True);

        Assert.That(_endpoint.Submissions, Is.Empty, "the necklace never goes through the Fusion merchant authority");
        MerchantTradeTicket ticket = _profile.ExecutedTickets.Single();
        Assert.That(ticket.Purchases.Select(l => (l.LootId.Value, l.Amount, l.UnitPrice)), Is.EqualTo(new[] { (Vitality, 1, 120) }));
        Assert.That(ticket.Sales, Is.Empty);
        Assert.That(ticket.GemWeekId, Is.EqualTo(WeekId), "a stale view is answered with ROTATION_EXPIRED");
        Assert.That(ticket.IsWellFormed, Is.True);
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.Success }));
    }

    [Test]
    public void AfterABoughtNecklace_TheShopShowsTheServersGoldAndInventory_AndTheStockTheServerNowReports()
    {
        _source.Book = Book(necklaceRemaining: 0); // what the backend reports after the purchase
        _session.AddPurchase(new LootId(Vitality), 1);

        _session.ConfirmTrade();

        Assert.That(_source.Calls, Is.EqualTo(2), "fetched again after a trade that bought a backend offer");
        Assert.That(View.ConfirmedCurrency, Is.EqualTo(380), "the profile's, which the server response set");
        Assert.That(View.InventoryRows.Count(r => r.LootId.Value == Vitality), Is.EqualTo(1), "the necklace the server placed");
        Assert.That(Row(Vitality).Available, Is.EqualTo(0));
        Assert.That(Row(Vitality).IsExhausted, Is.True);
        Assert.That(Row(Vitality).CanAdd, Is.False);
        Assert.That(View.HasDraft, Is.False);
    }

    [Test]
    public void AMixedCart_SendsOnlyTheWandToTheAuthority_AndMergesTheNecklaceAfterApproval()
    {
        _session.AddPurchase(new LootId(Wand), 1);
        _session.AddPurchase(new LootId(Vitality), 1);

        Assert.That(_session.ConfirmTrade(), Is.True);

        StubSubmission sent = _endpoint.Submissions.Single();
        Assert.That(sent.Purchases.Select(l => (l.LootId.Value, l.Amount)), Is.EqualTo(new[] { (Wand, 1) }));
        Assert.That(_profile.ExecuteCalls, Is.EqualTo(0), "nothing reaches the backend before the authority answers");

        var authorityTicket = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(new LootId(Wand), 1, 140) }, Array.Empty<MerchantPricedTradeLine>());
        Assert.That(_endpoint.Respond(MerchantTradeResponse.Approved(sent.RequestId, authorityTicket)), Is.True);

        MerchantTradeTicket persisted = _profile.ExecutedTickets.Single();
        Assert.That(persisted.Purchases.Select(l => (l.LootId.Value, l.Amount, l.UnitPrice)),
            Is.EqualTo(new[] { (Wand, 1, 140), (Vitality, 1, 120) }));
        Assert.That(persisted.GemWeekId, Is.EqualTo(WeekId));
        Assert.That(_source.Calls, Is.EqualTo(2), "the book is reloaded after the merged trade");
    }

    [Test]
    public void ATradeWithoutTheNecklace_DoesNotReloadTheBook()
    {
        _session.AddPurchase(new LootId(Wand), 1);
        _session.ConfirmTrade();
        StubSubmission sent = _endpoint.Submissions.Single();
        _endpoint.Respond(MerchantTradeResponse.Approved(sent.RequestId, new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(new LootId(Wand), 1, 140) }, Array.Empty<MerchantPricedTradeLine>())));

        Assert.That(_source.Calls, Is.EqualTo(1));
        Assert.That(_profile.ExecutedTickets.Single().GemWeekId, Is.Null.Or.Empty);
    }

    [TestCase(StashOperationResult.StockExhausted, MerchantTransactionResult.StockExhausted)]
    [TestCase(StashOperationResult.RotationExpired, MerchantTransactionResult.RotationExpired)]
    [TestCase(StashOperationResult.InvalidInventory, MerchantTransactionResult.RejectedByProfile)]
    [TestCase(StashOperationResult.PersistenceFailed, MerchantTransactionResult.PersistenceFailed)]
    public void ARejectedNecklacePurchase_ShowsTheExistingFeedback_ChangesNothingLocally_AndReloadsTheStock(
        StashOperationResult stash, MerchantTransactionResult expected)
    {
        _profile.NextResult = stash;
        _session.AddPurchase(new LootId(Vitality), 1);

        _session.ConfirmTrade();

        Assert.That(_results, Is.EqualTo(new[] { expected }));
        Assert.That(MerchantTradeFeedback.DescribeResult(expected, View), Is.Not.Empty);
        Assert.That(View.ConfirmedCurrency, Is.EqualTo(500), "Gold untouched");
        Assert.That(View.InventoryRows.Any(r => r.LootId.Value == Vitality), Is.False, "no necklace was placed");
        Assert.That(_session.IsSubmissionInFlight, Is.False, "the draft stays editable");
        Assert.That(View.HasDraft, Is.True);
        Assert.That(_source.Calls, Is.EqualTo(2), "a rejected trade reloads the stock the server now reports");
    }

    [Test]
    public void WhenTheWeeklyStockRunsOut_TheMessageNamesTheNecklace()
    {
        _profile.NextResult = StashOperationResult.StockExhausted;
        _session.AddPurchase(new LootId(Vitality), 1);

        _session.ConfirmTrade();

        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.StockExhausted, View),
            Does.StartWith("Se agotó el stock semanal de ").And.Contain(Vitality).And.EndWith("; revisa tu carrito"));
    }

    // ---- P7: a sold necklace can be bought back like any other equipment -------------------------------------------------------------

    [Test]
    public void ASoldNecklace_IsListedAsABuybackRow_AndIsBoughtBackThroughTheBuybackService()
    {
        _endpoint.MerchantType = TownMerchantType.General;
        var ledger = new BuybackLedger();
        ledger.Replace(new Grimhold.Backend.BuybackData
        {
            entries = new[] { new Grimhold.Backend.BuybackEntryData { entryId = "sale-1", lootId = Vitality, amount = 1, unitPrice = 90 } }
        });
        var buyback = new FakeBuyback();
        _session.Dispose();
        _session = new TownMerchantTradeSession(Profile, _endpoint, _profile, _profile, () => _profile.Currency, _ => { }, () => 0, 35,
            () => new Guid(++_requests, 0, 0, new byte[8]), buybackLedger: ledger, buybackService: buyback);
        _session.TradeCompleted += _results.Add;

        MerchantShopRowViewModel row = View.MerchantRows.Single(r => r.IsBuyback);
        Assert.That((row.LootId.Value, row.UnitPrice, row.Available, row.CanAdd), Is.EqualTo((Vitality, 90L, 1, true)));

        Assert.That(_session.SetBuyback("sale-1", 1), Is.True);
        Assert.That(View.CanConfirm, Is.True);
        Assert.That(_session.ConfirmTrade(), Is.True);

        MerchantBuybackRequest sent = buyback.Requests.Single();
        Assert.That((sent.EntryId, sent.LootId.Value, sent.Amount, sent.UnitPrice), Is.EqualTo(("sale-1", Vitality, 1, 90L)));
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.Success }));
        Assert.That(_endpoint.Submissions, Is.Empty);
    }

    // ---- no path sells a necklace without the backend's offer ---------------------------------------------------------------------

    [Test]
    public void ThePreview_BlocksANecklaceWithoutABackendOffer_WhateverTheMerchantTypeOrTheStockSays()
    {
        LootDefinitionCatalog catalog = _endpoint.Catalog;
        foreach (TownMerchantType? merchant in new TownMerchantType?[] { null, TownMerchantType.Arcanist, TownMerchantType.General, TownMerchantType.Blacksmith })
        {
            foreach (MerchantGemOfferBook book in new[] { null, MerchantGemOfferBook.Empty, new MerchantGemOfferBook(WeekId, null, new[] { Offer(Endurance, true, 120, 1, 1) }) })
            {
                var draft = new MerchantTradeDraft();
                draft.TryAddPurchase(new LootId(Vitality), 1);

                MerchantTradePreview preview = MerchantTradePreview.Calculate(
                    new List<LootEntry>(), 40, 500, draft, _ => MerchantStockItem.UnlimitedQuantity, catalog, null, merchant, null, book);

                Assert.That(preview.CanConfirm, Is.False, $"{merchant} / {(book == null ? "no book" : book.NecklaceOffers.Count + " offers")}");
                Assert.That(preview.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.NotPurchasable), Is.True);
            }
        }
    }

    [Test]
    public void ThePreview_PricesTheOfferedNecklaceByTheBackendOffer_AndItTakesOneSlot()
    {
        var draft = new MerchantTradeDraft();
        draft.TryAddPurchase(new LootId(Vitality), 1);

        MerchantTradePreview preview = MerchantTradePreview.Calculate(
            new List<LootEntry>(), 40, 500, draft, _ => 0, _endpoint.Catalog, null, TownMerchantType.Arcanist, null, Book());

        Assert.That(preview.CanConfirm, Is.True);
        Assert.That(preview.PurchaseTotal, Is.EqualTo(120));
        Assert.That(preview.ProjectedCurrency, Is.EqualTo(380));
        Assert.That(preview.ProjectedInventory.Count, Is.EqualTo(1));
        Assert.That(preview.ProjectedInventory.Single().LootId.Value, Is.EqualTo(Vitality));
    }

    [Test]
    public void ThePreview_BlocksTheNecklaceWithoutGoldOrSpace_OrAboveTheRemainingStock()
    {
        var draft = new MerchantTradeDraft();
        draft.TryAddPurchase(new LootId(Vitality), 1);

        MerchantTradePreview poor = MerchantTradePreview.Calculate(
            new List<LootEntry>(), 40, 119, draft, _ => 0, _endpoint.Catalog, null, TownMerchantType.Arcanist, null, Book());
        Assert.That(poor.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.InsufficientCurrency), Is.True);

        var full = new List<LootEntry> { new(new LootId("RES_WITHERED_BONE"), 1) };
        MerchantTradePreview noSpace = MerchantTradePreview.Calculate(
            full, 1, 500, draft, _ => 0, _endpoint.Catalog, null, TownMerchantType.Arcanist, null, Book());
        Assert.That(noSpace.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.CapacityExceeded), Is.True);

        var twice = new MerchantTradeDraft();
        twice.TryAddPurchase(new LootId(Vitality), 2);
        MerchantTradePreview tooMany = MerchantTradePreview.Calculate(
            new List<LootEntry>(), 40, 500, twice, _ => 0, _endpoint.Catalog, null, TownMerchantType.Arcanist, null, Book());
        Assert.That(tooMany.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.InsufficientStock), Is.True);
    }

    // ---- fakes (the same stand-ins as the gem session tests) ----------------------------------------------------------------------

    private sealed class FakeSource : IMerchantGemOfferSource
    {
        public FakeSource(MerchantGemOfferBook book) => Book = book;
        public MerchantGemOfferBook Book { get; set; }
        public int Calls { get; private set; }

        public Task<MerchantGemOfferLoad> LoadAsync()
        {
            Calls++;
            return Task.FromResult(Book != null
                ? new MerchantGemOfferLoad(true, Book)
                : new MerchantGemOfferLoad(false, MerchantGemOfferBook.Empty));
        }
    }

    private sealed class FakeBuyback : IBuybackService
    {
        public List<MerchantBuybackRequest> Requests { get; } = new();

        public Task<StashOperationResult> ExecuteBuybackAsync(ProfileId profileId, MerchantBuybackRequest request)
        {
            Requests.Add(request);
            return Task.FromResult(StashOperationResult.Success);
        }
    }

    private readonly struct StubSubmission
    {
        public readonly Guid RequestId;
        public readonly MerchantTradeLine[] Purchases;

        public StubSubmission(Guid requestId, MerchantTradeLine[] purchases)
        {
            RequestId = requestId;
            Purchases = purchases;
        }
    }

    private sealed class StubEndpoint : IMerchantTradeEndpoint
    {
        private IMerchantTradeClient _client;

        public StubEndpoint(LootDefinitionCatalog catalog, List<MerchantStockItem> stock)
        {
            Catalog = catalog;
            Stock = stock;
        }

        public TownMerchantType MerchantType { get; set; }
        public LootDefinitionCatalog Catalog { get; }
        public IReadOnlyList<MerchantStockItem> Stock { get; }
        public List<StubSubmission> Submissions { get; } = new();

        public event Action StockChanged { add { } remove { } }
        public event Action AuthorityChanged { add { } remove { } }

        public int GetAvailableStock(LootId lootId)
        {
            foreach (MerchantStockItem item in Stock)
                if (item.Item != null && item.Item.Id == lootId.Value) return item.InitialQuantity;
            return 0;
        }

        public bool TrySubmitTrade(ProfileId profileId, Guid requestId, IReadOnlyList<MerchantTradeLine> purchases,
            IReadOnlyList<MerchantTradeLine> sales)
        {
            Submissions.Add(new StubSubmission(requestId, purchases.ToArray()));
            return true;
        }

        public bool Respond(MerchantTradeResponse response) => _client.HandleTradeResponse(response);
        public void ReportTradeOutcome(Guid requestId, ShopTransactionId transactionId, bool persisted) { }
        public void RequestPendingTrades(ProfileId profileId) { }
        public void SetTradeClient(IMerchantTradeClient client) => _client = client;
        public void ClearTradeClient(IMerchantTradeClient client) { if (ReferenceEquals(_client, client)) _client = null; }
    }

    /// <summary>Confirmed-profile stand-in: a persisted ticket applies like the backend response would (Gold by the ticket, one entry per unit).</summary>
    private sealed class FakeProfile : IInventoryReadSource, IShopTransactionService
    {
        private readonly List<LootEntry> _inventory = new();

        public FakeProfile(long currency) => Currency = currency;

        public long Currency { get; private set; }
        public StashOperationResult NextResult { get; set; } = StashOperationResult.Success;
        public int ExecuteCalls { get; private set; }
        public List<MerchantTradeTicket> ExecutedTickets { get; } = new();
        public int SlotCapacity => 40;
        public int Revision { get; private set; }

        public event Action Changed;

        public bool TryGetLootContent(out IReadOnlyList<LootEntry> content)
        {
            content = _inventory.ToArray();
            return true;
        }

        public Task<StashOperationResult> ExecuteTradeAsync(ProfileId profileId, MerchantTradeTicket ticket)
        {
            ExecuteCalls++;
            ExecutedTickets.Add(ticket);
            if (NextResult != StashOperationResult.Success) return Task.FromResult(NextResult);

            foreach (MerchantPricedTradeLine purchase in ticket.Purchases)
            {
                Currency -= purchase.Total;
                _inventory.Add(new LootEntry(purchase.LootId, purchase.Amount));
            }

            foreach (MerchantPricedTradeLine sale in ticket.Sales) Currency += sale.Total;
            Revision++;
            Changed?.Invoke();
            return Task.FromResult(StashOperationResult.Success);
        }

        public bool IsTradeApplied(ProfileId profileId, ShopTransactionId transactionId) => ExecutedTickets.Any(t => t.TransactionId.Equals(transactionId));
    }
}
