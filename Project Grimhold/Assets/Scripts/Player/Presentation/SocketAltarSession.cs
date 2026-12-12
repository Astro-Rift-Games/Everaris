using System;
using System.Collections.Generic;

/// <summary>
/// Screen-local state of one visit to the Dungeon socket Altar (Doc 25 section 7, TASK-349 S7). It builds the candidate pieces from the
/// local player's replicated backpack and equipment, previews the cost of the next socket and the two payments with the verdict of
/// <see cref="SocketAltarRules.Evaluate"/> on local copies (never a second implementation of a check), sends the request that State
/// Authority validates and follows the reservation and the 5 s timer the Altar replicates. It owns no authoritative state: opening the
/// panel reserves nothing, a confirmed request is only an intention and closing the panel while the ritual runs sends the cancel.
/// <para>
/// The lists are rebuilt when the backpack or the equipment revision moves, never every frame; <see cref="Refresh"/> is the cheap poll the
/// presenter runs each frame. The three ports keep the class free of Fusion so it is covered in EditMode with fakes.
/// </para>
/// </summary>
public sealed class SocketAltarSession : IDisposable
{
    /// <summary>Equipped pieces in the order the panel lists them: weapon sets first, then the armor pieces, then the necklace.</summary>
    private static readonly EquipmentSlot[] EquippedOrder =
    {
        EquipmentSlot.WeaponSetAMainHand,
        EquipmentSlot.WeaponSetAOffHand,
        EquipmentSlot.WeaponSetBMainHand,
        EquipmentSlot.WeaponSetBOffHand,
        EquipmentSlot.Helmet,
        EquipmentSlot.Armor,
        EquipmentSlot.Gloves,
        EquipmentSlot.Boots,
        EquipmentSlot.Necklace
    };

    private readonly ISocketAltarBackpack _backpack;
    private readonly ISocketAltarEquipment _equipment;
    private readonly LootInventorySlot[] _slots = new LootInventorySlot[LootInventoryRules.PhysicalSlotCount];
    private readonly EquipmentUnitNetworkData[] _records = new EquipmentUnitNetworkData[LootInventoryRules.PhysicalSlotCount];
    private readonly List<SocketAltarTarget> _targets = new();
    private readonly List<SocketAltarSacrificeOption> _sacrifices = new();
    private ISocketAltarEndpoint _altar;
    private SocketAltarStage _stage;
    private int _backpackRevision = -1;
    private int _equipmentRevision = -1;
    private int _selectedTarget = -1;
    private int _selectedSacrifice = -1;
    private int _sacrificeSlot = -1;
    private int _sacrificeCatalogIndex = -1;
    private bool _observedSpent;
    private bool _observedBusy;
    private bool _hasCompleteSelection;
    private bool _disposed;

    public SocketAltarSession(ISocketAltarBackpack backpack, ISocketAltarEquipment equipment)
    {
        _backpack = backpack ?? throw new ArgumentNullException(nameof(backpack));
        _equipment = equipment ?? throw new ArgumentNullException(nameof(equipment));
    }

    /// <summary>The visible state changed; the view redraws. Progress is polled by the view and never raises this.</summary>
    public event Action Changed;

    /// <summary>
    /// A message for the HUD notice (second argument: true when it reports something that did not happen, so the HUD paints it Negative): a
    /// completed ritual and every rejection or interruption of the local player, with the panel open or closed
    /// (an open panel also keeps the text as <see cref="Message"/>, so the player cannot miss it inside the panel only).
    /// </summary>
    public event Action<string, bool> Notice;

    public SocketAltarStage Stage => _stage;
    public bool IsOpen => _stage != SocketAltarStage.Closed;
    public IReadOnlyList<SocketAltarTarget> Targets => _targets;
    public int SelectedTargetIndex => _selectedTarget;
    public bool HasTarget => _selectedTarget >= 0 && _selectedTarget < _targets.Count;
    public SocketAltarTarget SelectedTarget => HasTarget ? _targets[_selectedTarget] : default;
    public SocketAltarPaymentKind Payment { get; private set; } = SocketAltarPaymentKind.Materials;
    public IReadOnlyList<SocketAltarSacrificeOption> Sacrifices => _sacrifices;
    public int SelectedSacrificeIndex => _selectedSacrifice;
    public SocketAltarMaterials Materials { get; private set; }
    public bool ShowsSacrificeWarning => Payment == SocketAltarPaymentKind.Sacrifice;

