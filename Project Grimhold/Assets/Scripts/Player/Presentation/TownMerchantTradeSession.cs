using System;
using System.Collections.Generic;
using System.Threading.Tasks;

/// <summary>
/// Pure C# state of one open merchant session for the local Input Authority player, owned by
/// <see cref="TownMerchantPresenter"/>. It holds the <see cref="MerchantTradeDraft"/>, recomputes
/// the <see cref="MerchantTradePreview"/> from the confirmed profile and replicated stock, sends a
/// confirmation as one atomic ticket request, persists the authority-issued ticket through
/// <see cref="IShopTransactionService"/> and reports the outcome back to State Authority.
/// Confirmed Inventory and Currency are only re-read when the profile commits or stock changes.
/// It never persists a ticket outside its in-flight request, so a not-persisted report is final;
/// pending trades it no longer uses are resolved from the confirmed profile's receipts.
/// At the Arcanist it also shows the gem offers of the backend shop state (TASK-350): their price, stock and week come from the
/// server, a gem line never goes through the Fusion merchant authority (a gem-only cart is persisted directly, a mixed cart merges the
/// gem lines into the authority ticket after approval), and the offers are loaded again after every trade with gem lines.
/// The Arcanist's weekly necklace (US-95 T5) travels the same path: it is an offer of the backend state, priced and limited by it, never
/// of the Fusion stock, and the offers are loaded again after a trade that bought it so the remaining stock is the server's.
/// At the General merchant the finite offers (the Rune Fragment, the weekly utilities) are limited by the backend's remaining stock of
/// the player (TASK-365 S5), never by the stock every player of the Town shares: it is loaded when the shop opens, after every trade and
/// when the weekly reset passes, and a failed load blocks only those offers.
/// </summary>
public sealed class TownMerchantTradeSession : IMerchantShopIntentions, IBuybackShopIntentions, IMerchantTradeClient, IDisposable
{
    private readonly BuybackLedger _buybackLedger;
    private readonly IBuybackService _buybackService;
    private readonly ProfileId _profileId;
    private readonly IMerchantTradeEndpoint _endpoint;
    private readonly IShopTransactionService _shopService;
    private readonly IInventoryReadSource _inventory;
    private readonly Func<long> _readCurrency;
    private readonly Action<MerchantShopViewModel> _present;
    private readonly Func<double> _clock;
    private readonly double _submissionTimeoutSeconds;
    private readonly Func<LootId, bool> _isDemandItem;
    private readonly Func<DateTime> _utcNow;
    private readonly MerchantTradeDraft _draft;
    private readonly Func<bool> _canMutateBuild;
    private bool _presentedBuildLocked;
    private Guid? _unansweredRequestId;
    private double _submittedAt;
    private bool _disposed;
    private bool _persisting;
    private ShopTransactionId _localTransaction;
    private readonly IMerchantGemOfferSource _gemOfferSource;
    private MerchantGemOfferBook _gemOffers = MerchantGemOfferBook.Empty;
    private string _gemNotice = string.Empty;
    private int _gemLoadVersion;
    private readonly IMerchantStockOfferSource _stockOfferSource;
    private MerchantStockOfferBook _stockOffers = MerchantStockOfferBook.Empty;
    private string _stockNotice = string.Empty;
    private int _stockLoadVersion;
    private long _stockResetRequestedFor;
    private bool _stockOffersLoaded;

    public event Action<MerchantTransactionResult> TradeCompleted;

    public MerchantShopViewModel Current { get; private set; } = MerchantShopViewModel.Unavailable;
    public bool IsSubmissionInFlight => _draft.IsInFlight;

    public TownMerchantTradeSession(
        ProfileId profileId,
        IMerchantTradeEndpoint endpoint,
        IShopTransactionService shopService,
        IInventoryReadSource inventory,
        Func<long> readCurrency,
        Action<MerchantShopViewModel> present,
        Func<double> clock,
        double submissionTimeoutSeconds,
        Func<Guid> requestIdProvider = null,
        BuybackLedger buybackLedger = null,
        IBuybackService buybackService = null,
        Func<LootId, bool> isDemandItem = null,
        Func<DateTime> utcNow = null,
        Func<bool> canMutateBuild = null,
        IMerchantGemOfferSource gemOffers = null,
        IMerchantStockOfferSource stockOffers = null)
    {
        if (!profileId.IsValid)
        {
            throw new ArgumentException("The merchant profile must be valid.", nameof(profileId));
        }

        if (submissionTimeoutSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(submissionTimeoutSeconds));
        }

