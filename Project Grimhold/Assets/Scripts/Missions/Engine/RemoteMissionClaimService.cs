using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Grimhold.Backend;
using UnityEngine;

/// <summary>
/// Remote-first mission claim persistence boundary (TASK-310):
/// 1. Pre-validates local claim eligibility (state, delivery items, Stash capacity).
/// 2. Persists the claim as a pending claim in the local save BEFORE the request is sent (FIX-104 N1): its transaction id, claim key,
///    rotation window and delivery. The backend may apply the claim and consume the delivered units while the response is lost.
/// 3. Awaits backend acknowledgement for authoritative Gold credit and mission_reward telemetry, and for the post-claim lists.
/// 4. Commits the local mission claim using the exact authoritative values and clears the pending claim in the same write.
///
/// A pending claim is resumed with exactly the same request and WITHOUT checking local possession (the delivered units may already be
/// gone from a hydrated loadout): at startup, after each reconcile (with a backoff after an attempt with an unknown outcome) and when
/// the player presses Claim. A backend replay answers <c>alreadySecured</c>, which closes the contract. A definitive rejection clears
/// the pending claim without closing the contract; <c>MISSION_ALREADY_CLAIMED</c> closes it.
/// </summary>
public sealed class RemoteMissionClaimService : MonoBehaviour, IRemoteMissionClaimService
{
    public delegate Task<(bool success, ClaimMissionResult data, BackendError error)> BackendCall(
        string transactionId,
        string missionId,
        string claimKey,
        int expectedRevision);

    /// <summary>The claim call with the units delivered with it (FIX-104 I3); the backend consumes them in the same write.</summary>
    public delegate Task<(bool success, ClaimMissionResult data, BackendError error)> DeliveryBackendCall(
        string transactionId,
        string missionId,
        string claimKey,
        int expectedRevision,
        IReadOnlyList<MissionDeliveryLine> delivered);

    /// <summary>Default minimum seconds between automatic resumes of the same pending claim after an attempt with an unknown outcome.</summary>
    public const double DefaultAutoResumeBackoffSeconds = 15;

    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _nextAutoResume = new(StringComparer.Ordinal);
    private LocalProfileStore _store;
    private DeliveryBackendCall _backend;
    private Func<Task<bool>> _reconcile;
    private double _autoResumeBackoffSeconds = DefaultAutoResumeBackoffSeconds;

    public void Initialize(LocalProfileStore store, ProfileReconciliationService reconciliationService)
    {
        if (reconciliationService == null) throw new ArgumentNullException(nameof(reconciliationService));
        BackendConfiguration config = BackendConfigurationProvider.Resolve();
        if (config == null)
        {
            Debug.LogError("[RemoteMissionClaimService] BackendConfiguration is missing; authoritative mission claims are unavailable.");
            Attach(store ?? throw new ArgumentNullException(nameof(store)));
            _backend = null;
            return;
        }

        Initialize(
            store,
            (transactionId, missionId, claimKey, revision, delivered) => MissionClient.ClaimMissionAsync(
                config,
                ApplicationAuthContext.Instance?.Token,
                transactionId,
                missionId,
                claimKey,
                revision,
                delivered),
            reconciliationService.ReconcileAsync);
    }

    /// <summary>Explicit infrastructure injection, also used by deterministic EditMode tests.</summary>
    public void Initialize(LocalProfileStore store, BackendCall backend, Func<Task<bool>> reconcile,
        double autoResumeBackoffSeconds = DefaultAutoResumeBackoffSeconds)
    {
        Initialize(
            store,
            backend == null ? null : (DeliveryBackendCall)((transactionId, missionId, claimKey, revision, _) =>
                backend(transactionId, missionId, claimKey, revision)),
            reconcile,
            autoResumeBackoffSeconds);
    }

    /// <summary>Injection of a claim call that also receives the delivered units. Resumes any pending claim of the profile.</summary>
    public void Initialize(LocalProfileStore store, DeliveryBackendCall backend, Func<Task<bool>> reconcile,
        double autoResumeBackoffSeconds = DefaultAutoResumeBackoffSeconds)
    {
        Attach(store ?? throw new ArgumentNullException(nameof(store)));
        _backend = backend;
        _reconcile = reconcile;
        _autoResumeBackoffSeconds = Math.Max(0, autoResumeBackoffSeconds);
        _ = ResumePendingClaimsAsync();
    }

