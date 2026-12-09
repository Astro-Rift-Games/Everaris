using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Grimhold.Backend;

/// <summary>
/// Screen-local gem operation on one equipment piece (Doc 25 section 11, TASK-347): the Arcanist extraction recovers every
/// installed gem into the Inventory and destroys the piece, the Blacksmith removal destroys every gem and keeps the piece.
/// Both are free, previewed with an explicit warning and confirmed by the player. Previews read the store and
/// <see cref="GemPieceOperationRules"/> without mutating anything; asking for the operation freezes one request with a
/// transaction id generated once per preview, confirming sends it once through the shared Town queue, and a retry after an
/// unconfirmed outcome resends the same request.
/// </summary>
public sealed class TownGemPieceOperationSession : IDisposable
{
    /// <summary>An equipment piece with a backend identity: equipped, in the Inventory or in the Stash.</summary>
    public readonly struct Target
    {
        public LootId LootId { get; }
        public EquipmentInstance Instance { get; }
        public GemPieceOperationRules.PieceLocation Location { get; }
        /// <summary>Slot in the Inventory or Stash list; -1 for an equipped piece.</summary>
        public int Slot { get; }
        /// <summary>Equipment slot of an equipped piece; meaningful only when <see cref="IsEquipped"/>.</summary>
        public EquipmentSlot EquipmentSlot { get; }
        public GemSocketPieceKind Kind { get; }
        public int GemCount { get; }
        public bool IsEquipped => Location == GemPieceOperationRules.PieceLocation.Equipped;

        public Target(LootId lootId, EquipmentInstance instance, GemPieceOperationRules.PieceLocation location, int slot,
            EquipmentSlot equipmentSlot, GemSocketPieceKind kind)
        {
            LootId = lootId;
            Instance = instance;
            Location = location;
            Slot = slot;
            EquipmentSlot = equipmentSlot;
            Kind = kind;
            GemCount = GemInstallSocketCounter.CountOccupied(instance);
        }
    }

    /// <summary>The live preview of the selected piece; <see cref="Reason"/> is None when it can be confirmed.</summary>
    public readonly struct PiecePreview
    {
        public MerchantGemOperation Operation { get; }
        public GemPieceOperationRules.Reason Reason { get; }
        public bool CanConfirm => Reason == GemPieceOperationRules.Reason.None;
        public int GemCount { get; }
        /// <summary>Inventory slots free after an extraction (including the destroyed piece's own slot); 0 for a removal.</summary>
        public int AvailableSlots { get; }

        public PiecePreview(MerchantGemOperation operation, GemPieceOperationRules.Reason reason, int gemCount, int availableSlots)
        {
            Operation = operation;
            Reason = reason;
            GemCount = gemCount;
            AvailableSlots = availableSlots;
        }
    }

    private readonly LocalProfileStore _store;
    private readonly LootDefinitionCatalog _catalog;
    private readonly StashTransferCoordinator _coordinator;
    private readonly MerchantGemOperationFlow _flow;
    private string _selectedId;
    private bool _disposed;

    public event Action Changed;
    /// <summary>A sent request came back without a confirmed result; see <see cref="MerchantGemOperationFlow.ConfirmedRejection"/>.</summary>
    public event Action<MerchantRejectionNotice> ConfirmedRejection
    {
        add => _flow.ConfirmedRejection += value;
        remove => _flow.ConfirmedRejection -= value;
    }
    /// <summary>Extraction for the Arcanist, removal for the Blacksmith.</summary>
    public MerchantGemOperation Operation { get; }
    public bool IsConfirming => _flow.IsConfirming;
    public bool IsPending => _flow.IsPending;
    public bool CanRetry => _flow.CanRetry;
    public string Message => _flow.Message;
    /// <summary>How <see cref="Message"/> should read: None without a message, Progress while pending, then Success or Error.</summary>
    public UpgradeFeedbackKind MessageKind => _flow.IsPending ? UpgradeFeedbackKind.Progress : _flow.MessageKind;
    public bool HasSelection => _selectedId != null;
    /// <summary>The frozen request of the operation being confirmed (or retried); default otherwise.</summary>
    public GemPieceOperationRequest Request { get; private set; }

