using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// The Presenter component of the MVP pattern for the Lobby Stash and Loadout.
/// Bridges the UI view and the Stash/Loadout Services, isolating logic from rendering.
/// It turns user requests into <see cref="StashTransferCoordinator"/> actions: the coordinator owns
/// the rules, the remote calls and the serialized queue, so this class only binds events and
/// refreshes the view when the confirmed profile changes.
/// </summary>
public class LobbyStashPresenter : MonoBehaviour
{
    [SerializeField] private LobbyStashUI _stashUI;
    [SerializeField] private LootDefinitionCatalog _lootCatalog;
    [SerializeField, Tooltip("Gem effect values shown in the equipment tooltips.")]
    private GemEffectConfig _gemEffectConfig;
    private readonly GemEffectTableCache _gemEffects = new();
    private IPlayerStashService _stashService;
    private IPlayerLoadoutService _loadoutService;
    private ApplicationStashContext _context;
    private StashTransferCoordinator _coordinator;
    private ITownEquipmentMutationEndpoint _equipmentEndpoint;
    private ProfileId _localProfileId;
    private readonly List<RaidInventorySlotData> _preparedProjection = new();
    private DragPayload _activeDrag = DragPayload.Empty;
    private int _activeDragSlot = -1;
    private int _pendingActions;
    private bool _deferCommitRefresh;
    private bool _refreshDeferred;
    private TownGemInstallSession _gemSession;
    private TownGemInstallUIBinding _gemBinding;
    private readonly TownLootGemInstallContextActionProvider _gemProvider = new();
    private LootContextActionContext _gemContext;
    private Func<bool> _canMutateEquipment = AllowEquipmentMutation;
    private bool _presentedBuildLock;

    /// <summary>The line shown while Ready locks the build; only Sort stays available.</summary>
    public const string BuildLockedMessage = "Build bloqueada mientras estás Listo";

    /// <summary>
    /// Supplies the Town build gate (closed while the player is Ready). While it is closed every Stash
    /// transfer, split, gem install and Equipment change is refused; only Sort stays available.
    /// Without one, everything is allowed. The gate is observed every frame, so NotReady reopens the
    /// screen immediately.
    /// </summary>
    public void SetEquipmentGate(Func<bool> canMutateEquipment)
    {
        _canMutateEquipment = canMutateEquipment ?? AllowEquipmentMutation;
    }

    private static bool AllowEquipmentMutation() => true;

    private bool IsBuildLocked => !_canMutateEquipment();

    private void OnEnable()
    {
        _localProfileId = LocalProfileProvider.GetOrCreateLocalProfile();
        // Unlocked is what an opened screen shows first; the next Update presents an active lock.
        _presentedBuildLock = false;

        if (_stashUI != null)
        {
            _stashUI.StashPageChanged += OnGemPageChanged;
            _stashUI.ContextActionsRequested += CollectGemActions;
            _stashUI.GemContextActionRequested += ExecuteGemAction;
            _stashUI.SlotTransferRequested += OnTransferRequested;
            _stashUI.SplitRequested += OnSplitRequested;
            _stashUI.BindSplit(ResolveSplitDestination);
            _stashUI.SlotDragStarted += OnSlotDragStarted;
            _stashUI.SlotDropReceived += OnSlotDropReceived;
            _stashUI.TakeAllRequested += OnTakeAllRequested;
            _stashUI.LeaveAllRequested += OnLeaveAllRequested;
            _stashUI.SortRequested += OnSortRequested;
            _stashUI.PreparedEquipmentAssignmentRequested += OnPreparedEquipmentAssignmentRequested;
            _stashUI.PreparedEquipmentClearRequested += OnPreparedEquipmentClearRequested;

            _stashUI.DragStarted += OnDragStarted;
            _stashUI.DragUpdated += OnDragUpdated;
            _stashUI.DragEnded += OnDragEnded;
            _stashUI.DropReceived += OnDropReceived;
        }

        _context = FindAnyObjectByType<ApplicationStashContext>();
        if (_context != null)
        {
            _stashService = _context.StashService;
            _loadoutService = _context.LoadoutService;
            ResolveCoordinator();
            if (_context.Store != null && _stashUI != null)
            {
                _gemSession = new TownGemInstallSession(_context.Store, _coordinator, _lootCatalog);
                _gemBinding = new TownGemInstallUIBinding(_gemSession, _stashUI.GemInstallView);
                _gemBinding.BindPanel(_stashUI.StashPanel, InventoryList.Stash, () => _stashUI.StashPageStart);
                _gemBinding.BindPanel(_stashUI.LoadoutPanel, InventoryList.Loadout, () => 0);
                _gemSession.Changed += OnGemChanged;
                _gemSession.Installed += OnGemInstalled;
            }
            _context.ProfileCommitted += OnProfileCommitted;
            RefreshUI();
        }
        else
        {
            Debug.LogWarning("[LobbyStashPresenter] ApplicationStashContext not found. Stash UI will be empty.");
        }
        UpdateActions();
    }

