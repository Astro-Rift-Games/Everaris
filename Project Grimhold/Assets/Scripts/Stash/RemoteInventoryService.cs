using System.Threading.Tasks;
using UnityEngine;
using Grimhold.Backend;

/// <summary>
/// Handles backend synchronization for the stash/loadout inventory system.
/// Intended to be called by Presenters before applying local state changes.
/// </summary>
public class RemoteInventoryService : MonoBehaviour, IRemoteInventoryService, ISlotRemoteInventoryService, IRemoteGemInstallService, IRemoteGemOperationService, IRemoteBulkTransferService, IRemoteUpgradeService
{
    /// <summary>Serialized with every other inventory mutation; the coordinator applies the snapshot atomically.</summary>
    public async Task<(bool success, UpgradeItemResult data, BackendError error)> UpgradeItemAsync(UpgradeItemRequest request)
    {
        if (string.IsNullOrEmpty(AuthToken))
            return (false, default, new BackendError { error = "UNAUTHORIZED" });
        await _mutationLock.WaitAsync();
        try
        {
            if (_store == null || !ApplicationStashServiceBootstrapper.IsInstanceSchema(_store.InventorySchemaVersion) || _store.RequiresEquipmentHydration)
                return (false, default, new BackendError { error = "INVENTORY_MIGRATION_REQUIRED" });
            var result = await InventoryClient.UpgradeItemAsync(_backendConfig, AuthToken, request);
            if (!result.success && result.error.error == BackendErrorUtility.Unauthorized)
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            return result;
        }
        finally { _mutationLock.Release(); }
    }

    public async Task<(bool success, MoveItemResult data, BackendError error)> InstallGemAsync(InstallGemRequest request)
    {
        if (string.IsNullOrEmpty(AuthToken))
            return (false, default, new BackendError { error = "UNAUTHORIZED" });
        await _mutationLock.WaitAsync();
        try
        {
            if (_store == null || !ApplicationStashServiceBootstrapper.IsInstanceSchema(_store.InventorySchemaVersion) || _store.RequiresEquipmentHydration)
                return (false, default, new BackendError { error = "INVENTORY_MIGRATION_REQUIRED" });
            var result = await InventoryClient.InstallGemAsync(_backendConfig, AuthToken, request);
            if (!result.success && result.error.error == BackendErrorUtility.Unauthorized)
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            // No revision-only commit: the coordinator applies both authoritative lists atomically.
            return result;
        }
        finally { _mutationLock.Release(); }
    }

    public Task<(bool success, GemOperationResult data, BackendError error)> FuseGemsAsync(FuseGemsRequest request) =>
        RunGemOperationAsync(() => InventoryClient.FuseGemsAsync(_backendConfig, AuthToken, request));

    public Task<(bool success, GemOperationResult data, BackendError error)> ExtractGemsAsync(GemPieceOperationRequest request) =>
        RunGemOperationAsync(() => InventoryClient.ExtractGemsAsync(_backendConfig, AuthToken, request));

    public Task<(bool success, GemOperationResult data, BackendError error)> RemoveGemsAsync(GemPieceOperationRequest request) =>
        RunGemOperationAsync(() => InventoryClient.RemoveGemsAsync(_backendConfig, AuthToken, request));

    public Task<(bool success, GemOperationResult data, BackendError error)> ImbueGemAsync(ImbueGemRequest request) =>
        RunGemOperationAsync(() => InventoryClient.ImbueGemAsync(_backendConfig, AuthToken, request));

    /// <summary>Same guards as <see cref="InstallGemAsync"/>; the coordinator applies the authoritative snapshot atomically.</summary>
    private async Task<(bool success, GemOperationResult data, BackendError error)> RunGemOperationAsync(
        System.Func<Task<(bool success, GemOperationResult data, BackendError error)>> send)
    {
        if (string.IsNullOrEmpty(AuthToken))
            return (false, default, new BackendError { error = "UNAUTHORIZED" });
        await _mutationLock.WaitAsync();
        try
        {
            if (_store == null || !ApplicationStashServiceBootstrapper.IsInstanceSchema(_store.InventorySchemaVersion) || _store.RequiresEquipmentHydration)
                return (false, default, new BackendError { error = "INVENTORY_MIGRATION_REQUIRED" });
            var result = await send();
            if (!result.success && result.error.error == BackendErrorUtility.Unauthorized)
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            return result;
        }
        finally { _mutationLock.Release(); }
    }

