using System;
using System.Threading.Tasks;
using Grimhold.Backend;
using UnityEngine;

/// <summary>
/// Remote-first shop persistence boundary: dry run, await backend acknowledgement, then commit
/// the local receipt and revision. No automatic retries, including revision conflicts.
/// A lost transport response can hide a persisted trade; reconciliation converges the profile and
/// the backend receipt makes a later retry with the same transaction id safe while it is within the
/// newest 64 receipts; an older id is rejected with TRANSACTION_RETENTION_EXCEEDED, never re-applied.
/// </summary>
public sealed class RemoteShopTransactionService : MonoBehaviour, IShopTransactionService, IBuybackService
{
    // One infrastructure seam for the complete atomic ticket; buyback remains separate.
    public delegate Task<(bool success, ShopTransactionResult data, BackendError error)> BackendCall(
        ShopTradeRequest request);

    public delegate Task<(bool success, ShopTransactionResult data, BackendError error)> BuybackBackendCall(
        string transactionId, string entryId, int amount, int expectedRevision);

    private BuybackBackendCall _buybackBackend;
    private BuybackLedger _buybackLedger;
    private LocalProfileStore _store;
    private BackendCall _backend;
    private Func<Task<bool>> _reconcile;

    public void Initialize(LocalProfileStore store, LocalProfilePersistenceConfiguration localConfig,
        ProfileReconciliationService reconciliationService, BuybackLedger ledger = null)
    {
        if (reconciliationService == null) throw new ArgumentNullException(nameof(reconciliationService));
        BackendConfiguration config = BackendConfigurationProvider.Resolve();
        if (config == null)
        {
            Debug.LogError("[RemoteShopTransactionService] BackendConfiguration is missing; commerce is unavailable.");
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _backend = null;
            return;
        }

        Initialize(store, request => InventoryClient.ShopTradeAsync(config,
            ApplicationAuthContext.Instance?.Token, request), reconciliationService.ReconcileAsync);
        if (ledger != null)
            InitializeBuyback(ledger, (transactionId, entryId, amount, revision) =>
                InventoryClient.ShopBuybackAsync(config, ApplicationAuthContext.Instance?.Token,
                    transactionId, entryId, amount, revision));
    }

    private static int ResolveSaleSlot(LocalProfileStore store, LootId id)
    {
        var items = store.GetLoadout();
        int index = ProfileInventoryRules.FindIndex(items, id);
        return index < 0 ? -1 : items[index].Slot;
    }

