using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Collections;
using UnityEngine.TestTools;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

public class TownMerchantTradeSessionTests
{
    private const double Timeout = 35d;
    private static readonly ProfileId Profile = new ProfileId("profile-a");
    private static readonly LootId Potion = new LootId("CON_HEALTH_POTION");
    private static readonly LootId Bone = new LootId("RES_WITHERED_BONE");
    private static readonly LootId Hat = new LootId("placeholder_helmet");

    private FakeAuthorityEndpoint _endpoint;
    private FakeProfile _profile;
    private TownMerchantTradeSession _session;
    private List<MerchantShopViewModel> _presented;
    private List<MerchantTransactionResult> _results;
    private double _now;
    private int _requestIdCount;

    [SetUp]
    public void Setup()
    {
        LootDefinition potion = MerchantTestContent.CreateDefinition(Potion.Value, buyValue: 30, sellValue: 20);
        LootDefinition bone = MerchantTestContent.CreateDefinition(Bone.Value, buyValue: 5, sellValue: 4);
        LootDefinition hat = MerchantTestContent.CreateDefinition(Hat.Value, buyValue: 10, sellValue: 5);
        LootDefinitionCatalog catalog = MerchantTestContent.CreateCatalog(potion, bone, hat);
        var stock = new List<MerchantStockItem>
        {
            MerchantTestContent.Offer(potion, 3),
            MerchantTestContent.Offer(bone, MerchantStockItem.UnlimitedQuantity)
        };

        _endpoint = new FakeAuthorityEndpoint(catalog, stock);
        _profile = new FakeProfile(currency: 100, new LootEntry(Hat, 2), new LootEntry(Bone, 1));
        _presented = new List<MerchantShopViewModel>();
        _results = new List<MerchantTransactionResult>();
        _now = 0;
        _requestIdCount = 0;
        OpenSession();
    }

    private void OpenSession()
    {
        _session = new TownMerchantTradeSession(
            Profile,
            _endpoint,
            _profile,
            _profile,
            () => _profile.Currency,
            _presented.Add,
            () => _now,
            Timeout,
            () => new Guid(++_requestIdCount, 0, 0, new byte[8]));
        _session.TradeCompleted += _results.Add;
    }

    [TearDown]
    public void TearDown()
    {
        _session.Dispose();
    }

    private MerchantShopViewModel View => _session.Current;

    [UnityTest]
    public IEnumerator BackendPending_KeepsSubmissionLockedUntilRejectedOutcome()
    {
        _profile.Pending = new TaskCompletionSource<StashOperationResult>();
        _session.AddPurchase(Potion, 1);
        _session.ConfirmTrade();
        _endpoint.DeliverResponses();

        Assert.That(_endpoint.Outcomes, Is.Empty, "No persisted report before backend acknowledgement.");
        Assert.That(_results, Is.Empty);
        _now = Timeout + 1;
        _session.Tick();
        _endpoint.RaiseAuthorityChanged();
        Assert.That(_session.ConfirmTrade(), Is.False, "Acknowledgement must serialize confirmations even after timeout/authority change.");
        Assert.That(View.IsInFlight, Is.True);

        _profile.Pending.SetResult(StashOperationResult.InvalidInventory);
        yield return null;
        Assert.That(_endpoint.Outcomes.Single().Persisted, Is.False);
        Assert.That(_results.Single(), Is.EqualTo(MerchantTransactionResult.RejectedByProfile));
        Assert.That(MerchantTradeFeedback.DescribeResult(_results.Single()), Does.Not.Contain("completada"));
        Assert.That(View.IsInFlight, Is.False);
    }

    [UnityTest]
    public IEnumerator BackendException_ReportsNotPersistedAndFailureFeedback()
    {
        _profile.Pending = new TaskCompletionSource<StashOperationResult>();
        _session.AddPurchase(Potion, 1);
        _session.ConfirmTrade();
        var response = _endpoint.PendingResponses.Single();
        _endpoint.DeliverResponses();
        Assert.That(_session.HandleTradeResponse(response), Is.True, "Duplicate response stays handled.");
        Assert.That(_profile.ExecuteCalls, Is.EqualTo(1));
        _profile.Pending.SetException(new InvalidOperationException("Transport lost"));
        yield return null;
        Assert.That(_endpoint.Outcomes.Single().Persisted, Is.False);
        Assert.That(_results.Single(), Is.EqualTo(MerchantTransactionResult.PersistenceFailed));
        Assert.That(View.IsInFlight, Is.False);
    }

    [UnityTest]
    public IEnumerator DisposedDuringBackendCall_ReportsOutcomeWithoutPresenting()
    {
        _profile.Pending = new TaskCompletionSource<StashOperationResult>();
        _session.AddPurchase(Potion, 1);
        _session.ConfirmTrade();
        _endpoint.DeliverResponses();
        _session.Dispose();
        int presented = _presented.Count;
        _profile.Pending.SetResult(StashOperationResult.Success);
        yield return null;
        Assert.That(_endpoint.Outcomes.Single().Persisted, Is.True);
        Assert.That(_presented.Count, Is.EqualTo(presented));
        Assert.That(_results, Is.Empty);
    }

    [Test]
    public void BuybackComposition_IsAvailableWithoutChangingTheTradeEndpoint()
    {
        // Reflection keeps this RED executable before the new composition seam exists.
        var constructor = typeof(TownMerchantTradeSession).GetConstructors().Single();
        Assert.That(constructor.GetParameters().Any(p => p.ParameterType == typeof(BuybackLedger)),
            Is.True, "The merchant session must accept the application-owned buy-back ledger.");
        Assert.That(constructor.GetParameters().Any(p => p.ParameterType == typeof(IBuybackService)),
            Is.True, "Buy-back must have its own persistence boundary, not a Fusion trade ticket.");
    }