    /// <param name="merchant">Arcanist extracts, Blacksmith removes; any other merchant has no gem operation.</param>
    /// <param name="canMutateBuild">Ready-lock gate shared with merchant trades; null means always allowed.</param>
    /// <param name="isTradeInFlight">True while a merchant trade is being submitted; gem operations wait for it.</param>
    public TownGemPieceOperationSession(LocalProfileStore store, StashTransferCoordinator coordinator, LootDefinitionCatalog catalog,
        TownMerchantType merchant, Func<bool> canMutateBuild = null, Func<bool> isTradeInFlight = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _coordinator = coordinator;
        _catalog = catalog;
        Operation = merchant switch
        {
            TownMerchantType.Arcanist => MerchantGemOperation.Extraction,
            TownMerchantType.Blacksmith => MerchantGemOperation.Removal,
            _ => throw new ArgumentOutOfRangeException(nameof(merchant), merchant, "Only the Arcanist and the Blacksmith operate on installed gems.")
        };
        _flow = new MerchantGemOperationFlow(store, coordinator, Operation, canMutateBuild, isTradeInFlight);
        _flow.Changed += OnFlowChanged;
        _store.ProfileCommitted += OnCommitted;
    }

    /// <summary>
    /// Equipped pieces first, then the Inventory, then the Stash. The Blacksmith never lists magic weapons (they are the
    /// Arcanist's); every other piece that can hold sockets is listed even without gems, so its reason stays visible.
    /// </summary>
    public IReadOnlyList<Target> Targets()
    {
        var targets = new List<Target>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        PreparedEquipmentLoadout equipment = _store.GetPreparedEquipment();
        foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
            TryAdd(targets, seen, equipment.Get(slot), equipment.GetInstance(slot), GemPieceOperationRules.PieceLocation.Equipped, -1, slot);
        foreach (StashItem item in _store.GetLoadout())
            if (item.Amount == 1) TryAdd(targets, seen, item.LootId, item.Instance, GemPieceOperationRules.PieceLocation.Inventory, item.Slot, default);
        foreach (StashItem item in _store.GetStash())
            if (item.Amount == 1) TryAdd(targets, seen, item.LootId, item.Instance, GemPieceOperationRules.PieceLocation.Stash, item.Slot, default);
        return targets;
    }

    /// <summary>Eligibility of the operation for a piece. Public so every rejection can be previewed, listed or not.</summary>
    public PiecePreview Preview(in Target target)
    {
        if (Operation == MerchantGemOperation.Extraction)
        {
            GemPieceOperationRules.ExtractionPreview extraction =
                GemPieceOperationRules.PreviewExtraction(target.GemCount, _store.GetLoadout().Count, target.Location);
            return new PiecePreview(Operation, extraction.Rejection, extraction.GemCount, extraction.AvailableSlots);
        }
        GemPieceOperationRules.RemovalPreview removal = GemPieceOperationRules.PreviewRemoval(
            target.Kind, MerchantSpecializationPolicy.IsMagicalWeapon(target.LootId.Value), target.GemCount);
        return new PiecePreview(Operation, removal.Rejection, removal.GemCount, 0);
    }

    /// <summary>The currently selected piece, resolved against the store; false when none is selected or it is gone.</summary>
    public bool TryGetSelected(out Target target)
    {
        if (_selectedId != null)
            foreach (Target candidate in Targets())
                if (string.Equals(candidate.Instance.InstanceId, _selectedId, StringComparison.Ordinal)) { target = candidate; return true; }
        target = default;
        return false;
    }

