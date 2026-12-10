using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Grimhold.Backend;

/// <summary>
/// Screen-local Arcanist gem fusion intention (Doc 25 section 5, TASK-347). The player selects exactly three gems of the
/// Inventory or the Stash; previews read the store and <see cref="GemFusionRules"/> without mutating anything. Asking for the
/// fusion freezes one request with a transaction id generated once per preview, confirming sends it once through the shared
/// Town queue and only the authoritative result is applied; a retry after an unconfirmed outcome resends the same request.
/// </summary>
public sealed class TownGemFusionSession : IDisposable
{
    public enum Block
    {
        None = 0,
        /// <summary>Fewer than three gems are selected; a hint, not an error.</summary>
        NeedMoreGems = 1,
        InvalidInput = 2,
        Mismatch = 3,
        MaxSize = 4,
        InventoryFull = 5,
        InsufficientGold = 6
    }

    /// <summary>A gem of the Inventory or the Stash that can be offered to the fusion.</summary>
    public readonly struct Candidate
    {
        public InventoryList List { get; }
        public int Slot { get; }
        public LootId LootId { get; }
        public string InstanceId { get; }
        public bool IsSelected { get; }

        public Candidate(InventoryList list, int slot, LootId lootId, string instanceId, bool isSelected)
        {
            List = list;
            Slot = slot;
            LootId = lootId;
            InstanceId = instanceId;
            IsSelected = isSelected;
        }
    }

    /// <summary>The live preview of the current selection; output fields are meaningful only when <see cref="CanConfirm"/>.</summary>
    public readonly struct FusionPreview
    {
        public int SelectedCount { get; }
        public Block Block { get; }
        public bool CanConfirm => Block == Block.None;
        public GemFusionRules.Preview Rules { get; }
        public long Gold { get; }
        public int GoldCost { get; }
        public string OutputLootId { get; }

        public FusionPreview(int selectedCount, Block block, GemFusionRules.Preview rules, long gold)
        {
            SelectedCount = selectedCount;
            Block = block;
            Rules = rules;
            Gold = gold;
            GoldCost = rules.CanFuse ? rules.GoldCost : 0;
            OutputLootId = rules.CanFuse ? rules.OutputLootId : null;
        }

        /// <summary>Total spontaneous secondary chance in percent (15 for a conventional Perfect, else 0).</summary>
        public int SecondaryPercent => Rules.CanFuse ? (int)Math.Round(Rules.SecondaryChance * 100f) : 0;
        public long MissingGold => Block == Block.InsufficientGold ? GoldCost - Gold : 0;
    }

    private readonly LocalProfileStore _store;
    private readonly StashTransferCoordinator _coordinator;
    private readonly MerchantGemOperationFlow _flow;
    private readonly List<string> _selected = new List<string>(GemFusionRules.GemsRequired);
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
    public int SelectedCount => _selected.Count;
    /// <summary>The frozen request of the fusion being confirmed (or retried); default otherwise.</summary>
    public FuseGemsRequest Request { get; private set; }

    /// <param name="canMutateBuild">Ready-lock gate shared with merchant trades; null means always allowed.</param>
    /// <param name="isTradeInFlight">True while a merchant trade is being submitted; gem operations wait for it.</param>
    public TownGemFusionSession(LocalProfileStore store, StashTransferCoordinator coordinator,
        Func<bool> canMutateBuild = null, Func<bool> isTradeInFlight = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _coordinator = coordinator;
        _flow = new MerchantGemOperationFlow(store, coordinator, MerchantGemOperation.Fusion, canMutateBuild, isTradeInFlight);
        _flow.Changed += OnFlowChanged;
        _store.ProfileCommitted += OnCommitted;
    }

    /// <summary>Gems with a backend identity: Inventory first, then Stash. Legacy gems without identity cannot be fused.</summary>
    public IReadOnlyList<Candidate> Candidates()
    {
        var candidates = new List<Candidate>();
        Collect(_store.GetLoadout(), InventoryList.Loadout, candidates);
        Collect(_store.GetStash(), InventoryList.Stash, candidates);
        return candidates;
    }