    /// <summary>What the player is told about the current selection: what is missing, the rule's failure, or that it is ready.</summary>
    public string Verdict { get; private set; } = SocketAltarText.SelectPiece;

    /// <summary>The failure <see cref="SocketAltarRules.Evaluate"/> returned for the complete selection; None while it is incomplete.</summary>
    public SocketAltarFailure VerdictFailure { get; private set; }

    /// <summary>The last result or refusal to show in the panel; null when there is none.</summary>
    public string Message { get; private set; }

    /// <summary>Progress of the running ritual from 0 to 1, read live from the Altar's replicated timer; 0 outside the ritual.</summary>
    public float Progress => _stage == SocketAltarStage.Ritual && _altar != null ? _altar.RitualProgress : 0f;

    /// <summary>Why the Altar itself cannot be used now ("Altar agotado", "Altar en uso"); empty while it can.</summary>
    public string AltarStatus
    {
        get
        {
            if (_altar == null) return string.Empty;
            if (_altar.IsSpent) return SocketAltarText.SpentExplanation;
            return _altar.IsReserved && !_altar.IsReservedByLocalPlayer
                ? SocketAltarText.ReservedExplanation
                : string.Empty;
        }
    }

    /// <summary>The selection is complete, the Altar is free and the rule accepts it: Confirm sends the request.</summary>
    public bool CanConfirm =>
        _stage == SocketAltarStage.Selecting && _altar != null && _hasCompleteSelection &&
        VerdictFailure == SocketAltarFailure.None && AltarStatus.Length == 0;

    /// <summary>
    /// Opens the panel for <paramref name="altar"/>. Nothing is reserved or sent. When the local player already holds the Altar (the
    /// interaction reopens it while the ritual runs) the panel goes straight to the ritual.
    /// </summary>
    public void Open(ISocketAltarEndpoint altar)
    {
        if (_disposed) return;
        if (altar == null) throw new ArgumentNullException(nameof(altar));
        if (IsOpen && ReferenceEquals(_altar, altar)) return;

        _altar = altar;
        _stage = altar.IsReservedByLocalPlayer ? SocketAltarStage.Ritual : SocketAltarStage.Selecting;
        _selectedTarget = -1;
        _sacrificeSlot = -1;
        _sacrificeCatalogIndex = -1;
        Payment = SocketAltarPaymentKind.Materials;
        Message = null;
        _observedSpent = altar.IsSpent;
        _observedBusy = altar.IsReserved && !altar.IsReservedByLocalPlayer;
        Rebuild();
        Changed?.Invoke();
    }

    /// <summary>
    /// Closes the panel. While a ritual runs or its request is in flight the cancel is sent first: both requests travel on one ordered
    /// reliable channel, so even a cancel sent before the reservation shows is resolved after the request. With no ritual running
    /// nothing is sent.
    /// </summary>
    public void Close()
    {
        if (!IsOpen) return;
        bool cancel = _stage == SocketAltarStage.Requesting || _stage == SocketAltarStage.Ritual;
        CloseWithoutCancel();
        if (cancel) _altar.TryCancelRitual();
    }

    /// <summary>Asks State Authority to cancel the running ritual; the panel stays open and the outcome returns it to the selection.</summary>
    public void CancelRitual()
    {
        if (!IsOpen || _stage != SocketAltarStage.Requesting && _stage != SocketAltarStage.Ritual) return;
        _altar.TryCancelRitual();
    }

    public void SelectTarget(int index)
    {
        if (_stage != SocketAltarStage.Selecting || index < 0 || index >= _targets.Count || !_targets[index].IsSelectable) return;
        if (index == _selectedTarget) return;
        _selectedTarget = index;
        _sacrificeSlot = -1;
        _sacrificeCatalogIndex = -1;
        Message = null;
        RebuildSelection();
        Changed?.Invoke();
    }

    public void SelectPayment(SocketAltarPaymentKind payment)
    {
        if (_stage != SocketAltarStage.Selecting || payment == Payment) return;
        if (payment != SocketAltarPaymentKind.Materials && payment != SocketAltarPaymentKind.Sacrifice) return;
        Payment = payment;
        _sacrificeSlot = -1;
        _sacrificeCatalogIndex = -1;
        Message = null;
        RebuildSelection();
        Changed?.Invoke();
    }