    private void OnDisable()
    {
        CancelActiveDrag();
        _gemBinding?.Dispose(); _gemBinding = null;
        if (_gemSession != null) { _gemSession.Changed -= OnGemChanged; _gemSession.Installed -= OnGemInstalled; _gemSession.Dispose(); _gemSession = null; }
        if (_stashUI != null)
        {
            _stashUI.StashPageChanged -= OnGemPageChanged;
            _stashUI.ContextActionsRequested -= CollectGemActions;
            _stashUI.GemContextActionRequested -= ExecuteGemAction;
            _stashUI.SlotTransferRequested -= OnTransferRequested;
            _stashUI.SplitRequested -= OnSplitRequested;
            _stashUI.BindSplit(null);
            _stashUI.SlotDragStarted -= OnSlotDragStarted;
            _stashUI.SlotDropReceived -= OnSlotDropReceived;
            _stashUI.TakeAllRequested -= OnTakeAllRequested;
            _stashUI.LeaveAllRequested -= OnLeaveAllRequested;
            _stashUI.SortRequested -= OnSortRequested;
            _stashUI.SetActionsInteractable(false);
            _stashUI.PreparedEquipmentAssignmentRequested -= OnPreparedEquipmentAssignmentRequested;
            _stashUI.PreparedEquipmentClearRequested -= OnPreparedEquipmentClearRequested;

            _stashUI.DragStarted -= OnDragStarted;
            _stashUI.DragUpdated -= OnDragUpdated;
            _stashUI.DragEnded -= OnDragEnded;
            _stashUI.DropReceived -= OnDropReceived;
        }

        if (_context != null) _context.ProfileCommitted -= OnProfileCommitted;
        _context = null;
        _deferCommitRefresh = false;
        _refreshDeferred = false;
    }

    /// <summary>
    /// Borrows the application's queue; opening another screen must never create a second queue.
    /// </summary>
    private StashTransferCoordinator ResolveCoordinator()
    {
        if (!_localProfileId.IsValid || _stashService == null || _loadoutService == null || _lootCatalog == null)
        {
            Debug.LogWarning(
                "[LobbyStashPresenter] The profile, its services or the loot catalog are unavailable. " +
                "Stash actions are disabled.");
            _coordinator = null;
            return null;
        }

        _equipmentEndpoint = new TownEquipmentMutationEndpoint(
            _loadoutService, _localProfileId, _lootCatalog, () => _canMutateEquipment());
        _coordinator = _context.ProfileId == _localProfileId ? _context.GetTransferCoordinator() : null;
        return _coordinator;
    }

    private void CancelActiveDrag()
    {
        if (_activeDrag.IsValid)
        {
            _activeDrag = DragPayload.Empty;
            _activeDragSlot = -1;
            if (_stashUI != null && _stashUI.DragPreview != null) _stashUI.DragPreview.Hide();
        }
    }

    private void OnDragStarted(DragPayload payload)
    {
        if (!payload.IsValid || _gemSession?.LocksMutations == true) return;

        _activeDrag = payload;
        _activeDragSlot = -1;
        if (_stashUI.TooltipView != null) _stashUI.TooltipView.Hide();

        if (_stashUI.DragPreview != null)
        {
            _stashUI.DragPreview.Show(payload.Icon, UnityEngine.Input.mousePosition);
        }
    }

    private void OnSlotDragStarted(int sourceSlot, DragPayload payload)
    {
        // Town addresses stay separate from Raid's 0..29 address/revision and Origin contract.
        if (payload.IsValid) _activeDragSlot = sourceSlot;
    }

    private void OnSlotDropReceived(InventoryList targetList, int targetSlot)
    {
        if (!_activeDrag.IsValid || _activeDragSlot < 0) return;
        DragPayload payload = _activeDrag;
        if (payload.Source != DragSlotLocation.Stash && payload.Source != DragSlotLocation.Inventory) return;
        InventoryList sourceList = payload.Source == DragSlotLocation.Stash ? InventoryList.Stash : InventoryList.Loadout;
        int sourceSlot = _activeDragSlot;
        CancelActiveDrag();
        if (_gemSession?.LocksMutations == true) return;
        if (_gemSession != null && _gemSession.Drop(sourceList, sourceSlot, targetList, targetSlot)) return;
        Run(coordinator => coordinator.MoveAsync(sourceList, sourceSlot, targetList, targetSlot, payload.LootId));
    }

