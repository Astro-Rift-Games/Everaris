using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Grimhold.Backend;

/// <summary>
/// Presenter-owned adapter between the Gemas tab and the gem sessions: keeps the active operation of the merchant (Arcanist:
/// fusion or extraction, Blacksmith: removal) and rebuilds <see cref="MerchantGemViewModel"/> from fresh previews on every
/// change. Selecting and previewing never mutate the profile (Doc 25 section 12).
/// </summary>
public sealed class TownGemOperationsPresentation : IMerchantGemIntentions, IDisposable
{
    private readonly TownGemFusionSession _fusion;
    private readonly TownGemPieceOperationSession _pieces;
    private readonly LootDefinitionCatalog _catalog;
    private readonly IReadOnlyList<MerchantGemOperation> _operations;
    private IReadOnlyList<TownGemFusionSession.Candidate> _candidates = Array.Empty<TownGemFusionSession.Candidate>();
    private IReadOnlyList<TownGemPieceOperationSession.Target> _targets = Array.Empty<TownGemPieceOperationSession.Target>();
    private MerchantGemOperation _operation;
    private bool _disposed;

    public MerchantGemViewModel Current { get; private set; } = MerchantGemViewModel.Empty;
    public event Action<MerchantGemViewModel> Changed;

    /// <param name="fusion">Required for the Arcanist.</param>
    /// <param name="pieces">Required for the Arcanist (extraction) and the Blacksmith (removal).</param>
    public TownGemOperationsPresentation(TownMerchantType merchant, TownGemFusionSession fusion, TownGemPieceOperationSession pieces,
        LootDefinitionCatalog catalog)
    {
        _operations = MerchantGemTabPolicy.OperationsFor(merchant);
        if (_operations.Count == 0) throw new ArgumentOutOfRangeException(nameof(merchant), merchant, "This merchant has no Gemas tab.");
        _fusion = fusion;
        _pieces = pieces;
        _catalog = catalog;
        foreach (MerchantGemOperation operation in _operations)
            if (operation == MerchantGemOperation.Fusion ? fusion == null : pieces == null)
                throw new ArgumentNullException(operation == MerchantGemOperation.Fusion ? nameof(fusion) : nameof(pieces));
        _operation = _operations[0];
        if (_fusion != null) _fusion.Changed += Refresh;
        if (_pieces != null) _pieces.Changed += Refresh;
        Rebuild();
    }

    public void SelectMode(MerchantGemOperation operation)
    {
        if (_disposed || operation == _operation || Busy || !Contains(operation)) return;
        // Leaving a mode drops its confirmation and its selection: nothing is carried into the other operation.
        ActiveCancel();
        ActiveCancel();
        _operation = operation;
        Refresh();
    }

    public void SelectItem(int index)
    {
        if (_disposed || Busy) return;
        if (_operation == MerchantGemOperation.Fusion)
        {
            if (index >= 0 && index < _candidates.Count) _fusion.Toggle(_candidates[index].List, _candidates[index].Slot);
        }
        else if (index >= 0 && index < _targets.Count) _pieces.Select(_targets[index]);
    }

    /// <summary>Asks for the operation, confirms it once or resends an unconfirmed request; disabled actions send nothing.</summary>
    public async Task PrimaryAsync()
    {
        if (_disposed || !Current.CanPrimary) return;
        if (_operation == MerchantGemOperation.Fusion)
        {
            if (_fusion.CanRetry) await _fusion.RetryAsync();
            else if (_fusion.IsConfirming) await _fusion.ConfirmAsync();
            else _fusion.Begin();
        }
        else if (_pieces.CanRetry) await _pieces.RetryAsync();
        else if (_pieces.IsConfirming) await _pieces.ConfirmAsync();
        else _pieces.Begin();
    }

    public void Cancel()
    {
        if (_disposed || Busy) return;
        ActiveCancel();
    }

    public void Dispose()
    {
        _disposed = true;
        if (_fusion != null) _fusion.Changed -= Refresh;
        if (_pieces != null) _pieces.Changed -= Refresh;
        Changed = null;
    }

    private bool Busy => _operation == MerchantGemOperation.Fusion ? _fusion.IsPending : _pieces.IsPending;

