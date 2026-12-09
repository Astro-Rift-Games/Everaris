using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Grimhold.Backend;

/// <summary>
/// Screen-local Blacksmith elemental imbuing (Doc 25 section 10, TASK-348): the player picks one eligible piece (equipped, in the
/// Inventory or in the Stash: physical weapons, shields and armor pieces) and one elemental gem (Inventory or Stash). Previews
/// read the store and <see cref="GemImbuingRules"/> without mutating anything, and warn when the piece already has an imbuing
/// that the operation replaces without refund. Asking for the imbuing freezes one request with a transaction id generated once
/// per preview, confirming sends it once through the shared Town queue and only the authoritative result is applied; a retry
/// after an unconfirmed outcome resends the same request. Cancelling changes nothing (Doc 25 section 12).
/// </summary>
public sealed class TownGemImbueSession : IDisposable
{
    /// <summary>An elemental gem of the Inventory or the Stash that can be consumed by the imbuing.</summary>
    public readonly struct GemCandidate
    {
        public InventoryList List { get; }
        public int Slot { get; }
        public LootId LootId { get; }
        public string InstanceId { get; }

        public GemCandidate(InventoryList list, int slot, LootId lootId, string instanceId)
        {
            List = list;
            Slot = slot;
            LootId = lootId;
            InstanceId = instanceId;
        }
    }

    /// <summary>The live preview of the current selection; the gem-derived fields are meaningful only when <see cref="IsComplete"/>.</summary>
    public readonly struct ImbuePreview
    {
        public bool HasPiece { get; }
        public bool HasGem { get; }
        public bool IsComplete => HasPiece && HasGem;
        public GemImbuingRules.Preview Rules { get; }
        public long Gold { get; }
        /// <summary>The piece is a weapon: its imbuing adds damage; on a shield or an armor piece it adds resistance.</summary>
        public bool IsWeapon { get; }

        /// <summary>None unless both a piece and a gem are selected and the rules reject the operation.</summary>
        public GemImbuingRules.Reason Reason => IsComplete ? Rules.Rejection : GemImbuingRules.Reason.None;
        public bool CanConfirm => IsComplete && Rules.CanImbue;
        public EquipmentImbue Result => IsComplete ? Rules.Result : default;
        public EquipmentImbue Replaced => IsComplete ? Rules.Replaced : default;
        public bool ReplacesExisting => IsComplete && Rules.ReplacesExisting;
        public int GoldCost => IsComplete ? Rules.GoldCost : 0;
        public long MissingGold => Reason == GemImbuingRules.Reason.InsufficientGold ? Rules.GoldCost - Gold : 0;
        /// <summary>The result and its cost can be shown: the gem is elemental and the piece eligible, whatever the Gold.</summary>
        public bool ShowsResult => IsComplete && Rules.Element != ImbueElement.None &&
            (Reason == GemImbuingRules.Reason.None || Reason == GemImbuingRules.Reason.InsufficientGold);

        public ImbuePreview(bool hasPiece, bool hasGem, GemImbuingRules.Preview rules, long gold, bool isWeapon)
        {
            HasPiece = hasPiece;
            HasGem = hasGem;
            Rules = rules;
            Gold = gold;
            IsWeapon = isWeapon;
        }
    }

    private readonly LocalProfileStore _store;
    private readonly LootDefinitionCatalog _catalog;
    private readonly StashTransferCoordinator _coordinator;
    private readonly MerchantGemOperationFlow _flow;
    private string _pieceId;
    private string _gemId;
    private bool _disposed;

    public event Action Changed;
    /// <summary>A sent request came back without a confirmed result; see <see cref="MerchantGemOperationFlow.ConfirmedRejection"/>.</summary>
    public event Action<MerchantRejectionNotice> ConfirmedRejection
    {
        add => _flow.ConfirmedRejection += value;
        remove => _flow.ConfirmedRejection -= value;
    }
    public bool IsConfirming => _flow.IsConfirming;
    public bool IsPending => _flow.IsPending;
    public bool CanRetry => _flow.CanRetry;
    public string Message => _flow.Message;
    /// <summary>How <see cref="Message"/> should read: None without a message, Progress while pending, then Success or Error.</summary>
    public UpgradeFeedbackKind MessageKind => _flow.IsPending ? UpgradeFeedbackKind.Progress : _flow.MessageKind;
    public bool HasPiece => _pieceId != null;
    public bool HasGem => _gemId != null;
    /// <summary>The frozen request of the imbuing being confirmed (or retried); default otherwise.</summary>
    public ImbueGemRequest Request { get; private set; }

    /// <param name="canMutateBuild">Ready-lock gate shared with merchant trades; null means always allowed.</param>
    /// <param name="isTradeInFlight">True while a merchant trade is being submitted; gem operations wait for it.</param>
    public TownGemImbueSession(LocalProfileStore store, StashTransferCoordinator coordinator, LootDefinitionCatalog catalog,
        Func<bool> canMutateBuild = null, Func<bool> isTradeInFlight = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _coordinator = coordinator;
        _catalog = catalog;
        _flow = new MerchantGemOperationFlow(store, coordinator, MerchantGemOperation.Imbuing, canMutateBuild, isTradeInFlight);
        _flow.Changed += OnFlowChanged;
        _store.ProfileCommitted += OnCommitted;
    }

