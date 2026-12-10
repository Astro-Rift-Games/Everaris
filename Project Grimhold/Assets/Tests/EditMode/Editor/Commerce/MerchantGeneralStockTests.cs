using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json;
using NUnit.Framework;

/// <summary>
/// TASK-365 S5 (user decision "Hacerlo ahora"): the General merchant's finite offers (the Rune Fragment and the weekly utilities) are
/// limited by the backend's remaining stock of the player, not by the Fusion counter every player of the Town shares. The backend
/// state is parsed with the reader the client uses (the string "unlimited" included), the rows and the preview follow it, a failed
/// load blocks only the finite offers and keeps the unlimited consumables purchasable, and the book is loaded again after every trade
/// and when the weekly reset passes.
/// </summary>
public sealed class MerchantGeneralStockTests
{
    private const string WeekId = "2026-11-16";
    private const long NextRotationMs = 1795392000000; // 2026-11-23T00:00:00Z
    private const string Rune = "RES_RUNE_FRAGMENT";
    private const string Compass = "UTL_RUNE_COMPASS";
    private const string Potion = "CON_HEALTH_POTION";
    private static readonly ProfileId Profile = new("profile-a");
    private static readonly DateTime Monday = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    private StubEndpoint _endpoint;
    private FakeProfile _profile;
    private FakeSource _source;
    private TownMerchantTradeSession _session;
    private List<MerchantTransactionResult> _results;
    private DateTime _now;
    private int _requests;

