#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.PlayMode
{
    /// <summary>In-memory profile and controlled transport; commerce still crosses the real Fusion RPC boundary.</summary>
    internal sealed class PlayModeMerchantComposition : IDisposable, ITownSessionTicketVerifier
    {
        public readonly ProfileId ProfileId = new ProfileId("63636363636363636363636363636363");
        private readonly GameObject _owner;
        private readonly ApplicationStashContext[] _suspended;
        private readonly ApplicationAuthContext _auth;
        private readonly bool _ownsAuth;
        private readonly TownSessionTicket _previousTicket;
        private readonly ITownSessionTicketVerifier _previousTownVerifier;
        private readonly IRaidAdmissionVerifier _previousRaidVerifier;
        public LocalProfileStore Store { get; }
        public LocalLoadoutInventoryReadSource Inventory { get; }
        public RemoteShopTransactionService Shop { get; }
        public InMemoryPlayerCurrencyService Currency { get; }
        public BuybackLedger BuybackLedger { get; private set; }
        public bool CaptureEquipmentSales { get; set; }
        public int BuybackCalls { get; private set; }
        private BuybackEntryData _soldEntry;
        public int BackendCalls { get; private set; }
        public int Reconciliations { get; private set; }
        public string BackendErrorCode { get; set; }
        public string BackendTransactionId { get; private set; }
        public string BackendWeekId { get; private set; }
        public TaskCompletionSource<(bool success, ShopTransactionResult data, BackendError error)> Pending { get; set; }

        public PlayModeMerchantComposition(long gold, LootId owned = default, int amount = 0)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(catalog, Is.Not.Null);
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(ProfileId, catalog), Is.True);
            var snapshot = repository.Snapshot.Clone();
            snapshot.Currency = gold;
            snapshot.InventorySchemaVersion = 2;
            snapshot.Loadout.Clear();
            if (amount > 0) snapshot.Loadout.Add(new StashItem(owned, amount, 0));
            Assert.That(repository.TrySave(snapshot, out string error), Is.True, error);
            Store = new LocalProfileStore(repository, ProfileId, catalog);
            _suspended = Object.FindObjectsByType<ApplicationStashContext>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (var context in _suspended) context.gameObject.SetActive(false);
            _owner = new GameObject("Merchant in-memory test composition");
            Object.DontDestroyOnLoad(_owner); // Survives a Single Town scene load; Dispose still destroys it.
            var stash = _owner.AddComponent<InMemoryPlayerStashService>();
            stash.Initialize(Store);
            var loadout = _owner.AddComponent<InMemoryPlayerLoadoutService>();
            loadout.Initialize(Store);
            Currency = _owner.AddComponent<InMemoryPlayerCurrencyService>();
            Currency.Initialize(Store);
            Shop = _owner.AddComponent<RemoteShopTransactionService>();
            Shop.Initialize(Store, Backend, () => { Reconciliations++; return Task.FromResult(true); });
            var application = _owner.AddComponent<ApplicationStashContext>();
            application.Initialize(Store, stash, loadout, Currency, Shop);
            BuybackLedger = application.BuybackLedger;
            Shop.InitializeBuyback(BuybackLedger, Buyback);
            Inventory = new LocalLoadoutInventoryReadSource(application, ProfileId);

            _auth = ApplicationAuthContext.Instance;
            _ownsAuth = _auth == null;
            if (_ownsAuth) _auth = new GameObject("Merchant test auth").AddComponent<ApplicationAuthContext>();
            _previousTicket = _auth.ActiveTownTicket;
            _previousTownVerifier = _auth.TownTicketVerifier;
            _previousRaidVerifier = _auth.RaidAdmissionVerifier;
            // Ticket assignment and SocialPlayerIdentity prewarming must never reach a live backend.
            _auth.SetVerifiers(this, _previousRaidVerifier);
            string raw = TownSessionTicketCodec.CreateTestTicket(ProfileId, "Merchant test");
            Assert.That(TownSessionTicketCodec.TryDecode(raw, out var ticket), Is.True);
            _auth.SetTownSessionTicket(ticket);
        }

        private Task<(bool success, ShopTransactionResult data, BackendError error)> Backend(
            ShopTradeRequest request)
        {
            BackendCalls++;
            BackendTransactionId = request.transactionId;
            BackendWeekId = request.weekId;
            BuybackData buyback = default;
            if (CaptureEquipmentSales && request.sales.Length == 1 && BackendErrorCode == null)
            {
                var line = request.sales[0];
                var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                    "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
                Assert.That(catalog.TryGet(line.lootId, out var definition), Is.True);
                _soldEntry = new BuybackEntryData { entryId = "equipment-sale", lootId = line.lootId,
                    amount = line.amount, unitPrice = (long)Math.Ceiling(definition.SellValuePerUnit * 1.5) };
                buyback = new BuybackData { entries = new[] { _soldEntry } };
            }
            return Pending?.Task ?? Task.FromResult((BackendErrorCode == null,
                new ShopTransactionResult { revision = request.expectedRevision + 1, buyback = buyback }, new BackendError { error = BackendErrorCode }));
        }

        private Task<(bool success, ShopTransactionResult data, BackendError error)> Buyback(
            string transactionId, string entryId, int amount, int revision)
        {
            BuybackCalls++;
            Assert.That(entryId, Is.EqualTo(_soldEntry.entryId));
            Assert.That(amount, Is.InRange(1, _soldEntry.amount));
            long cost = amount * _soldEntry.unitPrice;
            _soldEntry.amount -= amount;
            return Task.FromResult((true, new ShopTransactionResult {
                revision = revision + 1, currency = Store.GetCurrency() - cost,
                stash = Array.Empty<InventoryItemData>(),
                loadout = new[] { new InventoryItemData { slot = 0, lootId = _soldEntry.lootId, amount = amount } },
                buyback = new BuybackData { entries = _soldEntry.amount > 0 ? new[] { _soldEntry } : Array.Empty<BuybackEntryData>() }
            }, default(BackendError)));
        }

        public Task<(bool valid, ProfileId profileId, string characterName, string error)> VerifyTownTicketAsync(string rawTicket) =>
            Task.FromResult((rawTicket == _auth.ActiveTownTicket.RawTicket, ProfileId, "Merchant test", (string)null));

        public void Dispose()
        {
            Inventory.Dispose();
            Object.DestroyImmediate(_owner);
            if (_ownsAuth) Object.DestroyImmediate(_auth.gameObject);
            else
            {
                _auth.SetTownSessionTicket(_previousTicket);
                _auth.SetVerifiers(_previousTownVerifier, _previousRaidVerifier);
            }
            foreach (var context in _suspended) if (context != null) context.gameObject.SetActive(true);
        }

        /// <summary>Observes requests/responses without bypassing the production endpoint or RPCs.</summary>
        internal sealed class EndpointObserver : IMerchantTradeEndpoint, IMerchantTradeClient
        {
            private readonly TownMerchantNetworkController _merchant;
            private IMerchantTradeClient _client;
            public int Submissions { get; private set; }
            public int Outcomes { get; private set; }
            public MerchantTradeTicket Ticket { get; private set; }
            public EndpointObserver(TownMerchantNetworkController merchant) { _merchant = merchant; }
            public LootDefinitionCatalog Catalog => _merchant.Catalog;
            public IReadOnlyList<MerchantStockItem> Stock => _merchant.Stock;
            public int GetAvailableStock(LootId id) => _merchant.GetAvailableStock(id);
            public event Action StockChanged { add => _merchant.StockChanged += value; remove => _merchant.StockChanged -= value; }
            public event Action AuthorityChanged { add => _merchant.AuthorityChanged += value; remove => _merchant.AuthorityChanged -= value; }
            public bool TrySubmitTrade(ProfileId profile, Guid request, IReadOnlyList<MerchantTradeLine> buys, IReadOnlyList<MerchantTradeLine> sales)
            { Submissions++; return _merchant.TrySubmitTrade(profile, request, buys, sales); }
            public void ReportTradeOutcome(Guid request, ShopTransactionId transaction, bool persisted)
            { Outcomes++; _merchant.ReportTradeOutcome(request, transaction, persisted); }
            public void RequestPendingTrades(ProfileId profile) => _merchant.RequestPendingTrades(profile);
            public void SetTradeClient(IMerchantTradeClient client) { _client = client; _merchant.SetTradeClient(this); }
            public void ClearTradeClient(IMerchantTradeClient client)
            { if (ReferenceEquals(_client, client)) { _client = null; _merchant.ClearTradeClient(this); } }
            public bool HandleTradeResponse(MerchantTradeResponse response)
            { if (response.IsApproved) Ticket = response.Ticket; return _client != null && _client.HandleTradeResponse(response); }
            public void HandlePendingTrade(Guid request, ShopTransactionId transaction) => _client?.HandlePendingTrade(request, transaction);
        }
    }
}
#endif
