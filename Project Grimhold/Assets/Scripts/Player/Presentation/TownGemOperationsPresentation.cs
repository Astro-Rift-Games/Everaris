using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Grimhold.Backend;

/// <summary>
/// Presenter-owned adapter between the Gemas tab and the gem sessions: keeps the active operation of the merchant (Arcanist:
/// fusion or extraction, Blacksmith: removal or imbuing) and rebuilds <see cref="MerchantGemViewModel"/> from fresh previews on
/// every change. Selecting and previewing never mutate the profile (Doc 25 section 12). The imbuing needs two selections, a piece
/// and a gem: both live in one row list (the eligible pieces first, then the elemental gems), so the view stays one thin list.
/// </summary>
public sealed class TownGemOperationsPresentation : IMerchantGemIntentions, IDisposable
{
    private readonly TownGemFusionSession _fusion;
    private readonly TownGemPieceOperationSession _pieces;
    private readonly TownGemImbueSession _imbue;
    private readonly LootDefinitionCatalog _catalog;
    private readonly IReadOnlyList<MerchantGemOperation> _operations;
    private IReadOnlyList<TownGemFusionSession.Candidate> _candidates = Array.Empty<TownGemFusionSession.Candidate>();
    private IReadOnlyList<TownGemPieceOperationSession.Target> _targets = Array.Empty<TownGemPieceOperationSession.Target>();
    private IReadOnlyList<TownGemPieceOperationSession.Target> _imbueTargets = Array.Empty<TownGemPieceOperationSession.Target>();
    private IReadOnlyList<TownGemImbueSession.GemCandidate> _imbueGems = Array.Empty<TownGemImbueSession.GemCandidate>();
    private MerchantGemOperation _operation;
    private bool _disposed;

    public MerchantGemViewModel Current { get; private set; } = MerchantGemViewModel.Empty;
    public event Action<MerchantGemViewModel> Changed;

    /// <param name="fusion">Required for the Arcanist.</param>
    /// <param name="pieces">Required for the Arcanist (extraction) and the Blacksmith (removal).</param>
    /// <param name="imbue">Required for the Blacksmith (imbuing).</param>
    public TownGemOperationsPresentation(TownMerchantType merchant, TownGemFusionSession fusion, TownGemPieceOperationSession pieces,
        LootDefinitionCatalog catalog, TownGemImbueSession imbue = null)
    {
        _operations = MerchantGemTabPolicy.OperationsFor(merchant);
        if (_operations.Count == 0) throw new ArgumentOutOfRangeException(nameof(merchant), merchant, "This merchant has no Gemas tab.");
        _fusion = fusion;
        _pieces = pieces;
        _imbue = imbue;
        _catalog = catalog;
        foreach (MerchantGemOperation operation in _operations)
            switch (operation)
            {
                case MerchantGemOperation.Fusion when fusion == null: throw new ArgumentNullException(nameof(fusion));
                case MerchantGemOperation.Extraction when pieces == null:
                case MerchantGemOperation.Removal when pieces == null: throw new ArgumentNullException(nameof(pieces));
                case MerchantGemOperation.Imbuing when imbue == null: throw new ArgumentNullException(nameof(imbue));
            }
        _operation = _operations[0];
        if (_fusion != null) _fusion.Changed += Refresh;
        if (_pieces != null) _pieces.Changed += Refresh;
        if (_imbue != null) _imbue.Changed += Refresh;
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
        if (_disposed || Busy || index < 0) return;
        switch (_operation)
        {
            case MerchantGemOperation.Fusion:
                if (index < _candidates.Count) _fusion.Toggle(_candidates[index].List, _candidates[index].Slot);
                break;
            case MerchantGemOperation.Extraction:
            case MerchantGemOperation.Removal:
                if (index < _targets.Count) _pieces.Select(_targets[index]);
                break;
            case MerchantGemOperation.Imbuing:
                if (index < _imbueTargets.Count) _imbue.SelectPiece(_imbueTargets[index]);
                else if (index - _imbueTargets.Count < _imbueGems.Count) _imbue.SelectGem(_imbueGems[index - _imbueTargets.Count]);
                break;
        }
    }