    private void OnDragUpdated()
    {
        if (!_activeDrag.IsValid || _stashUI.DragPreview == null) return;
        _stashUI.DragPreview.UpdatePosition(UnityEngine.Input.mousePosition);
    }

    private void OnDragEnded(bool isValidDropTarget)
    {
        CancelActiveDrag();
    }

    private void OnDropReceived(DragSlotLocation targetLocation, EquipmentSlot targetEquipmentSlot)
    {
        if (!_activeDrag.IsValid) return;
        DragPayload payload = _activeDrag;

        if (!DropPolicy.CanAttemptDrop(payload.Source, targetLocation, targetEquipmentSlot)) return;
        if (targetLocation == DragSlotLocation.Equipment && !DropPolicy.CanAttemptEquipmentDrop(in payload, targetEquipmentSlot, _stashUI.IsEquipmentDropReserved(targetEquipmentSlot))) return;

        // Inventory/Stash cell drops are handled by OnSlotDropReceived with both addresses.
        if (payload.Source == DragSlotLocation.Inventory && targetLocation == DragSlotLocation.Equipment)
        {
            OnPreparedEquipmentAssignmentRequested(payload.LootId, targetEquipmentSlot, false);
        }
        else if (payload.Source == DragSlotLocation.Equipment && targetLocation == DragSlotLocation.Inventory)
        {
            OnPreparedEquipmentClearRequested(payload.EquipmentSlot);
        }
        else if (payload.Source == DragSlotLocation.Stash && targetLocation == DragSlotLocation.Equipment)
        {
            Run(coordinator => coordinator.EquipAsync(payload.LootId, targetEquipmentSlot, fromStash: true, equipment: _equipmentEndpoint));
        }
    }

    private void OnSortRequested(InventoryList list) =>
        Run(coordinator => coordinator.SortAsync(list, _lootCatalog), allowWhileBuildLocked: true);

    private void OnTakeAllRequested() => Run(coordinator => coordinator.TakeAllAsync(), bulk: true);

    private void OnLeaveAllRequested() => Run(coordinator => coordinator.LeaveAllAsync(), bulk: true);

    private void OnTransferRequested(int sourceSlot, LootId lootId, bool isFromStash, LootTransferQuantityMode mode) =>
        Run(coordinator => coordinator.TransferAsync(sourceSlot, lootId, isFromStash, mode));

    private int ResolveSplitDestination(InventoryList list, int sourceSlot, LootId id, int observedQuantity, int amount)
    {
        if (_coordinator == null || _pendingActions > 0 || _gemSession?.LocksMutations == true || IsBuildLocked ||
            (list != InventoryList.Stash && list != InventoryList.Loadout) ||
            !_lootCatalog.TryGet(id.Value, out var definition) || EquipmentSlotRules.IsEquippableCategory(definition.Category) ||
            !QuantitySelectorRange.TryCreate(observedQuantity, out var range) || !range.Contains(amount)) return -1;
        var items = list == InventoryList.Stash ? _stashService.GetStash(_localProfileId) : _loadoutService.GetLoadout(_localProfileId);
        bool matches = false;
        var occupied = new HashSet<int>();
        foreach (var item in items)
        {
            occupied.Add(item.Slot);
            if (item.Slot == sourceSlot && item.LootId == id && item.Amount == observedQuantity) matches = true;
        }
        if (!matches) return -1;
        int destination = 0;
        while (occupied.Contains(destination)) destination++;
        return _coordinator.EvaluateSplit(list, sourceSlot, amount, destination, id) == StashOperationResult.Success
            ? destination : -1;
    }

    private void OnSplitRequested(InventoryList list, int sourceSlot, int amount, int destinationSlot, LootId id) =>
        Run(coordinator => coordinator.SplitAsync(list, sourceSlot, amount, destinationSlot, id), split: true);

    private void OnPreparedEquipmentAssignmentRequested(LootId lootId, EquipmentSlot slot, bool fromStash) =>
        Run(coordinator => coordinator.EquipAsync(lootId, slot, fromStash, _equipmentEndpoint));