    /// <summary>
    /// Equipped pieces first, then the Inventory, then the Stash. Only what <see cref="GemImbuingRules.IsEligible"/> accepts is
    /// listed: physical weapons, shields and armor pieces with a backend identity; never a magic or a training weapon.
    /// </summary>
    public IReadOnlyList<TownGemPieceOperationSession.Target> Targets()
    {
        var targets = new List<TownGemPieceOperationSession.Target>();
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

    /// <summary>Elemental gems with a backend identity: Inventory first, then Stash. Every other gem is left out.</summary>
    public IReadOnlyList<GemCandidate> Candidates()
    {
        var candidates = new List<GemCandidate>();
        Collect(_store.GetLoadout(), InventoryList.Loadout, candidates);
        Collect(_store.GetStash(), InventoryList.Stash, candidates);
        return candidates;
    }

    /// <summary>Preview of the current selection; incomplete until both a piece and a gem are selected.</summary>
    public ImbuePreview Preview()
    {
        bool hasPiece = TryGetSelectedPiece(out TownGemPieceOperationSession.Target piece);
        bool hasGem = TryGetSelectedGem(out GemCandidate gem);
        return hasPiece && hasGem ? Preview(piece, gem) : new ImbuePreview(hasPiece, hasGem, default, _store.GetCurrency(), hasPiece && piece.Kind == GemSocketPieceKind.Weapon);
    }

    /// <summary>Eligibility of the imbuing for a piece and a gem. Public so every rejection can be previewed, listed or not.</summary>
    public ImbuePreview Preview(in TownGemPieceOperationSession.Target piece, in GemCandidate gem)
    {
        bool isWeapon = piece.Kind == GemSocketPieceKind.Weapon;
        bool isTraining = isWeapon && _catalog != null && _catalog.TryGet(piece.LootId.Value, out LootDefinition definition) && definition.IsTrainingWeapon;
        long gold = _store.GetCurrency();
        GemImbuingRules.Preview rules = GemImbuingRules.Evaluate(piece.Kind, isWeapon && MerchantSpecializationPolicy.IsMagicalWeapon(piece.LootId.Value),
            gem.LootId.Value, gold, _store.InventorySchemaVersion, piece.Instance?.Imbue ?? default, isTraining);
        return new ImbuePreview(true, true, rules, gold, isWeapon);
    }

    /// <summary>The currently selected piece, resolved against the store; false when none is selected or it is gone.</summary>
    public bool TryGetSelectedPiece(out TownGemPieceOperationSession.Target target)
    {
        if (_pieceId != null)
            foreach (TownGemPieceOperationSession.Target candidate in Targets())
                if (string.Equals(candidate.Instance.InstanceId, _pieceId, StringComparison.Ordinal)) { target = candidate; return true; }
        target = default;
        return false;
    }

    /// <summary>The currently selected gem, resolved against the store; false when none is selected or it is gone.</summary>
    public bool TryGetSelectedGem(out GemCandidate gem)
    {
        if (_gemId != null)
            foreach (GemCandidate candidate in Candidates())
                if (string.Equals(candidate.InstanceId, _gemId, StringComparison.Ordinal)) { gem = candidate; return true; }
        gem = default;
        return false;
    }

    /// <summary>Selects the piece to imbue; false while a request is frozen or in flight, or when the piece is not listed.</summary>
    public bool SelectPiece(in TownGemPieceOperationSession.Target target)
    {
        if (_disposed || _flow.IsPending || _flow.IsConfirming) return false;
        string id = target.Instance?.InstanceId;
        bool listed = false;
        if (id != null)
            foreach (TownGemPieceOperationSession.Target candidate in Targets())
                if (string.Equals(candidate.Instance.InstanceId, id, StringComparison.Ordinal)) { listed = true; break; }
        if (!listed) return false;
        _pieceId = id;
        Reset();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Selects the elemental gem to consume; false while a request is frozen or in flight, or when the gem is not listed.</summary>
    public bool SelectGem(in GemCandidate gem)
    {
        if (_disposed || _flow.IsPending || _flow.IsConfirming) return false;
        string id = gem.InstanceId;
        bool listed = false;
        if (id != null)
            foreach (GemCandidate candidate in Candidates())
                if (string.Equals(candidate.InstanceId, id, StringComparison.Ordinal)) { listed = true; break; }
        if (!listed) return false;
        _gemId = id;
        Reset();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Freezes the imbuing for the explicit confirmation: validates the gates and the preview, then builds the request with a new
    /// transaction id. Nothing is sent and nothing changes locally.
    /// </summary>
    public bool Begin()
    {
        if (_disposed || _flow.IsPending || _flow.IsConfirming) return false;
        bool hasPiece = TryGetSelectedPiece(out TownGemPieceOperationSession.Target piece);
        bool hasGem = TryGetSelectedGem(out GemCandidate gem);
        if (!hasPiece || !hasGem)
        {
            _flow.Show(!hasPiece && !hasGem ? MerchantGemOperationText.SelectImbueHint :
                !hasPiece ? MerchantGemOperationText.SelectImbuePieceHint : MerchantGemOperationText.SelectImbueGemHint, UpgradeFeedbackKind.Info);
            return false;
        }

        if (!_flow.CheckAvailable(requiresSocketSchema: true)) return false;
        ImbuePreview preview = Preview(piece, gem);
        if (!preview.CanConfirm)
        {
            _flow.Show(MerchantGemOperationText.ImbueBlockMessage(preview.Reason, (int)Math.Min(int.MaxValue, preview.MissingGold)), UpgradeFeedbackKind.Error);
            return false;
        }

        var request = new ImbueGemRequest
        {
            transactionId = MerchantGemOperationText.NewTransactionId(),
            expectedRevision = _store.RemoteRevision,
            pieceList = piece.Location == GemPieceOperationRules.PieceLocation.Stash ? InventoryList.Stash : InventoryList.Loadout,
            pieceSlot = piece.IsEquipped ? 0 : piece.Slot,
            equipped = piece.IsEquipped,
            equipmentSlot = piece.EquipmentSlot,
            instanceId = piece.Instance.InstanceId,
            gem = new ImbueGemRequest.Gem { list = gem.List, slot = gem.Slot, lootId = gem.LootId.Value, instanceId = gem.InstanceId }
        };
        Request = request;
        _flow.Arm(request.expectedRevision, () => Send(request));
        return true;
    }

    /// <summary>Back from the confirmation (or a pending retry) to the preview; otherwise clears both selections. Never while in flight.</summary>
    public void Cancel()
    {
        if (_disposed || _flow.IsPending) return;
        if (!_flow.Cancel())
        {
            _pieceId = null;
            _gemId = null;
        }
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

    private Task<StashTransferOutcome> Send(ImbueGemRequest request) =>
        _coordinator == null ? Task.FromResult(StashTransferOutcome.Unavailable()) : _coordinator.ImbueGemAsync(request, _store);

    private void Reset()
    {
        _flow.Cancel();
        Request = default;
    }

    private void TryAdd(List<TownGemPieceOperationSession.Target> targets, HashSet<string> seen, LootId lootId, EquipmentInstance instance,
        GemPieceOperationRules.PieceLocation location, int slot, EquipmentSlot equipmentSlot)
    {
        if (instance?.HasIdentity != true || !lootId.IsValid || _catalog == null || !_catalog.TryGet(lootId.Value, out LootDefinition definition) ||
            !GemImbuingRules.IsEligible(definition) || !GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind) ||
            (kind == GemSocketPieceKind.Weapon && definition.WeaponDefinition == null)) return;
        if (!seen.Add(instance.InstanceId)) return;
        targets.Add(new TownGemPieceOperationSession.Target(lootId, instance, location, slot, equipmentSlot, kind));
    }

    private static void Collect(IReadOnlyList<StashItem> items, InventoryList list, List<GemCandidate> into)
    {
        foreach (StashItem item in items)
            if (IsElementalGem(item)) into.Add(new GemCandidate(list, item.Slot, item.LootId, item.GemInstance.InstanceId));
    }

    /// <summary>An elemental catalog gem with a backend-issued identity, the only thing the backend accepts as imbuing input.</summary>
    private static bool IsElementalGem(in StashItem item) =>
        item.IsValid && item.Amount == 1 && item.GemInstance.IsPresent && GemCatalogRules.TryGetEntry(item.LootId.Value, out GemCatalogEntry entry) &&
        GemCatalogRules.GetFamily(entry.Type) == GemFamily.Elemental;

    private void OnSucceeded()
    {
        string txId = Request.transactionId;
        _pieceId = null;
        _gemId = null;
        Request = default;
        if (!string.IsNullOrEmpty(txId))
        {
            TownMissionProgressReporter.TryReportTownActivity(
                _store,
                TownMissionActivityTargets.GemOperation,
                $"imbue:{txId}");
        }
    }

    private void OnFlowChanged()
    {
        if (!_flow.IsConfirming && !_flow.CanRetry && !_flow.IsPending) Request = default;
        Changed?.Invoke();
    }

    /// <summary>Both selections follow their instances, so a destroyed piece or a consumed gem never stays selected.</summary>
    private void OnCommitted(ProfileId profile)
    {
        if (_disposed || profile != _store.ProfileId || _flow.IsPending || (_pieceId == null && _gemId == null)) return;
        bool changed = false;
        if (_pieceId != null && !TryGetSelectedPiece(out _)) { _pieceId = null; changed = true; }
        if (_gemId != null && !TryGetSelectedGem(out _)) { _gemId = null; changed = true; }
        if (changed) Changed?.Invoke();
    }
}