    private bool Contains(MerchantGemOperation operation)
    {
        foreach (MerchantGemOperation candidate in _operations) if (candidate == operation) return true;
        return false;
    }

    private void ActiveCancel()
    {
        if (_operation == MerchantGemOperation.Fusion) _fusion.Cancel();
        else _pieces.Cancel();
    }

    private void Refresh()
    {
        if (_disposed) return;
        Rebuild();
        Changed?.Invoke(Current);
    }

    private void Rebuild()
    {
        var modes = new MerchantGemViewModel.Mode[_operations.Count];
        for (int i = 0; i < modes.Length; i++)
            modes[i] = new MerchantGemViewModel.Mode(_operations[i], MerchantGemTabPolicy.Label(_operations[i]), _operations[i] == _operation);
        Current = _operation == MerchantGemOperation.Fusion ? BuildFusion(modes) : BuildPiece(modes);
    }

    private MerchantGemViewModel BuildFusion(MerchantGemViewModel.Mode[] modes)
    {
        _candidates = _fusion.Candidates();
        var rows = new MerchantUpgradeRowViewModel[_candidates.Count];
        for (int i = 0; i < rows.Length; i++) rows[i] = GemRow(_candidates[i]);
        TownGemFusionSession.FusionPreview preview = _fusion.Preview();

        var lines = new List<string>();
        var costs = new List<UpgradeCostLine>();
        string block = string.Empty;
        if (_candidates.Count == 0) lines.Add(MerchantGemOperationText.NoGemsHint);
        else if (preview.Block == TownGemFusionSession.Block.NeedMoreGems)
            lines.Add(MerchantGemOperationText.FusionBlockMessage(preview.Block, preview.SelectedCount, 0));
        else
        {
            if (preview.Rules.CanFuse)
            {
                lines.AddRange(MerchantGemOperationText.FusionPreviewLines(OutputName(preview.OutputLootId), preview.GoldCost, preview.SecondaryPercent));
                int owned = (int)Math.Min(int.MaxValue, preview.Gold);
                costs.Add(new UpgradeCostLine("Oro", preview.GoldCost, owned, preview.Gold >= preview.GoldCost, string.Empty));
            }
            if (!preview.CanConfirm)
                block = MerchantGemOperationText.FusionBlockMessage(preview.Block, preview.SelectedCount, (int)Math.Min(int.MaxValue, preview.MissingGold));
        }
        if (_fusion.IsConfirming) lines.Add(ConfirmingHint);

        MerchantGemViewModel.PrimaryAction primary = _fusion.CanRetry ? MerchantGemViewModel.PrimaryAction.Retry :
            _fusion.IsConfirming ? MerchantGemViewModel.PrimaryAction.Confirm : MerchantGemViewModel.PrimaryAction.Begin;
        bool canPrimary = !_fusion.IsPending && (primary != MerchantGemViewModel.PrimaryAction.Begin || preview.CanConfirm);
        return new MerchantGemViewModel(rows, modes, _operation, MerchantGemTabPolicy.Label(_operation) + " de gemas",
            $"{preview.SelectedCount}/{GemFusionRules.GemsRequired} gemas seleccionadas", lines, costs, block, _fusion.Message,
            _fusion.MessageKind, primary, PrimaryLabel(primary), canPrimary,
            !_fusion.IsPending && (_fusion.SelectedCount > 0 || _fusion.IsConfirming || _fusion.CanRetry),
            _fusion.IsPending, _fusion.IsConfirming, false);
    }