    private void OnPreparedEquipmentClearRequested(EquipmentSlot slot) =>
        Run(coordinator => coordinator.UnequipAsync(slot, _equipmentEndpoint));

    /// <summary>Queues one action on the coordinator and reports, without throwing, how it ended.</summary>
    private void Run(
        Func<StashTransferCoordinator, Task<StashTransferOutcome>> action,
        bool split = false,
        bool allowWhileBuildLocked = false,
        bool bulk = false)
    {
        if (_coordinator == null || _gemSession?.LocksMutations == true) return;
        if (!allowWhileBuildLocked && IsBuildLocked)
        {
            _stashUI?.PresentGemFeedback(BuildLockedMessage, true);
            return;
        }

        _pendingActions++;
        // A bulk action commits once per stack; its commits refresh the view a single time when it ends.
        if (bulk) _deferCommitRefresh = true;
        UpdateActions();
        _ = ObserveAsync(action, _coordinator, split, bulk);
    }

    private void UpdateActions()
    {
        if (_stashUI == null) return;
        bool interactable = isActiveAndEnabled && _context != null && _coordinator != null &&
            _pendingActions == 0 && _gemSession?.LocksMutations != true;
        _stashUI.SetActionsInteractable(interactable, transfersInteractable: interactable && !IsBuildLocked);
    }

    /// <summary>Follows the Ready gate: closes or reopens transfers and shows or clears the locked line.</summary>
    private void ObserveBuildLock()
    {
        bool locked = IsBuildLocked;
        if (locked == _presentedBuildLock) return;
        _presentedBuildLock = locked;
        UpdateActions();
        if (_gemSession?.LocksMutations == true) return;
        _stashUI?.PresentGemFeedback(locked ? BuildLockedMessage : string.Empty, true);
    }

    private async Task ObserveAsync(
        Func<StashTransferCoordinator, Task<StashTransferOutcome>> action, StashTransferCoordinator coordinator, bool split, bool bulk)
    {
        try
        {
            StashTransferOutcome outcome = await action(coordinator);
            if (!outcome.IsSuccess)
            {
                Debug.LogWarning($"[{nameof(LobbyStashPresenter)}] Stash action did not complete: {outcome}.");
                if (split && this != null && isActiveAndEnabled)
                    _stashUI?.PresentGemFeedback("No se pudo dividir el stack", false);
            }
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            if (split && this != null && isActiveAndEnabled)
                _stashUI?.PresentGemFeedback("No se pudo dividir el stack", false);
        }
        finally
        {
            _pendingActions--;
            if (bulk)
            {
                _deferCommitRefresh = false;
                if (_refreshDeferred && this != null && isActiveAndEnabled && _context != null) RefreshUI();
                _refreshDeferred = false;
            }
            if (this != null) UpdateActions();
        }
    }

    private void Update()
    {
        ObserveBuildLock();
        if (_gemSession == null || UnityEngine.InputSystem.Keyboard.current?.escapeKey.wasPressedThisFrame != true) return;
        if (_gemSession.LocksMutations && !_gemSession.IsPending) _gemSession.Cancel();
        else if (_gemSession.HasResult) _gemSession.DismissResult();
    }

    private void OnGemPageChanged()
    {
        if (_gemSession?.LocksMutations != true) return;
        _gemBinding?.RefreshPanel(_stashUI.StashPanel, InventoryList.Stash, _stashUI.StashPageStart);
        if (!_gemSession.IsSelecting) _stashUI.RestoreOverflowHighlights();
    }

    private void CollectGemActions(InventoryList list, int slot, LootId id, List<LootContextActionDescriptor> actions)
    {
        if (_gemSession == null || _pendingActions > 0 || IsBuildLocked ||
            !_lootCatalog.TryGet(id.Value, out var definition)) return;
        var items = list == InventoryList.Stash ? _context.Store.GetStash() : _context.Store.GetLoadout();
        foreach (var item in items)
        {
            if (item.Slot != slot || item.LootId != id) continue;
            _gemContext = new LootContextActionContext(new LootEntry(id, item.Amount), definition);
            _gemProvider.Bind(_gemSession, list, slot);
            _gemProvider.CollectActions(_gemContext, actions);
            return;
        }
    }
    private void ExecuteGemAction(LootContextActionDescriptor action) => action.Provider?.TryExecute(action.Id, _gemContext);
    /// <summary>The backend accepted a gem install: the ceremony plays on the piece's cell (confirmed result only).</summary>
    private void OnGemInstalled(InventoryList list, int slot, GemType gem) => _stashUI?.PlayGemApplyEffect(list, slot, gem);