    private void Attach(LocalProfileStore store)
    {
        if (_store != null) _store.ProfileCommitted -= OnProfileCommitted;
        _store = store;
        _store.ProfileCommitted += OnProfileCommitted;
    }

    private void OnDestroy()
    {
        if (_store != null) _store.ProfileCommitted -= OnProfileCommitted;
    }

    /// <summary>A reconcile (or any commit) is a chance to resume a pending claim; the in-flight and backoff guards keep it from looping.</summary>
    private void OnProfileCommitted(ProfileId committedProfile)
    {
        if (_backend == null || _store == null) return;
        try
        {
            if (_store.GetMissionsWithPendingClaim().Count > 0) _ = ResumePendingClaimsAsync();
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[RemoteMissionClaimService] Automatic resume failed: {exception.Message}");
        }
    }

    public string BuildClaimKey(MissionDefinition mission)
    {
        return BuildClaimKey(mission, ResolveClaimWindowId(mission));
    }

    private string ResolveClaimWindowId(MissionDefinition mission)
    {
        if (mission != null && mission.Type == MissionType.Semanal)
        {
            return _store != null
                ? _store.GetCurrentWeeklyRotationWindow().WindowId
                : WeeklyMissionRotationEngine.ComputeWindow(DateTimeOffset.UtcNow).WindowId;
        }

        return _store != null
            ? _store.GetCurrentDailyRotationWindow().WindowId
            : DailyContractRotationEngine.ComputeWindow(DateTimeOffset.UtcNow).WindowId;
    }

    private static string BuildClaimKey(MissionDefinition mission, string windowId)
    {
        if (mission == null || !mission.MissionId.IsValid) return string.Empty;
        return mission.Type == MissionType.Unica ? mission.Id : $"{mission.Id}:{windowId}";
    }

    /// <summary>Resumes every pending claim of the profile that is not in flight and whose backoff has passed.</summary>
    public async Task ResumePendingClaimsAsync()
    {
        if (_store == null || _backend == null || !_store.IsAvailable || _store.MissionCatalog == null) return;
        // A raid reservation (pending locally or admitted) owns the loadout: the automatic resume waits for the first commit after it
        // clears (FIX-104 N8). Pressing Claim still resumes, and the hydration carries the reservation over unchanged.
        if (_store.HasActiveRaidReservation) return;
        foreach (MissionId missionId in _store.GetMissionsWithPendingClaim())
        {
            if (_inFlight.Contains(missionId.Value)) continue;
            if (_nextAutoResume.TryGetValue(missionId.Value, out DateTimeOffset next) && DateTimeOffset.UtcNow < next) continue;
            if (!_store.MissionCatalog.TryGet(missionId.Value, out MissionDefinition mission)) continue;
            PendingMissionClaim pending = _store.GetPendingClaim(missionId);
            if (pending == null) continue;
            await SendAsync(mission, pending, resumed: true);
        }
    }