    private const string GeneralStateJson = @"{
        ""merchant"":""general"",""weekId"":""2026-11-16"",""nextRotationTimestamp"":1795392000000,""currency"":5000,""revision"":4,
        ""offers"":{
            ""permanent"":[
                {""lootId"":""CON_HEALTH_POTION"",""merchant"":""general"",""objectValue"":20,""buyPrice"":40,""sellPrice"":20,""stock"":""unlimited"",""remainingStock"":""unlimited""},
                {""lootId"":""RES_RUNE_FRAGMENT"",""merchant"":""general"",""objectValue"":12,""buyPrice"":40,""sellPrice"":12,""stock"":10,""remainingStock"":6}],
            ""rotating"":[
                {""lootId"":""UTL_RUNE_COMPASS"",""merchant"":""general"",""objectValue"":140,""buyPrice"":280,""sellPrice"":140,""stock"":1,""remainingStock"":0}],
            ""demand"":[]}}";

    private static MerchantStockOfferBook Book(int runeRemaining, int compassRemaining = 1, string week = WeekId, long next = NextRotationMs) =>
        new(week, next, new[]
        {
            new MerchantStockOffer(new LootId(Potion), MerchantStockItem.UnlimitedQuantity, MerchantStockItem.UnlimitedQuantity),
            new MerchantStockOffer(new LootId(Rune), 10, runeRemaining),
            new MerchantStockOffer(new LootId(Compass), 1, compassRemaining)
        });

    [SetUp]
    public void SetUp()
    {
        LootDefinition rune = MerchantTestContent.CreateDefinition(Rune, 40, 12);
        LootDefinition compass = MerchantTestContent.CreateDefinition(Compass, 280, 140);
        LootDefinition potion = MerchantTestContent.CreateDefinition(Potion, 40, 20);
        // As the configuration seeds the General merchant: every offering unlimited in the shared stock, the finite ones flagged.
        _endpoint = new StubEndpoint(MerchantTestContent.CreateCatalog(rune, compass, potion), new List<MerchantStockItem>
        {
            new() { Item = potion, InitialQuantity = MerchantStockItem.UnlimitedQuantity },
            new() { Item = rune, InitialQuantity = MerchantStockItem.UnlimitedQuantity, BackendWeeklyStock = true },
            new() { Item = compass, InitialQuantity = MerchantStockItem.UnlimitedQuantity, BackendWeeklyStock = true }
        });
        _profile = new FakeProfile(currency: 5000);
        _source = new FakeSource(Book(runeRemaining: 6));
        _results = new List<MerchantTransactionResult>();
        _now = Monday;
        _requests = 0;
        Open();
    }

    private void Open(IMerchantStockOfferSource source = null, bool useSource = true)
    {
        _session?.Dispose();
        _session = new TownMerchantTradeSession(Profile, _endpoint, _profile, _profile, () => _profile.Currency, _ => { }, () => 0, 35,
            () => new Guid(++_requests, 0, 0, new byte[8]), utcNow: () => _now, stockOffers: useSource ? source ?? _source : null);
        _session.TradeCompleted += _results.Add;
    }

    [TearDown]
    public void TearDown() => _session.Dispose();

    private MerchantShopViewModel View => _session.Current;
    private MerchantShopRowViewModel Row(string id) => View.MerchantRows.Single(r => r.LootId.Value == id);

    // ---- the backend state ------------------------------------------------------------------------------------------------------

    [Test]
    public void TheGeneralState_ParsesTheUnlimitedString_AndTheFiniteStockOfThePlayer()
    {
        ShopStateData state = JsonConvert.DeserializeObject<ShopStateData>(GeneralStateJson);
        MerchantStockOfferBook book = MerchantStockOfferBook.FromState(state);

        Assert.That(book.WeekId, Is.EqualTo(WeekId));
        Assert.That(book.NextRotationTimestamp, Is.EqualTo(NextRotationMs));
        Assert.That(book.TryGet(new LootId(Potion), out MerchantStockOffer potion), Is.True);
        Assert.That(potion.IsUnlimited, Is.True);
        Assert.That(book.TryGet(new LootId(Rune), out MerchantStockOffer rune), Is.True);
        Assert.That((rune.Stock, rune.RemainingStock, rune.IsUnlimited), Is.EqualTo((10, 6, false)));
        Assert.That(book.TryGet(new LootId(Compass), out MerchantStockOffer compass), Is.True, "the weekly utilities are read too");
        Assert.That((compass.Stock, compass.RemainingStock), Is.EqualTo((1, 0)));
    }

    [Test]
    public void TheArcanistState_StillParsesItsNumericStock_AndHasNoGeneralOffers()
    {
        const string arcanist = @"{""merchant"":""arcanist"",""weekId"":""2026-11-16"",""offers"":{""permanentGems"":[
            {""lootId"":""GEM_FOCUS_FRAGMENT"",""merchant"":""arcanist"",""buyPrice"":50,""sellPrice"":15,""stock"":6,""remainingStock"":4}]}}";
        ShopStateData state = JsonConvert.DeserializeObject<ShopStateData>(arcanist);

        MerchantGemOfferBook gems = MerchantGemOfferBook.FromState(state);
        Assert.That(gems.Offers.Single().RemainingStock, Is.EqualTo(4));
        Assert.That(MerchantStockOfferBook.FromState(state).TryGet(new LootId("GEM_FOCUS_FRAGMENT"), out _), Is.False);
    }

    // ---- rows and preview --------------------------------------------------------------------------------------------------------

    [Test]
    public void TheFiniteOffers_ShowThePlayersRemainingStock_NotTheSharedCounter()
    {
        Assert.That(Row(Rune).Available, Is.EqualTo(6));
        Assert.That(Row(Rune).CanAdd, Is.True);
        Assert.That(Row(Compass).Available, Is.EqualTo(1));
        Assert.That(Row(Compass).IsWeekly, Is.True, "a weekly offer is marked as such, so its stock line explains the reset");
        Assert.That(Row(Rune).IsWeekly, Is.True);
        Assert.That(_source.Calls, Is.EqualTo(1), "fetched when the shop opens");
    }

    [Test]
    public void AnUnlimitedConsumable_StaysUnlimited_AndIsNotWeekly()
    {
        Assert.That(Row(Potion).Available, Is.EqualTo(MerchantStockItem.UnlimitedQuantity));
        Assert.That(Row(Potion).IsUnlimited, Is.True);
        Assert.That(Row(Potion).IsWeekly, Is.False);
    }

    [Test]
    public void AnExhaustedFiniteOffer_IsShownAsExhausted_AndCannotBeAdded()
    {
        _source.Book = Book(runeRemaining: 0);
        Open();

        Assert.That(Row(Rune).Available, Is.EqualTo(0));
        Assert.That(Row(Rune).IsExhausted, Is.True);
        Assert.That(Row(Rune).CanAdd, Is.False);
    }

    [TestCase(6, true)]
    [TestCase(7, false)]
    public void ThePreviewBlocksMoreUnitsThanThePlayerCanStillBuy(int amount, bool confirmable)
    {
        _session.AddPurchase(new LootId(Rune), amount);

        Assert.That(View.CanConfirm, Is.EqualTo(confirmable));
        Assert.That(View.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.InsufficientStock && b.LootId.Value == Rune), Is.EqualTo(!confirmable));
    }

    [Test]
    public void TwoPlayersOfTheSameTown_AreLimitedByTheirOwnStock_NotByEachOther()
    {
        // The shared counter is unlimited: what one player buys never takes units away from another.
        var other = new FakeSource(Book(runeRemaining: 10));
        _source.Book = Book(runeRemaining: 0);
        Open();
        Assert.That(Row(Rune).CanAdd, Is.False, "this player spent his 10");

        Open(other);
        Assert.That(Row(Rune).Available, Is.EqualTo(10), "another player of the same merchant still has his 10");
        Assert.That(_session.AddPurchase(new LootId(Rune), 10), Is.True);
        Assert.That(View.CanConfirm, Is.True);
    }

    // ---- a failed load -----------------------------------------------------------------------------------------------------------

    [Test]
    public void AFailedLoad_BlocksOnlyTheFiniteOffers_AndKeepsTheUnlimitedConsumablesPurchasable()
    {
        _source.Book = null;
        Open();

        Assert.That(Row(Rune).Available, Is.EqualTo(0));
        Assert.That(Row(Rune).CanAdd, Is.False);
        Assert.That(Row(Compass).CanAdd, Is.False);
        Assert.That(Row(Potion).CanAdd, Is.True);
        Assert.That(Row(Potion).Available, Is.EqualTo(MerchantStockItem.UnlimitedQuantity));
        Assert.That(View.Notice, Is.Not.Empty, "the player is told why those offers are unavailable");

        _session.AddPurchase(new LootId(Potion), 3);
        Assert.That(View.CanConfirm, Is.True);
        _session.AddPurchase(new LootId(Rune), 1);
        Assert.That(View.CanConfirm, Is.False, "a finite offer is never sold on the shared value when the backend stock is unknown");
    }

    [Test]
    public void AFailedLoad_IsRetriedTheNextTimeTheShopOpens_AndAfterEveryTrade()
    {
        _source.Book = null;
        Open();
        Assert.That(Row(Rune).CanAdd, Is.False);

        _source.Book = Book(runeRemaining: 6);
        Open();
        Assert.That(Row(Rune).CanAdd, Is.True, "reopening the merchant loads the stock again");
        Assert.That(View.Notice, Is.Empty);

        _source.Book = null;
        Open();
        _source.Book = Book(runeRemaining: 6);
        _session.AddPurchase(new LootId(Potion), 1);
        ApproveSent();
        Assert.That(Row(Rune).CanAdd, Is.True, "a trade of the unlimited consumable reloads the blocked offers");
    }

    [Test]
    public void AFlaggedOfferTheLoadedStockDoesNotList_IsNotOfferedThisWeek()
    {
        // The backend rotates two of the three utilities a week: the one it does not list is not on sale, not "exhausted".
        _source.Book = new MerchantStockOfferBook(WeekId, NextRotationMs, new[]
        {
            new MerchantStockOffer(new LootId(Potion), MerchantStockItem.UnlimitedQuantity, MerchantStockItem.UnlimitedQuantity),
            new MerchantStockOffer(new LootId(Rune), 10, 6)
        });
        Open();

        Assert.That(View.MerchantRows.Any(r => r.LootId.Value == Compass), Is.False);
        Assert.That(View.MerchantRows.Select(r => r.LootId.Value), Is.EqualTo(new[] { Potion, Rune }));
        _session.AddPurchase(new LootId(Compass), 1);
        Assert.That(View.CanConfirm, Is.False, "an offer that is not on sale cannot be bought from a stale cart either");
    }

    [Test]
    public void WithoutABackend_TheMerchantKeepsItsOwnStock()
    {
        Open(useSource: false);

        Assert.That(Row(Rune).Available, Is.EqualTo(MerchantStockItem.UnlimitedQuantity));
        Assert.That(View.Notice, Is.Empty);
    }

    [Test]
    public void OnlyTheGeneralMerchantLoadsTheStock()
    {
        foreach (TownMerchantType other in new[] { TownMerchantType.Blacksmith, TownMerchantType.Arcanist })
        {
            var source = new FakeSource(Book(runeRemaining: 6));
            _endpoint.MerchantType = other;
            Open(source);

            Assert.That(source.Calls, Is.EqualTo(0), other.ToString());
        }
    }

    // ---- trades ------------------------------------------------------------------------------------------------------------------

    [Test]
    public void ATradeWithAFiniteOffer_CarriesTheWeekOfTheLoadedStock_AndTheUnlimitedOneDoesNot()
    {
        _session.AddPurchase(new LootId(Potion), 2);
        ApproveSent();
        Assert.That(_profile.ExecutedTickets.Single().GemWeekId, Is.Null.Or.Empty, "no week for an unlimited consumable");

        _session.AddPurchase(new LootId(Rune), 2);
        ApproveSent();
        Assert.That(_profile.ExecutedTickets.Last().GemWeekId, Is.EqualTo(WeekId), "a stale view is answered with ROTATION_EXPIRED");
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.Success, MerchantTransactionResult.Success }));
    }

    [Test]
    public void AfterATrade_TheStockIsLoadedAgain_AndTheRowsShowWhatIsLeft()
    {
        _session.AddPurchase(new LootId(Rune), 4);
        _source.Book = Book(runeRemaining: 2);
        ApproveSent();

        Assert.That(_source.Calls, Is.EqualTo(2));
        Assert.That(Row(Rune).Available, Is.EqualTo(2));
    }

    [TestCase(StashOperationResult.StockExhausted, MerchantTransactionResult.StockExhausted)]
    [TestCase(StashOperationResult.RotationExpired, MerchantTransactionResult.RotationExpired)]
    public void ABackendRejection_ReachesItsResult_AndTheShopLoadsTheStockAgain(StashOperationResult stash, MerchantTransactionResult expected)
    {
        _profile.NextResult = stash;
        _session.AddPurchase(new LootId(Rune), 3);
        _source.Book = Book(runeRemaining: 0);
        ApproveSent();

        Assert.That(_results, Is.EqualTo(new[] { expected }));
        Assert.That(_source.Calls, Is.EqualTo(2));
        Assert.That(Row(Rune).IsExhausted, Is.True, "the server's answer is what the shop shows now");
    }

    // ---- the weekly reset --------------------------------------------------------------------------------------------------------

    [Test]
    public void WhenTheWeeklyResetPasses_TheStockIsLoadedOnce_AndTheNewWeeksStockIsShown()
    {
        _source.Book = Book(runeRemaining: 0);
        Open();
        Assert.That(Row(Rune).CanAdd, Is.False);
        int opened = _source.Calls;

        _now = new DateTime(2026, 11, 22, 23, 59, 59, DateTimeKind.Utc);
        _session.Tick();
        Assert.That(_source.Calls, Is.EqualTo(opened), "nothing before the reset");

        _source.Book = Book(runeRemaining: 10, week: "2026-11-23", next: NextRotationMs + 7L * 24 * 3600 * 1000);
        _now = new DateTime(2026, 11, 23, 0, 0, 0, DateTimeKind.Utc);
        _session.Tick();
        _session.Tick();

        Assert.That(_source.Calls, Is.EqualTo(opened + 1), "one reload at the reset, not one per tick");
        Assert.That(Row(Rune).Available, Is.EqualTo(10), "back to 10, not added to the previous week");
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------------------

    private void ApproveSent()
    {
        Assert.That(_session.ConfirmTrade(), Is.True);
        StubSubmission sent = _endpoint.Submissions.Last();
        var ticket = new MerchantTradeTicket(new ShopTransactionId(1000 + _endpoint.Submissions.Count, Guid.NewGuid()),
            sent.Purchases.Select(l => new MerchantPricedTradeLine(l.LootId, l.Amount, _endpoint.Catalog.TryGet(l.LootId.Value, out LootDefinition d) ? d.BuyValuePerUnit : 1)),
            Array.Empty<MerchantPricedTradeLine>());
        _endpoint.Respond(MerchantTradeResponse.Approved(sent.RequestId, ticket));
    }

    private sealed class FakeSource : IMerchantStockOfferSource
    {
        public FakeSource(MerchantStockOfferBook book) => Book = book;
        public MerchantStockOfferBook Book { get; set; }
        public int Calls { get; private set; }

        public Task<MerchantStockOfferLoad> LoadAsync()
        {
            Calls++;
            return Task.FromResult(Book != null
                ? new MerchantStockOfferLoad(true, Book)
                : new MerchantStockOfferLoad(false, MerchantStockOfferBook.Empty));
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

        public TownMerchantType MerchantType { get; set; } = TownMerchantType.General;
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

    private sealed class FakeProfile : IInventoryReadSource, IShopTransactionService
    {
        private readonly List<LootEntry> _inventory = new();

        public FakeProfile(long currency) => Currency = currency;

        public long Currency { get; private set; }
        public StashOperationResult NextResult { get; set; } = StashOperationResult.Success;
        public List<MerchantTradeTicket> ExecutedTickets { get; } = new();
        public int SlotCapacity { get; set; } = 40;
        public int Revision { get; private set; }

        public event Action Changed;

        public bool TryGetLootContent(out IReadOnlyList<LootEntry> content)
        {
            content = _inventory.ToArray();
            return true;
        }

        public Task<StashOperationResult> ExecuteTradeAsync(ProfileId profileId, MerchantTradeTicket ticket)
        {
            ExecutedTickets.Add(ticket);
            if (NextResult != StashOperationResult.Success) return Task.FromResult(NextResult);
            foreach (MerchantPricedTradeLine purchase in ticket.Purchases)
            {
                Currency -= purchase.Total;
                _inventory.Add(new LootEntry(purchase.LootId, purchase.Amount));
            }

            Changed?.Invoke();
            return Task.FromResult(StashOperationResult.Success);
        }

        public bool IsTradeApplied(ProfileId profileId, ShopTransactionId transactionId) => ExecutedTickets.Any(t => t.TransactionId.Equals(transactionId));
    }
}