    /// <summary>One revision-guarded request for Take All / Leave All; the coordinator applies both lists atomically.</summary>
    public async Task<(bool success, TransferAllResult data, BackendError error)> TransferAllAsync(bool fromStash)
    {
        if (string.IsNullOrEmpty(AuthToken))
            return (false, default, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" });
        await _mutationLock.WaitAsync();
        try
        {
            if (_store == null || !ApplicationStashServiceBootstrapper.SupportsSlots(_store.InventorySchemaVersion))
                return (false, default, new BackendError { error = "INVENTORY_MIGRATION_REQUIRED", message = "Inventory migration required" });
            var result = await InventoryClient.TransferAllAsync(_backendConfig, AuthToken, new TransferAllRequest
            {
                direction = fromStash ? "toLoadout" : "toStash", expectedRevision = _store.RemoteRevision
            });
            if (!result.success && result.error.error == BackendErrorUtility.Unauthorized)
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            // No revision-only commit: the coordinator applies the lists and revision in one local commit.
            return result;
        }
        finally { _mutationLock.Release(); }
    }

    public Task<(bool success, BackendError error)> OrderAsync(
        InventoryList list, System.Collections.Generic.IReadOnlyList<LootId> lootIds)
    {
        var slots = new System.Collections.Generic.List<int>();
        var source = list == InventoryList.Stash ? _store?.GetStash() : _store?.GetLoadout();
        if (source == null || lootIds == null) return InvalidSlotRequest();
        foreach (LootId id in lootIds)
        {
            int index = ProfileInventoryRules.FindIndex(source, id);
            if (index < 0) return InvalidSlotRequest();
            slots.Add(source[index].Slot);
        }
        return OrderSlotsAsync(list, slots);
    }

    private static Task<(bool success, BackendError error)> InvalidSlotRequest() =>
        Task.FromResult((false, new BackendError { error = "VALIDATION_FAILED", message = "Invalid inventory slots" }));

    public Task<(bool success, BackendError error)> OrderSlotsAsync(
        InventoryList list, System.Collections.Generic.IReadOnlyList<int> slots)
    {
        if ((list != InventoryList.Stash && list != InventoryList.Loadout) || slots == null) return InvalidSlotRequest();
        var order = new int[slots.Count];
        for (int i = 0; i < order.Length; i++) order[i] = slots[i];
        return MutateSlotsAsync(() => InventoryClient.OrderSlotsAsync(_backendConfig, AuthToken,
            new InventorySlotOrderRequest { list = ListName(list), slotOrder = order, expectedRevision = _store.RemoteRevision }));
    }

    public Task<(bool success, BackendError error)> TransferAsync(int sourceSlot, LootId id, int amount, bool fromStash) =>
        MutateSlotsAsync(() => fromStash
            ? InventoryClient.MoveToLoadoutAsync(_backendConfig, AuthToken, id.Value, amount, _store.RemoteRevision, sourceSlot)
            : InventoryClient.MoveToStashAsync(_backendConfig, AuthToken, id.Value, amount, _store.RemoteRevision, sourceSlot));

    public Task<(bool success, BackendError error)> MoveSlotsAsync(
        InventoryList from, int fromSlot, InventoryList to, int toSlot, LootId id)
    {
        if ((from != InventoryList.Stash && from != InventoryList.Loadout) ||
            (to != InventoryList.Stash && to != InventoryList.Loadout)) return InvalidSlotRequest();
        return MutateSlotsAsync(() => InventoryClient.MoveSlotsAsync(_backendConfig, AuthToken,
            new InventorySlotMoveRequest
            {
                fromList = ListName(from), fromSlot = fromSlot, toList = ListName(to), toSlot = toSlot,
                lootId = id.Value, expectedRevision = _store.RemoteRevision
            }));
    }

    /// <summary>Submits one revision-guarded split without retry; the coordinator applies ownership.</summary>
    public Task<(bool success, BackendError error)> SplitSlotAsync(
        InventoryList list, int sourceSlot, int amount, int destinationSlot, LootId lootId)
    {
        if (list != InventoryList.Stash && list != InventoryList.Loadout) return InvalidSlotRequest();
        return MutateSlotsAsync(() => InventoryClient.SplitSlotAsync(_backendConfig, AuthToken,
            new InventorySlotSplitRequest
            {
                list = ListName(list), sourceSlot = sourceSlot, amount = amount, destinationSlot = destinationSlot,
                lootId = lootId.Value, expectedRevision = _store.RemoteRevision
            }));
    }

    private static string ListName(InventoryList list) => list == InventoryList.Stash ? "stash" : "loadout";

    private async Task<(bool success, BackendError error)> MutateSlotsAsync(
        System.Func<Task<(bool success, MoveItemResult data, BackendError error)>> operation)
    {
        if (string.IsNullOrEmpty(AuthToken))
            return (false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" });
        await _mutationLock.WaitAsync();
        try
        {
            if (_store == null || !ApplicationStashServiceBootstrapper.SupportsSlots(_store.InventorySchemaVersion))
                return (false, new BackendError { error = "INVENTORY_MIGRATION_REQUIRED", message = "Inventory migration required" });
            var (success, data, error) = await operation();
            if (!success && error.error == BackendErrorUtility.Unauthorized)
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            if (success) _store.SetRemoteRevision(data.revision);
            return (success, error);
        }
        finally { _mutationLock.Release(); }
    }

    private int ResolveSourceSlot(LootId id, bool fromStash)
    {
        var source = fromStash ? _store?.GetStash() : _store?.GetLoadout();
        if (source == null) return -1;
        int index = ProfileInventoryRules.FindIndex(source, id);
        return index < 0 ? -1 : source[index].Slot;
    }

    private BackendConfiguration _backendConfig;
    private LocalProfileStore _store;
    /// <summary>Application-owned buy-back history; emptied when the backend accepts an expedition reservation.</summary>
    private BuybackLedger _buybackLedger;
    private readonly RemoteInventoryMutationGate _mutationLock = new RemoteInventoryMutationGate();

    /// <summary>Shared with Town writers outside this service (training weapon) so their revision reads serialize too.</summary>
    public RemoteInventoryMutationGate MutationGate => _mutationLock;

    // Use property getter for token to avoid caching it when not authenticated
    private string AuthToken => ApplicationAuthContext.Instance?.Token;

    public void Initialize(LocalProfilePersistenceConfiguration localConfig, LocalProfileStore store, BuybackLedger buybackLedger = null)
    {
        _store = store;
        _buybackLedger = buybackLedger;
        _backendConfig = BackendConfigurationProvider.ResolveOrDefault();
        Debug.Log($"[{nameof(RemoteInventoryService)}] Active BackendConfiguration: {_backendConfig.BaseUrl}");
    }

    /// <summary>
    /// Persists character progression and attribute allocations idempotently (FIX-36).
    /// Retries transient/lost-response failures with the same transactionId and expectedRevision
    /// so Unity converges to the backend's authoritative state without re-logging in or double spending.
    /// </summary>
    public async Task<(bool success, CharacterAttributesData data, BackendError error)> CommitProgressionAsync(string attributeName)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] CommitProgressionAsync: Not authenticated.");
            return (false, default, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" });
        }

        int expectedRevision = _store?.RemoteRevision ?? 0;

        var (success, result, error) = await AttributeCommitRetryCoordinator.ExecuteAsync(
            attributeName,
            expectedRevision,
            async request =>
            {
                if (string.IsNullOrEmpty(AuthToken))
                {
                    return (false, default, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" });
                }

                await _mutationLock.WaitAsync();
                try
                {
                    var attempt = await ProgressionClient.CommitProgressionAsync(_backendConfig, AuthToken, request);
                    if (!attempt.success && attempt.error.error == BackendErrorUtility.Unauthorized)
                    {
                        ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
                    }
                    return attempt;
                }
                finally
                {
                    _mutationLock.Release();
                }
            });

        if (success && _store != null)
        {
            _store.SetRemoteRevision(result.revision);
            if (result.alreadySecured)
            {
                Debug.Log($"[{nameof(RemoteInventoryService)}] Attribute spend already secured on backend " +
                          $"(attr={attributeName}, tx={result.transactionId}, rev={result.revision}). Converged without double spend.");
            }
        }

        return (success, result.characterAttributes, error);
    }

    /// <summary>
    /// One idempotent attribute respec (TASK-304). Serialized with every other mutation; the caller applies the
    /// returned snapshot atomically and reuses <paramref name="transactionId"/> when the outcome is unknown.
    /// </summary>
    public async Task<(bool success, RespecResult data, BackendError error)> RespecAsync(string transactionId, int expectedRevision)
    {
        if (string.IsNullOrEmpty(AuthToken))
            return (false, default, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" });

        await _mutationLock.WaitAsync();
        try
        {
            if (_store == null || _store.RequiresEquipmentHydration)
                return (false, default, new BackendError { error = "INVENTORY_MIGRATION_REQUIRED", message = "Equipment hydration required" });
            var result = await ProgressionClient.RespecAsync(_backendConfig, AuthToken, transactionId, expectedRevision);
            if (!result.success && result.error.error == BackendErrorUtility.Unauthorized)
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            return result;
        }
        finally
        {
            _mutationLock.Release();
        }
    }

    /// <summary>The server's respec price from the progression read, or null when it cannot be read.</summary>
    public async Task<int?> GetRespecCostAsync()
    {
        if (string.IsNullOrEmpty(AuthToken)) return null;
        var (success, data, error) = await ProgressionClient.GetProgressionAsync(_backendConfig, AuthToken);
        if (!success && error.error == BackendErrorUtility.Unauthorized)
            ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
        return success && data.respecCost >= 0 ? data.respecCost : (int?)null;
    }

    /// <summary>
    /// Persists a move from stash to loadout.
    /// </summary>
    public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId lootId, int amount) =>
        TransferAsync(ResolveSourceSlot(lootId, true), lootId, amount, true);

    /// <summary>
    /// Persists a move from loadout to stash.
    /// </summary>
    public Task<(bool success, BackendError error)> MoveToStashAsync(LootId lootId, int amount) =>
        TransferAsync(ResolveSourceSlot(lootId, false), lootId, amount, false);

    /// <summary>
    /// Persists the updated prepared equipment to the backend.
    /// </summary>
    public async Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] UpdatePreparedEquipmentAsync: Not authenticated.");
            return (false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" });
        }

