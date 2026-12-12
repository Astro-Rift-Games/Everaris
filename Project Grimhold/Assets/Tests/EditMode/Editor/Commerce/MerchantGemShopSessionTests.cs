using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;

/// <summary>
/// TASK-350 T5 (S6, S7): the Arcanist's gem rows, their caps and the purchase path of the merchant session. The backend is the
/// authority for gem price, stock and offers: the rows show what its shop state sent, a gem-only cart goes straight to the
/// transaction service (no Fusion request), and a mixed cart sends only the non-gem lines to the Fusion authority and merges the gem
/// lines into the ticket after it approves them.
/// </summary>
public sealed class MerchantGemShopSessionTests
{
    private const string WeekId = "2026-11-16";
    private const string Swiftness = "GEM_SWIFTNESS_FRAGMENT";
    private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
    private const string SwiftnessShard = "GEM_SWIFTNESS_SHARD";
    private const string Toxic = "GEM_TOXIC_GEM";
    private const string Wand = "magic_wand";
    private const string Rune = "RES_RUNE_FRAGMENT";
    private static readonly ProfileId Profile = new("profile-a");

    private StubEndpoint _endpoint;
    private FakeProfile _profile;
    private FakeSource _source;
    private TownMerchantTradeSession _session;
    private List<MerchantTransactionResult> _results;
    private int _requests;

    private static MerchantGemOffer Offer(string id, bool rotating, int price, int stock, int remaining) =>
        new(new LootId(id), rotating, price, 15, stock, remaining);

    private static MerchantGemOfferBook DefaultBook(int fireRemaining = 6) => new(WeekId, new[]
    {
        Offer(Swiftness, false, 50, 6, fireRemaining), Offer(Fortitude, false, 50, 6, 0), Offer(SwiftnessShard, false, 200, 3, 3), Offer(Toxic, true, 750, 1, 1)
    });

    [SetUp]
    public void SetUp()
    {
        LootDefinition wand = MerchantTestContent.CreateDefinition(Wand, 140, 70);
        LootDefinition rune = MerchantTestContent.CreateDefinition(Rune, 40, 12);
        LootDefinitionCatalog catalog = MerchantTestContent.CreateCatalog(
            MerchantTestContent.CreateDefinition(Swiftness, 0, 15), MerchantTestContent.CreateDefinition(Fortitude, 0, 15),
            MerchantTestContent.CreateDefinition(SwiftnessShard, 0, 60), MerchantTestContent.CreateDefinition(Toxic, 0, 225), wand, rune);
        _endpoint = new StubEndpoint(catalog, new List<MerchantStockItem>
        {
            MerchantTestContent.Offer(wand, 2), MerchantTestContent.Offer(rune, MerchantStockItem.UnlimitedQuantity)
        })
        {
            MerchantType = TownMerchantType.Arcanist
        };
        _profile = new FakeProfile(currency: 5000);
        _source = new FakeSource(DefaultBook());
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

    // ---- rows -----------------------------------------------------------------------------------------------------------------

    [Test]
    public void TheArcanistListsTheGemOffersTheServerSent_WithPriceAndRemainingStock()
    {
        string[] gems = { Swiftness, Fortitude, SwiftnessShard, Toxic };
        Assert.That(View.MerchantRows.Select(r => r.LootId.Value).Where(gems.Contains), Is.EqualTo(gems), "the server's order");

        Assert.That(Row(Swiftness).UnitPrice, Is.EqualTo(50));
        Assert.That(Row(Swiftness).Available, Is.EqualTo(6));
        Assert.That(Row(SwiftnessShard).UnitPrice, Is.EqualTo(200));
        Assert.That(Row(Toxic).UnitPrice, Is.EqualTo(750));
        Assert.That(Row(Toxic).Available, Is.EqualTo(1));
        Assert.That(View.MerchantRows.Any(r => r.LootId.Value == Wand), Is.True, "the Fusion offering is untouched");
        Assert.That(_source.Calls, Is.EqualTo(1), "fetched when the shop opens");
    }

    [Test]
    public void ARotatingOfferIsMarkedWeekly_APermanentOneIsNot()
    {
        Assert.That(Row(Toxic).IsWeekly, Is.True);
        Assert.That(Row(Swiftness).IsWeekly, Is.False);
        Assert.That(Row(Wand).IsWeekly, Is.False);
    }

    [Test]
    public void TheGeneralAndTheBlacksmith_ListNoGemOffers_AndNeverFetch()
    {
        foreach (TownMerchantType other in new[] { TownMerchantType.General, TownMerchantType.Blacksmith })
        {
            var source = new FakeSource(DefaultBook());
            _endpoint.MerchantType = other;
            Open(source);

            Assert.That(View.MerchantRows.Any(r => r.LootId.Value.StartsWith("GEM_", StringComparison.Ordinal)), Is.False, other.ToString());
            Assert.That(source.Calls, Is.EqualTo(0), other.ToString());
        }
    }

    [Test]
    public void AnExhaustedOffer_IsShownAsExhausted_AndCannotBeAdded()
    {
        Assert.That(Row(Fortitude).Available, Is.EqualTo(0));
        Assert.That(Row(Fortitude).IsExhausted, Is.True);
        Assert.That(Row(Fortitude).CanAdd, Is.False);
        Assert.That(Row(Swiftness).IsExhausted, Is.False);

        _session.AddPurchase(new LootId(Fortitude), 1);
        Assert.That(View.CanConfirm, Is.False, "the preview still blocks it");
        Assert.That(View.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.InsufficientStock), Is.True);
    }