    private BuybackLedger OpenBuyback(FakeBuybackService service, int amount = 2, long price = 8)
    {
        _session.Dispose();
        var ledger = new BuybackLedger();
        ledger.Replace(new Grimhold.Backend.BuybackData { entries = new[] {
            new Grimhold.Backend.BuybackEntryData { entryId = "sale-1", lootId = Hat.Value, amount = amount, unitPrice = price }
        }});
        _session = new TownMerchantTradeSession(Profile, _endpoint, _profile, _profile,
            () => _profile.Currency, _presented.Add, () => _now, Timeout,
            buybackLedger: ledger, buybackService: service);
        _session.TradeCompleted += _results.Add;
        return ledger;
    }

    [Test]
    public void BuybackRows_FollowStockAndRefreshFromLedgerAndProfile()
    {
        var ledger = OpenBuyback(new FakeBuybackService());
        Assert.That(View.MerchantRows.Select(r => r.LootId), Is.EqualTo(new[] { Potion, Bone, Hat }));
        var row = View.MerchantRows.Last();
        Assert.That(row.IsBuyback, Is.True);
        Assert.That(row.Available, Is.EqualTo(2));
        Assert.That(row.UnitPrice, Is.EqualTo(8), "Use the frozen ledger price, not the catalog buy price.");
        _profile.CommitExternally(77);
        Assert.That(View.ConfirmedCurrency, Is.EqualTo(77));
        ledger.Replace(default);
        Assert.That(View.MerchantRows.Count, Is.EqualTo(2));
    }