    public async Task<(StashOperationResult result, string feedbackMessage)> ClaimMissionAsync(MissionDefinition mission)
    {
        if (_store == null || !_store.IsAvailable || mission == null || !mission.MissionId.IsValid)
        {
            return (StashOperationResult.InvalidInventory, "No se puede reclamar el contrato en este momento.");
        }

        if (_inFlight.Contains(mission.Id))
        {
            return (StashOperationResult.ClaimPending, "El reclamo de este contrato ya se está enviando al servidor.");
        }

        // A pending claim (a previous attempt with an unknown outcome, possibly from before a restart) is resumed with the SAME
        // request and without checking local possession: the backend may already hold it and have consumed the delivered units.
        PendingMissionClaim pending = _store.GetPendingClaim(mission.MissionId);
        if (pending != null)
        {
            if (_backend == null) return (StashOperationResult.PersistenceFailed, "El servidor de misiones no está disponible.");
            return await SendAsync(mission, pending, resumed: true);
        }

        if (!_store.CanClaimMission(mission, out string reason))
        {
            var failureResult = reason != null && reason.Contains("Espacio insuficiente")
                ? StashOperationResult.InventoryFull
                : StashOperationResult.InvalidInventory;
            return (failureResult, reason);
        }

        if (_backend == null)
        {
            return (StashOperationResult.PersistenceFailed, "El servidor de misiones no está disponible.");
        }

        // The window is resolved once: the claim key sent to the backend and the window stamped locally after
        // the await must be the same even if the global reset happens while the call is in flight.
        string claimWindowId = ResolveClaimWindowId(mission);
        // The units the engine selects for delivery travel with the claim and the backend consumes exactly those (FIX-104 I3).
        if (!_store.TryPlanClaimDelivery(mission, out IReadOnlyList<MissionDeliveryLine> delivery))
        {
            return (StashOperationResult.InvalidInventory, "No se puede reclamar el contrato en este momento.");
        }

        // The backend consumes the delivered units from ITS loadout: while an extraction commit is still unconfirmed the local loadout is
        // not the backend one, so a delivery claim waits for it (FIX-104 N7). Local-only profiles never reach this service.
        if (delivery.Count > 0 && _store.PendingExtractionCommit != null)
        {
            return (StashOperationResult.InvalidInventory,
                "Hay una extracción pendiente de confirmar con el servidor. Reclamá el contrato cuando termine de sincronizarse.");
        }

        pending = new PendingMissionClaim(
            new ShopTransactionId(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Guid.NewGuid()).ToString(),
            BuildClaimKey(mission, claimWindowId),
            claimWindowId,
            delivery);

        // Durable before the request leaves: a lost response or a restart finds it and resumes the same request.
        _inFlight.Add(mission.Id);
        StashOperationResult recorded;
        try
        {
            recorded = _store.TryRecordPendingClaim(mission, pending);
        }
        finally
        {
            _inFlight.Remove(mission.Id);
        }

        if (recorded != StashOperationResult.Success)
        {
            return (recorded, "No se pudo registrar el reclamo del contrato. Intentá nuevamente.");
        }

        return await SendAsync(mission, pending, resumed: false);
    }

    private async Task<(StashOperationResult result, string feedbackMessage)> SendAsync(
        MissionDefinition mission, PendingMissionClaim pending, bool resumed)
    {
        if (!_inFlight.Add(mission.Id))
        {
            return (StashOperationResult.ClaimPending, "El reclamo de este contrato ya se está enviando al servidor.");
        }

        try
        {
            return await SendCoreAsync(mission, pending, resumed);
        }
        finally
        {
            _inFlight.Remove(mission.Id);
        }
    }