    public void SelectSacrifice(int index)
    {
        if (_stage != SocketAltarStage.Selecting || Payment != SocketAltarPaymentKind.Sacrifice || index < 0 ||
            index >= _sacrifices.Count || !_sacrifices[index].IsSelectable) return;
        _sacrificeSlot = _sacrifices[index].Slot;
        _sacrificeCatalogIndex = _sacrifices[index].CatalogIndex;
        _selectedSacrifice = index;
        Message = null;
        EvaluateSelection();
        Changed?.Invoke();
    }

    /// <summary>Sends the request the selection describes, once. State Authority decides; nothing is written here.</summary>
    public void Confirm()
    {
        if (!CanConfirm) return;
        SocketAltarTarget target = _targets[_selectedTarget];
        int sacrificeSlot = Payment == SocketAltarPaymentKind.Sacrifice ? _sacrificeSlot : -1;
        int targetSlot = target.IsEquipped ? (int)target.EquippedSlot : target.BackpackSlot;
        if (!SocketAltarRitualRequest.TryCreate(target.IsEquipped, targetSlot, (int)Payment, sacrificeSlot,
                out SocketAltarRitualRequest request, _backpack.Revision) || !_altar.TryRequestRitual(request))
        {
            Message = SocketAltarText.RequestNotSent;
            Changed?.Invoke();
            return;
        }

        Message = null;
        _stage = SocketAltarStage.Requesting;
        Changed?.Invoke();
    }

    /// <summary>
    /// Shows one observable result of the Altar. Only an outcome of the local player counts (a rejection reaches only its requester;
    /// a completed or interrupted ritual is replicated to everyone). A completed ritual closes the panel; an interruption by death,
    /// Downed or disconnection closes it too; any other interruption or rejection keeps it open with the reason.
    /// </summary>
    public void Observe(SocketAltarOutcomeEvent outcome)
    {
        if (_disposed || _altar == null || outcome.Player != _altar.LocalPlayer) return;
        string text = SocketAltarText.Outcome(outcome);

        switch (outcome.Kind)
        {
            case SocketAltarOutcomeKind.Completed:
                CloseWithoutCancel();
                Notice?.Invoke(text, false);
                break;
            case SocketAltarOutcomeKind.Interrupted:
                if (!IsOpen)
                {
                    Notice?.Invoke(text, true);
                    break;
                }

                _stage = SocketAltarStage.Selecting;
                Message = text;
                if (ClosesPanel(outcome.Reason)) CloseWithoutCancel();
                else Changed?.Invoke();
                Notice?.Invoke(text, true);
                break;
            case SocketAltarOutcomeKind.Rejected:
                if (!IsOpen)
                {
                    Notice?.Invoke(text, true);
                    break;
                }

                if (_stage == SocketAltarStage.Requesting) _stage = SocketAltarStage.Selecting;
                Message = text;
                Changed?.Invoke();
                Notice?.Invoke(text, true);
                break;
        }
    }

    /// <summary>
    /// The cheap poll the presenter runs every frame while the panel is open: rebuilds the lists only when the backpack or equipment
    /// revision moved and follows the Altar's replicated state (spent, reserved, reserved by the local player).
    /// </summary>
    public void Refresh()
    {
        if (_disposed || !IsOpen) return;
        bool changed = false;
        if (_backpack.Revision != _backpackRevision || _equipment.Revision != _equipmentRevision)
        {
            Rebuild();
            changed = true;
        }

        bool spent = _altar.IsSpent;
        bool mine = _altar.IsReservedByLocalPlayer;
        bool busy = _altar.IsReserved && !mine;
        if (spent != _observedSpent || busy != _observedBusy)
        {
            _observedSpent = spent;
            _observedBusy = busy;
            changed = true;
        }

        SocketAltarStage next = _stage;
        switch (_stage)
        {
            case SocketAltarStage.Requesting:
                if (mine) next = SocketAltarStage.Ritual;
                else if (spent || busy) next = SocketAltarStage.Selecting;
                break;
            case SocketAltarStage.Ritual:
                if (!mine) next = SocketAltarStage.Selecting;
                break;
            case SocketAltarStage.Selecting:
                if (mine) next = SocketAltarStage.Ritual;
                break;
        }

        if (next != _stage)
        {
            _stage = next;
            changed = true;
        }

        if (changed) Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Close();
        _disposed = true;
        Changed = null;
        Notice = null;
    }