    [Test]
    public void TheAddableAmount_NeverExceedsTheRemainingStock()
    {
        Open(new FakeSource(DefaultBook(fireRemaining: 2)));

        Assert.That(Row(Swiftness).MaxDraftAmount, Is.EqualTo(2));
        _session.AddPurchase(new LootId(Swiftness), 2);
        Assert.That(Row(Swiftness).CanAdd, Is.False);
        Assert.That(Row(Swiftness).DraftAmount, Is.EqualTo(2));
        Assert.That(View.CanConfirm, Is.True);
    }

    [Test]
    public void TheAddableAmount_NeverExceedsTheFreeSlots_EachGemTakesOne()
    {
        _profile.SlotCapacity = 4;
        _profile.Seed(new LootEntry(new LootId("RES_WITHERED_BONE"), 5), new LootEntry(new LootId("TRE_CHALICE"), 1),
            new LootEntry(new LootId("TRE_CROWN"), 1));
        Open(); // re-read the confirmed inventory

        Assert.That(Row(Swiftness).MaxDraftAmount, Is.EqualTo(1), "four slots, three occupied: one gem fits");
        _session.AddPurchase(new LootId(Swiftness), 1);
        Assert.That(Row(Swiftness).CanAdd, Is.False);
        Assert.That(View.ProjectedOccupiedSlots, Is.EqualTo(4));
        Assert.That(View.CanConfirm, Is.True);

        _session.SetPurchaseAmount(new LootId(Swiftness), 2);
        Assert.That(View.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.CapacityExceeded), Is.True, "two gems need two free slots");
        Assert.That(View.CanConfirm, Is.False);
    }

    [Test]
    public void AFailedFetch_ShowsTheShopWithoutGemOffers_AndAShortNotice()
    {
        Open(new FakeSource(null));

        Assert.That(View.IsAvailable, Is.True);
        Assert.That(View.MerchantRows.Select(r => r.LootId.Value), Is.EqualTo(new[] { Wand }));
        Assert.That(View.Notice, Is.EqualTo("No se pudieron cargar las ofertas del Arcanista. Cierra el mercader y vuelve a abrirlo para reintentar."));
        Assert.That(_session.AddPurchase(new LootId(Wand), 1), Is.True, "the rest of the shop keeps working");
        Assert.That(View.CanConfirm, Is.True);
    }

    [Test]
    public void ASuccessfulFetch_HasNoNotice()
    {
        Assert.That(View.Notice, Is.Empty);
    }

    // ---- purchase ---------------------------------------------------------------------------------------------------------------

    [Test]
    public void AGemOnlyCart_GoesStraightToTheTransactionService_PricedByTheServerOffer_WithoutAFusionRequest()
    {
        _session.AddPurchase(new LootId(Swiftness), 2);
        _session.AddPurchase(new LootId(Toxic), 1);

        Assert.That(_session.ConfirmTrade(), Is.True);

        Assert.That(_endpoint.Submissions, Is.Empty, "gems never go through the Fusion merchant authority");
        MerchantTradeTicket ticket = _profile.ExecutedTickets.Single();
        Assert.That(ticket.Purchases.Select(l => (l.LootId.Value, l.Amount, l.UnitPrice)),
            Is.EqualTo(new[] { (Swiftness, 2, 50), (Toxic, 1, 750) }));
        Assert.That(ticket.Sales, Is.Empty);
        Assert.That(ticket.GemWeekId, Is.EqualTo(WeekId), "the week of the state the offers came from");
        Assert.That(ticket.IsWellFormed, Is.True);
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.Success }));
    }

    [Test]
    public void AfterASuccessfulGemTrade_TheShopShowsTheServersGoldInventoryAndRemainingStock()
    {
        _source.Book = DefaultBook(fireRemaining: 4); // what the backend will report after the purchase
        _session.AddPurchase(new LootId(Swiftness), 2);

        _session.ConfirmTrade();

        Assert.That(_source.Calls, Is.EqualTo(2), "fetched again after a trade with gem lines");
        Assert.That(View.ConfirmedCurrency, Is.EqualTo(4900), "the profile's, which the server response set");
        Assert.That(Row(Swiftness).Available, Is.EqualTo(4));
        Assert.That(View.InventoryRows.Count(r => r.LootId.Value == Swiftness), Is.EqualTo(2), "one entry per gem the server placed");
        Assert.That(View.HasDraft, Is.False);
    }

    [Test]
    public void AMixedCart_SendsOnlyTheNonGemLinesToTheAuthority_AndMergesTheGemLinesAfterApproval()
    {
        _session.AddPurchase(new LootId(Wand), 1);
        _session.AddPurchase(new LootId(Swiftness), 3);

        Assert.That(_session.ConfirmTrade(), Is.True);

        StubSubmission sent = _endpoint.Submissions.Single();
        Assert.That(sent.Purchases.Select(l => (l.LootId.Value, l.Amount)), Is.EqualTo(new[] { (Wand, 1) }));
        Assert.That(_profile.ExecuteCalls, Is.EqualTo(0), "nothing reaches the backend before the authority answers");

        var authorityTicket = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(new LootId(Wand), 1, 140) }, Array.Empty<MerchantPricedTradeLine>());
        Assert.That(_endpoint.Respond(MerchantTradeResponse.Approved(sent.RequestId, authorityTicket)), Is.True);

        MerchantTradeTicket persisted = _profile.ExecutedTickets.Single();
        Assert.That(persisted.TransactionId, Is.EqualTo(authorityTicket.TransactionId));
        Assert.That(persisted.Purchases.Select(l => (l.LootId.Value, l.Amount, l.UnitPrice)),
            Is.EqualTo(new[] { (Wand, 1, 140), (Swiftness, 3, 50) }));
        Assert.That(persisted.GemWeekId, Is.EqualTo(WeekId));
        Assert.That(_endpoint.Outcomes, Is.EqualTo(new[] { true }), "reported persisted to the authority");
    }

    [Test]
    public void ARejectedAuthorityRequest_SendsNothingToTheBackend()
    {
        _session.AddPurchase(new LootId(Wand), 1);
        _session.AddPurchase(new LootId(Swiftness), 1);
        _session.ConfirmTrade();

        _endpoint.Respond(MerchantTradeResponse.Rejected(_endpoint.Submissions.Single().RequestId));

        Assert.That(_profile.ExecuteCalls, Is.EqualTo(0));
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.RejectedByMerchant }));
    }

    [Test]
    public void AGemSaleAtTheArcanist_StillGoesThroughTheAuthority_AlongsideAGemPurchase()
    {
        _profile.Seed(new LootEntry(new LootId(SwiftnessShard), 1));
        Open();
        _session.AddSale(new LootId(SwiftnessShard), 1);
        _session.AddPurchase(new LootId(Swiftness), 1);

        Assert.That(_session.ConfirmTrade(), Is.True);

        StubSubmission sent = _endpoint.Submissions.Single();
        Assert.That(sent.Sales.Select(l => (l.LootId.Value, l.Amount)), Is.EqualTo(new[] { (SwiftnessShard, 1) }));
        Assert.That(sent.Purchases, Is.Empty, "the gem purchase is not a Fusion line");
    }

    [Test]
    public void TheRuneFragmentAtTheGeneral_TakesTheFusionRoute_NotTheGemPath()
    {
        var source = new FakeSource(DefaultBook());
        _endpoint.MerchantType = TownMerchantType.General;
        Open(source);

        Assert.That(source.Calls, Is.EqualTo(0), "the General never loads gem offers");
        Assert.That(Row(Rune).UnitPrice, Is.EqualTo(40));
        Assert.That(Row(Rune).IsUnlimited, Is.True);
        Assert.That(DefaultBook().Contains(new LootId(Rune)), Is.False);

        _session.AddPurchase(new LootId(Rune), 3);
        Assert.That(_session.ConfirmTrade(), Is.True);

        Assert.That(_endpoint.Submissions.Single().Purchases.Select(l => (l.LootId.Value, l.Amount)), Is.EqualTo(new[] { (Rune, 3) }));
        Assert.That(_profile.ExecuteCalls, Is.EqualTo(0), "nothing is persisted before the authority approves the ticket");
    }

    // ---- result codes -----------------------------------------------------------------------------------------------------------

    [TestCase(StashOperationResult.RotationExpired, MerchantTransactionResult.RotationExpired)]
    [TestCase(StashOperationResult.StockExhausted, MerchantTransactionResult.StockExhausted)]
    [TestCase(StashOperationResult.InventoryFull, MerchantTransactionResult.InventoryFull)]
    [TestCase(StashOperationResult.InventoryMigrationRequired, MerchantTransactionResult.MigrationRequired)]
    [TestCase(StashOperationResult.ItemNotOffered, MerchantTransactionResult.ItemNotOffered)]
    [TestCase(StashOperationResult.InvalidInventory, MerchantTransactionResult.RejectedByProfile)]
    [TestCase(StashOperationResult.PersistenceFailed, MerchantTransactionResult.PersistenceFailed)]
    public void EachBackendRejection_ReachesItsOwnResult_AndTheShopReloadsTheOffers(StashOperationResult stash, MerchantTransactionResult expected)
    {
        _profile.NextResult = stash;
        _session.AddPurchase(new LootId(Swiftness), 1);

        _session.ConfirmTrade();

        Assert.That(_results, Is.EqualTo(new[] { expected }));
        Assert.That(_session.IsSubmissionInFlight, Is.False, "the draft stays editable");
        Assert.That(View.HasDraft, Is.True);
        Assert.That(_source.Calls, Is.EqualTo(2), "a rejected gem trade also reloads the stock the server now reports");
    }

    [Test]
    public void EachRejectionCode_HasItsOwnSpanishMessage_AndTheExistingOnesAreUnchanged()
    {
        MerchantTransactionResult[] gemResults =
        {
            MerchantTransactionResult.StockExhausted, MerchantTransactionResult.InventoryFull, MerchantTransactionResult.MigrationRequired,
            MerchantTransactionResult.RotationExpired, MerchantTransactionResult.ItemNotOffered
        };
        string[] messages = gemResults.Select(MerchantTradeFeedback.DescribeResult).ToArray();

        Assert.That(messages, Has.All.Not.Empty);
        Assert.That(messages.Distinct().Count(), Is.EqualTo(messages.Length));
        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.RotationExpired),
            Is.EqualTo("La rotación semanal ha cambiado. Por favor reconfirma tu carrito."));
        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.RejectedByProfile),
            Is.EqualTo("La transacción no se pudo aplicar. Comprueba que tienes Oro, objetos y espacio suficientes y confirma de nuevo."));
        Assert.That(MerchantTradeFeedback.DescribeResult(MerchantTransactionResult.PersistenceFailed),
            Is.EqualTo("No se pudo guardar la transacción"));
    }

    [Test]
    public void AGemRowTradeWithNoFusionStock_DoesNotDisturbTheExistingNonGemFlow()
    {
        _session.AddPurchase(new LootId(Wand), 1);
        _session.ConfirmTrade();

        StubSubmission sent = _endpoint.Submissions.Single();
        Assert.That(sent.Purchases.Select(l => l.LootId.Value), Is.EqualTo(new[] { Wand }));
        var ticket = new MerchantTradeTicket(new ShopTransactionId(1000, Guid.NewGuid()),
            new[] { new MerchantPricedTradeLine(new LootId(Wand), 1, 140) }, Array.Empty<MerchantPricedTradeLine>());
        _endpoint.Respond(MerchantTradeResponse.Approved(sent.RequestId, ticket));

        Assert.That(_profile.ExecutedTickets.Single().GemWeekId, Is.Null.Or.Empty, "no week id for a trade without gem lines");
        Assert.That(_source.Calls, Is.EqualTo(1), "no reload without gem lines");
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.Success }));
    }

    // ---- fakes ------------------------------------------------------------------------------------------------------------------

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

    private readonly struct StubSubmission
    {
        public readonly Guid RequestId;
        public readonly MerchantTradeLine[] Purchases;
        public readonly MerchantTradeLine[] Sales;

        public StubSubmission(Guid requestId, MerchantTradeLine[] purchases, MerchantTradeLine[] sales)
        {
            RequestId = requestId;
            Purchases = purchases;
            Sales = sales;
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
        public List<bool> Outcomes { get; } = new();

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
            Submissions.Add(new StubSubmission(requestId, purchases.ToArray(), sales.ToArray()));
            return true;
        }

        public bool Respond(MerchantTradeResponse response) => _client.HandleTradeResponse(response);
        public void ReportTradeOutcome(Guid requestId, ShopTransactionId transactionId, bool persisted) => Outcomes.Add(persisted);
        public void RequestPendingTrades(ProfileId profileId) { }
        public void SetTradeClient(IMerchantTradeClient client) => _client = client;
        public void ClearTradeClient(IMerchantTradeClient client) { if (ReferenceEquals(_client, client)) _client = null; }
    }

    /// <summary>
    /// Confirmed-profile stand-in. A persisted ticket applies like the backend response would: Gold by the ticket and one entry per
    /// purchased gem unit (the server places each gem as its own instance); the session never creates them.
    /// </summary>
    private sealed class FakeProfile : IInventoryReadSource, IShopTransactionService
    {
        private readonly List<LootEntry> _inventory = new();

        public FakeProfile(long currency) => Currency = currency;

        public long Currency { get; private set; }
        public StashOperationResult NextResult { get; set; } = StashOperationResult.Success;
        public int ExecuteCalls { get; private set; }
        public List<MerchantTradeTicket> ExecutedTickets { get; } = new();
        public int SlotCapacity { get; set; } = 40;
        public int Revision { get; private set; }

        public event Action Changed;

        public void Seed(params LootEntry[] entries) => _inventory.AddRange(entries);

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
                bool gem = GemCatalogRules.TryGetEntry(purchase.LootId.Value, out _);
                if (gem)
                    for (int i = 0; i < purchase.Amount; i++) _inventory.Add(new LootEntry(purchase.LootId, 1));
                else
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
