using System;
using System.Threading.Tasks;

/// <summary>
/// Confirmation, in-flight and retry state shared by the gem fusion and piece operation sessions (TASK-347 S7). The session
/// freezes one request when the player asks for the operation and hands this flow the revision it was built against and a
/// <c>send</c> that submits that same request: confirming sends it once, a retry after an unconfirmed outcome resends it
/// unchanged (same transaction id), and every definitive outcome drops it so the next preview gets a new id. Cancelling
/// changes nothing: only the coordinator's confirmed result ever touches the profile.
/// </summary>
public sealed class MerchantGemOperationFlow : IDisposable
{
    private readonly LocalProfileStore _store;
    private readonly StashTransferCoordinator _coordinator;
    private readonly MerchantGemOperation _operation;
    private readonly Func<bool> _canMutateBuild;
    private readonly Func<bool> _isTradeInFlight;
    private Func<Task<StashTransferOutcome>> _send;
    private int _armedRevision;
    private bool _isPending;
    private bool _disposed;
    private string _message;

    public event Action Changed;

    /// <summary>
    /// The player confirmed and the operation ended without a confirmed result: a backend rejection, a refusal of the coordinator when it
    /// sends (for example a revision conflict or a pending Raid reservation that appeared after confirming) or an unconfirmed outcome.
    /// Never raised by <see cref="Reject"/>, the gate checks or a conflict observed while still confirming: those stay inline.
    /// </summary>
    public event Action<MerchantRejectionNotice> ConfirmedRejection;

    /// <summary>A request is frozen and waits for the player's explicit confirmation.</summary>
    public bool IsConfirming { get; private set; }
    /// <summary>The last attempt ended without a confirmed result and the same request can be resent.</summary>
    public bool CanRetry => _send != null && !IsConfirming && !_isPending;
    public UpgradeFeedbackKind MessageKind { get; private set; }

    /// <summary>True while this flow, another gem operation or a gem install is in flight; the profile changes only when they finish.</summary>
    public bool IsPending => _isPending || ExternalPending;

    private bool ExternalPending => _coordinator != null && (_coordinator.HasGemOperationPending || _coordinator.HasGemInstallPending);

    public string Message => _isPending ? MerchantGemOperationText.PendingMessage(_operation) :
        ExternalPending ? MerchantGemOperationText.BusyMessage : _message;

    public MerchantGemOperationFlow(LocalProfileStore store, StashTransferCoordinator coordinator, MerchantGemOperation operation,
        Func<bool> canMutateBuild = null, Func<bool> isTradeInFlight = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _coordinator = coordinator;
        _operation = operation;
        _canMutateBuild = canMutateBuild;
        _isTradeInFlight = isTradeInFlight;
        _store.ProfileCommitted += OnCommitted;
        if (_coordinator != null)
        {
            _coordinator.GemOperationPendingChanged += OnPendingChanged;
            _coordinator.GemInstallPendingChanged += OnPendingChanged;
        }
    }

    /// <summary>
    /// Gates every new request: another gem flow in flight, the Ready lock, a trade in flight, the inventory schema
    /// (<paramref name="requiresSocketSchema"/> for non-weapon pieces) and a pending Raid reservation. A closed gate shows its reason.
    /// </summary>
    public bool CheckAvailable(bool requiresSocketSchema = false)
    {
        if (_disposed || _isPending) return false;
        if (ExternalPending) return Reject(MerchantGemOperationText.BusyMessage);
        if (_canMutateBuild != null && !_canMutateBuild()) return Reject(MerchantGemOperationText.BuildLockedMessage);
        if (_isTradeInFlight != null && _isTradeInFlight()) return Reject(MerchantGemOperationText.TradeInFlightMessage);
        int minimum = requiresSocketSchema ? ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion : ApplicationStashServiceBootstrapper.GemInstanceSchemaVersion;
        if (!_store.IsAvailable || _store.RequiresEquipmentHydration) return RejectCode(MerchantGemOperationText.InventoryNotReadyCode);
        if (!ApplicationStashServiceBootstrapper.IsInstanceSchema(_store.InventorySchemaVersion) || _store.InventorySchemaVersion < minimum)
            return RejectCode("INVENTORY_MIGRATION_REQUIRED");
        return _store.PendingReservation == null || RejectCode("RESERVATION_PENDING");
    }

    /// <summary>Freezes the request behind <paramref name="send"/> and waits for the explicit confirmation.</summary>
    public void Arm(int expectedRevision, Func<Task<StashTransferOutcome>> send)
    {
        _armedRevision = expectedRevision;
        _send = send ?? throw new ArgumentNullException(nameof(send));
        IsConfirming = true;
        SetMessage(null, UpgradeFeedbackKind.None);
        Changed?.Invoke();
    }