    private async Task<(StashOperationResult result, string feedbackMessage)> SendCoreAsync(
        MissionDefinition mission, PendingMissionClaim pending, bool resumed)
    {
        (bool success, ClaimMissionResult data, BackendError error) response;
        try
        {
            response = await _backend(pending.TransactionId, mission.Id, pending.ClaimKey, _store.RemoteRevision, pending.Delivery);
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[RemoteMissionClaimService] Backend outcome unknown for '{mission.Id}': {exception.Message}");
            return await UnknownOutcomeAsync(mission);
        }

        if (response.success)
        {
            IReadOnlyList<StashItem> grantedItems = null;
            StashOperationResult commitResult;
            try
            {
                if (response.data.grantedGems != null && response.data.grantedGems.Length > 0)
                {
                    if (_store.LootCatalog == null ||
                        !ApplicationStashServiceBootstrapper.TryNormalizeItems(
                            response.data.grantedGems,
                            _store.LootCatalog,
                            "mission-claim",
                            out var normalizedGems,
                            _store.InventorySchemaVersion))
                    {
                        Debug.LogError($"[RemoteMissionClaimService] Backend granted gems for '{mission.Id}' could not be normalized locally; reconciling.");
                        _ = ReconcileSafelyAsync();
                        return (StashOperationResult.HydrationFailed, "Error al sincronizar la gema de recompensa.");
                    }
                    grantedItems = normalizedGems;
                }

                bool itemRewardsGrantedByBackend = response.data.grantedItems != null && response.data.grantedItems.Length > 0;
                commitResult = _store.TryClaimMissionWithAuthority(
                    mission,
                    authoritativeCurrency: response.data.currency,
                    authoritativeRevision: response.data.revision,
                    claimRotationWindowId: pending.WindowId,
                    authoritativeStash: response.data.stash,
                    authoritativeLoadout: response.data.loadout,
                    // Any success means the backend holds the claim: the contract always closes locally.
                    confirmedByBackend: true,
                    deliveryConsumedByBackend: resumed || response.data.alreadySecured,
                    authoritativeGrantedItems: grantedItems,
                    itemRewardsGrantedByBackend: itemRewardsGrantedByBackend);
            }
            catch (Exception exception)
            {
                Debug.LogError($"[RemoteMissionClaimService] Backend persisted mission claim '{mission.Id}' but local persistence threw: {exception.Message}");
                _ = ReconcileSafelyAsync();
                return (StashOperationResult.PersistenceFailed, "Error local tras confirmar el reclamo en el servidor. Se reintentará automáticamente.");
            }

            if (commitResult != StashOperationResult.Success)
            {
                // The claim stays pending in the save, so the next attempt resumes instead of re-checking possession.
                Debug.LogError($"[RemoteMissionClaimService] Backend persisted mission claim '{mission.Id}' but local commit failed ({commitResult}); reconciling.");
                _ = ReconcileSafelyAsync();
                return (commitResult, $"Error al actualizar el perfil local tras el reclamo: {commitResult}");
            }

            if (response.data.narrativeChain != null && !string.IsNullOrWhiteSpace(response.data.narrativeChain.chainId))
            {
                _store.ApplyRemoteNarrativeChains(new[]
                {
                    new NarrativeChainProgressState(
                        response.data.narrativeChain.chainId,
                        response.data.narrativeChain.claimedMissionIds)
                });
            }

            _nextAutoResume.Remove(mission.Id);
            if ((resumed || response.data.alreadySecured) && response.data.loadout == null && pending.Delivery.Count > 0)
            {
                // A replay without the post-claim lists: the delivered units are still in the local loadout until a reconcile.
                _ = ReconcileSafelyAsync();
            }

            string warning = _store.TakeClaimWarning();
            bool hasGem = grantedItems != null && grantedItems.Count > 0;
            bool hasItemReward = response.data.grantedItems != null && response.data.grantedItems.Length > 0;
            string message;
            if (hasGem)
            {
                message = $"¡Recompensa del contrato '{mission.Title}' reclamada con éxito! Gema añadida al Inventario.";
            }
            else if (hasItemReward)
            {
                bool anyToStash = Array.Exists(response.data.grantedItems,
                    g => string.Equals(g.destination, "stash", StringComparison.OrdinalIgnoreCase));
                message = anyToStash
                    ? $"¡Recompensa del contrato '{mission.Title}' reclamada con éxito! Objetos añadidos (algunos enviados al Alijo por espacio en el Inventario)."
                    : $"¡Recompensa del contrato '{mission.Title}' reclamada con éxito! Objetos añadidos al Inventario.";
            }
            else
            {
                message = $"¡Recompensa del contrato '{mission.Title}' reclamada con éxito!";
            }
            return (StashOperationResult.Success, string.IsNullOrEmpty(warning) ? message : $"{message} {warning}");
        }

        if (response.error.error == BackendErrorUtility.Unauthorized)
        {
            ApplicationAuthContext.Instance?.HandleUnauthorizedSession();
            return (StashOperationResult.PersistenceFailed, "Tu sesión expiró. Iniciá sesión nuevamente.");
        }

        // A definitive rejection means the backend did not apply this request: the pending claim ends and a later attempt gets a fresh id.
        // Anything else (transport failure, timeout, server error) leaves the outcome unknown and keeps the claim pending.
        bool alreadyClaimed = response.error.error == "MISSION_ALREADY_CLAIMED";
        bool definitive = alreadyClaimed || response.error.error is "MISSION_NOT_FOUND" or "VALIDATION_FAILED" or "TRANSACTION_ID_REUSED" or
            "MISSION_DELIVERY_ITEMS_UNAVAILABLE" or "RESERVATION_PENDING" or "REVISION_CONFLICT" or "TRANSACTION_RETENTION_EXCEEDED" or
            "MISSION_EXPIRED" or "MISSION_NOT_COMPLETED" or "INVENTORY_FULL" or "CHAIN_PREREQUISITE_NOT_MET";
        if (!definitive)
        {
            return await UnknownOutcomeAsync(mission, response.error.error);
        }

        if (alreadyClaimed)
        {
            // The backend already holds this claim (for example under another transaction): close the contract locally with the window of
            // the claim key, without local rewards (this also clears the pending claim), then reconcile so the lists converge.
            StashOperationResult closed = _store.TryCloseClaimedMission(mission, pending.WindowId);
            if (closed != StashOperationResult.Success && closed != StashOperationResult.AlreadyApplied)
            {
                Debug.LogWarning($"[RemoteMissionClaimService] Could not close the already claimed contract '{mission.Id}' locally ({closed}).");
            }
        }
        else
        {
            _store.TryClearPendingClaim(mission.MissionId);
        }

        _nextAutoResume.Remove(mission.Id);
        if (response.error.error == "MISSION_EXPIRED")
        {
            _store?.EnsureWeeklyMissionsCurrent();
        }
        _ = ReconcileSafelyAsync();
        return response.error.error switch
        {
            "RESERVATION_PENDING" => (StashOperationResult.ReservationPending, "No podés reclamar contratos con una incursión pendiente."),
            "MISSION_ALREADY_CLAIMED" => (StashOperationResult.AlreadyApplied, "Esta recompensa de contrato ya fue reclamada."),
            "MISSION_EXPIRED" => (StashOperationResult.InvalidInventory, "La misión semanal expiró al finalizar el ciclo."),
            "MISSION_NOT_COMPLETED" => (StashOperationResult.InvalidInventory, "La misión aún no está completada."),
            "CHAIN_PREREQUISITE_NOT_MET" => (StashOperationResult.InvalidInventory, "Debés completar y reclamar la misión anterior de esta cadena narrativa."),
            "INVENTORY_FULL" => (StashOperationResult.InventoryFull, "Espacio insuficiente en el Inventario y el Alijo para recibir la recompensa."),
            "REVISION_CONFLICT" => (StashOperationResult.InvalidInventory, "El perfil se sincronizó con el servidor. Intentá reclamar nuevamente."),
            "MISSION_DELIVERY_ITEMS_UNAVAILABLE" => (StashOperationResult.InvalidInventory,
                "Los materiales de mazmorra requeridos ya no están en tu inventario personal según el servidor. Se sincronizó tu perfil: revisá tu inventario y reintentá el reclamo."),
            _ => (StashOperationResult.InvalidInventory, $"Reclamo rechazado por el servidor ({response.error.error}).")
        };
    }

    /// <summary>The outcome is unknown: the claim stays pending (durable), the profile is reconciled and the automatic resume backs off.</summary>
    private async Task<(StashOperationResult result, string feedbackMessage)> UnknownOutcomeAsync(MissionDefinition mission, string code = null)
    {
        _nextAutoResume[mission.Id] = DateTimeOffset.UtcNow.AddSeconds(_autoResumeBackoffSeconds);
        _ = ReconcileSafelyAsync();
        await Task.CompletedTask;
        return code == null
            ? (StashOperationResult.PersistenceFailed, "No se pudo confirmar el reclamo con el servidor. Queda pendiente de confirmación y se reintentará.")
            : (StashOperationResult.PersistenceFailed, $"Error del servidor al reclamar recompensa ({code}). Queda pendiente de confirmación y se reintentará.");
    }

    private async Task ReconcileSafelyAsync()
    {
        try
        {
            if (_reconcile != null && !await _reconcile())
            {
                Debug.LogWarning("[RemoteMissionClaimService] Reconciliation failed.");
            }
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[RemoteMissionClaimService] Reconciliation failed: {exception.Message}");
        }
    }
}