        await _mutationLock.WaitAsync();
        try
        {
            if (_store == null || _store.RequiresEquipmentHydration)
                return (false, new BackendError { error = "INVENTORY_MIGRATION_REQUIRED", message = "Equipment hydration required" });
            int expectedRevision = _store.RemoteRevision;
            // Every slot id, the necklace included, comes from one mapping: an omitted key would unequip that slot on the backend.
            UpdatePreparedEquipmentRequest request = UpdatePreparedEquipmentRequest.From(
                PreparedEquipmentData.FromLoadoutIds(equipment, ""), expectedRevision);

            if (ApplicationStashServiceBootstrapper.IsInstanceSchema(_store.InventorySchemaVersion))
                request.instanceEquipment = PreparedEquipmentData.FromLoadout(equipment);
            var (success, result, error) = await InventoryClient.UpdatePreparedEquipmentAsync(_backendConfig, AuthToken, request, expectedRevision);
            if (!success && error.error == BackendErrorUtility.Unauthorized)
            {
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            }
            if (success && _store != null)
            {
                _store.SetRemoteRevision(result.revision);
            }
            return (success, error);
        }
        finally
        {
            _mutationLock.Release();
        }
    }

    /// <summary>
    /// Persists the active raid reservation. Accepting it starts the expedition (GD Doc 23 §8.3, TASK-384): the backend
    /// empties its buy-back history and its response carries none, so the local ledger is emptied once the save has
    /// succeeded, after the retries and outside the mutation gate. A failed save keeps the ledger; a launch that fails
    /// after acceptance does not bring the history back.
    /// </summary>
    public async Task<(bool success, BackendError error)> SavePendingReservationAsync(PendingLoadoutReservation reservation)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] SavePendingReservationAsync: Not authenticated.");
            return (false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" });
        }

        var outcome = await SaveReservationWithRetryAsync(reservation);
        if (outcome.success) _buybackLedger?.Clear();
        return outcome;
    }

    private Task<(bool success, BackendError error)> SaveReservationWithRetryAsync(PendingLoadoutReservation reservation)
    {
        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            await _mutationLock.WaitAsync();
            try
            {
                if (_store != null && _store.RequiresEquipmentHydration)
                    return (false, new BackendError { error = "INVENTORY_MIGRATION_REQUIRED", message = "Equipment hydration required" });
                var request = new SaveReservationRequest
                {
                    reservationId = reservation.ReservationId
                };

                var (success, result, error) = await InventoryClient.SavePendingReservationAsync(_backendConfig, AuthToken, request);
                if (!success && error.error == BackendErrorUtility.Unauthorized)
                {
                    ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
                }
                if (success && _store != null)
                {
                    _store.SetRemoteRevision(result.revision);
                }
                return (success, error);
            }
            finally
            {
                _mutationLock.Release();
            }
        }, retryRevisionConflict: true);
    }

    /// <summary>
    /// Marks the reservation admitted while preserving it for the participation outcome.
    /// </summary>
    public Task<(bool success, BackendError error)> MarkPendingReservationAdmittedAsync(string reservationId)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] MarkPendingReservationAdmittedAsync: Not authenticated.");
            return Task.FromResult((false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" }));
        }

        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            await _mutationLock.WaitAsync();
            try
            {
                var (success, result, error) = await InventoryClient.MarkPendingReservationAdmittedAsync(
                    _backendConfig, AuthToken, reservationId);
                if (!success && error.error == BackendErrorUtility.Unauthorized)
                {
                    ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
                }
                if (success && _store != null)
                {
                    _store.SetRemoteRevision(result.revision);
                }
                return (success, error);
            }
            finally
            {
                _mutationLock.Release();
            }
        }, retryRevisionConflict: true);
    }

    /// <summary>Outer rounds of the admission confirmation; each round is the 3-attempt idempotent policy.</summary>
    public const int AdmissionRetryRounds = 4;
    internal const int AdmissionRoundBaseMs = 2000;
    /// <summary>Pause between admission rounds; replaceable so tests need not wait.</summary>
    internal static System.Func<int, Task> AdmissionRoundDelayAsync = Task.Delay;

    /// <summary>
    /// Confirms the reservation admission on the backend with bounded rounds and progressive pauses.
    /// The local admission mark is cleared only on backend proof: the admit succeeded, or the backend no
    /// longer holds the reservation (NO_ACTIVE_RESERVATION). Any other failure keeps the mark so the next
    /// login retries; the reservation is never rolled back meanwhile.
    /// </summary>
    public async Task<(bool success, BackendError error)> EnsureReservationAdmittedAsync(string reservationId)
    {
        BackendError error = default;
        for (int round = 1; round <= AdmissionRetryRounds; round++)
        {
            bool success;
            (success, error) = await MarkPendingReservationAdmittedAsync(reservationId);
            if (success)
            {
                ClearAdmissionMark(reservationId);
                return (true, default);
            }

            if (error.error == "NO_ACTIVE_RESERVATION")
            {
                ClearAdmissionMark(reservationId);
                return (false, error);
            }

            if (!IsTransientAdmissionError(error) || BackendRetrySchedule.ExceedsWaitBudget(error))
                return (false, error);
            if (round == AdmissionRetryRounds) break;

            await AdmissionRoundDelayAsync(BackendRetrySchedule.DelayMilliseconds(error, round, AdmissionRoundBaseMs));
        }

        Debug.LogWarning($"[{nameof(RemoteInventoryService)}] Reservation admission not confirmed after {AdmissionRetryRounds} rounds: {error.error}. The local mark stays; login retries.");
        return (false, error);
    }

    private static bool IsTransientAdmissionError(BackendError error) =>
        BackendErrorClassifier.Classify(error.error) == BackendErrorClass.Retryable ||
        BackendErrorUtility.IsTransportFailure(error.error) ||
        error.error == "REVISION_CONFLICT";

    private void ClearAdmissionMark(string reservationId)
    {
        if (_store != null && _store.AdmissionPendingReservationId == reservationId)
            _store.TryClearReservationAdmission(reservationId);
    }

    /// <summary>
    /// Consumes the active raid reservation as a loss, without rollback.
    /// The expected id is captured across retries so a newer reservation cannot be cleared.
    /// </summary>
    public Task<(bool success, BackendError error)> ClearPendingReservationAsync(string expectedReservationId = null)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] ClearPendingReservationAsync: Not authenticated.");
            return Task.FromResult((false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" }));
        }

        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            await _mutationLock.WaitAsync();
            try
            {
                var (success, result, error) = await InventoryClient.ClearPendingReservationAsync(_backendConfig, AuthToken, expectedReservationId);
                if (!success && error.error == "EXTRACTION_RESULT_PENDING")
                {
                    Debug.LogWarning($"[{nameof(RemoteInventoryService)}] Loss clear skipped: EXTRACTION_RESULT_PENDING - {error.message}");
                }
                if (!success && error.error == BackendErrorUtility.Unauthorized)
                {
                    ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
                }
                if (success && _store != null)
                {
                    _store.SetRemoteRevision(result.revision);
                }
                return (success, error);
            }
            finally
            {
                _mutationLock.Release();
            }
        }, retryRevisionConflict: true, stopOnError: "EXTRACTION_RESULT_PENDING");
    }

    /// <summary>
    /// Rolls back the active raid reservation on the backend, restoring reserved items and equipment.
    /// </summary>
    /// <param name="expectedReservationId">
    /// When set, the backend only rolls back that reservation, so a retry that lands after a newer
    /// reservation was saved cannot undo it.
    /// </param>
    public Task<(bool success, BackendError error)> RollbackPendingReservationAsync(string expectedReservationId = null)
    {
        // A reservation confirmed locally for a raid was used: its items are gone from the profile, so a
        // backend rollback would duplicate them. Exact id only; a stale mark never blocks unrelated cleanup.
        if (!string.IsNullOrEmpty(expectedReservationId) && _store != null &&
            _store.AdmissionPendingReservationId == expectedReservationId)
        {
            return Task.FromResult((false, new BackendError
            {
                error = "RESERVATION_ADMITTED",
                message = "Reservation was used in a raid; it cannot be rolled back."
            }));
        }

        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] RollbackPendingReservationAsync: Not authenticated.");
            return Task.FromResult((false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" }));
        }

        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            await _mutationLock.WaitAsync();
            try
            {
                var (success, result, error) = await InventoryClient.RollbackPendingReservationAsync(_backendConfig, AuthToken, expectedReservationId);
                if (!success && error.error == BackendErrorUtility.Unauthorized)
                {
                    ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
                }
                if (success && _store != null)
                {
                    _store.SetRemoteRevision(result.revision);
                }
                return (success, error);
            }
            finally
            {
                _mutationLock.Release();
            }
        }, retryRevisionConflict: true);
    }

    /// <summary>
    /// Pre-start refund (FIX-95): the backend restores the admitted reservation's items and equipment
    /// while the raid has not effectively started. A repeat after a lost response is a backend no-op, so
    /// transient failures are retried with the same reservation id. RESERVATION_MISMATCH,
    /// RAID_ALREADY_STARTED, REFUND_WINDOW_EXPIRED and RESULT_ALREADY_CONSUMED are never retried by the
    /// policy; EXTRACTION_RESULT_PENDING is retryable elsewhere but final here.
    /// <c>refunded</c> is true only when the backend actually restored the reservation; a successful
    /// no-op (nothing active, for example a retry whose first attempt already refunded) reports false so
    /// the caller never restores items locally that the backend no longer owns.
    /// </summary>
    public Task<(bool success, bool refunded, BackendError error)> RefundPendingReservationAsync(string reservationId)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] RefundPendingReservationAsync: Not authenticated.");
            return Task.FromResult((false, false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" }));
        }

        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            await _mutationLock.WaitAsync();
            try
            {
                var (success, result, error) = await InventoryClient.RefundReservationAsync(_backendConfig, AuthToken, reservationId);
                if (!success && error.error == BackendErrorUtility.Unauthorized)
                {
                    ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
                }
                if (success && _store != null)
                {
                    _store.SetRemoteRevision(result.revision);
                }
                return (success, success && result.refunded, error);
            }
            finally
            {
                _mutationLock.Release();
            }
        }, retryRevisionConflict: true, stopOnError: "EXTRACTION_RESULT_PENDING");
    }

    /// <summary>
    /// Start marker (FIX-95): the Host reports that the raid reached InProgress, which closes the refund
    /// for every admitted reservation bound to it. It increments the revision of every marked participant
    /// (the response carries no revision, so this client does not track that bump), and repeating it is a
    /// backend no-op, so transient failures are retried.
    /// </summary>
    public Task<(bool success, BackendError error)> ReportRaidStartedAsync(string raidId)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] ReportRaidStartedAsync: Not authenticated.");
            return Task.FromResult((false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" }));
        }

        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            var (success, _, error) = await InventoryClient.ReportRaidStartedAsync(_backendConfig, AuthToken, raidId);
            if (!success && error.error == BackendErrorUtility.Unauthorized)
            {
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            }
            return (success, error);
        });
    }

    /// <summary>
    /// Persists the loot items from a successful raid extraction to the backend loadout.
    /// Idempotent: safe to call multiple times with the same receipt.
    /// </summary>
    public async Task<(bool success, BackendError error)> CommitExtractionAsync(
        ExtractionReceipt receipt,
        System.Collections.Generic.IReadOnlyList<StashItem> items)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] CommitExtractionAsync: Not authenticated.");
            return (false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" });
        }

        var request = new CommitExtractionRequest
        {
            raidId         = receipt.RaidId,
            resultSequence = receipt.ResultSequence,
            items          = MapToDTO(items)
        };

        var (success, result, error) = await InventoryClient.CommitExtractionAsync(_backendConfig, AuthToken, request);
        if (!success && error.error == BackendErrorUtility.Unauthorized)
        {
            ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
        }

        if (success && result.alreadySecured)
        {
            Debug.Log($"[{nameof(RemoteInventoryService)}] Extraction already secured on backend " +
                      $"(raidId={receipt.RaidId}, seq={receipt.ResultSequence}). No action needed.");
        }

        return (success, error);
    }

    public Task<(bool success, CommitExtractionUnifiedResult result, BackendError error)> CommitExtractionUnifiedAsync(
        ExtractionReceipt receipt,
        System.Collections.Generic.IReadOnlyList<StashItem> items,
        PreparedEquipmentLoadout preparedEquipment,
        long consolidatedExperience,
        int resultingLevel,
        System.Action<BackendError> onRetry = null)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] CommitExtractionUnifiedAsync: Not authenticated.");
            return Task.FromResult<(bool, CommitExtractionUnifiedResult, BackendError)>((false, default, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" }));
        }

        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            await _mutationLock.WaitAsync();
            try
            {
                var request = new CommitExtractionUnifiedRequest
                {
                    raidId         = receipt.RaidId,
                    resultSequence = receipt.ResultSequence,
                    items          = MapToDTO(items),
                    preparedEquipment = PreparedEquipmentData.FromLoadoutIds(preparedEquipment, null),
                    progression    = new ExtractionProgressionData 
                    {
                        consolidatedExperience = consolidatedExperience,
                        resultingLevel = resultingLevel
                    }
                };

                var (success, result, error) = await InventoryClient.CommitExtractionUnifiedAsync(_backendConfig, AuthToken, request);
                if (!success && error.error == BackendErrorUtility.Unauthorized)
                {
                    ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
                }

                // Extraction revision/ownership are accepted together only by the receipt-bound
                // authoritative hydration, never through an early revision-only save.
                if (success && result.alreadySecured)
                    Debug.Log($"[{nameof(RemoteInventoryService)}] Unified extraction already secured on backend " +
                              $"(raidId={receipt.RaidId}, seq={receipt.ResultSequence}). Awaiting authoritative hydration.");

                return (success, result, error);
            }
            finally
            {
                _mutationLock.Release();
            }
        }, onRetry, retryRevisionConflict: true);
    }

    public Task<(bool success, CommitDefeatUnifiedResult result, BackendError error)> CommitDefeatUnifiedAsync(
        ProgressionReceipt receipt,
        System.Action<BackendError> onRetry = null)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] CommitDefeatUnifiedAsync: Not authenticated.");
            return Task.FromResult<(bool, CommitDefeatUnifiedResult, BackendError)>((false, default, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" }));
        }

        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            await _mutationLock.WaitAsync();
            try
            {
                var request = new CommitDefeatUnifiedRequest
                {
                    raidId         = receipt.RaidId,
                    resultSequence = receipt.ResultSequence
                };

                var (success, result, error) = await InventoryClient.CommitDefeatUnifiedAsync(_backendConfig, AuthToken, request);
                if (!success)
                {
                    if (error.error == BackendErrorUtility.Unauthorized)
                    {
                        ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
                    }
                    else
                    {
                        Debug.LogError($"[{nameof(RemoteInventoryService)}] CommitDefeatUnifiedAsync failed (raidId={receipt.RaidId}, seq={receipt.ResultSequence}): Error={error.error}: {error.message}");
                    }
                }

                if (success && _store != null)
                {
                    // A pending defeat accepts revision and progression together with receipt retirement.
                    if (_store.PendingDefeatCommit == null) _store.SetRemoteRevision(result.revision);
                    if (result.alreadySecured)
                    {
                        Debug.Log($"[{nameof(RemoteInventoryService)}] Defeat progression already secured on backend " +
                                  $"(raidId={receipt.RaidId}, seq={receipt.ResultSequence}). No action needed.");
                    }
                }

                return (success, result, error);
            }
            finally
            {
                _mutationLock.Release();
            }
        }, onRetry);
    }

    public Task<(bool success, BackendError error)> PublishDefeatResultAsync(
        string raidId,
        ProfileId profileId,
        int resultSequence,
        long experienceGranted)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] PublishDefeatResultAsync: Not authenticated.");
            return Task.FromResult((false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" }));
        }

        string targetId = profileId.IsValid ? profileId.Value : "";
        string resultId = $"{raidId}:{targetId}:{resultSequence}";
        string issuedAt = System.DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var itemsDTO = System.Array.Empty<InventoryItemData>();
        var eqDTO = new PreparedEquipmentData();

        var request = new PublishExtractionResultRequest
        {
            raidId            = raidId,
            resultId          = resultId,
            resultSequence    = resultSequence,
            targetCharacterId = targetId,
            items             = itemsDTO,
            preparedEquipment = eqDTO,
            experienceGranted = experienceGranted,
            issuedAt          = issuedAt,
            hostSignature     = string.Empty
        };

        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            var (success, _, error) = await InventoryClient.PublishExtractionResultAsync(_backendConfig, AuthToken, request);
            if (!success && error.error == BackendErrorUtility.Unauthorized)
            {
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            }
            return (success, error);
        });
    }

    public Task<(bool success, BackendError error)> PublishExtractionResultAsync(
        ExtractionReceipt receipt,
        System.Collections.Generic.IReadOnlyList<StashItem> items,
        PreparedEquipmentLoadout preparedEquipment,
        long experienceGranted)
    {
        if (string.IsNullOrEmpty(AuthToken))
        {
            Debug.LogError($"[{nameof(RemoteInventoryService)}] PublishExtractionResultAsync: Not authenticated.");
            return Task.FromResult((false, new BackendError { error = "UNAUTHORIZED", message = "Not authenticated" }));
        }

        string targetId = receipt.ProfileId.IsValid ? receipt.ProfileId.Value : "";
        string resultId = $"{receipt.RaidId}:{targetId}:{receipt.ResultSequence}";
        string issuedAt = System.DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var itemsDTO = MapToDTO(items, receipt.RaidId);
        // The published result is ID-free: units carry their modifiers, never an instance ID.
        PreparedEquipmentData eqDTO = PreparedEquipmentData.FromLoadout(preparedEquipment);

        // Under Bounded Player-Host Authority (TASK-223 / SEC-223 / FIX-65), the client no longer holds
        // or uses a shared HMAC secret. The backend validates the host's JWT, raid membership,
        // and per-raid loot/experience bounds.
        string hostSignature = string.Empty;

        var request = new PublishExtractionResultRequest
        {
            raidId            = receipt.RaidId,
            resultId          = resultId,
            resultSequence    = receipt.ResultSequence,
            targetCharacterId = targetId,
            items             = itemsDTO,
            preparedEquipment = eqDTO,
            experienceGranted = experienceGranted,
            issuedAt          = issuedAt,
            hostSignature     = hostSignature
        };

        return RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(async () =>
        {
            var (success, _, error) = await InventoryClient.PublishExtractionResultAsync(_backendConfig, AuthToken, request);
            if (!success && error.error == BackendErrorUtility.Unauthorized)
            {
                ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            }
            return (success, error);
        });
    }

    private InventoryItemData[] MapToDTO(System.Collections.Generic.IReadOnlyList<StashItem> items, string currentRaidId = null) =>
        MapResultItems(items, currentRaidId);

    /// <summary>
    /// Maps published result items for this client. Provenance is emitted whenever the client speaks inventory protocol 7: the backend
    /// ignores it on stackables for a recipient below schema 7, so the decision never depends on this peer's own store schema (the Host
    /// publishes for other participants).
    /// </summary>
    internal static InventoryItemData[] MapResultItems(System.Collections.Generic.IReadOnlyList<StashItem> items, string currentRaidId) =>
        MapItemsToDto(items,
            int.Parse(InventoryProtocol.Version) >= ItemProvenance.SchemaVersion,
            currentRaidId,
            int.Parse(InventoryProtocol.Version) >= ItemProvenance.TraceabilitySchemaVersion);

    /// <summary>
    /// Maps result items to the wire. In schema 8 (<paramref name="includeTraceability"/>) stackables merge by loot id with
    /// coalesced <c>lots</c> and equipment/gems carry <c>traceability</c> (and <c>gemTraceabilities</c> on socketed equipment).
    /// Below schema 8, schema 7 provenance (<paramref name="includeProvenance"/>) splits by <c>lootId|origin|expeditionId</c>.
    /// </summary>
    internal static InventoryItemData[] MapItemsToDto(System.Collections.Generic.IReadOnlyList<StashItem> items,
        bool includeProvenance = false, string currentRaidId = null, bool includeTraceability = false)
    {
        if (items == null || items.Count == 0)
        {
            return System.Array.Empty<InventoryItemData>();
        }

        var result = new System.Collections.Generic.List<InventoryItemData>(items.Count);
        var stackableIndices = new System.Collections.Generic.Dictionary<string, int>(System.StringComparer.Ordinal);
        var stackableLotBuilders = includeTraceability
            ? new System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<LootTraceabilityLot>>()
            : null;

        for (int i = 0; i < items.Count; i++)
        {
            StashItem item = items[i];
            if (!item.IsUniqueInstance && includeTraceability && item.HasUnitTraceability)
            {
                result.Add(new InventoryItemData
                {
                    lootId = item.LootId.Value,
                    amount = item.Amount,
                    instance = new EquipmentInstanceData
                    {
                        traceability = LootTraceabilityData.FromTraceabilityOrNull(item.UnitTraceability.Value)
                    }
                });
                continue;
            }

            if (!item.IsUniqueInstance && includeTraceability && item.HasTraceabilityLots)
            {
                if (stackableIndices.TryGetValue(item.LootId.Value, out int lotTargetIdx))
                {
                    InventoryItemData merged = result[lotTargetIdx];
                    merged.amount += item.Amount;
                    result[lotTargetIdx] = merged;
                    stackableLotBuilders[lotTargetIdx].AddRange(item.TraceabilityLots);
                    continue;
                }

                var dtoV8 = new InventoryItemData
                {
                    lootId = item.LootId.Value,
                    amount = item.Amount
                };
                int newIdx = result.Count;
                stackableIndices[item.LootId.Value] = newIdx;
                stackableLotBuilders[newIdx] = new System.Collections.Generic.List<LootTraceabilityLot>(item.TraceabilityLots);
                result.Add(dtoV8);
                continue;
            }

            string origin = null, expeditionId = null, key = item.LootId.Value;
            // Items without an origin (gems and anything the extraction builder did not label) carry no provenance: the backend rejects it
            // on gems and equipment and reads its absence on a stackable as Town.
            if (!item.IsUniqueInstance && includeProvenance && !string.IsNullOrEmpty(item.Origin))
            {
                ItemProvenance.ToWire(item.Origin, item.ExpeditionId, out origin, out expeditionId);
                if (origin == ItemProvenance.WireDungeon &&
                    string.Equals(expeditionId, currentRaidId, System.StringComparison.Ordinal))
                    expeditionId = string.Empty;
                key = item.LootId.Value + "|" + origin + "|" + expeditionId;
            }

            if (!item.IsUniqueInstance && stackableIndices.TryGetValue(key, out int existingIdx))
            {
                InventoryItemData merged = result[existingIdx];
                merged.amount += item.Amount;
                result[existingIdx] = merged;
                continue;
            }

            var instanceData = EquipmentInstanceData.FromItem(item);
            LootTraceabilityData[] gemTraceabilities = null;
            if (includeTraceability && instanceData?.modifiers?.gems != null)
            {
                bool anyGemTrace = false;
                var candidate = new LootTraceabilityData[instanceData.modifiers.gems.Length];
                for (int g = 0; g < instanceData.modifiers.gems.Length; g++)
                {
                    candidate[g] = instanceData.modifiers.gems[g]?.traceability;
                    if (candidate[g] != null) anyGemTrace = true;
                }
                if (anyGemTrace) gemTraceabilities = candidate;
            }

            var dto = new InventoryItemData
            {
                lootId = item.LootId.Value,
                amount = item.Amount,
                instance = instanceData,
                origin = origin,
                expeditionId = expeditionId,
                gemTraceabilities = gemTraceabilities
            };

            if (!item.IsUniqueInstance)
            {
                stackableIndices[key] = result.Count;
            }

            result.Add(dto);
        }

        if (stackableLotBuilders != null)
        {
            foreach (var kvp in stackableLotBuilders)
            {
                InventoryItemData entry = result[kvp.Key];
                entry.lots = LootTraceabilityLotData.FromLots(LootTraceabilityLotRules.Coalesce(kvp.Value));
                result[kvp.Key] = entry;
            }
        }

        return result.ToArray();
    }
}