    /// <summary>Asks for the operation, confirms it once or resends an unconfirmed request; disabled actions send nothing.</summary>
    public async Task PrimaryAsync()
    {
        if (_disposed || !Current.CanPrimary) return;
        switch (_operation)
        {
            case MerchantGemOperation.Fusion:
                if (_fusion.CanRetry) await _fusion.RetryAsync();
                else if (_fusion.IsConfirming) await _fusion.ConfirmAsync();
                else _fusion.Begin();
                break;
            case MerchantGemOperation.Extraction:
            case MerchantGemOperation.Removal:
                if (_pieces.CanRetry) await _pieces.RetryAsync();
                else if (_pieces.IsConfirming) await _pieces.ConfirmAsync();
                else _pieces.Begin();
                break;
            case MerchantGemOperation.Imbuing:
                if (_imbue.CanRetry) await _imbue.RetryAsync();
                else if (_imbue.IsConfirming) await _imbue.ConfirmAsync();
                else _imbue.Begin();
                break;
        }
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
        if (_imbue != null) _imbue.Changed -= Refresh;
        Changed = null;
    }

    private bool Busy => _operation switch
    {
        MerchantGemOperation.Fusion => _fusion.IsPending,
        MerchantGemOperation.Extraction => _pieces.IsPending,
        MerchantGemOperation.Removal => _pieces.IsPending,
        MerchantGemOperation.Imbuing => _imbue.IsPending,
        _ => throw new InvalidOperationException($"Unknown gem operation {_operation}.")
    };

    private bool Contains(MerchantGemOperation operation)
    {
        foreach (MerchantGemOperation candidate in _operations) if (candidate == operation) return true;
        return false;
    }