    private static bool ClosesPanel(SocketAltarOutcomeReason reason) =>
        reason == SocketAltarOutcomeReason.Dead || reason == SocketAltarOutcomeReason.Downed ||
        reason == SocketAltarOutcomeReason.Disconnected;

    private void CloseWithoutCancel()
    {
        _stage = SocketAltarStage.Closed;
        _selectedTarget = -1;
        _selectedSacrifice = -1;
        _sacrificeSlot = -1;
        _sacrificeCatalogIndex = -1;
        Message = null;
        Changed?.Invoke();
    }

    // ---- building the lists --------------------------------------------------------------------------------------------------

    /// <summary>Reads the backpack and the equipment again and rebuilds every list, keeping the selection that still holds.</summary>
    private void Rebuild()
    {
        _backpackRevision = _backpack.Revision;
        _equipmentRevision = _equipment.Revision;
        for (int slot = 0; slot < _slots.Length; slot++)
        {
            if (_backpack.TryGetSlot(slot, out _slots[slot], out _records[slot])) continue;
            _slots[slot] = default;
            _records[slot] = default;
        }

        SocketAltarTarget previous = HasTarget ? _targets[_selectedTarget] : default;
        bool hadTarget = HasTarget;
        BuildTargets();
        _selectedTarget = -1;
        if (hadTarget)
        {
            for (int index = 0; index < _targets.Count; index++)
            {
                if (!_targets[index].IsSamePlace(previous) || !_targets[index].IsSelectable) continue;
                _selectedTarget = index;
                break;
            }
        }

        if (_selectedTarget < 0)
        {
            _sacrificeSlot = -1;
            _sacrificeCatalogIndex = -1;
        }

        RebuildSelection();
    }

    private void RebuildSelection()
    {
        BuildSacrifices();
        BuildMaterials();
        EvaluateSelection();
    }

    private void BuildTargets()
    {
        _targets.Clear();
        LootDefinitionCatalog catalog = _backpack.Catalog;
        if (catalog == null) return;

        for (int index = 0; index < EquippedOrder.Length; index++)
        {
            EquipmentSlot slot = EquippedOrder[index];
            if (!_equipment.TryGetSlotDefinition(slot, out LootDefinition definition) || definition == null ||
                !_equipment.TryGetSlotRecord(slot, out EquipmentUnitNetworkData record) ||
                !catalog.TryGetIndex(definition.LootId, out int catalogIndex)) continue;
            AddTarget(true, slot, -1, catalogIndex, definition, record);
        }

        for (int slot = 0; slot < _slots.Length; slot++)
        {
            LootInventorySlot inventory = _slots[slot];
            if (!inventory.IsValid || inventory.Quantity != 1 || !catalog.TryGetByIndex(inventory.CatalogIndex, out LootDefinition definition) ||
                definition == null) continue;
            AddTarget(false, EquipmentSlot.None, slot, inventory.CatalogIndex, definition, _records[slot]);
        }
    }

    private void AddTarget(bool isEquipped, EquipmentSlot equippedSlot, int backpackSlot, int catalogIndex, LootDefinition definition,
        in EquipmentUnitNetworkData record)
    {
        if (!EquipmentInstance.IsEquipment(definition) || !GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind)) return;
        int maximum = GemSocketRules.MaxSockets(kind);
        int count = 0;
        SocketAltarCost cost = default;
        bool selectable = false;
        string reason;
        if (!GemInstallSocketCounter.TryCount(record, definition, _backpack.Catalog, out _, out count))
        {
            count = 0;
            reason = SocketAltarText.Failure(SocketAltarFailure.NotRepresentable);
        }
        else if (count >= maximum) reason = SocketAltarText.MaximumReached;
        else if (!SocketAltarRules.TryGetCost(count + 1, out cost)) reason = SocketAltarText.Failure(SocketAltarFailure.NotRepresentable);
        else
        {
            selectable = true;
            reason = null;
        }