    [Test]
    public void BuybackPreview_PricesQuantityAndBlocksGoldAndExpiredEntries()
    {
        var ledger = OpenBuyback(new FakeBuybackService());
        Assert.That(_session.SetBuyback("sale-1", 0), Is.False);
        Assert.That(_session.SetBuyback("sale-1", 3), Is.False);
        Assert.That(_session.SetBuyback("sale-1", 2), Is.True);
        Assert.That(View.PurchaseTotal, Is.EqualTo(16));
        Assert.That(View.ProjectedCurrency, Is.EqualTo(84));
        _profile.CommitExternally(15);
        Assert.That(View.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.InsufficientCurrency), Is.True);
        Assert.That(View.CanConfirm, Is.False);
        ledger.Replace(default);
        Assert.That(View.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.InsufficientStock), Is.True);
        Assert.That(_session.ConfirmTrade(), Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BuybackMixedWithTrade_AllowsUnifiedConfirmationAndBalancesTogether(bool purchase)
    {
        OpenBuyback(new FakeBuybackService());
        _session.SetBuyback("sale-1", 1);
        if (purchase) _session.AddPurchase(Potion, 1); else _session.AddSale(Hat, 1);
        Assert.That(View.Blocks.Any(b => b.Reason == MerchantTradeBlockReason.BuybackMustBeAlone), Is.False);
        Assert.That(View.CanConfirm, Is.True);
        Assert.That(_session.ConfirmTrade(), Is.True);
    }

    [UnityTest]
    public IEnumerator BuybackConfirm_AwaitsOwnServiceWithoutFusionAndClearsOnlyOnSuccess()
    {
        var service = new FakeBuybackService();
        OpenBuyback(service);
        _session.SetBuyback("sale-1", 2);
        Assert.That(_session.ConfirmTrade(), Is.True);
        Assert.That(service.Request.Amount, Is.EqualTo(2));
        Assert.That(service.Request.EntryId, Is.EqualTo("sale-1"));
        Assert.That(service.Request.UnitPrice, Is.EqualTo(8));
        Assert.That(service.Profile, Is.EqualTo(Profile));
        Assert.That(_endpoint.Submissions, Is.Empty);
        Assert.That(_profile.ExecuteCalls, Is.Zero);
        Assert.That(View.IsInFlight, Is.True);
        _now = Timeout + 1;
        _session.Tick();
        _endpoint.RaiseAuthorityChanged();
        Assert.That(View.IsInFlight, Is.True);
        Assert.That(_session.ConfirmTrade(), Is.False);
        Assert.That(_session.ClearTrade(), Is.False);
        service.Pending.SetResult(StashOperationResult.Success);
        yield return null;
        Assert.That(View.HasDraft, Is.False);
        Assert.That(View.IsInFlight, Is.False);
        Assert.That(_results.Single(), Is.EqualTo(MerchantTransactionResult.Success));
        Assert.That(MerchantTradeFeedback.DescribeResult(_results.Single()), Does.Contain("completada"));
        Assert.That(_endpoint.Outcomes, Is.Empty);
    }

    [UnityTest]
    public IEnumerator BuybackFailure_KeepsDraftAndRequestIdentityForRetry()
    {
        var service = new FakeBuybackService();
        OpenBuyback(service);
        _session.SetBuyback("sale-1", 1);
        _session.ConfirmTrade();
        var transaction = service.Request.TransactionId;
        service.Pending.SetResult(StashOperationResult.InvalidInventory);
        yield return null;
        Assert.That(View.HasDraft, Is.True);
        Assert.That(View.IsInFlight, Is.False);
        Assert.That(_results.Single(), Is.EqualTo(MerchantTransactionResult.RejectedByProfile));
        service.Pending = new TaskCompletionSource<StashOperationResult>();
        _session.ConfirmTrade();
        Assert.That(service.Request.TransactionId, Is.EqualTo(transaction));
        service.Pending.SetException(new InvalidOperationException("Lost acknowledgement"));
        yield return null;
        Assert.That(View.HasDraft, Is.True);
        Assert.That(_results.Last(), Is.EqualTo(MerchantTransactionResult.PersistenceFailed));
        Assert.That(_endpoint.Outcomes, Is.Empty);
    }

    private sealed class FakeBuybackService : IBuybackService
    {
        public TaskCompletionSource<StashOperationResult> Pending = new TaskCompletionSource<StashOperationResult>();
        public MerchantBuybackRequest Request;
        public ProfileId Profile;
        public Task<StashOperationResult> ExecuteBuybackAsync(ProfileId profileId, MerchantBuybackRequest request)
        {
            Profile = profileId;
            Request = request;
            return Pending.Task;
        }
    }

    // --- Buy-back lifetime (TASK-384: GD Doc 23 §8.3 "Cerrar UI no borra historial") ---

    private BuybackLedger SeedSharedLedger()
    {
        var ledger = new BuybackLedger();
        ledger.Replace(new Grimhold.Backend.BuybackData { entries = new[]
        {
            new Grimhold.Backend.BuybackEntryData { entryId = "sale-hat", lootId = Hat.Value, amount = 2, unitPrice = 8 },
            new Grimhold.Backend.BuybackEntryData { entryId = "sale-bone", lootId = Bone.Value, amount = 3, unitPrice = 2 }
        }});
        return ledger;
    }

    /// <summary>Opens a merchant UI of the given type over the application-owned ledger, closing the previous one.</summary>
    private void OpenMerchantOver(BuybackLedger ledger, TownMerchantType merchantType, FakeBuybackService service)
    {
        _session.Dispose();
        _endpoint.MerchantType = merchantType;
        _session = new TownMerchantTradeSession(Profile, _endpoint, _profile, _profile,
            () => _profile.Currency, _presented.Add, () => _now, Timeout,
            buybackLedger: ledger, buybackService: service);
        _session.TradeCompleted += _results.Add;
    }

    private static void AssertSeededEntries(BuybackLedger ledger)
    {
        Assert.That(ledger.Entries.Select(e => (e.EntryId, e.LootId, e.Amount, e.UnitPrice)),
            Is.EqualTo(new[] { ("sale-hat", Hat, 2, 8L), ("sale-bone", Bone, 3, 2L) }));
    }

    private void AssertBuybackRowsShown(TownMerchantType merchantType)
    {
        Assert.That(View.MerchantType, Is.EqualTo(merchantType));
        var rows = View.MerchantRows.Where(r => r.IsBuyback).ToList();
        Assert.That(rows.Select(r => (r.LootId, r.Available, r.UnitPrice)),
            Is.EqualTo(new[] { (Hat, 2, 8L), (Bone, 3, 2L) }),
            $"The {merchantType} UI must list the preserved history.");
    }

    [Test]
    public void BuybackLedgerLifetime_ClosingAndReopeningAMerchant_PreservesTheHistory()
    {
        var ledger = SeedSharedLedger();
        int changed = 0;
        ledger.Changed += () => changed++;
        var service = new FakeBuybackService();
        OpenMerchantOver(ledger, TownMerchantType.General, service);
        Assert.That(_session.SetBuyback("sale-hat", 1), Is.True, "A pending draft must not leak into the history either.");

        _session.Dispose();
        AssertSeededEntries(ledger);
        OpenMerchantOver(ledger, TownMerchantType.General, service);
        _session.Dispose();
        OpenMerchantOver(ledger, TownMerchantType.General, service);

        AssertSeededEntries(ledger);
        AssertBuybackRowsShown(TownMerchantType.General);
        Assert.That(View.HasDraft, Is.False, "Reopening starts a fresh draft; only the history persists.");
        Assert.That(changed, Is.Zero, "Closing or opening a merchant UI never replaces or clears the ledger.");
    }

    [Test]
    public void BuybackLedgerLifetime_SwitchingBetweenTheThreeTownMerchants_PreservesTheHistory()
    {
        var ledger = SeedSharedLedger();
        int changed = 0;
        ledger.Changed += () => changed++;
        var service = new FakeBuybackService();
        var route = new[]
        {
            TownMerchantType.General, TownMerchantType.Blacksmith, TownMerchantType.Arcanist,
            TownMerchantType.Blacksmith, TownMerchantType.General, TownMerchantType.Arcanist
        };
        Assert.That(route.Distinct().Count(), Is.EqualTo(Enum.GetValues(typeof(TownMerchantType)).Length),
            "The route must visit every Town merchant.");

        foreach (TownMerchantType merchant in route)
        {
            OpenMerchantOver(ledger, merchant, service);

            AssertSeededEntries(ledger);
            AssertBuybackRowsShown(merchant);
        }

        Assert.That(changed, Is.Zero, "Moving between merchants never replaces or clears the ledger.");
    }

    // --- Draft and preview ---

    [Test]
    public void Opening_PresentsConfirmedProfileAndStockWithoutDraft()
    {
        Assert.That(_presented, Is.Not.Empty);
        Assert.That(View.IsAvailable, Is.True);
        Assert.That(View.ConfirmedCurrency, Is.EqualTo(100));
        Assert.That(View.HasDraft, Is.False);
        Assert.That(View.CanConfirm, Is.False, "An empty draft cannot be confirmed.");
        Assert.That(View.MerchantRows.Select(r => r.LootId), Is.EqualTo(new[] { Potion, Bone }));
        Assert.That(View.MerchantRows[0].Available, Is.EqualTo(3));
        Assert.That(View.MerchantRows[1].IsUnlimited, Is.True);
        Assert.That(View.InventoryRows.Select(r => r.Available), Is.EqualTo(new[] { 2, 1 }));
    }

    [Test]
    public void Specialization_TitlesAndWeeklyCountdown_ArePresented()
    {
        Assert.That(View.MerchantType, Is.EqualTo(TownMerchantType.General));
        Assert.That(View.Title, Is.EqualTo("Mercader General"));
        Assert.That(View.RotationCountdown, Does.Contain("d"));
    }

    [Test]
    public void Specialization_Blacksmith_AcceptsOnlyPhysicalWeaponsAndArmors()
    {
        _session.Dispose();
        _endpoint.MerchantType = TownMerchantType.Blacksmith;
        OpenSession();
        Assert.That(View.Title, Is.EqualTo("Herrero"));

        int hatIndex = View.InventoryRows.ToList().FindIndex(r => r.LootId == Hat);
        Assert.That(hatIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(View.InventoryRows[hatIndex].CanAdd, Is.True);

        int boneIndex = View.InventoryRows.ToList().FindIndex(r => r.LootId == Bone);
        Assert.That(boneIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(View.InventoryRows[boneIndex].CanAdd, Is.False);
    }

    [Test]
    public void DemandItem_Applies20PercentBonusToSalePrice()
    {
        _session.Dispose();
        _session = new TownMerchantTradeSession(
            Profile,
            _endpoint,
            _profile,
            _profile,
            () => _profile.Currency,
            _presented.Add,
            () => _now,
            Timeout,
            () => new Guid(++_requestIdCount, 0, 0, new byte[8]),
            isDemandItem: id => id == Hat);

        int hatIndex = View.InventoryRows.ToList().FindIndex(r => r.LootId == Hat);
        Assert.That(hatIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(View.InventoryRows[hatIndex].IsDemand, Is.True);
        Assert.That(View.InventoryRows[hatIndex].UnitPrice, Is.EqualTo(6));

        _session.AddSale(Hat, 2);
        Assert.That(View.SaleTotal, Is.EqualTo(12));
    }

    [Test]
    public void WeeklyRotationCountdown_CalculatesUntilNextMondayUtc()
    {
        var wednesday = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);
        DateTime nextMonday = TownMerchantTradeSession.GetNextWeeklyRotationUtc(wednesday);
        Assert.That(nextMonday, Is.EqualTo(new DateTime(2026, 11, 23, 0, 0, 0, DateTimeKind.Utc)));
        Assert.That(nextMonday.DayOfWeek, Is.EqualTo(DayOfWeek.Monday));
    }

    [Test]
    public void Edits_RecomputePreviewFromConfirmedStateAndAuthorityPrices()
    {
        _session.AddPurchase(Potion, 2);
        _session.AddSale(Hat, 2);

        Assert.That(View.PurchaseTotal, Is.EqualTo(60));
        Assert.That(View.SaleTotal, Is.EqualTo(10));
        Assert.That(View.Balance, Is.EqualTo(-50));
        Assert.That(View.ProjectedCurrency, Is.EqualTo(50));
        Assert.That(View.ConfirmedCurrency, Is.EqualTo(100), "Editing never changes confirmed Gold.");
        Assert.That(View.CanConfirm, Is.True);
        Assert.That(View.MerchantRows[0].DraftAmount, Is.EqualTo(2));
        Assert.That(View.MerchantRows[0].DraftTotal, Is.EqualTo(60));
        Assert.That(View.InventoryRows[0].DraftAmount, Is.EqualTo(2));
        Assert.That(View.InventoryRows[0].CanAdd, Is.False, "Every owned unit is already in the draft.");
        Assert.That(_profile.Currency, Is.EqualTo(100));
        Assert.That(_endpoint.Submissions, Is.Empty);
    }

    [Test]
    public void ViewModel_ProjectsCapacityAndCurrencyShortfall()
    {
        _session.AddPurchase(Potion, 3);
        _session.AddPurchase(Bone, 1);
        _session.AddSale(Hat, 2);

        Assert.That(View.OccupiedSlots, Is.EqualTo(2));
        Assert.That(View.ProjectedOccupiedSlots, Is.EqualTo(2), "The sold Hat slot is reused by the Potion.");
        Assert.That(View.SlotCapacity, Is.EqualTo(_profile.SlotCapacity));
        Assert.That(View.ProjectedCurrency, Is.EqualTo(100 - 95 + 10));
        Assert.That(View.CurrencyShortfall, Is.Zero);

        _session.RemoveSale(Hat);

        Assert.That(View.ProjectedCurrency, Is.EqualTo(5));
        _session.SetPurchaseAmount(Bone, 3);
        Assert.That(View.CurrencyShortfall, Is.EqualTo(5));
        Assert.That(View.Blocks.Select(b => b.Reason), Does.Contain(MerchantTradeBlockReason.InsufficientCurrency));
    }

    [Test]
    public void ClearTrade_DiscardsEveryLine()
    {
        _session.AddPurchase(Potion, 1);
        _session.AddSale(Hat, 1);

        Assert.That(_session.ClearTrade(), Is.True);

        Assert.That(View.HasDraft, Is.False);
        Assert.That(View.ProjectedCurrency, Is.EqualTo(100));
    }

    [Test]
    public void Confirm_IsOnlySentWhenThePreviewAllowsIt()
    {
        Assert.That(_session.ConfirmTrade(), Is.False, "Empty draft.");

        _session.AddPurchase(Potion, 3);
        _session.AddPurchase(Bone, 3);
        Assert.That(View.Blocks.Any(block => block.Reason == MerchantTradeBlockReason.InsufficientCurrency), Is.True);
        Assert.That(_session.ConfirmTrade(), Is.False, "Insufficient Gold.");

        _session.SetPurchaseAmount(Potion, 4);
        Assert.That(_session.ConfirmTrade(), Is.False, "Insufficient stock.");

        Assert.That(_endpoint.Submissions, Is.Empty);
    }

    // --- Confirmation ---

    [Test]
    public void OneConfirmation_SendsOneSingleLineRequestWithProfileAndRequestId()
    {
        _session.AddPurchase(Potion, 1);

        Assert.That(_session.ConfirmTrade(), Is.True);

        Assert.That(_endpoint.Submissions.Count, Is.EqualTo(1));
        Submission submission = _endpoint.Submissions[0];
        Assert.That(submission.ProfileId, Is.EqualTo(Profile));
        Assert.That(submission.RequestId, Is.EqualTo(RequestId(1)));
        Assert.That(submission.Purchases.Select(l => (l.LootId, l.Amount)), Is.EqualTo(new[] { (Potion, 1) }));
        Assert.That(submission.Sales, Is.Empty);
    }

    [Test]
    public void WhileInFlight_TheDraftIsLockedAndCannotBeConfirmedAgain()
    {
        _session.AddPurchase(Potion, 1);
        _session.ConfirmTrade();

        Assert.That(View.IsInFlight, Is.True);
        Assert.That(View.CanConfirm, Is.False);
        Assert.That(View.CanEdit, Is.False);
        Assert.That(_session.AddPurchase(Bone, 1), Is.False);
        Assert.That(_session.ClearTrade(), Is.False);
        Assert.That(_session.ConfirmTrade(), Is.False);
        Assert.That(_endpoint.Submissions.Count, Is.EqualTo(1));
    }

    [Test]
    public void ApprovedTicket_IsPersistedWithAuthorityPricesAndClearsTheDraft()
    {
        _session.AddPurchase(Potion, 2);
        _session.ConfirmTrade();

        _endpoint.DeliverResponses();

        MerchantTradeTicket ticket = _profile.ExecutedTickets.Single();
        Assert.That(ticket.Purchases.Single().UnitPrice, Is.EqualTo(30));
        Assert.That(ticket.Sales, Is.Empty);
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.Success }));
        Assert.That(View.HasDraft, Is.False, "Success clears the draft.");
        Assert.That(View.IsInFlight, Is.False);
    }

    [Test]
    public void PersistedOutcome_ConsumesTheReservation()
    {
        _session.AddPurchase(Potion, 2);
        _session.ConfirmTrade();
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(1), "Reserved while pending.");

        _endpoint.DeliverResponses();

        Assert.That(_endpoint.Outcomes.Single().Persisted, Is.True);
        Assert.That(_endpoint.State.GetStockQuantity(0), Is.EqualTo(1));
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(1));
    }

    [Test]
    public void ProfileCommitted_RefreshesConfirmedData()
    {
        _session.AddPurchase(Potion, 2);
        _session.ConfirmTrade();
        _endpoint.DeliverResponses();

        Assert.That(View.ConfirmedCurrency, Is.EqualTo(40));
        Assert.That(View.InventoryRows.Single(r => r.LootId == Potion).Available, Is.EqualTo(2));

        _profile.CommitExternally(currency: 500);

        Assert.That(View.ConfirmedCurrency, Is.EqualTo(500));
    }

    [Test]
    public void StockChanges_RefreshTheRows()
    {
        _endpoint.State.SetStockQuantity(0, 1);
        _endpoint.RaiseStockChanged();

        Assert.That(View.MerchantRows[0].Available, Is.EqualTo(1));
    }

    [Test]
    public void AlreadyApplied_CountsAsPersisted()
    {
        _profile.NextResult = StashOperationResult.AlreadyApplied;
        _session.AddPurchase(Potion, 1);
        _session.ConfirmTrade();

        _endpoint.DeliverResponses();

        Assert.That(_endpoint.Outcomes.Single().Persisted, Is.True);
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.AlreadyApplied }));
        Assert.That(View.HasDraft, Is.False);
    }

    // --- Rejection and failure ---

    [Test]
    public void AuthorityRejection_KeepsTheDraftEditableAndRetryReusesTheRequestId()
    {
        _session.AddPurchase(Potion, 2);
        _endpoint.RejectNext = true; // e.g. another player took the stock after the preview.
        _session.ConfirmTrade();
        _endpoint.DeliverResponses();

        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.RejectedByMerchant }));
        Assert.That(View.HasDraft, Is.True);
        Assert.That(View.CanEdit, Is.True);
        Assert.That(_profile.ExecutedTickets, Is.Empty);
        Assert.That(_endpoint.Outcomes, Is.Empty, "Nothing was reserved.");

        _session.ConfirmTrade();

        Assert.That(_endpoint.Submissions[1].RequestId, Is.EqualTo(_endpoint.Submissions[0].RequestId));
    }

    [TestCase(StashOperationResult.InvalidInventory)]
    [TestCase(StashOperationResult.ReservationPending)]
    public void PersistenceRejection_ReleasesTheReservationAndKeepsTheDraft(StashOperationResult result)
    {
        _profile.NextResult = result;
        _session.AddPurchase(Potion, 2);
        _session.ConfirmTrade();

        _endpoint.DeliverResponses();

        Assert.That(_endpoint.Outcomes.Single().Persisted, Is.False);
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(3), "Reservation released.");
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.RejectedByProfile }));
        Assert.That(View.HasDraft, Is.True);
        Assert.That(View.CanConfirm, Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MultiLineDraft_SubmitsAndPersistsAsOneTicket(bool mixedPurchaseAndSale)
    {
        _session.AddPurchase(Potion, 1);
        if (mixedPurchaseAndSale) _session.AddSale(Hat, 1);
        else _session.AddPurchase(Bone, 1);

        Assert.That(_profile.Currency, Is.EqualTo(100), "Draft edits do not persist.");
        Assert.That(_session.ConfirmTrade(), Is.True);
        Assert.That(_endpoint.Submissions, Has.Count.EqualTo(1));
        Assert.That(_profile.ExecutedTickets, Is.Empty);
        Assert.That(View.IsInFlight, Is.True);
        _endpoint.DeliverResponses();
        Assert.That(_profile.ExecutedTickets.Single().LineCount, Is.EqualTo(2));
        Assert.That(_profile.Currency, Is.EqualTo(mixedPurchaseAndSale ? 75 : 65));
        Assert.That(_endpoint.Outcomes.Single().Persisted, Is.True);
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.Success }));
        Assert.That(View.HasDraft, Is.False);
        Assert.That(View.IsInFlight, Is.False);
    }

    [Test]
    public void RetryAfterFailure_ReusesTheTicketTransactionId()
    {
        _profile.NextResult = StashOperationResult.PersistenceFailed;
        _session.AddPurchase(Potion, 1);
        _session.ConfirmTrade();
        _endpoint.DeliverResponses();

        _profile.NextResult = StashOperationResult.Success;
        _session.ConfirmTrade();
        _endpoint.DeliverResponses();

        Assert.That(_profile.ExecutedTickets.Select(t => t.TransactionId).Distinct().Count(), Is.EqualTo(1));
        Assert.That(View.HasDraft, Is.False);
    }

    [Test]
    public void EditAfterRejection_GeneratesANewRequestId()
    {
        _profile.NextResult = StashOperationResult.InvalidInventory;
        _session.AddPurchase(Potion, 1);
        _session.ConfirmTrade();
        _endpoint.DeliverResponses();

        _session.SetPurchaseAmount(Potion, 2);
        _profile.NextResult = StashOperationResult.Success;
        _session.ConfirmTrade();

        Assert.That(_endpoint.Submissions[1].RequestId, Is.Not.EqualTo(_endpoint.Submissions[0].RequestId));
        _endpoint.DeliverResponses();
        Assert.That(_profile.ExecutedTickets[1].TransactionId, Is.Not.EqualTo(_profile.ExecutedTickets[0].TransactionId));
    }

    [Test]
    public void SubmissionThatCannotBeSent_KeepsTheDraft()
    {
        _endpoint.AcceptSubmissions = false;
        _session.AddPurchase(Potion, 1);

        Assert.That(_session.ConfirmTrade(), Is.False);

        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.SubmissionFailed }));
        Assert.That(View.HasDraft, Is.True);
        Assert.That(View.IsInFlight, Is.False);
    }

    // --- Ready build lock ---

    private bool _buildUnlocked;

    private void OpenBuildGatedSession(bool buildUnlocked, BuybackLedger ledger = null, IBuybackService buyback = null)
    {
        _session.Dispose();
        _buildUnlocked = buildUnlocked;
        _session = new TownMerchantTradeSession(Profile, _endpoint, _profile, _profile,
            () => _profile.Currency, _presented.Add, () => _now, Timeout,
            () => new Guid(++_requestIdCount, 0, 0, new byte[8]),
            buybackLedger: ledger, buybackService: buyback,
            canMutateBuild: () => _buildUnlocked);
        _session.TradeCompleted += _results.Add;
    }

    [Test]
    public void ReadyBuildLock_RejectsPurchaseAndSaleWithoutSubmittingOrPersisting()
    {
        OpenBuildGatedSession(buildUnlocked: false);
        Assert.That(_session.AddPurchase(Potion, 1), Is.True, "Planning a draft is not a build mutation.");
        Assert.That(_session.AddSale(Hat, 1), Is.True);

        Assert.That(View.CanConfirm, Is.False, "A Ready player sees the trade as not confirmable.");
        Assert.That(_session.ConfirmTrade(), Is.False);

        Assert.That(_endpoint.Submissions, Is.Empty, "No trade request reaches State Authority while Ready.");
        Assert.That(_endpoint.PendingResponses, Is.Empty);
        Assert.That(_profile.ExecuteCalls, Is.EqualTo(0), "Nothing is persisted while Ready.");
        Assert.That(_profile.Currency, Is.EqualTo(100));
        Assert.That(_results, Is.Empty);
        Assert.That(View.HasDraft, Is.True, "The draft is kept for when Ready is cancelled.");
        Assert.That(View.IsInFlight, Is.False);
    }

    [Test]
    public void ReadyBuildLock_RejectsBuybackPurchase()
    {
        var service = new FakeBuybackService();
        var ledger = new BuybackLedger();
        ledger.Replace(new Grimhold.Backend.BuybackData { entries = new[] {
            new Grimhold.Backend.BuybackEntryData { entryId = "sale-1", lootId = Hat.Value, amount = 2, unitPrice = 8 }
        }});
        OpenBuildGatedSession(buildUnlocked: false, ledger, service);
        Assert.That(_session.SetBuyback("sale-1", 1), Is.True);

        Assert.That(View.CanConfirm, Is.False);
        Assert.That(_session.ConfirmTrade(), Is.False);

        Assert.That(service.Profile.IsValid, Is.False, "The buyback service is never called while Ready.");
        Assert.That(View.IsInFlight, Is.False);
        Assert.That(_results, Is.Empty);
    }

    [Test]
    public void ReadyBuildLock_FollowsTheGateOnTickAndAllowsTradeOnceLifted()
    {
        OpenBuildGatedSession(buildUnlocked: true);
        _session.AddPurchase(Potion, 1);
        Assert.That(View.CanConfirm, Is.True);

        _buildUnlocked = false;
        _session.Tick();
        Assert.That(View.CanConfirm, Is.False, "Becoming Ready re-presents the open shop as locked.");
        Assert.That(_session.ConfirmTrade(), Is.False);
        Assert.That(_endpoint.Submissions, Is.Empty);

        _buildUnlocked = true;
        _session.Tick();
        Assert.That(View.CanConfirm, Is.True, "Cancelling Ready re-presents the shop as confirmable.");
        Assert.That(_session.ConfirmTrade(), Is.True);
        Assert.That(_endpoint.Submissions.Count, Is.EqualTo(1));
    }

    // --- Lost answers ---

    [Test]
    public void NoAnswerInTime_UnlocksTheDraftKeepingTheRequestId()
    {
        _session.AddPurchase(Potion, 1);
        _session.ConfirmTrade();

        _now = Timeout - 1;
        _session.Tick();
        Assert.That(View.IsInFlight, Is.True);

        _now = Timeout;
        _session.Tick();

        Assert.That(View.IsInFlight, Is.False);
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.NoResponse }));
        _session.ConfirmTrade();
        Assert.That(_endpoint.Submissions[1].RequestId, Is.EqualTo(_endpoint.Submissions[0].RequestId));
    }

    [Test]
    public void LocalTimeout_UnlocksTheDraftButKeepsTheAcceptedReservation()
    {
        _session.AddPurchase(Potion, 2);
        _session.ConfirmTrade();

        _now = Timeout;
        _session.Tick();

        Assert.That(View.IsInFlight, Is.False);
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(1), "A persisted outcome may still arrive.");
        Assert.That(_endpoint.Outcomes, Is.Empty);
    }

    [Test]
    public void EditDiscardingASentRequest_ResolvesItsReservation()
    {
        _session.AddPurchase(Potion, 2);
        _session.ConfirmTrade();
        _now = Timeout;
        _session.Tick();

        _session.SetPurchaseAmount(Potion, 1);

        Assert.That(_endpoint.Outcomes.Single().Persisted, Is.False, "The discarded request can never be persisted.");
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(3));
    }

    [Test]
    public void AuthorityChange_UnlocksAnInFlightDraft()
    {
        _session.AddPurchase(Potion, 1);
        _session.ConfirmTrade();

        _endpoint.RaiseAuthorityChanged();

        Assert.That(View.IsInFlight, Is.False);
        Assert.That(_results, Is.EqualTo(new[] { MerchantTransactionResult.NoResponse }));
        Assert.That(_endpoint.Outcomes, Is.Empty, "The current request may still be retried and persisted.");
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(2));
    }

    [Test]
    public void OpeningASession_ResolvesUnreportedTradesFromTheProfileReceipts()
    {
        _session.Dispose();
        var persistedRequest = new Guid("aaaaaaaa-0000-0000-0000-000000000001");
        var abandonedRequest = new Guid("aaaaaaaa-0000-0000-0000-000000000002");
        _endpoint.Submit(new Submission(Profile, persistedRequest, new[] { new MerchantTradeLine(Potion, 1) }, Array.Empty<MerchantTradeLine>()));
        _endpoint.Submit(new Submission(Profile, abandonedRequest, new[] { new MerchantTradeLine(Potion, 1) }, Array.Empty<MerchantTradeLine>()));
        // The first ticket was persisted but its report never reached State Authority.
        _profile.MarkApplied(_endpoint.PendingResponses[0].Ticket.TransactionId);
        _endpoint.PendingResponses.Clear();

        OpenSession();

        Assert.That(_endpoint.Outcomes.Select(o => (o.RequestId, o.Persisted)),
            Is.EquivalentTo(new[] { (persistedRequest, true), (abandonedRequest, false) }));
        Assert.That(_endpoint.State.GetStockQuantity(0), Is.EqualTo(2), "The persisted unit is consumed.");
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(2));
    }

    [Test]
    public void LateAnswerAfterUnlock_IsNotPersistedAndItsReservationIsReleased()
    {
        _session.AddPurchase(Potion, 2);
        _session.ConfirmTrade();
        _endpoint.RaiseAuthorityChanged();

        _endpoint.DeliverResponses();

        Assert.That(_profile.ExecutedTickets, Is.Empty);
        Assert.That(_endpoint.Outcomes.Single().Persisted, Is.False);
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(3));
    }

    [Test]
    public void ClosingTheSession_DiscardsTheDraftAndReleasesAnUnhandledTicket()
    {
        _session.AddPurchase(Potion, 2);
        _session.ConfirmTrade();

        _session.Dispose();
        _endpoint.DeliverResponses();

        Assert.That(_endpoint.HasHandler, Is.False);
        Assert.That(_profile.ExecutedTickets, Is.Empty);
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(3));
    }

    [Test]
    public void LateDuplicateRetryAfterSuccess_CreatesNoSecondTransaction()
    {
        _session.AddPurchase(Potion, 2);
        _session.ConfirmTrade();
        Submission original = _endpoint.Submissions[0];
        _endpoint.DeliverResponses();

        // The same request arrives again after its outcome (e.g. a duplicated send).
        _endpoint.Submit(original);

        MerchantTradeResponse late = _endpoint.PendingResponses.Single();
        Assert.That(late.Ticket.TransactionId, Is.EqualTo(_profile.ExecutedTickets.Single().TransactionId));
        Assert.That(_endpoint.State.GetStockQuantity(0), Is.EqualTo(1));
        Assert.That(_endpoint.GetAvailableStock(Potion), Is.EqualTo(1), "No new reservation.");
    }

    private static Guid RequestId(int value) => new Guid(value, 0, 0, new byte[8]);

    // --- Fakes ---

    private readonly struct Submission
    {
        public readonly ProfileId ProfileId;
        public readonly Guid RequestId;
        public readonly MerchantTradeLine[] Purchases;
        public readonly MerchantTradeLine[] Sales;

        public Submission(ProfileId profileId, Guid requestId, MerchantTradeLine[] purchases, MerchantTradeLine[] sales)
        {
            ProfileId = profileId;
            RequestId = requestId;
            Purchases = purchases;
            Sales = sales;
        }
    }

    private readonly struct Outcome
    {
        public readonly Guid RequestId;
        public readonly bool Persisted;

        public Outcome(Guid requestId, bool persisted)
        {
            RequestId = requestId;
            Persisted = persisted;
        }
    }

    /// <summary>
    /// Endpoint backed by the real State Authority rules. Responses are queued until delivered,
    /// and an approved response no handler accepts is reported as not persisted, like the controller.
    /// </summary>
    private sealed class FakeAuthorityEndpoint : IMerchantTradeEndpoint
    {
        private readonly MerchantRequestValidator _validator;
        private readonly Dictionary<Guid, ProfileId> _profiles = new Dictionary<Guid, ProfileId>();
        private IMerchantTradeClient _client;
        private long _timestamp = 1000;

        public FakeAuthorityEndpoint(LootDefinitionCatalog catalog, List<MerchantStockItem> stock)
        {
            Catalog = catalog;
            Stock = stock;
            State = new FakeMerchantAuthorityState();
            _validator = new MerchantRequestValidator(stock, State, () => _timestamp++);
            _validator.TryInitializeStock();
        }

        public FakeMerchantAuthorityState State { get; }
        public LootDefinitionCatalog Catalog { get; }
        public IReadOnlyList<MerchantStockItem> Stock { get; }
        public TownMerchantType MerchantType { get; set; } = TownMerchantType.General;
        public bool AcceptSubmissions { get; set; } = true;
        public bool RejectNext { get; set; }
        public bool HasHandler => _client != null;
        public List<Submission> Submissions { get; } = new List<Submission>();
        public List<Outcome> Outcomes { get; } = new List<Outcome>();
        public List<MerchantTradeResponse> PendingResponses { get; } = new List<MerchantTradeResponse>();

        public event Action StockChanged;
        public event Action AuthorityChanged;

        public int GetAvailableStock(LootId lootId) => _validator.GetAvailableStock(lootId);

        public bool TrySubmitTrade(ProfileId profileId, Guid requestId, IReadOnlyList<MerchantTradeLine> purchases, IReadOnlyList<MerchantTradeLine> sales)
        {
            if (!AcceptSubmissions)
            {
                return false;
            }

            var submission = new Submission(profileId, requestId, purchases.ToArray(), sales.ToArray());
            Submissions.Add(submission);
            Submit(submission);
            return true;
        }

        public void Submit(Submission submission)
        {
            _profiles[submission.RequestId] = submission.ProfileId;
            if (RejectNext)
            {
                RejectNext = false;
                PendingResponses.Add(MerchantTradeResponse.Rejected(submission.RequestId));
                return;
            }

            _validator.TryProcessTradeRequest(submission.ProfileId, submission.RequestId,
                submission.Purchases, submission.Sales, Catalog, out MerchantTradeResponse response);
            PendingResponses.Add(response);
        }

        public void ReportTradeOutcome(Guid requestId, ShopTransactionId transactionId, bool persisted)
        {
            Outcomes.Add(new Outcome(requestId, persisted));
            _validator.TryCompleteTrade(_profiles[requestId], requestId, transactionId, persisted);
        }

        public void RequestPendingTrades(ProfileId profileId)
        {
            var pending = new List<MerchantTradeRecord>();
            _validator.GetPendingTrades(profileId, pending);
            foreach (MerchantTradeRecord record in pending)
            {
                _profiles[record.RequestId] = profileId;
                _client?.HandlePendingTrade(record.RequestId, record.TransactionId);
            }
        }

        public void SetTradeClient(IMerchantTradeClient client) => _client = client;

        public void ClearTradeClient(IMerchantTradeClient client)
        {
            if (ReferenceEquals(_client, client))
            {
                _client = null;
            }
        }

        public void DeliverResponses()
        {
            MerchantTradeResponse[] responses = PendingResponses.ToArray();
            PendingResponses.Clear();
            foreach (MerchantTradeResponse response in responses)
            {
                bool handled = _client != null && _client.HandleTradeResponse(response);
                if (response.IsApproved && !handled)
                {
                    ReportTradeOutcome(response.RequestId, response.Ticket.TransactionId, persisted: false);
                }
            }
        }

        public void RaiseStockChanged() => StockChanged?.Invoke();
        public void RaiseAuthorityChanged() => AuthorityChanged?.Invoke();
    }

    /// <summary>
    /// Confirmed profile stand-in: applies a persisted ticket to Inventory and Gold and signals the
    /// commit through <see cref="IInventoryReadSource.Changed"/>, like ProfileCommitted does.
    /// </summary>
    private sealed class FakeProfile : IInventoryReadSource, IShopTransactionService
    {
        private readonly List<LootEntry> _inventory;
        private readonly HashSet<ShopTransactionId> _applied = new HashSet<ShopTransactionId>();

        public FakeProfile(long currency, params LootEntry[] inventory)
        {
            Currency = currency;
            _inventory = inventory.ToList();
        }

        public long Currency { get; private set; }
        public StashOperationResult NextResult { get; set; } = StashOperationResult.Success;
        public TaskCompletionSource<StashOperationResult> Pending { get; set; }
        public int ExecuteCalls { get; private set; }

        public async Task<StashOperationResult> ExecuteTradeAsync(ProfileId profileId, MerchantTradeTicket ticket)
        {
            ExecuteCalls++;
            if (Pending != null) return await Pending.Task;
            return ApplyTrade(profileId, ticket);
        }
        public List<MerchantTradeTicket> ExecutedTickets { get; } = new List<MerchantTradeTicket>();
        public int SlotCapacity => LocalProfileSnapshot.MaxLoadoutSlots;
        public int Revision { get; private set; }

        public event Action Changed;

        public bool TryGetLootContent(out IReadOnlyList<LootEntry> content)
        {
            content = _inventory.ToArray();
            return true;
        }

        private StashOperationResult ApplyTrade(ProfileId profileId, MerchantTradeTicket ticket)
        {
            ExecutedTickets.Add(ticket);
            if (NextResult != StashOperationResult.Success)
            {
                return NextResult;
            }

            _applied.Add(ticket.TransactionId);

            foreach (MerchantPricedTradeLine sale in ticket.Sales)
            {
                Apply(sale.LootId, -sale.Amount);
                Currency += sale.Total;
            }

            foreach (MerchantPricedTradeLine purchase in ticket.Purchases)
            {
                Apply(purchase.LootId, purchase.Amount);
                Currency -= purchase.Total;
            }

            Commit();
            return StashOperationResult.Success;
        }

        public bool IsTradeApplied(ProfileId profileId, ShopTransactionId transactionId) => _applied.Contains(transactionId);

        public void MarkApplied(ShopTransactionId transactionId) => _applied.Add(transactionId);

        public void CommitExternally(long currency)
        {
            Currency = currency;
            Commit();
        }

        private void Commit()
        {
            Revision++;
            Changed?.Invoke();
        }

        private void Apply(LootId lootId, int delta)
        {
            int index = _inventory.FindIndex(entry => entry.LootId == lootId);
            int amount = (index >= 0 ? _inventory[index].Amount : 0) + delta;
            if (index >= 0)
            {
                _inventory.RemoveAt(index);
            }

            if (amount > 0)
            {
                _inventory.Insert(index >= 0 ? index : _inventory.Count, new LootEntry(lootId, amount));
            }
        }
    }
}