    /// <summary>Selects the piece to preview; false while a request is frozen or in flight, or when the piece is not listed.</summary>
    public bool Select(in Target target)
    {
        if (_disposed || _flow.IsPending || _flow.IsConfirming) return false;
        string id = target.Instance?.InstanceId;
        bool listed = false;
        if (id != null)
            foreach (Target candidate in Targets())
                if (string.Equals(candidate.Instance.InstanceId, id, StringComparison.Ordinal)) { listed = true; break; }
        if (!listed) return false;
        _selectedId = id;
        _flow.Cancel();
        Request = default;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Freezes the operation for the explicit confirmation: validates the gates and the preview, then builds the request with
    /// a new transaction id. Nothing is sent and nothing changes locally.
    /// </summary>
    public bool Begin()
    {
        if (_disposed || _flow.IsPending || _flow.IsConfirming) return false;
        if (!TryGetSelected(out Target target))
        {
            _flow.Show(MerchantGemOperationText.SelectPieceHint, UpgradeFeedbackKind.Info);
            return false;
        }
        if (!_flow.CheckAvailable(target.Kind != GemSocketPieceKind.Weapon)) return false;
        PiecePreview preview = Preview(target);
        if (!preview.CanConfirm)
        {
            _flow.Show(MerchantGemOperationText.PieceBlockMessage(preview.Reason, preview.GemCount, preview.AvailableSlots), UpgradeFeedbackKind.Error);
            return false;
        }

        var request = new GemPieceOperationRequest
        {
            transactionId = MerchantGemOperationText.NewTransactionId(),
            expectedRevision = _store.RemoteRevision,
            pieceList = target.Location == GemPieceOperationRules.PieceLocation.Stash ? InventoryList.Stash : InventoryList.Loadout,
            pieceSlot = target.IsEquipped ? 0 : target.Slot,
            equipped = target.IsEquipped,
            equipmentSlot = target.EquipmentSlot,
            instanceId = target.Instance.InstanceId
        };
        Request = request;
        _flow.Arm(request.expectedRevision, () => Send(request));
        return true;
    }

    /// <summary>Back from the confirmation (or a pending retry) to the preview; otherwise clears the selection. Never while in flight.</summary>
    public void Cancel()
    {
        if (_disposed || _flow.IsPending) return;
        if (!_flow.Cancel()) _selectedId = null;
        Request = default;
        Changed?.Invoke();
    }

    /// <summary>Sends the frozen request once; repeated calls while it is in flight are ignored.</summary>
    public Task ConfirmAsync() => _flow.ConfirmAsync(OnSucceeded);

    /// <summary>Resends the same request, with the same transaction id, after an unconfirmed outcome.</summary>
    public Task RetryAsync() => _flow.RetryAsync(OnSucceeded);

    public void Dispose()
    {
        _disposed = true;
        _store.ProfileCommitted -= OnCommitted;
        _flow.Changed -= OnFlowChanged;
        _flow.Dispose();
        Changed = null;
    }

    private Task<StashTransferOutcome> Send(GemPieceOperationRequest request)
    {
        if (_coordinator == null) return Task.FromResult(StashTransferOutcome.Unavailable());
        return Operation == MerchantGemOperation.Extraction
            ? _coordinator.ExtractGemsAsync(request, _store) : _coordinator.RemoveGemsAsync(request, _store);
    }

    private void TryAdd(List<Target> targets, HashSet<string> seen, LootId lootId, EquipmentInstance instance,
        GemPieceOperationRules.PieceLocation location, int slot, EquipmentSlot equipmentSlot)
    {
        if (instance?.HasIdentity != true || !lootId.IsValid || _catalog == null || !_catalog.TryGet(lootId.Value, out LootDefinition definition) ||
            !GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind) ||
            (kind == GemSocketPieceKind.Weapon && definition.WeaponDefinition == null)) return;
        if (Operation == MerchantGemOperation.Removal && MerchantSpecializationPolicy.IsMagicalWeapon(lootId.Value)) return;
        if (!seen.Add(instance.InstanceId)) return;
        targets.Add(new Target(lootId, instance, location, slot, equipmentSlot, kind));
    }

    private void OnSucceeded()
    {
        string txId = Request.transactionId;
        _selectedId = null;
        Request = default;
        if (!string.IsNullOrEmpty(txId))
        {
            TownMissionProgressReporter.TryReportTownActivity(
                _store,
                TownMissionActivityTargets.GemOperation,
                $"gempiece:{txId}");
        }
    }

    private void OnFlowChanged()
    {
        if (!_flow.IsConfirming && !_flow.CanRetry && !_flow.IsPending) Request = default;
        Changed?.Invoke();
    }

    /// <summary>The selection follows the piece instance, so a destroyed piece never stays selected.</summary>
    private void OnCommitted(ProfileId profile)
    {
        if (_disposed || profile != _store.ProfileId || _flow.IsPending || _selectedId == null) return;
        if (TryGetSelected(out _)) return;
        _selectedId = null;
        Changed?.Invoke();
    }
}