    /// <summary>Explicit infrastructure injection, also used by deterministic tests.</summary>
    public void Initialize(LocalProfileStore store, BackendCall backend, Func<Task<bool>> reconcile)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _reconcile = reconcile ?? throw new ArgumentNullException(nameof(reconcile));
    }

    public void InitializeBuyback(BuybackLedger ledger, BuybackBackendCall backend)
    {
        _buybackLedger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _buybackBackend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public async Task<StashOperationResult> ExecuteBuybackAsync(ProfileId profileId, MerchantBuybackRequest request)
    {
        if (_store == null || !_store.IsAvailable || _buybackBackend == null || !SupportsInventorySchema()) return StashOperationResult.PersistenceFailed;
        if (string.IsNullOrWhiteSpace(request.EntryId) || request.UnitPrice < 0 || request.Amount < 1 ||
            (request.UnitPrice > 0 && request.Amount > long.MaxValue / request.UnitPrice))
            return StashOperationResult.InvalidInventory;
        var localResult = _store.EvaluateBuyback(profileId, request.TransactionId, request.LootId,
            request.Amount, request.Amount * request.UnitPrice);
        if (localResult != StashOperationResult.Success) return localResult;

        (bool success, ShopTransactionResult data, BackendError error) response;
        try
        {
            response = await _buybackBackend(request.TransactionId.ToString(), request.EntryId,
                request.Amount, _store.RemoteRevision);
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[RemoteShopTransactionService] Backend outcome unknown: {exception.Message}");
            _ = ReconcileSafelyAsync();
            return StashOperationResult.PersistenceFailed;
        }
        if (response.success)
        {
            try
            {
                var committed = _store.ApplyBuybackAcknowledgement(profileId, request.TransactionId, response.data);
                _buybackLedger.Replace(response.data.buyback);
                if (committed != StashOperationResult.Success && committed != StashOperationResult.AlreadyApplied)
                {
                    Debug.LogError($"[RemoteShopTransactionService] Backend persisted buyback but local commit failed ({committed}); reconciling.");
                    _ = ReconcileSafelyAsync();
                }
            }
            catch (Exception exception)
            {
                Debug.LogError($"[RemoteShopTransactionService] Backend persisted buyback but local persistence threw: {exception.Message}");
                _ = ReconcileSafelyAsync();
            }
            return StashOperationResult.Success;
        }
        if (response.error.error == BackendErrorUtility.Unauthorized)
        {
            ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            return StashOperationResult.PersistenceFailed;
        }
        _ = ReconcileSafelyAsync();
        bool backendUnitBuyback = MerchantTradeTicket.IsBackendInventoryUnit(request.LootId, _store.LootCatalog);
        return response.error.error switch
        {
            "RESERVATION_PENDING" => StashOperationResult.ReservationPending,
            "INVENTORY_FULL" when backendUnitBuyback => StashOperationResult.InventoryFull,
            "INVENTORY_MIGRATION_REQUIRED" when backendUnitBuyback => StashOperationResult.InventoryMigrationRequired,
            "BUYBACK_ENTRY_NOT_FOUND" or "INSUFFICIENT_BUYBACK_UNITS" or "INSUFFICIENT_FUNDS" or
                "REVISION_CONFLICT" or "VALIDATION_FAILED" or "TRANSACTION_RETENTION_EXCEEDED" => StashOperationResult.InvalidInventory,
            _ => StashOperationResult.PersistenceFailed
        };
    }

    public async Task<StashOperationResult> ExecuteTradeAsync(ProfileId profileId, MerchantTradeTicket ticket)
    {
        if (_store == null || !_store.IsAvailable || _backend == null || !SupportsInventorySchema()) return StashOperationResult.PersistenceFailed;
        if (!profileId.IsValid || _store.ProfileId != profileId || ticket == null)
            return StashOperationResult.InvalidInventory;
        StashOperationResult localResult = _store.EvaluateTrade(profileId, ticket);
        if (localResult != StashOperationResult.Success) return localResult;

        var purchases = new ShopTradePurchaseLine[ticket.Purchases.Count];
        for (int i = 0; i < purchases.Length; i++)
        {
            var line = ticket.Purchases[i];
            purchases[i] = new ShopTradePurchaseLine { lootId = line.LootId.Value, amount = line.Amount };
        }
        var sales = new ShopTradeSaleLine[ticket.Sales.Count];
        for (int i = 0; i < sales.Length; i++)
        {
            var line = ticket.Sales[i];
            sales[i] = new ShopTradeSaleLine
            {
                lootId = line.LootId.Value, amount = line.Amount,
                sourceSlot = ResolveSaleSlot(_store, line.LootId)
            };
        }
        ShopTradeBuybackLine[] buybacks = null;
        if (ticket.Buybacks != null && ticket.Buybacks.Count > 0)
        {
            buybacks = new ShopTradeBuybackLine[ticket.Buybacks.Count];
            for (int i = 0; i < buybacks.Length; i++)
            {
                var line = ticket.Buybacks[i];
                buybacks[i] = new ShopTradeBuybackLine { entryId = line.EntryId, amount = line.Amount };
            }
        }
        (bool success, ShopTransactionResult data, BackendError error) response;
        try
        {
            // Deliberately preserve Unity's synchronization context for all store/UI consumers.
            response = await _backend(new ShopTradeRequest
            {
                transactionId = ticket.TransactionId.ToString(),
                expectedRevision = _store.RemoteRevision,
                purchases = purchases,
                sales = sales,
                buybacks = buybacks,
                // The week of the state the gem offers came from: a stale view is answered with ROTATION_EXPIRED.
                weekId = string.IsNullOrEmpty(ticket.GemWeekId) ? null : ticket.GemWeekId
            });
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[RemoteShopTransactionService] Backend outcome unknown: {exception.Message}");
            _ = ReconcileSafelyAsync();
            return StashOperationResult.PersistenceFailed;
        }

        if (response.success)
        {
            try
            {
                // A legacy response may prove a durable trade whose local receipt was skipped
                // during cache recovery. Its advisory ticket cannot prove whether hydration
                // already copied the reward: reconcile, never apply that ticket a second time.
                if (_store.InventorySchemaVersion == 2 && response.data.alreadySecured)
                {
                    await ReconcileSafelyAsync();
                    return StashOperationResult.Success;
                }
                // V3/V4 equipment and gem identities and gem-inclusive totals belong to the backend.
                // Hydrate the acknowledged aggregate and receipt in one commit, not a local re-plan.
                StashOperationResult committed = ApplicationStashServiceBootstrapper.IsInstanceSchema(_store.InventorySchemaVersion)
                    ? _store.ApplyBuybackAcknowledgement(profileId, ticket.TransactionId, response.data)
                    : _store.TryCommitTrade(profileId, ticket);
                if (_store.InventorySchemaVersion == 2) _store.SetRemoteRevision(response.data.revision);
                _buybackLedger?.Replace(response.data.buyback);
                if ((committed != StashOperationResult.Success && committed != StashOperationResult.AlreadyApplied) ||
                    _store.RemoteRevision != response.data.revision)
                {
                    Debug.LogError($"[RemoteShopTransactionService] Backend persisted trade {ticket.TransactionId.Value:N} but local commit/revision save failed ({committed}); reconciling.");
                    _ = ReconcileSafelyAsync();
                }
            }
            catch (Exception exception)
            {
                Debug.LogError($"[RemoteShopTransactionService] Backend persisted trade {ticket.TransactionId.Value:N} but local persistence threw: {exception.Message}");
                _ = ReconcileSafelyAsync();
            }
            // Includes alreadySecured: backend persistence is authoritative even if the cache failed.
            // Reporting failure here would incorrectly release stock for a durable transaction.
            return StashOperationResult.Success;
        }

        if (response.error.error == BackendErrorUtility.Unauthorized)
        {
            ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            return StashOperationResult.PersistenceFailed;
        }

        Debug.LogWarning($"[RemoteShopTransactionService] Backend rejected trade {ticket.TransactionId.Value:N}: " +
                         $"{response.error.error} {response.error.message}");
        _ = ReconcileSafelyAsync();
        // Space, migration and offer rejections of a trade that buys or buys back gems or necklaces (the units the backend issues from its offers) get their own results; any other trade keeps its mapping. A weekly
        // stock per player limits gems and the General merchant's finite offers alike (TASK-365), so any trade that buys can run out of it.
        bool backendUnitTrade = ticket.HasBackendInventoryLines(_store.LootCatalog);
        bool buys = ticket.Purchases.Count > 0;
        return response.error.error switch
        {
            "RESERVATION_PENDING" => StashOperationResult.ReservationPending,
            "ROTATION_EXPIRED" => StashOperationResult.RotationExpired,
            "STOCK_EXHAUSTED" when buys => StashOperationResult.StockExhausted,
            "INVENTORY_FULL" when backendUnitTrade => StashOperationResult.InventoryFull,
            "INVENTORY_MIGRATION_REQUIRED" when backendUnitTrade => StashOperationResult.InventoryMigrationRequired,
            "ITEM_NOT_OFFERED" when backendUnitTrade => StashOperationResult.ItemNotOffered,
            "INSUFFICIENT_FUNDS" or "INSUFFICIENT_ITEMS" or "ITEM_NOT_SELLABLE" or "ITEM_NOT_OFFERED" or
                "REVISION_CONFLICT" or "VALIDATION_FAILED" or "TRANSACTION_RETENTION_EXCEEDED" => StashOperationResult.InvalidInventory,
            _ => StashOperationResult.PersistenceFailed
        };
    }

    private bool SupportsInventorySchema()
    {
        int schema = _store.InventorySchemaVersion;
        if (ApplicationStashServiceBootstrapper.SupportsSlots(schema)) return true;
        Debug.LogWarning($"[RemoteShopTransactionService] Unsupported inventory schema version {schema}; commerce requires schema 2, 3 or 4.");
        return false;
    }

    private async Task ReconcileSafelyAsync()
    {
        try
        {
            if (!await _reconcile()) Debug.LogWarning("[RemoteShopTransactionService] Reconciliation failed.");
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[RemoteShopTransactionService] Reconciliation failed: {exception.Message}");
        }
    }

    public bool IsTradeApplied(ProfileId profileId, ShopTransactionId transactionId) =>
        _store != null && _store.IsTradeApplied(profileId, transactionId);
}