    private MerchantGemViewModel BuildPiece(MerchantGemViewModel.Mode[] modes)
    {
        _targets = _pieces.Targets();
        bool hasSelected = _pieces.TryGetSelected(out TownGemPieceOperationSession.Target selected);
        var rows = new MerchantUpgradeRowViewModel[_targets.Count];
        for (int i = 0; i < rows.Length; i++)
            rows[i] = PieceRow(_targets[i], hasSelected && _targets[i].Instance.InstanceId == selected.Instance.InstanceId);

        var lines = new List<string>();
        string block = string.Empty;
        string subtitle = MerchantGemOperationText.SelectPieceHint;
        if (hasSelected)
        {
            TownGemPieceOperationSession.PiecePreview preview = _pieces.Preview(selected);
            subtitle = PieceName(selected.LootId);
            if (preview.CanConfirm)
                lines.AddRange(_operation == MerchantGemOperation.Extraction
                    ? MerchantGemOperationText.ExtractionPreviewLines(preview.GemCount)
                    : MerchantGemOperationText.RemovalPreviewLines(preview.GemCount));
            else block = MerchantGemOperationText.PieceBlockMessage(preview.Reason, preview.GemCount, preview.AvailableSlots);
        }
        else lines.Add(_targets.Count == 0 ? MerchantGemOperationText.NoPiecesHint : MerchantGemOperationText.SelectPieceHint);
        if (_pieces.IsConfirming) lines.Add(ConfirmingHint);

        MerchantGemViewModel.PrimaryAction primary = _pieces.CanRetry ? MerchantGemViewModel.PrimaryAction.Retry :
            _pieces.IsConfirming ? MerchantGemViewModel.PrimaryAction.Confirm : MerchantGemViewModel.PrimaryAction.Begin;
        bool canPrimary = !_pieces.IsPending && (primary != MerchantGemViewModel.PrimaryAction.Begin ||
            hasSelected && _pieces.Preview(selected).CanConfirm);
        return new MerchantGemViewModel(rows, modes, _operation, MerchantGemTabPolicy.Label(_operation), subtitle, lines,
            Array.Empty<UpgradeCostLine>(), block, _pieces.Message, _pieces.MessageKind, primary, PrimaryLabel(primary), canPrimary,
            !_pieces.IsPending && (hasSelected || _pieces.IsConfirming || _pieces.CanRetry), _pieces.IsPending, _pieces.IsConfirming,
            hasSelected && selected.IsEquipped);
    }

    private const string ConfirmingHint = "Confirma para continuar. Cancelar no cambia nada.";

    private string PrimaryLabel(MerchantGemViewModel.PrimaryAction primary) => primary switch
    {
        MerchantGemViewModel.PrimaryAction.Confirm => MerchantGemOperationText.FinalConfirmLabel,
        MerchantGemViewModel.PrimaryAction.Retry => MerchantGemOperationText.RetryLabel,
        _ => MerchantGemOperationText.ConfirmLabel(_operation)
    };

    private MerchantUpgradeRowViewModel GemRow(in TownGemFusionSession.Candidate candidate)
    {
        string name = GemName(candidate.LootId);
        string where = candidate.List == InventoryList.Loadout ? "Inventario" : "Stash";
        LootDefinition definition = null;
        _catalog?.TryGet(candidate.LootId.Value, out definition);
        return new MerchantUpgradeRowViewModel(name + " (" + where + ")", candidate.IsSelected, name, where, false, true, string.Empty,
            candidate.LootId.Value, definition != null ? definition.Icon : null, where);
    }

    private MerchantUpgradeRowViewModel PieceRow(in TownGemPieceOperationSession.Target target, bool isSelected)
    {
        string name = PieceName(target.LootId);
        string subtitle = target.GemCount == 0 ? "Sin gemas instaladas" : MerchantGemOperationText.GemCount(target.GemCount) + " instaladas";
        bool available = _pieces.Preview(target).CanConfirm;
        string availability = available ? "Disponible" : "No disponible";
        LootDefinition definition = null;
        _catalog?.TryGet(target.LootId.Value, out definition);
        return new MerchantUpgradeRowViewModel(target.IsEquipped ? name + " (Equipado)" : name, isSelected, name, subtitle,
            target.IsEquipped, available, availability, target.LootId.Value, definition != null ? definition.Icon : null,
            subtitle + (target.IsEquipped ? "\nEquipado" : string.Empty) + "\n" + availability);
    }

    private string OutputName(string lootId) => GemName(new LootId(lootId));

    private string GemName(LootId lootId)
    {
        if (_catalog != null && _catalog.TryGet(lootId.Value, out LootDefinition definition) && !string.IsNullOrEmpty(definition.DisplayName))
            return definition.DisplayName;
        return GemCatalogRules.TryGetEntry(lootId.Value, out GemCatalogEntry entry) ? entry.DisplayName : lootId.Value;
    }

    private string PieceName(LootId lootId) =>
        _catalog != null && _catalog.TryGet(lootId.Value, out LootDefinition definition) && !string.IsNullOrEmpty(definition.DisplayName)
            ? definition.DisplayName : lootId.Value;
}
