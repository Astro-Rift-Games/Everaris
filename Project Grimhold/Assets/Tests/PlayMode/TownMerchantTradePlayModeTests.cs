#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Reflection;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using TMPro;
using UnityEditor;
using Fusion;
using Grimhold.Backend;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;
using Tests.PlayMode;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class TownMerchantTradePlayModeTests
{
    private NetworkRunner _runner;
    private PlayModeMerchantComposition _profile;
    private TownMerchantNetworkController _merchant;
    private PlayModeMerchantComposition.EndpointObserver _endpoint;
    private TownMerchantTradeSession _session;
    private GameObject _uiObject;
    private MerchantShopUI _ui;
    private TMP_Text _feedback;
    private int _commits;
    private int _completed;
    private MerchantTransactionResult _result;

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        _session?.Dispose();
        if (_profile?.Pending != null && !_profile.Pending.Task.IsCompleted)
            _profile.Pending.SetResult((false, default, new BackendError { error = "TEST_TEARDOWN" }));
        if (_runner != null && _runner.IsRunning)
        {
            var shutdown = _runner.Shutdown();
            yield return WaitFor(() => shutdown.IsCompleted, "Runner shutdown");
        }
        if (_runner != null) UnityEngine.Object.DestroyImmediate(_runner.gameObject);
        if (_uiObject != null) UnityEngine.Object.DestroyImmediate(_uiObject);
        _profile?.Dispose();
    }

    private IEnumerator Start(long gold = 10000, bool seedSale = false, LootId ownedOverride = default,
        Func<bool> canMutateBuild = null, bool finiteSharedStock = true, IMerchantStockOfferSource stockOffers = null)
    {
        _completed = _commits = 0;
        var merchantPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/TownMerchantNPC.prefab");
        var owned = ownedOverride.IsValid ? ownedOverride : merchantPrefab.GetComponent<TownMerchantNetworkController>().Stock[0].Item.LootId;
        _profile = new PlayModeMerchantComposition(gold, owned, seedSale ? 2 : 0);
        _profile.Store.ProfileCommitted += _ => _commits++;
        var owner = new GameObject("Town merchant E2E runner");
        _runner = owner.AddComponent<NetworkRunner>();
        owner.AddComponent<EntityRegistry>();
        owner.AddComponent<LocalInputContext>();
        owner.AddComponent<TownSenderIdentityContext>();
        owner.AddComponent<LocalPlayerJoinContext>().Initialize(new PlayerJoinData(_profile.ProfileId));
        var start = _runner.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Single,
            SessionName = "merchant-test-" + Guid.NewGuid().ToString("N"),
            SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
            ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
        });
        yield return WaitFor(() => start.IsCompleted, "Runner startup");
        Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        var player = Spawn("b58bec13d63beb74ca61349f7d983c36");
        _runner.SetPlayerObject(_runner.LocalPlayer, player);
        _merchant = Spawn("2b48446013b1f154b878ae1793dab811", finiteSharedStock ? SeedFiniteSharedStock : null).GetComponent<TownMerchantNetworkController>();
        Assert.That(_merchant, Is.Not.Null);
        Assert.That(_merchant.HasStateAuthority, Is.True);
        _merchant.TicketVerifier = _profile;
        var senders = owner.GetComponent<TownSenderIdentityContext>();
        yield return WaitFor(() => senders.Registry.TryResolve(_runner.LocalPlayer, _profile, out _), "Local sender registration");
        _endpoint = new PlayModeMerchantComposition.EndpointObserver(_merchant);
        _uiObject = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(
            "Assets/Prefabs/UI/MerchantShopUI.prefab"));
        _ui = _uiObject.GetComponent<MerchantShopUI>();
        _feedback = (TMP_Text)new SerializedObject(_ui).FindProperty("_feedbackText").objectReferenceValue;
        Assert.That(_feedback, Is.Not.Null, "Real merchant UI must wire its feedback label");
        _session = new TownMerchantTradeSession(_profile.ProfileId, _endpoint, _profile.Shop,
            _profile.Inventory, () => _profile.Currency.GetCurrency(_profile.ProfileId), _ui.Present, () => 0, 35,
            buybackLedger: _profile.BuybackLedger, buybackService: _profile.Shop,
            canMutateBuild: canMutateBuild, stockOffers: stockOffers);
        _ui.Bind(_session);
        _session.TradeCompleted += _ui.PresentResult;
        _session.TradeCompleted += result => { _completed++; _result = result; };
        Assert.That(_session.Current.IsAvailable, Is.True);
    }

    private NetworkObject Spawn(string guid, Action<NetworkObject> beforeSpawned = null)
    {
        var id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
        var prefab = _runner.Config.PrefabTable.Load(id, true);
        Assert.That(prefab, Is.Not.Null, "Required prefab is absent from the Fusion PrefabTable: " + guid);
        return _runner.Spawn(prefab, Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
            beforeSpawned == null ? null : (runner, spawned) => beforeSpawned(spawned));
    }

    /// <summary>
    /// The General merchant seeds every offering unlimited (the weekly stock per player is the backend's, TASK-365 S5). The tests of the
    /// Host reservation and the stock RPCs need a shared counter that moves, so the offerings the configuration flags as backend-limited
    /// get a finite shared stock here; everything else of the real prefab, configuration and authority path is untouched.
    /// </summary>
    private static void SeedFiniteSharedStock(NetworkObject spawned)
    {
        var config = AssetDatabase.LoadAssetAtPath<TownCommerceConfiguration>("Assets/Scriptable Objects/Commerce/TownCommerceConfiguration.asset");
        var stock = config.BuildInitialStockForMerchant(TownMerchantType.General, TownMerchantNetworkController.MaxStockSlots);
        for (int i = 0; i < stock.Count; i++)
        {
            if (!stock[i].BackendWeeklyStock) continue;
            MerchantStockItem item = stock[i];
            item.InitialQuantity = 10;
            item.BackendWeeklyStock = false;
            stock[i] = item;
        }

        typeof(TownMerchantNetworkController).GetField("_stock", BindingFlags.NonPublic | BindingFlags.Instance)
            .SetValue(spawned.GetComponent<TownMerchantNetworkController>(), stock);
    }

    private LootId Item => _merchant.Stock[0].Item.LootId;
    private int Stock => _merchant.GetAvailableStock(Item);

    // Purchases that must move merchant stock use an offer with finite shared stock: the unlimited offers have an available stock of -1
    // that never decrements, and the backend-limited ones are seeded finite for these tests by SeedFiniteSharedStock.
    private MerchantStockItem FiniteOffer(int index)
    {
        int seen = 0;
        foreach (var offer in _merchant.Stock)
        {
            if (offer.IsUnlimited) continue;
            if (seen++ == index) return offer;
        }
        Assert.Fail("The merchant needs at least " + (index + 1) + " finite-stock offers for this test.");
        return default;
    }

    private LootId Purchase => FiniteOffer(0).Item.LootId;
    private int PurchasePrice => FiniteOffer(0).Item.BuyValuePerUnit;
    private int PurchaseStock => _merchant.GetAvailableStock(Purchase);
    private static IEnumerator WaitFor(Func<bool> ready, string operation)
    {
        for (int frame = 0; frame < 120 && !ready(); frame++) yield return null;
        Assert.That(ready(), Is.True, operation + " did not complete within 120 frames");
    }

    private bool HasAuthorityOutcome(MerchantTradeRecordStatus expected)
    {
        if (_endpoint.Ticket == null) return false;
        var state = (IMerchantAuthorityState)_merchant;
        for (int index = 0; index < state.TradeRecordCapacity; index++)
        {
            var record = state.GetTradeRecord(index);
            if (record.IsOccupied && record.TransactionId.Equals(_endpoint.Ticket.TransactionId))
                return record.RecordStatus == expected;
        }
        return false;
    }

    private void AssertOutcome(MerchantTransactionResult expected)
    {
        Assert.That(_completed, Is.EqualTo(1));
        Assert.That(_result, Is.EqualTo(expected));
        Assert.That(_feedback.text, Is.EqualTo(MerchantTradeFeedback.DescribeResult(expected)));
        Assert.That(_session.IsSubmissionInFlight, Is.False);
    }

    private void AssertProfile(long gold, int units) => AssertProfile(gold, units, Item);

    private void AssertProfile(long gold, int units, LootId expected)
    {
        Assert.That(_profile.Store.GetCurrency(), Is.EqualTo(gold));
        var loadout = _profile.Store.GetLoadout();
        Assert.That(loadout.Count, Is.EqualTo(units == 0 ? 0 : 1));
        if (units > 0)
        {
            Assert.That(loadout[0].LootId, Is.EqualTo(expected));
            Assert.That(loadout[0].Amount, Is.EqualTo(units));
        }
    }

    [UnityTest]
    public IEnumerator ReadyLockedPlayer_CannotBuyOrSellWithTheMerchant()
    {
        yield return Start(seedSale: true, canMutateBuild: () => false);
        int stockBefore = PurchaseStock;
        // Compare against the seeded profile itself: live merchant stock may differ from the prefab stock.
        var loadoutBefore = _profile.Store.GetLoadout();
        Assert.That(loadoutBefore.Count, Is.EqualTo(1), "The fixture seeds one owned stack to sell.");
        LootId owned = loadoutBefore[0].LootId;
        int ownedAmount = loadoutBefore[0].Amount;
        Assert.That(_session.AddPurchase(Purchase, 1), Is.True);
        Assert.That(_session.AddSale(owned, 1), Is.True);

        Assert.That(_session.Current.CanConfirm, Is.False, "The real shop UI is presented as not confirmable while Ready.");
        Assert.That(_session.ConfirmTrade(), Is.False);
        for (int frame = 0; frame < 10; frame++) yield return null;

        Assert.That(_endpoint.Ticket, Is.Null, "No trade request reaches the merchant State Authority while Ready.");
        Assert.That(PurchaseStock, Is.EqualTo(stockBefore));
        Assert.That(_completed, Is.EqualTo(0));
        Assert.That(_commits, Is.EqualTo(0), "The profile is not written while Ready.");
        Assert.That(_profile.Store.GetCurrency(), Is.EqualTo(10000));
        var loadoutAfter = _profile.Store.GetLoadout();
        Assert.That(loadoutAfter.Count, Is.EqualTo(1));
        Assert.That(loadoutAfter[0].LootId, Is.EqualTo(owned));
        Assert.That(loadoutAfter[0].Amount, Is.EqualTo(ownedAmount));
        Assert.That(_session.IsSubmissionInFlight, Is.False);
    }

    [UnityTest]
    public IEnumerator SaleOfEquipment_ThenBuyback_RestoresItemAtBuybackPrice()
    {
        var equipment = new LootId("placeholder_helmet");
        yield return Start(seedSale: true, ownedOverride: equipment);
        _profile.CaptureEquipmentSales = true;
        Assert.That(_merchant.Catalog.TryGet(equipment.Value, out LootDefinition definition), Is.True);
        long sellValue = definition.SellValuePerUnit;
        long buybackPrice = (long)Math.Ceiling(sellValue * 1.5);
        Assert.That(_session.AddSale(equipment, 2), Is.True);
        Assert.That(_session.ConfirmTrade(), Is.True);
        yield return WaitFor(() => _completed == 1, "Equipment sale");
        Assert.That(_result, Is.EqualTo(MerchantTransactionResult.Success));
        Assert.That(_profile.Store.GetLoadout(), Is.Empty);
        Assert.That(_profile.BuybackLedger.Entries.Count, Is.EqualTo(1));
        int submissions = _endpoint.Submissions;
        int outcomes = _endpoint.Outcomes;
        var rows = _session.Current.MerchantRows;
        Assert.That(rows[rows.Count - 1].IsBuyback, Is.True);
        Assert.That(rows[rows.Count - 1].UnitPrice, Is.EqualTo(buybackPrice));
        Assert.That(_session.SetBuyback("equipment-sale", 2), Is.True);
        Assert.That(_session.Current.PurchaseTotal, Is.EqualTo(2 * buybackPrice));
        Assert.That(_session.ConfirmTrade(), Is.True);
        yield return WaitFor(() => _completed == 2, "Equipment buy-back");
        Assert.That(_result, Is.EqualTo(MerchantTransactionResult.Success));
        Assert.That(_feedback.text, Is.EqualTo(MerchantTradeFeedback.DescribeResult(_result)));
        Assert.That(_profile.Store.GetCurrency(), Is.EqualTo(10000 + 2 * sellValue - 2 * buybackPrice));
        Assert.That(_profile.Store.GetLoadout().Count, Is.EqualTo(1));
        Assert.That(_profile.Store.GetLoadout()[0].LootId, Is.EqualTo(equipment));
        Assert.That(_profile.Store.GetLoadout()[0].Amount, Is.EqualTo(2));
        Assert.That(_profile.BuybackLedger.Entries, Is.Empty);
        Assert.That(_profile.BuybackCalls, Is.EqualTo(1));
        Assert.That(_endpoint.Submissions, Is.EqualTo(submissions));
        Assert.That(_endpoint.Outcomes, Is.EqualTo(outcomes));
        Assert.That(_session.Current.HasDraft, Is.False);
    }

    [UnityTest]
    public IEnumerator Purchase_BackendAcknowledges_UpdatesProfileStockAndReportsSuccess()
    {
        yield return Start();
        int stock = PurchaseStock;
        int price = PurchasePrice;
        Assert.That(_session.AddPurchase(Purchase, 1), Is.True);
        Assert.That(_session.Current.CanConfirm, Is.True);
        Assert.That(_session.ConfirmTrade(), Is.True);
        yield return WaitFor(() => _completed > 0, "Acknowledged purchase");
        yield return WaitFor(() => PurchaseStock == stock - 1, "Purchase stock commit");
        AssertProfile(10000 - price, 1, Purchase);
        AssertOutcome(MerchantTransactionResult.Success);
        Assert.That(_profile.Shop.IsTradeApplied(_profile.ProfileId, _endpoint.Ticket.TransactionId), Is.True);
        Assert.That(_profile.BackendCalls, Is.EqualTo(1));
        Assert.That(_profile.Store.RemoteRevision, Is.EqualTo(1));
        Assert.That(HasAuthorityOutcome(MerchantTradeRecordStatus.Committed), Is.True);
        Assert.That(_endpoint.Outcomes, Is.EqualTo(1));
    }

    [UnityTest]
    public IEnumerator Sale_BackendRejects_KeepsProfileAndStockAndReportsFailure()
    {
        yield return Start(seedSale: true);
        int stock = Stock;
        _profile.BackendErrorCode = "ITEM_NOT_SELLABLE";
        Assert.That(_session.AddSale(Item, 1), Is.True);
        Assert.That(_session.ConfirmTrade(), Is.True);
        yield return WaitFor(() => _completed > 0, "Rejected sale");
        yield return WaitFor(() => HasAuthorityOutcome(MerchantTradeRecordStatus.Released), "Sale reservation release");
        AssertProfile(10000, 2);
        Assert.That(Stock, Is.EqualTo(stock));
        AssertOutcome(MerchantTransactionResult.RejectedByProfile);
        Assert.That(_result, Is.Not.EqualTo(MerchantTransactionResult.Success));
        Assert.That(_profile.BackendCalls, Is.EqualTo(1));
        Assert.That(_profile.Reconciliations, Is.EqualTo(1));
        Assert.That(_commits, Is.Zero);
        Assert.That(_profile.Store.RemoteRevision, Is.Zero);
        Assert.That(_profile.Shop.IsTradeApplied(_profile.ProfileId, _endpoint.Ticket.TransactionId), Is.False);
        Assert.That(_endpoint.Outcomes, Is.EqualTo(1));
    }

    [UnityTest]
    public IEnumerator Purchase_InsufficientCurrency_DisablesConfirmWithoutRequest()
    {
        yield return Start(0);
        int stock = PurchaseStock;
        Assert.That(_session.AddPurchase(Purchase, 1), Is.True);
        Assert.That(_session.Current.CanConfirm, Is.False);
        Assert.That(_session.ConfirmTrade(), Is.False);
        for (int frame = 0; frame < 10; frame++) yield return null;
        Assert.That(_endpoint.Submissions, Is.Zero);
        Assert.That(_profile.BackendCalls, Is.Zero);
        Assert.That(_endpoint.Ticket, Is.Null);
        Assert.That(_completed, Is.Zero);
        Assert.That(_commits, Is.Zero);
        AssertProfile(0, 0);
        Assert.That(PurchaseStock, Is.EqualTo(stock));
        Assert.That(MerchantTradeFeedback.TryGetPrimaryBlock(_session.Current.Blocks, out var block), Is.True);
        Assert.That(block.Reason, Is.EqualTo(MerchantTradeBlockReason.InsufficientCurrency));
        Assert.That(_feedback.text, Is.EqualTo(MerchantTradeFeedback.DescribePrimaryBlock(_session.Current)));
    }

    [UnityTest]
    public IEnumerator SecondConfirm_WhileBackendPending_IsRefused()
    {
        yield return Start();
        int stock = PurchaseStock;
        _profile.Pending = new TaskCompletionSource<(bool, ShopTransactionResult, BackendError)>();
        Assert.That(_session.AddPurchase(Purchase, 1), Is.True);
        Assert.That(_session.ConfirmTrade(), Is.True);
        yield return WaitFor(() => _profile.BackendCalls == 1, "Pending backend call");
        Assert.That(_session.Current.CanConfirm, Is.False);
        Assert.That(_session.ConfirmTrade(), Is.False);
        for (int frame = 0; frame < 10; frame++) { _session.Tick(); yield return null; }
        Assert.That(_endpoint.Submissions, Is.EqualTo(1));
        Assert.That(_profile.BackendCalls, Is.EqualTo(1));
        Assert.That(_completed, Is.Zero);
        Assert.That(_endpoint.Outcomes, Is.Zero);
        Assert.That(PurchaseStock, Is.EqualTo(stock - 1));
        AssertProfile(10000, 0);
        Assert.That(_commits, Is.Zero);
        Assert.That(_feedback.text, Is.EqualTo(MerchantTradeFeedback.DescribePrimaryBlock(_session.Current)));
        _profile.Pending.SetResult((true, new ShopTransactionResult { revision = 1 }, default));
        yield return WaitFor(() => _completed > 0, "Pending purchase release");
        for (int frame = 0; frame < 10; frame++) yield return null;
        AssertOutcome(MerchantTransactionResult.Success);
        AssertProfile(10000 - PurchasePrice, 1, Purchase);
        Assert.That(PurchaseStock, Is.EqualTo(stock - 1));
        Assert.That(_profile.BackendCalls, Is.EqualTo(1));
        Assert.That(_endpoint.Outcomes, Is.EqualTo(1));
        Assert.That(_profile.Shop.IsTradeApplied(_profile.ProfileId, _endpoint.Ticket.TransactionId), Is.True);
    }

    [UnityTest]
    public IEnumerator MultiLineDraft_SubmitsOnceAndCommitsBothLines()
    {
        yield return Start();
        var second = FiniteOffer(1).Item.LootId;
        int stock = PurchaseStock;
        int secondStock = _merchant.GetAvailableStock(second);
        Assert.That(_session.AddPurchase(Purchase, 1), Is.True);
        Assert.That(_session.AddPurchase(second, 1), Is.True);
        AssertProfile(10000, 0);
        Assert.That(_session.ConfirmTrade(), Is.True);
        yield return WaitFor(() => _completed == 1, "Multi-line trade completion");
        yield return WaitFor(() => PurchaseStock == stock - 1 && _merchant.GetAvailableStock(second) == secondStock - 1,
            "Multi-line stock commit");
        AssertOutcome(MerchantTransactionResult.Success);
        Assert.That(_endpoint.Submissions, Is.EqualTo(1));
        Assert.That(_endpoint.Outcomes, Is.EqualTo(1));
        Assert.That(_profile.BackendCalls, Is.EqualTo(1));
        Assert.That(_profile.Store.GetLoadout(), Has.Count.EqualTo(2));
        Assert.That(_profile.Store.GetCurrency(), Is.EqualTo(10000 - PurchasePrice - FiniteOffer(1).Item.BuyValuePerUnit));
        Assert.That(_profile.Store.RemoteRevision, Is.EqualTo(1));
        Assert.That(_commits, Is.EqualTo(2));
        Assert.That(_session.Current.HasDraft, Is.False);
    }

    [UnityTest]
    public IEnumerator TradeRequest_SingleRunner_ReceivesAuthorityTicketThroughRpc()
    {
        yield return Start();
        _profile.Pending = new TaskCompletionSource<(bool, ShopTransactionResult, BackendError)>();
        int stock = PurchaseStock;
        Assert.That(_session.AddPurchase(Purchase, 1), Is.True);
        Assert.That(_session.ConfirmTrade(), Is.True);
        yield return WaitFor(() => _endpoint.Ticket != null, "RPC authority ticket response");
        Assert.That(_endpoint.Ticket.Purchases[0].LootId, Is.EqualTo(Purchase));
        Assert.That(_endpoint.Ticket.Purchases[0].UnitPrice, Is.EqualTo(PurchasePrice));
        Assert.That(_profile.BackendCalls, Is.EqualTo(1));
        Assert.That(PurchaseStock, Is.EqualTo(stock - 1), "Authority reserved the ticket's purchase");
        Assert.That(_profile.Store.GetCurrency(), Is.EqualTo(10000));
        Assert.That(_completed, Is.Zero);
        _profile.Pending.SetResult((true, new ShopTransactionResult { revision = 1 }, default));
        yield return WaitFor(() => _completed == 1, "Smoke trade completion");
        Assert.That(_result, Is.EqualTo(MerchantTransactionResult.Success));
    }

    [UnityTest]
    public IEnumerator GeneralMerchant_RuneFragment_IsLimitedByTheBackendRemainingStock_NotByTheSharedCounter()
    {
        var rune = new LootId("RES_RUNE_FRAGMENT");
        const string week = "2026-11-16";
        var source = new FakeStockSource(week, remaining: 2);
        // The real seeding: every General offering is unlimited in the shared counter and the Rune Fragment is flagged backend-limited.
        yield return Start(finiteSharedStock: false, stockOffers: source);
        Assert.That(_merchant.GetAvailableStock(rune), Is.EqualTo(MerchantStockItem.UnlimitedQuantity), "the shared counter holds no quota");
        yield return WaitFor(() => source.Calls == 1 && RuneRow(rune).Available == 2, "Backend stock of the player");
        Assert.That(RuneRow(rune).IsWeekly, Is.True);

        Assert.That(_session.AddPurchase(rune, 3), Is.True);
        Assert.That(_session.Current.CanConfirm, Is.False, "3 units are more than the 2 the player can still buy");
        Assert.That(_session.SetPurchaseAmount(rune, 2), Is.True);
        Assert.That(_session.Current.CanConfirm, Is.True);

        source.Remaining = 0; // what the backend reports once the 2 units are bought
        Assert.That(_session.ConfirmTrade(), Is.True);
        yield return WaitFor(() => _completed > 0, "Rune Fragment purchase");
        AssertOutcome(MerchantTransactionResult.Success);
        AssertProfile(10000 - 2 * RuneRow(rune).UnitPrice, 2, rune);
        Assert.That(_profile.BackendWeekId, Is.EqualTo(week), "the backend request names the week of the stock the player saw");
        Assert.That(_merchant.GetAvailableStock(rune), Is.EqualTo(MerchantStockItem.UnlimitedQuantity), "the shared counter never moved");
        yield return WaitFor(() => source.Calls == 2 && RuneRow(rune).IsExhausted, "Stock loaded again after the trade");
        Assert.That(RuneRow(rune).CanAdd, Is.False);
    }

    private MerchantShopRowViewModel RuneRow(LootId rune)
    {
        foreach (MerchantShopRowViewModel row in _session.Current.MerchantRows)
            if (row.LootId == rune) return row;
        Assert.Fail("The General merchant lists no Rune Fragment row.");
        return default;
    }

    private sealed class FakeStockSource : IMerchantStockOfferSource
    {
        private readonly string _week;

        public FakeStockSource(string week, int remaining)
        {
            _week = week;
            Remaining = remaining;
        }

        public int Remaining { get; set; }
        public int Calls { get; private set; }

        public Task<MerchantStockOfferLoad> LoadAsync()
        {
            Calls++;
            var book = new MerchantStockOfferBook(_week, 0, new[] { new MerchantStockOffer(new LootId("RES_RUNE_FRAGMENT"), 10, Remaining) });
            return Task.FromResult(new MerchantStockOfferLoad(true, book));
        }
    }
}
#endif