        _buybackLedger = buybackLedger;
        _buybackService = buybackService;
        _isDemandItem = isDemandItem;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _profileId = profileId;
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _shopService = shopService ?? throw new ArgumentNullException(nameof(shopService));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _readCurrency = readCurrency ?? throw new ArgumentNullException(nameof(readCurrency));
        _present = present ?? throw new ArgumentNullException(nameof(present));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _submissionTimeoutSeconds = submissionTimeoutSeconds;
        _draft = new MerchantTradeDraft(requestIdProvider);
        _canMutateBuild = canMutateBuild;
        // Only the Arcanist sells gems; every other merchant never asks the backend for them.
        _gemOfferSource = _endpoint.MerchantType == TownMerchantType.Arcanist ? gemOffers : null;
        // Only the General merchant has a weekly stock per player that the shared Fusion stock cannot express.
        _stockOfferSource = _endpoint.MerchantType == TownMerchantType.General ? stockOffers : null;

        if (_buybackLedger != null) _buybackLedger.Changed += Refresh;
        _endpoint.StockChanged += Refresh;
        _endpoint.AuthorityChanged += OnAuthorityChanged;
        _inventory.Changed += Refresh;
        _endpoint.SetTradeClient(this);
        Refresh();
        _ = RefreshGemOffersAsync();
        _ = RefreshStockOffersAsync();