    private void ActiveCancel()
    {
        switch (_operation)
        {
            case MerchantGemOperation.Fusion: _fusion.Cancel(); break;
            case MerchantGemOperation.Extraction:
            case MerchantGemOperation.Removal: _pieces.Cancel(); break;
            case MerchantGemOperation.Imbuing: _imbue.Cancel(); break;
        }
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
        Current = _operation switch
        {
            MerchantGemOperation.Fusion => BuildFusion(modes),
            MerchantGemOperation.Extraction => BuildPiece(modes),
            MerchantGemOperation.Removal => BuildPiece(modes),
            MerchantGemOperation.Imbuing => BuildImbue(modes),
            _ => throw new InvalidOperationException($"Unknown gem operation {_operation}.")
        };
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
                lines.AddRange(MerchantGemOperationText.FusionPreviewLines(OutputName(preview.OutputLootId), preview.GoldCost, preview.SecondaryPercent,
                    SelectedTitles(rows)));
                int owned = (int)Math.Min(int.MaxValue, preview.Gold);
                costs.Add(new UpgradeCostLine("Oro", preview.GoldCost, owned, preview.Gold >= preview.GoldCost, string.Empty));
            }
            if (!preview.CanConfirm)
                block = MerchantGemOperationText.FusionBlockMessage(preview.Block, preview.SelectedCount, (int)Math.Min(int.MaxValue, preview.MissingGold));
        }
        if (_fusion.IsConfirming) AddConfirmingHint(lines);

        MerchantGemViewModel.PrimaryAction primary = _fusion.CanRetry ? MerchantGemViewModel.PrimaryAction.Retry :
            _fusion.IsConfirming ? MerchantGemViewModel.PrimaryAction.Confirm : MerchantGemViewModel.PrimaryAction.Begin;
        bool canPrimary = !_fusion.IsPending && (primary != MerchantGemViewModel.PrimaryAction.Begin || preview.CanConfirm);
        return new MerchantGemViewModel(rows, modes, _operation, MerchantGemTabPolicy.Label(_operation) + " de gemas",
            $"{preview.SelectedCount}/{GemFusionRules.GemsRequired} gemas seleccionadas", lines, costs, block, _fusion.Message,
            _fusion.MessageKind, primary, PrimaryLabel(primary), canPrimary,
            !_fusion.IsPending && (_fusion.SelectedCount > 0 || _fusion.IsConfirming || _fusion.CanRetry),
            _fusion.IsPending, _fusion.IsConfirming, false);
    }

    private static List<string> SelectedTitles(MerchantUpgradeRowViewModel[] rows)
    {
        var titles = new List<string>(GemFusionRules.GemsRequired);
        foreach (MerchantUpgradeRowViewModel row in rows) if (row.IsSelected) titles.Add(row.Title);
        return titles;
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
                    ? MerchantGemOperationText.ExtractionPreviewLines(preview.GemCount, selected.IsEquipped)
                    : MerchantGemOperationText.RemovalPreviewLines(preview.GemCount));
            else block = MerchantGemOperationText.PieceBlockMessage(preview.Reason, preview.GemCount, preview.AvailableSlots);
        }
        else lines.Add(_targets.Count == 0 ? MerchantGemOperationText.NoPiecesHint : MerchantGemOperationText.SelectPieceHint);
        if (_pieces.IsConfirming) AddConfirmingHint(lines);

        MerchantGemViewModel.PrimaryAction primary = _pieces.CanRetry ? MerchantGemViewModel.PrimaryAction.Retry :
            _pieces.IsConfirming ? MerchantGemViewModel.PrimaryAction.Confirm : MerchantGemViewModel.PrimaryAction.Begin;
        bool canPrimary = !_pieces.IsPending && (primary != MerchantGemViewModel.PrimaryAction.Begin ||
            hasSelected && _pieces.Preview(selected).CanConfirm);
        return new MerchantGemViewModel(rows, modes, _operation, MerchantGemTabPolicy.Label(_operation), subtitle, lines,
            Array.Empty<UpgradeCostLine>(), block, _pieces.Message, _pieces.MessageKind, primary, PrimaryLabel(primary), canPrimary,
            !_pieces.IsPending && (hasSelected || _pieces.IsConfirming || _pieces.CanRetry), _pieces.IsPending, _pieces.IsConfirming,
            hasSelected && selected.IsEquipped);
    }

    private MerchantGemViewModel BuildImbue(MerchantGemViewModel.Mode[] modes)
    {
        _imbueTargets = _imbue.Targets();
        _imbueGems = _imbue.Candidates();
        bool hasPiece = _imbue.TryGetSelectedPiece(out TownGemPieceOperationSession.Target piece);
        bool hasGem = _imbue.TryGetSelectedGem(out TownGemImbueSession.GemCandidate gem);
        var rows = new MerchantUpgradeRowViewModel[_imbueTargets.Count + _imbueGems.Count];
        for (int i = 0; i < _imbueTargets.Count; i++)
            rows[i] = ImbuePieceRow(_imbueTargets[i], hasPiece && _imbueTargets[i].Instance.InstanceId == piece.Instance.InstanceId);
        for (int i = 0; i < _imbueGems.Count; i++)
            rows[_imbueTargets.Count + i] = ImbueGemRow(_imbueGems[i], hasGem && _imbueGems[i].InstanceId == gem.InstanceId);

        TownGemImbueSession.ImbuePreview preview = _imbue.Preview();
        var lines = new List<string>();
        var costs = new List<UpgradeCostLine>();
        string block = string.Empty;
        if (!preview.IsComplete) lines.Add(ImbueSelectionHint(hasPiece, hasGem));
        else
        {
            if (preview.ShowsResult)
            {
                lines.AddRange(MerchantGemOperationText.ImbuePreviewLines(preview.Result, preview.IsWeapon, preview.GoldCost, GemName(gem.LootId), preview.Replaced));
                costs.Add(new UpgradeCostLine("Oro", preview.GoldCost, (int)Math.Min(int.MaxValue, preview.Gold), preview.Gold >= preview.GoldCost, string.Empty));
            }
            if (!preview.CanConfirm)
                block = MerchantGemOperationText.ImbueBlockMessage(preview.Reason, (int)Math.Min(int.MaxValue, preview.MissingGold));
        }
        if (_imbue.IsConfirming) AddConfirmingHint(lines);

        string subtitle = hasPiece && hasGem ? PieceName(piece.LootId) + " + " + GemName(gem.LootId) :
            hasPiece ? PieceName(piece.LootId) : hasGem ? GemName(gem.LootId) : MerchantGemOperationText.ImbueScopeNote;
        MerchantGemViewModel.PrimaryAction primary = _imbue.CanRetry ? MerchantGemViewModel.PrimaryAction.Retry :
            _imbue.IsConfirming ? MerchantGemViewModel.PrimaryAction.Confirm : MerchantGemViewModel.PrimaryAction.Begin;
        bool canPrimary = !_imbue.IsPending && (primary != MerchantGemViewModel.PrimaryAction.Begin || preview.CanConfirm);
        return new MerchantGemViewModel(rows, modes, _operation, ImbueTitle, subtitle, lines, costs, block, _imbue.Message,
            _imbue.MessageKind, primary, PrimaryLabel(primary), canPrimary,
            !_imbue.IsPending && (hasPiece || hasGem || _imbue.IsConfirming || _imbue.CanRetry), _imbue.IsPending, _imbue.IsConfirming,
            hasPiece && piece.IsEquipped);
    }

    private string ImbueSelectionHint(bool hasPiece, bool hasGem)
    {
        if (_imbueTargets.Count == 0) return MerchantGemOperationText.NoImbuePiecesHint;
        if (_imbueGems.Count == 0) return MerchantGemOperationText.NoElementalGemsHint;
        if (hasPiece) return MerchantGemOperationText.SelectImbueGemHint;
        return hasGem ? MerchantGemOperationText.SelectImbuePieceHint : MerchantGemOperationText.SelectImbueHint;
    }

    private const string ImbueTitle = "Imbución elemental";
    private const string ConfirmingHint = "Confirma para continuar. Cancelar no cambia nada.";

    /// <summary>Audit C5: the irreversible consequence is the last line read before confirming, so the hint goes above the first warning.</summary>
    private static void AddConfirmingHint(List<string> lines)
    {
        int firstWarning = lines.FindIndex(l => l.StartsWith("Advertencia:", StringComparison.Ordinal));
        if (firstWarning < 0) lines.Add(ConfirmingHint);
        else lines.Insert(firstWarning, ConfirmingHint);
    }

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
        TownGemPieceOperationSession.PiecePreview preview = _pieces.Preview(target);
        bool available = preview.CanConfirm;
        // A disabled row says why in its tooltip, in the words the block shows once the row is selected.
        string availability = available
            ? "Disponible"
            : "No disponible\n" + MerchantGemOperationText.PieceBlockMessage(preview.Reason, preview.GemCount, preview.AvailableSlots);
        LootDefinition definition = null;
        _catalog?.TryGet(target.LootId.Value, out definition);
        return new MerchantUpgradeRowViewModel(target.IsEquipped ? name + " (Equipado)" : name, isSelected, name, subtitle,
            target.IsEquipped, available, availability, target.LootId.Value, definition != null ? definition.Icon : null,
            subtitle + (target.IsEquipped ? "\nEquipado" : string.Empty) + "\n" + availability);
    }

    private MerchantUpgradeRowViewModel ImbuePieceRow(in TownGemPieceOperationSession.Target target, bool isSelected)
    {
        string name = PieceName(target.LootId);
        string current = ImbueText.Line(target.Instance.Imbue, target.Kind == GemSocketPieceKind.Weapon);
        string state = current.Length > 0 ? "Imbución: " + current : "Sin imbución";
        LootDefinition definition = null;
        _catalog?.TryGet(target.LootId.Value, out definition);
        return new MerchantUpgradeRowViewModel(target.IsEquipped ? name + " (Equipado)" : name, isSelected, name, state, target.IsEquipped, true,
            string.Empty, target.LootId.Value, definition != null ? definition.Icon : null, state + (target.IsEquipped ? "\nEquipado" : string.Empty));
    }

    private MerchantUpgradeRowViewModel ImbueGemRow(in TownGemImbueSession.GemCandidate candidate, bool isSelected)
    {
        string name = GemName(candidate.LootId);
        string where = candidate.List == InventoryList.Loadout ? "Inventario" : "Stash";
        string subtitle = "Gema elemental · " + where;
        string result = string.Empty;
        if (GemCatalogRules.TryGetEntry(candidate.LootId.Value, out GemCatalogEntry entry) && GemImbuingRules.TryGetElement(entry.Type, out ImbueElement element))
            result = ImbueText.Name(new EquipmentImbue(element, GemImbuingRules.GetLevel(entry.Size)));
        LootDefinition definition = null;
        _catalog?.TryGet(candidate.LootId.Value, out definition);
        return new MerchantUpgradeRowViewModel(name + " (" + where + ")", isSelected, name, subtitle, false, true, string.Empty,
            candidate.LootId.Value, definition != null ? definition.Icon : null, subtitle + (result.Length > 0 ? "\nAl imbuir: " + result : string.Empty));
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