    /// <summary>Selects or deselects the gem at the address; false when it is not a fusable gem or the selection is full.</summary>
    public bool Toggle(InventoryList list, int slot)
    {
        if (_disposed || _flow.IsPending || _flow.IsConfirming) return false;
        if (!TryRead(list, slot, out StashItem item) || !IsFusableGem(item)) return false;
        string id = item.GemInstance.InstanceId;
        if (!_selected.Remove(id))
        {
            if (_selected.Count >= GemFusionRules.GemsRequired) return false;
            _selected.Add(id);
        }
        Reset();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Live preview of the selection: selection hint, rule rejection, Gold, then the output.</summary>
    public FusionPreview Preview()
    {
        long gold = _store.GetCurrency();
        if (!TryBuildInputs(out var inputs, out _)) return new FusionPreview(_selected.Count, Block.NeedMoreGems, default, gold);
        if (inputs.Count < GemFusionRules.GemsRequired) return new FusionPreview(inputs.Count, Block.NeedMoreGems, default, gold);
        GemFusionRules.Preview rules = GemFusionRules.Evaluate(inputs, _store.GetLoadout().Count);
        if (!rules.CanFuse) return new FusionPreview(inputs.Count, BlockFor(rules.Rejection), rules, gold);
        return new FusionPreview(inputs.Count, gold >= rules.GoldCost ? Block.None : Block.InsufficientGold, rules, gold);
    }

    /// <summary>
    /// Freezes the fusion for the explicit confirmation: validates the gates and the preview, then builds the request with a
    /// new transaction id. Nothing is sent and nothing changes locally.
    /// </summary>
    public bool Begin()
    {
        if (_disposed || _flow.IsPending || _flow.IsConfirming) return false;
        if (!_flow.CheckAvailable()) return false;
        FusionPreview preview = Preview();
        if (!preview.CanConfirm)
        {
            _flow.Show(MerchantGemOperationText.FusionBlockMessage(preview.Block, preview.SelectedCount, (int)Math.Min(int.MaxValue, preview.MissingGold)),
                preview.Block == Block.NeedMoreGems ? UpgradeFeedbackKind.Info : UpgradeFeedbackKind.Error);
            return false;
        }

        TryBuildInputs(out _, out var gems);
        var request = new FuseGemsRequest
        {
            transactionId = MerchantGemOperationText.NewTransactionId(),
            expectedRevision = _store.RemoteRevision,
            gems = gems.ToArray()
        };
        Request = request;
        _flow.Arm(request.expectedRevision, () => _coordinator != null
            ? _coordinator.FuseGemsAsync(request, _store) : Task.FromResult(StashTransferOutcome.Unavailable()));
        return true;
    }

    /// <summary>Back from the confirmation (or a pending retry) to the preview; otherwise clears the selection. Never while in flight.</summary>
    public void Cancel()
    {
        if (_disposed || _flow.IsPending) return;
        if (!_flow.Cancel()) _selected.Clear();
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

    private static Block BlockFor(GemFusionRules.Reason reason) => reason switch
    {
        GemFusionRules.Reason.Mismatch => Block.Mismatch,
        GemFusionRules.Reason.MaxSize => Block.MaxSize,
        GemFusionRules.Reason.InventoryFull => Block.InventoryFull,
        GemFusionRules.Reason.InvalidInput => Block.InvalidInput,
        _ => Block.None
    };

    private void OnSucceeded()
    {
        string txId = Request.transactionId;
        _selected.Clear();
        Request = default;
        if (!string.IsNullOrEmpty(txId))
        {
            TownMissionProgressReporter.TryReportTownActivity(
                _store,
                TownMissionActivityTargets.GemFusion,
                $"fusion:{txId}");
            TownMissionProgressReporter.TryReportTownActivity(
                _store,
                TownMissionActivityTargets.GemOperation,
                $"gemfusionop:{txId}");
        }
    }

    private void OnFlowChanged()
    {
        if (!_flow.IsConfirming && !_flow.CanRetry && !_flow.IsPending) Request = default;
        Changed?.Invoke();
    }

    /// <summary>The selection follows the gem instances, so a refreshed profile never leaves a stale address behind.</summary>
    private void OnCommitted(ProfileId profile)
    {
        if (_disposed || profile != _store.ProfileId || _flow.IsPending || _selected.Count == 0) return;
        if (_selected.RemoveAll(id => !TryFind(id, out _, out _)) > 0) Changed?.Invoke();
    }

    private void Reset()
    {
        _flow.Cancel();
        Request = default;
    }

    /// <summary>Addresses and identities of the selected gems in selection order; false on a gem that is gone.</summary>
    private bool TryBuildInputs(out List<GemFusionRules.Input> inputs, out List<FuseGemsRequest.Gem> gems)
    {
        inputs = new List<GemFusionRules.Input>(_selected.Count);
        gems = new List<FuseGemsRequest.Gem>(_selected.Count);
        foreach (string id in _selected)
        {
            if (!TryFind(id, out InventoryList list, out StashItem item)) return false;
            inputs.Add(new GemFusionRules.Input(item.LootId.Value, id, list == InventoryList.Loadout));
            gems.Add(new FuseGemsRequest.Gem { list = list, slot = item.Slot, lootId = item.LootId.Value, instanceId = id });
        }
        return true;
    }

    private bool TryFind(string instanceId, out InventoryList list, out StashItem found)
    {
        list = InventoryList.Loadout;
        if (TryFindIn(_store.GetLoadout(), instanceId, out found)) return true;
        list = InventoryList.Stash;
        return TryFindIn(_store.GetStash(), instanceId, out found);
    }

    private static bool TryFindIn(IReadOnlyList<StashItem> items, string instanceId, out StashItem found)
    {
        foreach (StashItem item in items)
            if (IsFusableGem(item) && string.Equals(item.GemInstance.InstanceId, instanceId, StringComparison.Ordinal)) { found = item; return true; }
        found = default;
        return false;
    }

    private bool TryRead(InventoryList list, int slot, out StashItem found)
    {
        foreach (StashItem item in list == InventoryList.Stash ? _store.GetStash() : _store.GetLoadout())
            if (item.Slot == slot) { found = item; return true; }
        found = default;
        return false;
    }

    private void Collect(IReadOnlyList<StashItem> items, InventoryList list, List<Candidate> into)
    {
        foreach (StashItem item in items)
            if (IsFusableGem(item))
                into.Add(new Candidate(list, item.Slot, item.LootId, item.GemInstance.InstanceId, _selected.Contains(item.GemInstance.InstanceId)));
    }

    /// <summary>
    /// A conventional gem with a backend-issued identity: the only thing the Arcanist offers to the fusion. Elemental and special gems
    /// never fuse (Doc 25 section 5), so they are not candidates and cannot be selected; a Perfect gem is offered and rejected by the rules.
    /// </summary>
    private static bool IsFusableGem(in StashItem item) =>
        item.IsValid && item.Amount == 1 && item.GemInstance.IsPresent && GemCatalogRules.TryGetEntry(item.LootId.Value, out GemCatalogEntry entry) &&
        GemCatalogRules.GetFamily(entry.Type) == GemFamily.Conventional;
}