    private void OnGemChanged()
    {
        CancelActiveDrag();
        RefreshUI();
        _stashUI?.PresentGemFeedback(_gemSession.Message, _gemSession.IsSelecting || _gemSession.IsPending);
    }

    private void OnProfileCommitted(ProfileId updatedProfileId)
    {
        if (updatedProfileId.Value == _localProfileId.Value)
        {
            if (_deferCommitRefresh) _refreshDeferred = true;
            else RefreshUI();
        }
    }

    private void RefreshUI()
    {
        if (_stashUI == null)
            return;

        CancelActiveDrag();

        // Refresh Stash
        if (_stashService != null)
        {
            var stashItems = _stashService.GetStash(_localProfileId);
            _stashUI.DisplayStash(MapToPresentation(stashItems),
                _context?.Store?.StashCapacity ?? LocalProfileStore.DefaultStashCapacity);
        }

        // Refresh Loadout
        if (_loadoutService != null)
        {
            var loadoutItems = _loadoutService.GetLoadout(_localProfileId);
            _stashUI.DisplayLoadout(MapToPresentation(loadoutItems));
            PreparedEquipmentLoadout prepared = _loadoutService.GetPreparedEquipment(_localProfileId);
            EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
            _preparedProjection.Clear();
            for (int index = 0; index < slots.Length; index++)
            {
                _preparedProjection.Add(MapPreparedUnit(prepared.Get(slots[index]), prepared.GetInstance(slots[index])));
            }

            _stashUI.DisplayPreparedEquipment(
                _preparedProjection,
                PreparedEquipmentLoadout.IsOffHandBlocked(prepared, WeaponSetSlot.SetA, _lootCatalog),
                PreparedEquipmentLoadout.IsOffHandBlocked(prepared, WeaponSetSlot.SetB, _lootCatalog));
        }
        _stashUI.SetGemLocksMutations(_gemSession?.LocksMutations == true);
        _gemBinding?.RefreshPanel(_stashUI.StashPanel, InventoryList.Stash, _stashUI.StashPageStart);
        _gemBinding?.RefreshPanel(_stashUI.LoadoutPanel, InventoryList.Loadout);
        if (_gemSession?.IsSelecting != true) _stashUI.RestoreOverflowHighlights();
        UpdateActions();
    }

    private IReadOnlyList<RaidInventorySlotData> MapToPresentation(IReadOnlyList<StashItem> items)
    {
        var result = new List<RaidInventorySlotData>();
        if (items == null) return result;
        foreach (StashItem item in items)
        {
            if (item.Slot < 0) continue;
            while (result.Count <= item.Slot) result.Add(RaidInventorySlotData.Empty);
            LootDefinition definition = null;
            if (_lootCatalog != null) _lootCatalog.TryGet(item.LootId.Value, out definition);
            var slot = RaidInventorySlotData.Create(new LootEntry(item.LootId, item.Amount), definition,
                ResolvePlaceholderIcon(), item.Instance, ReadConfirmedAttributes(), _lootCatalog,
                _gemEffects.ResolveFor(definition, item.Instance, _gemEffectConfig, this), item.GemInstance);
            if (slot.IsOccupied && string.IsNullOrWhiteSpace(slot.DisplayName))
                slot = slot.WithDisplayName(item.LootId.Value);
            result[item.Slot] = slot;
        }
        return result;
    }

    private RaidInventorySlotData MapPreparedUnit(LootId lootId, EquipmentInstance instance)
    {
        if (!lootId.IsValid)
        {
            return RaidInventorySlotData.Empty;
        }

        LootDefinition definition = null;
        if (_lootCatalog != null)
        {
            _lootCatalog.TryGet(lootId.Value, out definition);
        }
        return RaidInventorySlotData.Create(new LootEntry(lootId, 1), definition,
            ResolvePlaceholderIcon(), instance, ReadConfirmedAttributes(), _lootCatalog,
            _gemEffects.ResolveFor(definition, instance, _gemEffectConfig, this));
    }

    private CharacterAttributeState? ReadConfirmedAttributes() =>
        _context?.Store != null && _context.ProfileId == _localProfileId &&
        _context.Store.TryGetCharacterAttributeState(out CharacterAttributeState attributes)
            ? attributes : null;

    /// <summary>The fallback icon authored on the panels, used when a definition has no icon.</summary>
    private Sprite ResolvePlaceholderIcon() => _stashUI != null ? _stashUI.PlaceholderIcon : null;
}