        _targets.Add(new SocketAltarTarget(isEquipped, equippedSlot, backpackSlot, catalogIndex, record, NameOf(definition), count, maximum, cost,
            selectable, reason));
    }

    /// <summary>
    /// Lists the backpack equipment pieces that can be offered as the sacrifice for the selected target: every piece other than the
    /// target itself. Whether one is accepted is the rule's answer for that exact request, so the value threshold lives only in
    /// <see cref="SocketAltarRules"/>.
    /// </summary>
    private void BuildSacrifices()
    {
        _sacrifices.Clear();
        _selectedSacrifice = -1;
        if (!HasTarget || Payment != SocketAltarPaymentKind.Sacrifice) return;

        SocketAltarTarget target = _targets[_selectedTarget];
        LootDefinitionCatalog catalog = _backpack.Catalog;
        for (int slot = 0; slot < _slots.Length; slot++)
        {
            LootInventorySlot inventory = _slots[slot];
            if (!inventory.IsValid || inventory.Quantity != 1 || !target.IsEquipped && slot == target.BackpackSlot ||
                !catalog.TryGetByIndex(inventory.CatalogIndex, out LootDefinition definition) ||
                !NpcUpgradeRules.TryGetInstanceObjectValue(definition, _records[slot], catalog, out int value)) continue;

            SocketAltarFailure failure = Evaluate(target, SocketAltarPaymentKind.Sacrifice, slot).Failure;
            bool selectable = failure == SocketAltarFailure.None;
            string reason = selectable ? null
                : failure == SocketAltarFailure.InsufficientSacrificeValue ? SocketAltarText.InsufficientValueReason
                : SocketAltarText.Failure(failure);
            if (selectable && slot == _sacrificeSlot && inventory.CatalogIndex == _sacrificeCatalogIndex) _selectedSacrifice = _sacrifices.Count;
            _sacrifices.Add(new SocketAltarSacrificeOption(slot, inventory.CatalogIndex, NameOf(definition), value, selectable, reason,
                target.NextCost.MinimumSacrificeValue));
        }

        if (_selectedSacrifice < 0)
        {
            _sacrificeSlot = -1;
            _sacrificeCatalogIndex = -1;
        }
    }

    private void BuildMaterials()
    {
        LootDefinitionCatalog catalog = _backpack.Catalog;
        int fragments = Owned(catalog, SocketAltarRules.FragmentLootId);
        int gems = Owned(catalog, SocketAltarRules.AttunementGemLootId);
        SocketAltarCost cost = HasTarget ? _targets[_selectedTarget].NextCost : default;
        Materials = new SocketAltarMaterials(cost.FragmentQuantity, fragments, cost.AttunementGemQuantity, gems);
    }

    /// <summary>Units of a material across every backpack stack, whatever their loot origin.</summary>
    private int Owned(LootDefinitionCatalog catalog, string lootId)
    {
        if (catalog == null || !catalog.TryGetIndex(new LootId(lootId), out int catalogIndex)) return 0;
        long total = 0;
        for (int slot = 0; slot < _slots.Length; slot++)
            if (_slots[slot].IsValid && _slots[slot].CatalogIndex == catalogIndex) total += _slots[slot].Quantity;
        return (int)Math.Min(total, int.MaxValue);
    }

    /// <summary>The verdict shown comes from <see cref="SocketAltarRules.Evaluate"/> on the local copies of the backpack.</summary>
    private void EvaluateSelection()
    {
        VerdictFailure = SocketAltarFailure.None;
        _hasCompleteSelection = false;
        if (!HasTarget)
        {
            Verdict = SocketAltarText.SelectPiece;
            return;
        }

        if (Payment == SocketAltarPaymentKind.Sacrifice && _selectedSacrifice < 0)
        {
            Verdict = SocketAltarText.SelectSacrifice;
            return;
        }

        _hasCompleteSelection = true;
        VerdictFailure = Evaluate(_targets[_selectedTarget], Payment, Payment == SocketAltarPaymentKind.Sacrifice ? _sacrificeSlot : -1).Failure;
        Verdict = VerdictFailure == SocketAltarFailure.None ? SocketAltarText.ReadyToStart : SocketAltarText.Failure(VerdictFailure);
    }

    private SocketAltarEvaluation Evaluate(in SocketAltarTarget target, SocketAltarPaymentKind payment, int sacrificeSlot)
    {
        SocketAltarRequest request = target.IsEquipped
            ? SocketAltarRequest.ForEquippedTarget(target.CatalogIndex, target.Record, payment, sacrificeSlot)
            : SocketAltarRequest.ForBackpackTarget(target.BackpackSlot, payment, sacrificeSlot);
        return SocketAltarRules.Evaluate(_slots, _records, request, _backpack.Catalog);
    }

    private static string NameOf(LootDefinition definition) =>
        string.IsNullOrEmpty(definition.DisplayName) ? definition.LootId.Value : definition.DisplayName;
}