        // Trades left unreported by an earlier session keep their stock reserved until resolved.
        _endpoint.RequestPendingTrades(_profileId);
    }

    public bool AddPurchase(LootId lootId, int amount) => Edit(_draft.TryAddPurchase(lootId, amount));
    public bool SetPurchaseAmount(LootId lootId, int amount) => Edit(_draft.TrySetPurchaseAmount(lootId, amount));
    public bool RemovePurchase(LootId lootId) => Edit(_draft.TryRemovePurchase(lootId));

    public bool AddSale(LootId lootId, int amount) => Edit(_draft.TryAddSale(lootId, amount));
    public bool SetSaleAmount(LootId lootId, int amount) => Edit(_draft.TrySetSaleAmount(lootId, amount));
    public bool RemoveSale(LootId lootId) => Edit(_draft.TryRemoveSale(lootId));

    public bool ClearTrade() => Edit(_draft.TryClear());

    public bool SetBuyback(string entryId, int amount)
    {
        if (_disposed || _buybackService == null || _buybackLedger == null) return false;
        foreach (MerchantBuybackEntry entry in _buybackLedger.Entries)
            if (entry.EntryId == entryId) return Edit(_draft.TrySetBuyback(entry, amount));
        return false;
    }

    public bool RemoveBuyback(string entryId) => !_disposed && Edit(_draft.TryRemoveBuyback(entryId));

    /// <summary>
    /// Sends the complete purchase/sale draft only when the current preview allows it.
    /// Accepted drafts stay locked until State Authority answers and persistence completes.
    /// </summary>
    public bool ConfirmTrade()
    {
        // Ready locks the Town build (TownRaidPreparationRules.CanMutateTownBuild): no purchase,
        // sale or buyback may be sent; the draft itself stays editable for when Ready is cancelled.
        if (_disposed || _draft.IsInFlight || IsBuildLocked)
        {
            return false;
        }

        if (!TryCalculatePreview(out MerchantTradePreview preview, out _, out _) || !preview.CanConfirm ||
            !_draft.TryBeginSubmission(out Guid requestId))
        {
            return false;
        }

        // Gem lines are priced and limited by the backend, so the Fusion authority never sees them.
        IReadOnlyList<MerchantTradeLine> authorityPurchases = SplitAuthorityPurchases(out bool hasGemPurchases);
        bool needsAuthority = authorityPurchases.Count > 0 || _draft.Sales.Count > 0;

        if (!needsAuthority && (_draft.Buybacks.Count > 0 || hasGemPurchases))
        {
            _persisting = true;
            Refresh();
            if (_localTransaction.Value != requestId)
                _localTransaction = new ShopTransactionId(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), requestId);

            if (!hasGemPurchases && _draft.Buybacks.Count == 1 && _buybackService != null)
            {
                MerchantDraftBuybackLine single = _draft.Buybacks[0];
                _ = PersistBuybackAsync(new MerchantBuybackRequest(_localTransaction,
                    single.Entry.EntryId, single.Entry.LootId, single.Amount, single.Entry.UnitPrice));
            }
            else
            {
                var ticket = new MerchantTradeTicket(_localTransaction,
                    BuildDraftGemPurchaseLines(),
                    Array.Empty<MerchantPricedTradeLine>(),
                    BuildDraftBuybackTicketLines(),
                    hasGemPurchases ? _gemOffers.WeekId : null);
                _ = PersistLocalTicketAsync(ticket);
            }
            return true;
        }

        if (!_endpoint.TrySubmitTrade(_profileId, requestId, authorityPurchases, _draft.Sales))
        {
            _draft.MarkSubmissionRejectedOrFailed();
            Complete(MerchantTransactionResult.SubmissionFailed);
            return false;
        }

        _unansweredRequestId = requestId;
        _submittedAt = _clock();
        Refresh();
        return true;
    }

    /// <summary>
    /// Unlocks a submission that got no answer in time; an unchanged retry reuses its request id.
    /// Presentation only: a reservation accepted meanwhile stays held until its outcome is known.
    /// </summary>
    public void Tick()
    {
        if (!_disposed && !_persisting && _draft.IsInFlight && _clock() - _submittedAt >= _submissionTimeoutSeconds)
        {
            AbandonSubmission();
        }

        if (!_disposed && IsBuildLocked != _presentedBuildLocked)
        {
            Refresh();
        }

        // The weekly reset passed while the shop was open: the quota of the player is a new one.
        long resetAt = _stockOffers.NextRotationTimestamp;
        if (!_disposed && _stockOfferSource != null && resetAt > 0 && resetAt != _stockResetRequestedFor &&
            new DateTimeOffset(_utcNow(), TimeSpan.Zero).ToUnixTimeMilliseconds() >= resetAt)
        {
            _stockResetRequestedFor = resetAt;
            _ = RefreshStockOffersAsync();
        }
    }

    private bool IsBuildLocked => _canMutateBuild != null && !_canMutateBuild();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_buybackLedger != null) _buybackLedger.Changed -= Refresh;
        _endpoint.StockChanged -= Refresh;
        _endpoint.AuthorityChanged -= OnAuthorityChanged;
        _inventory.Changed -= Refresh;
        _endpoint.ClearTradeClient(this);
        TradeCompleted = null;
    }

    public bool HandleTradeResponse(MerchantTradeResponse response)
    {
        if (_disposed || !_draft.IsInFlight || _draft.RequestId != response.RequestId)
        {
            return false;
        }

        // A duplicate response must not start a second persistence call or release its reservation.
        if (_persisting) return true;
        _unansweredRequestId = null;

        if (!response.IsApproved)
        {
            _draft.MarkSubmissionRejectedOrFailed();
            Complete(MerchantTransactionResult.RejectedByMerchant);
            return true;
        }

        _persisting = true;
        _ = PersistAndReportAsync(response);
        return true;
    }

    private async Task PersistBuybackAsync(MerchantBuybackRequest request)
    {
        StashOperationResult result;
        try
        {
            result = await _buybackService.ExecuteBuybackAsync(_profileId, request);
        }
        catch (Exception exception)
        {
            UnityEngine.Debug.LogWarning($"[TownMerchantTradeSession] Buy-back persistence failed: {exception.Message}");
            result = StashOperationResult.PersistenceFailed;
        }
        _persisting = false;
        if (_disposed) return;
        if (result == StashOperationResult.Success || result == StashOperationResult.AlreadyApplied)
            _draft.MarkSubmissionSucceeded();
        else
            _draft.MarkSubmissionRejectedOrFailed();
        Complete(MapPersistenceResult(result));
    }

    private MerchantPricedBuybackLine[] BuildDraftBuybackTicketLines()
    {
        var lines = new MerchantPricedBuybackLine[_draft.Buybacks.Count];
        for (int i = 0; i < _draft.Buybacks.Count; i++)
        {
            MerchantDraftBuybackLine line = _draft.Buybacks[i];
            lines[i] = new MerchantPricedBuybackLine(line.Entry.EntryId, line.Entry.LootId, line.Amount, line.Entry.UnitPrice);
        }
        return lines;
    }

    private async Task PersistLocalTicketAsync(MerchantTradeTicket ticket)
    {
        StashOperationResult result;
        bool reloadOffers = ticket.HasGemLines || BuysBackendOffer(ticket);
        try
        {
            result = await _shopService.ExecuteTradeAsync(_profileId, ticket);
        }
        catch (Exception exception)
        {
            UnityEngine.Debug.LogWarning($"[TownMerchantTradeSession] Local ticket persistence failed: {exception.Message}");
            result = StashOperationResult.PersistenceFailed;
        }
        _persisting = false;
        if (_disposed) return;
        if (result == StashOperationResult.Success || result == StashOperationResult.AlreadyApplied)
            _draft.MarkSubmissionSucceeded();
        else
            _draft.MarkSubmissionRejectedOrFailed();
        Complete(MapPersistenceResult(result));
        if (reloadOffers) _ = RefreshGemOffersAsync();
        _ = RefreshStockOffersAsync();
    }

    private async Task PersistAndReportAsync(MerchantTradeResponse response)
    {
        StashOperationResult result;
        bool hadGemLines = false;
        try
        {
            MerchantTradeTicket ticketToPersist = BuildTicketToPersist(response.Ticket);
            hadGemLines = ticketToPersist.HasGemLines || BuysBackendOffer(ticketToPersist);

            // Keep Unity's SynchronizationContext: endpoint and presentation are main-thread only.
            result = await _shopService.ExecuteTradeAsync(_profileId, ticketToPersist);
        }
        catch (Exception exception)
        {
            UnityEngine.Debug.LogWarning($"[TownMerchantTradeSession] Trade persistence failed: {exception.Message}");
            result = StashOperationResult.PersistenceFailed;
        }

        bool persisted = result == StashOperationResult.Success || result == StashOperationResult.AlreadyApplied;
        _endpoint.ReportTradeOutcome(response.RequestId, response.Ticket.TransactionId, persisted);
        _persisting = false;
        if (_disposed) return;

        if (persisted)
        {
            _draft.MarkSubmissionSucceeded();
        }
        else
        {
            _draft.MarkSubmissionRejectedOrFailed();
        }

        Complete(MapPersistenceResult(result));
        if (hadGemLines) _ = RefreshGemOffersAsync();
        _ = RefreshStockOffersAsync();
    }

    /// <summary>
    /// The authority ticket plus what the authority never saw: the draft's buyback lines and its gem purchase lines, priced by the
    /// backend offers. Without either, the authority ticket is persisted as it is.
    /// </summary>
    private MerchantTradeTicket BuildTicketToPersist(MerchantTradeTicket authorityTicket)
    {
        List<MerchantPricedTradeLine> gemLines = BuildDraftGemPurchaseLines();
        string weekId = gemLines.Count > 0 ? _gemOffers.WeekId : WeekIdOfStockLimitedLines(authorityTicket.Purchases);
        if (_draft.Buybacks.Count == 0 && gemLines.Count == 0 && string.IsNullOrEmpty(weekId)) return authorityTicket;

        var purchases = new List<MerchantPricedTradeLine>(authorityTicket.Purchases);
        purchases.AddRange(gemLines);
        return new MerchantTradeTicket(
            authorityTicket.TransactionId,
            purchases,
            authorityTicket.Sales,
            _draft.Buybacks.Count > 0 ? BuildDraftBuybackTicketLines() : authorityTicket.Buybacks,
            weekId);
    }

    /// <summary>The week of the loaded stock when the lines buy an offer limited by it, so a stale view is answered with ROTATION_EXPIRED.</summary>
    private string WeekIdOfStockLimitedLines(IReadOnlyList<MerchantPricedTradeLine> purchases)
    {
        if (_stockOfferSource == null || string.IsNullOrEmpty(_stockOffers.WeekId)) return null;
        foreach (MerchantPricedTradeLine line in purchases)
            if (IsLimitedByBackendStock(line.LootId)) return _stockOffers.WeekId;
        return null;
    }

    /// <summary>Whether a purchase line of the ticket is an offer of the loaded backend book (a gem or the weekly necklace).</summary>
    private bool BuysBackendOffer(MerchantTradeTicket ticket)
    {
        foreach (MerchantPricedTradeLine line in ticket.Purchases)
            if (_gemOffers.Contains(line.LootId)) return true;
        return false;
    }

    private IReadOnlyList<MerchantTradeLine> SplitAuthorityPurchases(out bool hasGemPurchases)
    {
        hasGemPurchases = false;
        for (int i = 0; i < _draft.Purchases.Count; i++)
        {
            if (_gemOffers.Contains(_draft.Purchases[i].LootId))
            {
                hasGemPurchases = true;
                break;
            }
        }

        if (!hasGemPurchases) return _draft.Purchases;
        var lines = new List<MerchantTradeLine>(_draft.Purchases.Count);
        foreach (MerchantTradeLine line in _draft.Purchases)
            if (!_gemOffers.Contains(line.LootId)) lines.Add(line);
        return lines;
    }

    private List<MerchantPricedTradeLine> BuildDraftGemPurchaseLines()
    {
        var lines = new List<MerchantPricedTradeLine>();
        foreach (MerchantTradeLine line in _draft.Purchases)
            if (_gemOffers.TryGet(line.LootId, out MerchantGemOffer offer))
                lines.Add(new MerchantPricedTradeLine(line.LootId, line.Amount, offer.BuyPrice));
        return lines;
    }

    /// <summary>
    /// Loads the gem offers of the backend shop state. A failed load shows the shop without gem offers and a short notice; it never
    /// blocks the rest of the shop. A later load supersedes an earlier one that is still in flight.
    /// </summary>
    private async Task RefreshGemOffersAsync()
    {
        if (_gemOfferSource == null || _disposed) return;
        int version = ++_gemLoadVersion;
        MerchantGemOfferLoad load;
        try
        {
            load = await _gemOfferSource.LoadAsync();
        }
        catch (Exception exception)
        {
            UnityEngine.Debug.LogWarning($"[TownMerchantTradeSession] The gem offers could not be loaded: {exception.Message}");
            load = new MerchantGemOfferLoad(false, MerchantGemOfferBook.Empty);
        }

        if (_disposed || version != _gemLoadVersion) return;
        _gemOffers = load.Success ? load.Book : MerchantGemOfferBook.Empty;
        _gemNotice = load.Success ? string.Empty : GemOffersUnavailableNotice;
        Refresh();
    }

    /// <summary>
    /// Loads the General merchant's weekly stock of the player. A failed load leaves an empty book, so the finite offers are blocked
    /// (never sold on the shared value) while the unlimited consumables stay purchasable; the next opening or trade loads it again.
    /// A later load supersedes an earlier one that is still in flight.
    /// </summary>
    private async Task RefreshStockOffersAsync()
    {
        if (_stockOfferSource == null || _disposed) return;
        int version = ++_stockLoadVersion;
        MerchantStockOfferLoad load;
        try
        {
            load = await _stockOfferSource.LoadAsync();
        }
        catch (Exception exception)
        {
            UnityEngine.Debug.LogWarning($"[TownMerchantTradeSession] The weekly stock could not be loaded: {exception.Message}");
            load = new MerchantStockOfferLoad(false, MerchantStockOfferBook.Empty);
        }

        if (_disposed || version != _stockLoadVersion) return;
        _stockOffers = load.Success ? load.Book : MerchantStockOfferBook.Empty;
        _stockOffersLoaded = load.Success;
        _stockNotice = load.Success ? string.Empty : StockOffersUnavailableNotice;
        Refresh();
    }

    private const string StockOffersUnavailableNotice =
        "No se pudo cargar tu stock semanal. Las ofertas con cupo semanal no están disponibles; cierra el mercader y vuelve a abrirlo para reintentar.";

    /// <summary>Whether an offering has a weekly stock per player that only the loaded backend state can tell.</summary>
    private bool IsLimitedByBackendStock(LootId lootId)
    {
        if (_stockOfferSource == null) return false;
        if (_stockOffers.TryGet(lootId, out MerchantStockOffer offer) && !offer.IsUnlimited) return true;
        IReadOnlyList<MerchantStockItem> stock = _endpoint.Stock;
        for (int i = 0; stock != null && i < stock.Count; i++)
            if (stock[i].BackendWeeklyStock && stock[i].Item != null && stock[i].Item.Id == lootId.Value) return true;
        return false;
    }

    /// <summary>
    /// Units that can still be bought: the player's remaining weekly stock for an offering the backend limits (zero while it is unknown),
    /// the merchant's own stock for everything else.
    /// </summary>
    private int AvailableStock(LootId lootId)
    {
        if (_stockOfferSource != null)
        {
            if (_stockOffers.TryGet(lootId, out MerchantStockOffer offer)) return offer.RemainingStock;
            if (IsLimitedByBackendStock(lootId)) return 0;
        }

        return _endpoint.GetAvailableStock(lootId);
    }

    private const string GemOffersUnavailableNotice = "No se pudieron cargar las ofertas del Arcanista. Cierra el mercader y vuelve a abrirlo para reintentar.";

    /// <summary>
    /// Reports the real outcome of a pending trade this session no longer uses: persisted when the
    /// confirmed profile holds its receipt, otherwise not persisted, which is final because only
    /// the in-flight request is ever persisted. The current request is left alone.
    /// </summary>
    public void HandlePendingTrade(Guid requestId, ShopTransactionId transactionId)
    {
        if (_disposed || _draft.RequestId == requestId)
        {
            return;
        }

        _endpoint.ReportTradeOutcome(requestId, transactionId, _shopService.IsTradeApplied(_profileId, transactionId));
    }

    private void OnAuthorityChanged()
    {
        if (_draft.IsInFlight && !_persisting)
        {
            AbandonSubmission();
        }

        // Reports sent to the previous authority may be lost; the replicated records remain.
        _endpoint.RequestPendingTrades(_profileId);
    }

    private void AbandonSubmission()
    {
        _draft.MarkSubmissionRejectedOrFailed();
        Complete(MerchantTransactionResult.NoResponse);
    }

    private void Complete(MerchantTransactionResult result)
    {
        Refresh();
        TradeCompleted?.Invoke(result);
    }

    private bool Edit(bool changed)
    {
        if (_disposed || !changed)
        {
            return changed;
        }

        if (_unansweredRequestId.HasValue && _draft.RequestId != _unansweredRequestId)
        {
            // The edit discarded a sent request, so it can no longer be persisted: resolve it now
            // instead of holding its reservation until the next session.
            _unansweredRequestId = null;
            _endpoint.RequestPendingTrades(_profileId);
        }

        Refresh();
        return changed;
    }

    private void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        _presentedBuildLocked = IsBuildLocked;
        Current = BuildViewModel();
        _present(Current);
    }

    private bool TryCalculatePreview(out MerchantTradePreview preview, out IReadOnlyList<LootEntry> inventory, out long currency)
    {
        preview = null;
        currency = 0;
        if (_endpoint.Catalog == null || !_inventory.TryGetLootContent(out inventory))
        {
            inventory = null;
            return false;
        }

        currency = _readCurrency();
        if (currency < 0)
        {
            return false;
        }

        try
        {
            preview = MerchantTradePreview.Calculate(
                inventory, _inventory.SlotCapacity, currency, _draft, AvailableStock, _endpoint.Catalog, _buybackLedger,
                _endpoint.MerchantType, _isDemandItem, _gemOffers);
            return true;
        }
        catch (ArgumentException)
        {
            // An invalid confirmed Inventory never allows a confirmation.
            return false;
        }
    }

    private MerchantShopViewModel BuildViewModel()
    {
        if (!TryCalculatePreview(out MerchantTradePreview preview, out IReadOnlyList<LootEntry> inventory, out long currency))
        {
            return MerchantShopViewModel.Unavailable;
        }

        bool canEdit = !_draft.IsInFlight;
        DateTime nextRotationUtc = GetNextWeeklyRotationUtc(_utcNow());
        TimeSpan remaining = nextRotationUtc - _utcNow();
        string countdownStr = remaining.TotalSeconds > 0 ? $"{remaining.Days}d {remaining.Hours}h {remaining.Minutes}m" : "Rotando…";

        return new MerchantShopViewModel(
            isAvailable: true,
            currency,
            preview.ProjectedCurrency,
            preview.PurchaseTotal,
            preview.SaleTotal,
            preview.Balance,
            preview.ConfirmedOccupiedSlots,
            preview.ProjectedOccupiedSlots,
            preview.SlotCapacity,
            hasDraft: !_draft.IsEmpty,
            _draft.IsInFlight,
            preview.CanConfirm && !_presentedBuildLocked,
            preview.Blocks,
            BuildMerchantRows(canEdit, preview),
            BuildInventoryRows(inventory, canEdit),
            _endpoint.MerchantType,
            rotationCountdown: countdownStr,
            notice: string.IsNullOrEmpty(_gemNotice) ? _stockNotice : _gemNotice);
    }

    public static DateTime GetNextWeeklyRotationUtc(DateTime utcNow)
    {
        int daysUntilMonday = ((int)DayOfWeek.Monday - (int)utcNow.DayOfWeek + 7) % 7;
        if (daysUntilMonday == 0)
        {
            daysUntilMonday = 7;
        }
        DateTime nextMonday = utcNow.Date.AddDays(daysUntilMonday);
        return new DateTime(nextMonday.Year, nextMonday.Month, nextMonday.Day, 0, 0, 0, DateTimeKind.Utc);
    }

    private IReadOnlyList<MerchantShopRowViewModel> BuildMerchantRows(bool canEdit, MerchantTradePreview preview)
    {
        var rows = new List<MerchantShopRowViewModel>();
        IReadOnlyList<MerchantStockItem> stock = _endpoint.Stock;
        for (int i = 0; stock != null && i < stock.Count; i++)
        {
            LootDefinition definition = stock[i].Item;
            if (definition == null || string.IsNullOrWhiteSpace(definition.Id))
            {
                continue;
            }

            if (!MerchantSpecializationPolicy.IsAllowedToBuyFromMerchant(_endpoint.MerchantType, definition))
            {
                continue;
            }

            var lootId = new LootId(definition.Id);
            // A backend-limited offering the loaded state does not list is not on sale this week (the backend rotates two of the three
            // utilities); while the state is unknown it stays listed, unavailable.
            if (_stockOffersLoaded && !_stockOffers.TryGet(lootId, out _) && IsLimitedByBackendStock(lootId)) continue;
            int available = AvailableStock(lootId);
            int draftAmount = FindAmount(_draft.Purchases, lootId);
            int limit = available == MerchantStockItem.UnlimitedQuantity ? MerchantShopRowViewModel.UnlimitedDraftAmount : available;
            rows.Add(new MerchantShopRowViewModel(
                definition,
                lootId,
                isMerchantStock: true,
                definition.BuyValuePerUnit,
                available,
                draftAmount,
                (long)definition.BuyValuePerUnit * draftAmount,
                canAdd: canEdit && definition.BuyValuePerUnit > 0 && draftAmount < limit,
                maxDraftAmount: Math.Max(limit, draftAmount),
                isWeekly: IsLimitedByBackendStock(lootId)));
        }

        AddGemOfferRows(rows, canEdit, preview);

        if (_buybackLedger != null)
        {
            foreach (MerchantBuybackEntry entry in _buybackLedger.Entries)
            {
                if (!_endpoint.Catalog.TryGet(entry.LootId.Value, out LootDefinition definition) || definition == null)
                    continue;
                int draftAmount = _draft.GetBuybackAmount(entry.EntryId);
                rows.Add(new MerchantShopRowViewModel(definition, entry.LootId, true,
                    entry.UnitPrice, entry.Amount, draftAmount, entry.UnitPrice * draftAmount,
                    canEdit && (_buybackService != null || _shopService != null),
                    Math.Max(entry.Amount, draftAmount), entry.EntryId));
            }
        }
        return rows;
    }

    /// <summary>
    /// One row per backend gem offer, in the server's order. What can still be added is the smaller of the remaining weekly stock and
    /// the free slots (each gem takes one), counting the gems already in the draft.
    /// </summary>
    private void AddGemOfferRows(List<MerchantShopRowViewModel> rows, bool canEdit, MerchantTradePreview preview)
    {
        int freeSlots = Math.Max(0, preview.SlotCapacity - preview.ProjectedOccupiedSlots);
        AddOfferRows(rows, _gemOffers.Offers, canEdit, freeSlots);
        // The weekly necklace is listed after the gems, with the same weekly mark and stock text (Doc 23 section 5.4.1).
        AddOfferRows(rows, _gemOffers.NecklaceOffers, canEdit, freeSlots);
    }

    private void AddOfferRows(List<MerchantShopRowViewModel> rows, IReadOnlyList<MerchantGemOffer> offers, bool canEdit, int freeSlots)
    {
        foreach (MerchantGemOffer offer in offers)
        {
            if (!_endpoint.Catalog.TryGet(offer.LootId.Value, out LootDefinition definition) || definition == null) continue;

            int draftAmount = FindAmount(_draft.Purchases, offer.LootId);
            int limit = Math.Min(offer.RemainingStock, draftAmount + freeSlots);
            rows.Add(new MerchantShopRowViewModel(
                definition,
                offer.LootId,
                isMerchantStock: true,
                offer.BuyPrice,
                offer.RemainingStock,
                draftAmount,
                (long)offer.BuyPrice * draftAmount,
                canAdd: canEdit && draftAmount < limit,
                maxDraftAmount: Math.Max(limit, draftAmount),
                isWeekly: offer.IsRotating));
        }
    }

    private IReadOnlyList<MerchantShopRowViewModel> BuildInventoryRows(IReadOnlyList<LootEntry> inventory, bool canEdit)
    {
        var rows = new List<MerchantShopRowViewModel>();
        foreach (LootEntry entry in inventory)
        {
            AddInventoryRow(rows, entry.LootId, entry.Amount, canEdit, inventory);
        }

        // Sale lines whose units are no longer owned stay visible so they can be removed.
        foreach (MerchantTradeLine sale in _draft.Sales)
        {
            if (FindRow(rows, sale.LootId) < 0)
            {
                AddInventoryRow(rows, sale.LootId, owned: 0, canEdit, inventory);
            }
        }

        return rows;
    }

    private void AddInventoryRow(List<MerchantShopRowViewModel> rows, LootId lootId, int owned, bool canEdit, IReadOnlyList<LootEntry> inventory)
    {
        if (!_endpoint.Catalog.TryGet(lootId.Value, out LootDefinition definition) || definition == null)
        {
            return;
        }

        int draftAmount = FindAmount(_draft.Sales, lootId);
        bool isAllowedToSell = MerchantSpecializationPolicy.IsAllowedToSellToMerchant(_endpoint.MerchantType, definition);
        bool isDemand = _isDemandItem != null && _isDemandItem(lootId);
        // The price is the one of the entry the sale will send (the lowest slot), like the backend pays it.
        StashItem saleEntry = MerchantSalePricing.TryFindSaleEntry(inventory, lootId, out StashItem found) ? found : new StashItem(lootId, 1);
        int unitSellPrice = MerchantSalePricing.UnitSellValue(definition, saleEntry, isDemand);

        rows.Add(new MerchantShopRowViewModel(
            definition,
            lootId,
            isMerchantStock: false,
            unitSellPrice,
            owned,
            draftAmount,
            (long)unitSellPrice * draftAmount,
            canAdd: canEdit && isAllowedToSell && unitSellPrice > 0 && draftAmount < owned,
            maxDraftAmount: Math.Max(owned, draftAmount),
            buybackEntryId: null,
            isDemand: isDemand));
    }

    private static int FindRow(List<MerchantShopRowViewModel> rows, LootId lootId)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].LootId == lootId)
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindAmount(IReadOnlyList<MerchantTradeLine> lines, LootId lootId)
    {
        foreach (MerchantTradeLine line in lines)
        {
            if (line.LootId == lootId)
            {
                return line.Amount;
            }
        }

        return 0;
    }

    private static MerchantTransactionResult MapPersistenceResult(StashOperationResult result)
    {
        return result switch
        {
            StashOperationResult.Success => MerchantTransactionResult.Success,
            StashOperationResult.AlreadyApplied => MerchantTransactionResult.AlreadyApplied,
            StashOperationResult.PersistenceFailed => MerchantTransactionResult.PersistenceFailed,
            StashOperationResult.RotationExpired => MerchantTransactionResult.RotationExpired,
            StashOperationResult.StockExhausted => MerchantTransactionResult.StockExhausted,
            StashOperationResult.InventoryFull => MerchantTransactionResult.InventoryFull,
            StashOperationResult.InventoryMigrationRequired => MerchantTransactionResult.MigrationRequired,
            StashOperationResult.ItemNotOffered => MerchantTransactionResult.ItemNotOffered,
            _ => MerchantTransactionResult.RejectedByProfile
        };
    }
}