    /// <summary>Shows a rejection and drops any frozen request; nothing was sent.</summary>
    public bool Reject(string message)
    {
        Disarm();
        SetMessage(message, UpgradeFeedbackKind.Error);
        Changed?.Invoke();
        return false;
    }

    /// <summary>Same as <see cref="Reject"/> with the Spanish text of a backend or local error code.</summary>
    public bool RejectCode(string code) => Reject(MerchantGemOperationText.FailureMessage(code));

    /// <summary>Shows a hint or a block reason without touching a frozen request (the session guards that).</summary>
    public void Show(string message, UpgradeFeedbackKind kind)
    {
        SetMessage(message, kind);
        Changed?.Invoke();
    }

    public void ClearMessage()
    {
        if (_isPending || string.IsNullOrEmpty(_message)) return;
        SetMessage(null, UpgradeFeedbackKind.None);
    }

    /// <summary>Drops the frozen request or the retry; true when there was one. Never while in flight.</summary>
    public bool Cancel()
    {
        if (_isPending) return false;
        bool had = IsConfirming || _send != null;
        Disarm();
        SetMessage(null, UpgradeFeedbackKind.None);
        if (had) Changed?.Invoke();
        return had;
    }

    /// <summary>Sends the frozen request once; repeated calls while it is in flight or not confirming are ignored.</summary>
    public Task ConfirmAsync(Action onSuccess = null) => IsConfirming ? SendAsync(onSuccess) : Task.CompletedTask;

    /// <summary>Resends the same request, with the same transaction id, after an unconfirmed outcome.</summary>
    public Task RetryAsync(Action onSuccess = null) => CanRetry ? SendAsync(onSuccess) : Task.CompletedTask;

    private async Task SendAsync(Action onSuccess)
    {
        if (_disposed || _isPending) return;
        if (ExternalPending) { SetMessage(MerchantGemOperationText.BusyMessage, UpgradeFeedbackKind.Error); Changed?.Invoke(); return; }
        if (_canMutateBuild != null && !_canMutateBuild()) { Reject(MerchantGemOperationText.BuildLockedMessage); return; }
        if (_isTradeInFlight != null && _isTradeInFlight()) { Reject(MerchantGemOperationText.TradeInFlightMessage); return; }
        var send = _send;
        _isPending = true;
        IsConfirming = false;
        SetMessage(null, UpgradeFeedbackKind.Progress);
        Changed?.Invoke();
        MerchantRejectionNotice? rejection = null;
        try
        {
            StashTransferOutcome outcome = send != null ? await send() : StashTransferOutcome.Unavailable();
            SetMessage(MerchantGemOperationText.OutcomeMessage(outcome, _operation), MerchantGemOperationText.OutcomeKind(outcome));
            if (MessageKind == UpgradeFeedbackKind.Error) rejection = MerchantRejectionNotice.ForGemOperation(_operation, _message);
            if (outcome.IsSuccess || outcome.Status == StashTransferStatus.Diverged)
            {
                Disarm();
                if (outcome.IsSuccess) onSuccess?.Invoke();
            }
            else if (!MerchantGemOperationText.IsRetryable(outcome) || _store.RemoteRevision != _armedRevision)
            {
                // A definitive rejection, or a reread that already advanced the revision (the coordinator would refuse the stale request).
                Disarm();
            }
        }
        finally
        {
            _isPending = false;
            if (!_disposed) Changed?.Invoke();
        }

        // After the state settled: the popup repeats the inline line and nothing else changes.
        if (rejection.HasValue && !_disposed) ConfirmedRejection?.Invoke(rejection.Value);
    }

    private void Disarm()
    {
        IsConfirming = false;
        _send = null;
    }

    private void SetMessage(string message, UpgradeFeedbackKind kind)
    {
        _message = message;
        MessageKind = string.IsNullOrEmpty(message) && kind != UpgradeFeedbackKind.Progress ? UpgradeFeedbackKind.None : kind;
    }

    private void OnPendingChanged() => Changed?.Invoke();

    private void OnCommitted(ProfileId profile)
    {
        if (_disposed || profile != _store.ProfileId || _isPending) return;
        if (IsConfirming) RejectCode("REVISION_CONFLICT");
        else if (_send != null && _store.RemoteRevision != _armedRevision) { Disarm(); Changed?.Invoke(); }
    }

    public void Dispose()
    {
        _disposed = true;
        _store.ProfileCommitted -= OnCommitted;
        if (_coordinator != null)
        {
            _coordinator.GemOperationPendingChanged -= OnPendingChanged;
            _coordinator.GemInstallPendingChanged -= OnPendingChanged;
        }
        Changed = null;
        ConfirmedRejection = null;
    }
}
