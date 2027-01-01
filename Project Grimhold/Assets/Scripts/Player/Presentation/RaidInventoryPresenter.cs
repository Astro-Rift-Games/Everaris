using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Orchestrates the local personal-inventory and confirmed container-looting screen.
/// It observes replicated snapshots and sends single-unit or full-stack intentions without mutating gameplay state.
/// </summary>
[DisallowMultipleComponent]
public sealed class RaidInventoryPresenter : MonoBehaviour
{
    private enum ScreenMode
    {
        Closed,
        Personal,
        ContainerLoot,
        OpeningContainer
    }

    // Which kind of cell opened the context menu.
    private enum ItemContextSource
    {
        Inventory,
        Equipment,
        Container,
        QuickSlot
    }

    [SerializeField]
    private RaidInventoryView _view;

    private const string NotTransferableMessage = "Este objeto no se puede transferir a contenedores";

    [SerializeField]
    private LootDefinitionCatalog _lootCatalog;

    [SerializeField]
    private PlayerInteractionConfig _interactionConfig;

    [SerializeField, Tooltip("Gem effect values shown in the Town equipment tooltips.")]
    private GemEffectConfig _gemEffectConfig;

    [SerializeField] private AudioClip _transferSuccessSound;
    [SerializeField] private AudioClip _transferRejectedSound;

    private readonly LootTransferFeedbackState _playerTransferFeedback = new();
    private readonly LootTransferFeedbackState _containerTransferFeedback = new();
    private float _nextTransferSoundTime;

    private readonly GemEffectTableCache _gemEffects = new();
    private Func<LootDefinition, EquipmentInstance, GemEffectTable> _resolveGemEffects;

    /// <summary>The Town tooltips read the gem effect values only for items that carry an installed gem.</summary>
    private Func<LootDefinition, EquipmentInstance, GemEffectTable> ResolveGemEffects =>
        _resolveGemEffects ??= (definition, instance) => _gemEffects.ResolveFor(definition, instance, _gemEffectConfig, this);
    private readonly RaidLootPanelPresenter _playerPanelPresenter = new();
    private readonly RaidLootPanelPresenter _containerPanelPresenter = new();
    private readonly RaidLootSelectionState _playerSelection = new();
    private readonly RaidLootSelectionState _containerSelection = new();
    private readonly RaidLootTakeAllState _takeAllState = new();
    private readonly LootDropContextActionProvider _dropActionProvider = new();
    private readonly LootSplitContextActionProvider _splitActionProvider = new();
    private PlayerLootSplitNetworkController _splitController;
    private readonly LootConsumeContextActionProvider _consumeActionProvider = new();
    private readonly LootEquipContextActionProvider _equipActionProvider = new();
    private readonly TownLootEquipContextActionProvider _townEquipActionProvider = new();
    private readonly EquipmentUnequipContextActionProvider _unequipActionProvider = new();
    private readonly LootQuickSlotContextActionProvider _quickSlotActionProvider = new();
    private readonly QuickSlotClearContextActionProvider _quickSlotClearProvider = new();
    private readonly LootMoveContextActionProvider _depositActionProvider = new("Depositar");
    private readonly LootMoveContextActionProvider _takeActionProvider = new("Tomar");
    private readonly ContainerEquipContextActionProvider _containerEquipProvider = new();
    private readonly List<LootContextActionDescriptor> _gestureActions = new();
    private readonly List<ILootContextActionProvider> _contextActionProviders = new();
    private readonly List<LootContextActionDescriptor> _contextActions = new();
    private QuantitySelectorDialogView _subscribedQuantityDialog;
    private LootContextActionContext _pendingQuantityContext;
    private Func<int, bool> _pendingQuantityCommit;

    // Retained empty for legacy diagnostics; Raid never permutes its physical projection.
    private readonly RaidInventoryDisplayOrder _displayOrder = new();
    private StashTransferCoordinator _townSortCoordinator;
    private Func<bool> _canSortTown;
    private bool _sortPending;

    private IInventoryReadSource _inventorySource;
    private QuickSlotController _quickSlots;
    private IPreparedEquipmentReadSource _preparedEquipmentSource;
    private Func<CharacterAttributeState?> _readTownAttributes;
    private ITownEquipmentMutationEndpoint _townEquipmentEndpoint;
    private PlayerLootReceiver _lootReceiver;
    private PlayerInputReader _inputReader;
    private PlayerInteractionNetworkController _interactionController;
    private PlayerLootTransferNetworkController _transferController;
    private PlayerLootDropNetworkController _dropController;
    private PlayerConsumableNetworkController _consumableController;
    private PlayerWeaponEquipmentNetworkController _equipmentController;
    private DragPayload _activeDrag;
    private NetworkRunner _runner;
    private Transform _localPlayerTransform;
    private EntityRegistry _registry;
    private IDisposable _inputSuppression;
    private ScreenMode _mode;
    private bool _isBound;
    private bool _isSubscribed;
    private int _lastObservedInteractionSequence;
    private int _observedPlayerLootSequence;
    private int _observedContainerLootSequence;
    private int _observedEquipmentRevision;
    private RaidInventorySlotData[] _equipmentSlotData;
    private bool _playerValueRefreshPending;
    private bool _playerValueFailureReported;
    private bool _takeAllHadFailure;
    private string _takeAllLastFailureMessage;
    private LootContextActionContext _contextActionContext;
    private bool _gameplayMutationsBlocked;
    private PlayerCharacter _boundPlayerCharacter;
    // Deterministic test seam; production reads the cached avatar, never Fusion state writes.
    private Func<bool> _readDowned;
    private bool _downedReadOnly;
    private bool MutationsBlocked => _gameplayMutationsBlocked || _downedReadOnly || _gemSession?.LocksMutations == true ||
        _raidGemSession?.LocksMutations == true;
    // TASK-344 T6b: Raid socketing from the backpack (the open preview is the pending action).
    private RaidGemSocketSession _raidGemSession;
    // The Raid HUD notice (non-blocking, unscaled time): a rejected socketing is told there too, since the modal is only visible while the inventory is open.
    private Action<string> _hudNotice;
    private GemInstallConfirmationView _raidGemView;
    private DragPayload _raidGemDrag;
    private TownGemInstallSession _gemSession;
    private TownGemInstallUIBinding _gemBinding;
    private readonly TownLootGemInstallContextActionProvider _gemActionProvider = new();
    private readonly List<Action> _townCellUnbind = new();
    private int _townDragSlot = -1;

    private void ObserveDowned()
    {
        bool downed = _isRaidBinding && IsOpen && (_readDowned != null
            ? _readDowned() : PlayerDownedGate.IsDowned(_boundPlayerCharacter));
        if (_downedReadOnly == downed) return;
        _downedReadOnly = downed;
        if (downed)
        {
            CancelActiveDrag();
            HideContextMenu();
            CloseQuantityDialog();
            _view?.TooltipView?.Hide();
            CancelTakeAll();
        }
        _view?.SetDownedReadOnly(downed && IsOpen);
        RefreshTransferInteraction();
        RefreshEquipmentSlots();
        RefreshQuickSlots();
        UpdateSortInteractable();
    }
    private bool _isRaidBinding;
    private bool _isExternallyHosted;
    private bool _observedTownEquipmentCanMutate;
    private ItemContextSource _contextSource;
    private EquipmentSlot _equipmentContextSlot;
    private int _quickSlotContextIndex = -1;

    /// <summary>Item actions work the same with and without an open container.</summary>
    private bool IsItemScreenOpen => _mode == ScreenMode.Personal || _mode == ScreenMode.ContainerLoot;

    private bool CanActOnItems => !MutationsBlocked && (_mode == ScreenMode.Personal ||
        _mode == ScreenMode.ContainerLoot && !_takeAllState.IsActive &&
        _transferController != null && !_transferController.HasRequestInFlight);

    private NetworkId _containerNetworkId;
    private NetworkObject _containerNetworkObject;
    private NetworkLootContainer _container;
    private NetworkLootContainerInteractable _containerInteractable;
    private Collider2D[] _containerColliders = Array.Empty<Collider2D>();
    private ChestOpeningPresenter _pendingChestOpening;

    public bool IsOpen => _mode != ScreenMode.Closed;
    public bool GameplayMutationsBlocked => _gameplayMutationsBlocked;

    /// <summary>
    /// Blocks every local inventory mutation entry point for a defeated participant.
    /// The block is presentation-local and does not replace authoritative validation.
    /// </summary>
    public void SetGameplayMutationsBlocked(bool blocked)
    {
        if (_gameplayMutationsBlocked == blocked)
        {
            return;
        }

        _gameplayMutationsBlocked = blocked;
        if (blocked)
        {
            CancelTakeAll();
            Close();
        }
    }

    public void Bind(
        PlayerLootReceiver lootReceiver,
        PlayerInputReader inputReader,
        PlayerInteractionNetworkController interactionController,
        PlayerLootTransferNetworkController transferController,
        PlayerLootDropNetworkController dropController,
        PlayerConsumableNetworkController consumableController,
        PlayerWeaponEquipmentNetworkController equipmentController,
        NetworkRunner runner,
        Transform localPlayerTransform,
        QuickSlotController quickSlots = null,
        PlayerLootSplitNetworkController splitController = null,
        Action<string> hudNotice = null)
    {
        Unbind();

        if (lootReceiver == null || inputReader == null || interactionController == null ||
            transferController == null || dropController == null || consumableController == null ||
            equipmentController == null || runner == null ||
            localPlayerTransform == null ||
            _view == null || _view.PlayerPanel == null || _view.ContainerPanel == null ||
            _view.ContextMenu == null || _lootCatalog == null || _interactionConfig == null)
        {
            Debug.LogError($"{nameof(RaidInventoryPresenter)} has missing binding or serialized dependencies.", this);
            return;
        }

        _inventorySource = lootReceiver;
        _lootReceiver = lootReceiver;
        _hudNotice = hudNotice;
        _inputReader = inputReader;
        _interactionController = interactionController;
        _transferController = transferController;
        _dropController = dropController;
        _splitController = splitController;
        _splitActionProvider.Bind(splitController, () => TryGetSplitDestination(out _));
        _splitActionProvider.SetSplitHandler(OnSplitRequested);
        _consumableController = consumableController;
        _equipmentController = equipmentController;
        _dropActionProvider.Bind(dropController);
        _dropActionProvider.SetPartialDropHandler(OnPartialDropRequested);
        _consumeActionProvider.Bind(consumableController);
        _equipActionProvider.Bind(equipmentController);
        _depositActionProvider.Bind(() => CanActOnItems, RequestDeposit);
        _containerEquipProvider.Bind(CanEquipFromContainer, TryEquipFromContainer);
        _contextActionProviders.Clear();
        _contextActionProviders.Add(_dropActionProvider);
        _contextActionProviders.Add(_splitActionProvider);
        _contextActionProviders.Add(_consumeActionProvider);
        _contextActionProviders.Add(_equipActionProvider);
        AttachQuickSlots(quickSlots);
        _runner = runner;
        _localPlayerTransform = localPlayerTransform;
        _boundPlayerCharacter = localPlayerTransform.GetComponent<PlayerCharacter>();
        _registry = runner.GetComponent<EntityRegistry>();
        if (_registry == null)
        {
            Debug.LogError($"{nameof(RaidInventoryPresenter)} could not resolve {nameof(EntityRegistry)} from the runner.", this);
            ClearBindingReferences();
            return;
        }

        _isRaidBinding = true;
        _view.SetEquipmentPanelVisible(true);
        BindRaidGemSocketing(lootReceiver);
        _isBound = true;
        if (isActiveAndEnabled)
        {
            Subscribe();
            RefreshPlayerPanel();
            RefreshEquipmentSlots();
            RefreshQuickSlots();
            Close();
        }
    }

    /// <summary>
    /// Binds the existing personal inventory screen to confirmed persistent Town state.
    /// Containers and Raid-only mutation endpoints remain unavailable.
    /// When <paramref name="externallyHosted"/> is true, a host (the Town tabbed menu) owns the
    /// open/close hotkeys and the input-suppression token and drives the screen through
    /// <see cref="ShowHosted"/> and <see cref="HideHosted"/>.
    /// </summary>
    public void BindTown(
        IInventoryReadSource inventorySource,
        IPreparedEquipmentReadSource preparedEquipmentSource,
        ITownEquipmentMutationEndpoint equipmentEndpoint,
        PlayerInputReader inputReader,
        bool externallyHosted = false,
        QuickSlotController quickSlots = null,
        StashTransferCoordinator sortCoordinator = null,
        Func<bool> canSort = null,
        Func<CharacterAttributeState?> readConfirmedAttributes = null,
        TownGemInstallSession gemInstall = null)
    {
        Unbind();

        if (inventorySource == null || preparedEquipmentSource == null || equipmentEndpoint == null ||
            inputReader == null || _view == null || _view.PlayerPanel == null ||
            _view.ContextMenu == null || _lootCatalog == null)
        {
            Debug.LogError($"{nameof(RaidInventoryPresenter)} has missing Town binding or serialized dependencies.", this);
            return;
        }

        _inventorySource = inventorySource;
        _townSortCoordinator = sortCoordinator;
        _canSortTown = canSort;
        _preparedEquipmentSource = preparedEquipmentSource;
        _readTownAttributes = readConfirmedAttributes;
        _townEquipmentEndpoint = equipmentEndpoint;
        _inputReader = inputReader;
        _townEquipActionProvider.Bind(equipmentEndpoint);
        _contextActionProviders.Clear();
        _contextActionProviders.Add(_townEquipActionProvider);
        _gemSession = gemInstall;
        if (_gemSession != null)
        {
            _contextActionProviders.Add(_gemActionProvider);
            _gemBinding = new TownGemInstallUIBinding(_gemSession, _view.GemInstallView);
            _gemBinding.BindPanel(_view.PlayerPanel, InventoryList.Loadout, () => 0);
            _gemSession.Changed += OnTownGemChanged;
            _gemSession.Installed += OnTownGemInstalled;
            BindTownCells();
        }
        AttachQuickSlots(quickSlots);
        _isRaidBinding = false;
        _isExternallyHosted = externallyHosted;
        _observedTownEquipmentCanMutate = equipmentEndpoint.CanMutate;
        _view.SetContainerPanelVisible(false);
        _view.SetEquipmentPanelVisible(true);
        _isBound = true;

        if (isActiveAndEnabled)
        {
            Subscribe();
            RefreshPlayerPanel();
            RefreshEquipmentSlots();
            RefreshQuickSlots();
            Close();
        }
    }

    public void Unbind()
    {
        UnbindRaidGemSocketing();
        _gemBinding?.Dispose(); _gemBinding = null;
        foreach (var unbind in _townCellUnbind) unbind();
        _townCellUnbind.Clear();
        if (_gemSession != null)
        {
            _gemSession.Changed -= OnTownGemChanged;
            _gemSession.Installed -= OnTownGemInstalled;
            _gemSession.Dispose(); _gemSession = null;
        }
        Unsubscribe();
        Close();
        UnsubscribeQuantityDialog();
        _displayOrder.Seed(null);
        _townSortCoordinator = null;
        _canSortTown = null;
        _playerPanelPresenter.Clear();
        _containerPanelPresenter.Clear();
        _view?.ClearContent();
        _observedPlayerLootSequence = 0;
        _playerValueRefreshPending = false;
        _playerValueFailureReported = false;
        _lastObservedInteractionSequence = 0;
        _gameplayMutationsBlocked = false;
        _isRaidBinding = false;
        _isExternallyHosted = false;
        _observedTownEquipmentCanMutate = false;
        _isBound = false;
        ClearBindingReferences();
    }

    /// <summary>The inventory screen content a host reparents into its window.</summary>
    public RectTransform HostedContentRoot => _view != null ? _view.ScreenRootRect : null;

    /// <summary>Shows the personal inventory for a host that owns hotkeys and input suppression.</summary>
    public void ShowHosted()
    {
        if (_isExternallyHosted)
        {
            OpenPersonalInventory();
        }
    }

    /// <summary>Hides the personal inventory for a host that owns hotkeys and input suppression.</summary>
    public void HideHosted()
    {
        if (_isExternallyHosted)
        {
            Close();
        }
    }

    public void Close()
    {
        _gemSession?.Cancel();
        _raidGemSession?.Cancel();
        _raidGemSession?.DismissResult();
        CancelActiveDrag();
        _downedReadOnly = false;
        _view?.SetDownedReadOnly(false);
        _mode = ScreenMode.Closed;
        HideContextMenu();
        CloseQuantityDialog();
        ClearContainerBinding();
        _view?.HideTransferFeedback();
        _view?.SetContainerPanelVisible(false);
        _view?.SetSortInteractable(false);
        _view?.SetScreenVisible(false);
        ReleaseInputSuppression();
    }

    private void OnEnable()
    {
        if (!_isBound)
        {
            return;
        }

        Subscribe();
        RefreshPlayerPanel();
        RefreshEquipmentSlots();
        RefreshQuickSlots();
        Close();
    }

    private void OnDisable()
    {
        Unsubscribe();
        Close();
    }

    private void OnDestroy()
    {
        Unbind();
    }

    private void Update()
    {
        if (!_isBound || _inventorySource == null)
        {
            return;
        }

        bool escape = UnityEngine.InputSystem.Keyboard.current?.escapeKey.wasPressedThisFrame == true;
        if (_gemSession?.LocksMutations == true && !_gemSession.IsPending && escape) _gemSession.Cancel();
        else if (_gemSession?.HasResult == true && escape) _gemSession.DismissResult();
        if (_raidGemSession != null)
        {
            _raidGemSession.Observe();
            if (_raidGemSession.IsConfirming && escape) _raidGemSession.Cancel();
            else if (_raidGemSession.HasResult && escape) _raidGemSession.DismissResult();
        }
        InvalidateStaleInventoryInteractions();
        ObserveDowned();
        UpdateSortInteractable();
        if (_playerValueRefreshPending)
        {
            RetryPlayerValue();
        }

        if (!_isRaidBinding)
        {
            bool canMutate = _townEquipmentEndpoint != null && _townEquipmentEndpoint.CanMutate;
            if (canMutate != _observedTownEquipmentCanMutate)
            {
                _observedTownEquipmentCanMutate = canMutate;
                HideContextMenu();
                RefreshPlayerPanel();
                RefreshEquipmentSlots();
            }
            return;
        }

        if (_equipmentController != null &&
            _equipmentController.ObservedEquipmentRevision != _observedEquipmentRevision)
        {
            RefreshEquipmentSlots();
        }

        if (_mode != ScreenMode.ContainerLoot && _mode != ScreenMode.OpeningContainer)
        {
            return;
        }

        if (!IsContainerBindingValidAndInRange())
        {
            Close();
            return;
        }

        if (_mode == ScreenMode.OpeningContainer)
        {
            if (_pendingChestOpening == null || !_pendingChestOpening.IsOpening)
            {
                ShowBoundContainer();
            }
            return;
        }

        if (_container.LootChangeSequence != _observedContainerLootSequence)
        {
            RefreshContainerPanel();
        }
    }

    private void Subscribe()
    {
        if (_isSubscribed)
        {
            return;
        }

        _lastObservedInteractionSequence = _isRaidBinding
            ? _interactionController.CurrentInteractionSequence
            : 0;
        _view.SortRequested += OnSortRequested;
        _inventorySource.Changed += OnInventorySourceChanged;
        if (_quickSlots != null)
        {
            _quickSlots.Changed += OnQuickSlotsChanged;
            _view.QuickSlotDropReceived += OnQuickSlotDropReceived;
            _view.QuickSlotContextRequested += OnQuickSlotContextRequested;
            _inputReader.QuickSlotPressedWhileSuppressed += OnQuickSlotKeyPressed;
        }
        if (!_isExternallyHosted)
        {
            _inputReader.InventoryToggleRequested += OnInventoryToggleRequested;
            _inputReader.InventoryCloseRequested += OnInventoryCloseRequested;
        }
        if (_contextActionProviders.Count > 0)
        {
            _view.PlayerPanel.ContextRequested += OnPlayerSlotContextRequested;
            _view.PlayerPanel.InventoryContextRequested += OnPlayerInventoryContextRequested;
            _view.PlayerPanel.GestureRequested += OnPlayerGestureRequested;
            if (!_isRaidBinding) _view.PlayerPanel.SelectionRequested += OnTownSlotMoveRequested;
            _view.ContextMenu.ActionRequested += OnContextActionRequested;
            _view.ContextMenu.DismissRequested += OnContextMenuDismissRequested;
        }
        if (_equipmentController != null || _preparedEquipmentSource != null)
        {
            _view.EquipmentUnequipRequested += OnEquipmentUnequipRequested;
            _view.EquipmentContextRequested += OnEquipmentSlotContextRequested;
            
            _view.DragStarted += OnDragStarted;
            _view.DragUpdated += OnDragUpdated;
            _view.DroppedOutside += OnDroppedOutside;
            _view.DragEnded += OnDragEnded;
            _view.DropReceived += OnDropReceived;
        }

        
        if (!_isRaidBinding)
        {
            _isSubscribed = true;
            return;
        }

        _inputReader.InteractPressedLocally += OnInteractPressedLocally;
        _interactionController.InteractionResolved += OnInteractionResolved;
        _transferController.RequestInFlightChanged += OnRequestInFlightChanged;
        _transferController.TransportRejected += OnTransportRejected;
        _transferController.TransferConfirmed += OnTransferConfirmed;
        _dropController.RequestInFlightChanged += OnDropRequestInFlightChanged;
        _dropController.TransportRejected += OnDropTransportRejected;
        _dropController.DropConfirmed += OnDropConfirmed;
        if (_splitController != null) _splitController.SplitConfirmed += OnSplitConfirmed;
        _consumableController.ConsumeConfirmed += OnConsumeConfirmed;
        _consumableController.ConsumeRejected += OnConsumeRejected;
        _equipmentController.EquipRequestResolved += OnEquipRequestResolved;
        _lootReceiver.SortResolved += OnRaidSortResolved;
        _view.PlayerPanel.InventorySelectionRequested += OnPlayerInventorySlotSelected;
        _view.ContainerPanel.SelectionRequested += OnContainerSlotSelected;
        _view.ContainerPanel.InventorySelectionRequested += OnContainerUnitSelected;
        _view.ContainerPanel.ContextRequested += OnContainerStackContextRequested;
        _view.ContainerPanel.InventoryContextRequested += OnContainerContextRequested;
        _view.ContainerPanel.GestureRequested += OnContainerGestureRequested;
        _view.CorpseEquipmentUnitSelected += OnContainerUnitSelected;
        _view.CorpseEquipmentContextRequested += OnContainerContextRequested;
        _view.CorpseEquipmentGestureRequested += OnContainerGestureRequested;
        _view.TakeAllRequested += OnTakeAllRequested;
        _isSubscribed = true;
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed)
        {
            return;
        }

        if (_inputReader != null)
        {
            _inputReader.QuickSlotPressedWhileSuppressed -= OnQuickSlotKeyPressed;
            _inputReader.InventoryToggleRequested -= OnInventoryToggleRequested;
            _inputReader.InventoryCloseRequested -= OnInventoryCloseRequested;
            _inputReader.InteractPressedLocally -= OnInteractPressedLocally;
        }

        if (_inventorySource != null)
        {
            _inventorySource.Changed -= OnInventorySourceChanged;
        }

        if (_quickSlots != null)
        {
            _quickSlots.Changed -= OnQuickSlotsChanged;
        }

        if (_view != null)
        {
            _view.SortRequested -= OnSortRequested;
            _view.QuickSlotDropReceived -= OnQuickSlotDropReceived;
            _view.QuickSlotContextRequested -= OnQuickSlotContextRequested;
        }

        if (_view != null && _view.PlayerPanel != null)
        {
            _view.PlayerPanel.ContextRequested -= OnPlayerSlotContextRequested;
            _view.PlayerPanel.InventoryContextRequested -= OnPlayerInventoryContextRequested;
            _view.PlayerPanel.GestureRequested -= OnPlayerGestureRequested;
            _view.PlayerPanel.SelectionRequested -= OnTownSlotMoveRequested;
        }

        if (_view != null)
        {
            _view.EquipmentUnequipRequested -= OnEquipmentUnequipRequested;
            _view.EquipmentContextRequested -= OnEquipmentSlotContextRequested;
            
            _view.DragStarted -= OnDragStarted;
            _view.DragUpdated -= OnDragUpdated;
            _view.DroppedOutside -= OnDroppedOutside;
            _view.DragEnded -= OnDragEnded;
            _view.DropReceived -= OnDropReceived;

            

            if (_view.ContextMenu != null)
            {
                _view.ContextMenu.ActionRequested -= OnContextActionRequested;
                _view.ContextMenu.DismissRequested -= OnContextMenuDismissRequested;
            }
        }

        if (!_isRaidBinding)
        {
            _isSubscribed = false;
            return;
        }

        if (_interactionController != null)
        {
            _interactionController.InteractionResolved -= OnInteractionResolved;
        }

        if (_transferController != null)
        {
            _transferController.RequestInFlightChanged -= OnRequestInFlightChanged;
            _transferController.TransportRejected -= OnTransportRejected;
            _transferController.TransferConfirmed -= OnTransferConfirmed;
        }

        if (_dropController != null)
        {
            _dropController.RequestInFlightChanged -= OnDropRequestInFlightChanged;
            _dropController.TransportRejected -= OnDropTransportRejected;
            _dropController.DropConfirmed -= OnDropConfirmed;
        }

        if (_splitController != null) _splitController.SplitConfirmed -= OnSplitConfirmed;

        if (_consumableController != null)
        {
            _consumableController.ConsumeConfirmed -= OnConsumeConfirmed;
            _consumableController.ConsumeRejected -= OnConsumeRejected;
        }

        if (_equipmentController != null)
        {
            _equipmentController.EquipRequestResolved -= OnEquipRequestResolved;
        }

        if (_lootReceiver != null)
        {
            _lootReceiver.SortResolved -= OnRaidSortResolved;
        }

        if (_view != null && _view.PlayerPanel != null)
        {
            _view.PlayerPanel.InventorySelectionRequested -= OnPlayerInventorySlotSelected;
        }

        if (_view != null && _view.ContainerPanel != null)
        {
            _view.ContainerPanel.SelectionRequested -= OnContainerSlotSelected;
            _view.ContainerPanel.InventorySelectionRequested -= OnContainerUnitSelected;
            _view.ContainerPanel.ContextRequested -= OnContainerStackContextRequested;
            _view.ContainerPanel.InventoryContextRequested -= OnContainerContextRequested;
            _view.ContainerPanel.GestureRequested -= OnContainerGestureRequested;
        }

        if (_view != null)
        {
            _view.CorpseEquipmentUnitSelected -= OnContainerUnitSelected;
            _view.CorpseEquipmentContextRequested -= OnContainerContextRequested;
            _view.CorpseEquipmentGestureRequested -= OnContainerGestureRequested;
            _view.TakeAllRequested -= OnTakeAllRequested;
        }

        _isSubscribed = false;
    }

    private void OnInventoryToggleRequested()
    {
        if (_gameplayMutationsBlocked)
        {
            Close();
            return;
        }

        if (_mode != ScreenMode.Closed)
        {
            Close();
            return;
        }

        OpenPersonalInventory();
    }

    private void OnInventorySourceChanged()
    {
        if (!_isBound || _inventorySource == null)
        {
            return;
        }

        RefreshPlayerPanel();
        RefreshEquipmentSlots();
    }

    private bool OnInventoryCloseRequested()
    {
        if (_mode == ScreenMode.Closed)
        {
            return false;
        }

        CancelActiveDrag();
        Close();
        return true;
    }



    private void OnInteractPressedLocally()
    {
        if (_mode != ScreenMode.ContainerLoot && _mode != ScreenMode.OpeningContainer)
        {
            return;
        }

        Close();
    }

    private void OpenPersonalInventory()
    {
        if (!_isBound || _gameplayMutationsBlocked)
        {
            return;
        }

        HideContextMenu();
        ClearContainerBinding();
        _mode = ScreenMode.Personal;
        ObserveDowned();
        _view.SetDownedReadOnly(_downedReadOnly);
        RefreshPlayerPanel();
        RefreshEquipmentSlots();
        RefreshQuickSlots();
        EnsureInputSuppression();
        _view.SetContainerPanelVisible(false);
        _view.SetScreenVisible(true);
    }

    private void OnInteractionResolved(InteractionPresentationEvent interactionEvent)
    {
        if (!_isBound || _gameplayMutationsBlocked ||
            interactionEvent.Sequence <= _lastObservedInteractionSequence)
        {
            return;
        }

        _lastObservedInteractionSequence = interactionEvent.Sequence;
        if (_lootReceiver == null || interactionEvent.InteractorId != _lootReceiver.Id ||
            !interactionEvent.Success || interactionEvent.TargetId.Value == 0 ||
            interactionEvent.FailureReason == InteractionFailureReason.LockpickingStarted)
        {
            return;
        }

        TryOpenConfirmedContainer(interactionEvent.TargetId);
    }

    private void TryOpenConfirmedContainer(EntityId targetId)
    {
        if (_gameplayMutationsBlocked)
        {
            return;
        }

        HideContextMenu();
        var networkId = new NetworkId { Raw = unchecked((uint)targetId.Value) };
        if (!_runner.TryFindObject(networkId, out NetworkObject networkObject) || networkObject == null ||
            networkObject.Id.Raw != networkId.Raw)
        {
            return;
        }

        NetworkLootContainer container = networkObject.GetComponent<NetworkLootContainer>();
        NetworkLootContainerInteractable interactable = networkObject.GetComponent<NetworkLootContainerInteractable>();
        if (container == null || interactable == null ||
            !ReferenceEquals(container.Object, networkObject) ||
            !ReferenceEquals(interactable.Object, networkObject) ||
            container.Id != targetId || interactable.Id != targetId ||
            !_registry.TryGetInteractable(targetId, out IInteractable registered) ||
            !ReferenceEquals(registered, interactable) ||
            !container.IsInitialized || !container.IsAvailable ||
            container.IsLocked)
        {
            return;
        }

        Collider2D[] colliders = networkObject.GetComponentsInChildren<Collider2D>(true);
        if (colliders == null || colliders.Length == 0)
        {
            return;
        }

        ClearContainerBinding();
        _containerNetworkId = networkId;
        _containerNetworkObject = networkObject;
        _container = container;
        _containerInteractable = interactable;
        _containerColliders = colliders;
        _mode = ScreenMode.ContainerLoot;
        _observedContainerLootSequence = container.LootChangeSequence;

        ChestOpeningPresenter chestOpening = networkObject.GetComponent<ChestOpeningPresenter>();
        if (chestOpening != null)
        {
            chestOpening.ObserveConfirmedOpen();
            if (chestOpening.IsOpening)
            {
                _pendingChestOpening = chestOpening;
                _mode = ScreenMode.OpeningContainer;
                EnsureInputSuppression();
                _view.SetContainerPanelVisible(false);
                _view.SetScreenVisible(false);
                return;
            }
        }

        ShowBoundContainer();
    }

    private void ShowBoundContainer()
    {
        _pendingChestOpening = null;
        _mode = ScreenMode.ContainerLoot;
        ObserveDowned();
        _view.SetDownedReadOnly(_downedReadOnly);
        bool isCorpse = _container != null && _container.SupportsFullPlayerInventory && _view.HasCorpseEquipmentSlots;
        _view.SetContainerCorpseMode(isCorpse);
        RefreshPlayerPanel();
        RefreshEquipmentSlots();
        RefreshContainerPanel();
        EnsureInputSuppression();
        _view.SetContainerPanelVisible(true);
        _view.SetScreenVisible(true);
    }

    /// <summary>Withdraws exactly the selected container equipment unit.</summary>
    private void OnContainerUnitSelected(RaidInventorySlotData data, LootTransferQuantityMode quantityMode)
    {
        if (!data.HasSourceUnitAddress || MutationsBlocked || _mode != ScreenMode.ContainerLoot || _container == null ||
            _takeAllState.IsActive || _transferController.HasRequestInFlight ||
            !_containerSelection.TrySelect(data.LootId, _containerPanelPresenter.OccupiedEntries))
        {
            return;
        }

        _playerSelection.Clear();
        _view.HideTransferFeedback();
        if (!TryRequestTransferWithFeedback(_container.Id, _lootReceiver.Id, data.LootId,
                LootTransferQuantityMode.SingleUnit, sourceUnitIndex: data.SourceUnitIndex,
                sourceUnitRecord: data.SourceUnitRecord))
        {
            _containerSelection.Reconcile(_containerPanelPresenter.OccupiedEntries);
            _view.ShowTransferFeedback("No se pudo solicitar la transferencia");
        }

        RefreshTransferInteraction();
    }

    private void OnContainerSlotSelected(LootId lootId, LootTransferQuantityMode quantityMode)
    {
        if (MutationsBlocked || _mode != ScreenMode.ContainerLoot || _container == null ||
            _takeAllState.IsActive || _transferController.HasRequestInFlight ||
            !_containerSelection.TrySelect(lootId, _containerPanelPresenter.OccupiedEntries))
        {
            return;
        }

        _playerSelection.Clear();
        _view.HideTransferFeedback();
        if (!TryRequestTransferWithFeedback(
                _container.Id,
                _lootReceiver.Id,
                lootId,
                quantityMode))
        {
            _containerSelection.Reconcile(_containerPanelPresenter.OccupiedEntries);
            _view.ShowTransferFeedback("No se pudo solicitar la transferencia");
        }

        RefreshTransferInteraction();
    }

    private void OnPlayerInventorySlotSelected(RaidInventorySlotData data, LootTransferQuantityMode quantityMode)
    {
        if (_isRaidBinding && !MutationsBlocked && _mode == ScreenMode.Personal)
        {
            ShowNotApplicable(ItemGesture.MoveToOtherPanel);
            return;
        }

        RequestDeposit(data.LootId, data.Amount, data.SourceInventorySlotIndex, data.ExpectedInventoryRevision, quantityMode);
    }

    private void RequestDeposit(LootContextActionContext context) =>
        RequestDeposit(context.Entry.LootId, context.Entry.Amount, context.SourceInventorySlotIndex,
            context.ExpectedInventoryRevision, LootTransferQuantityMode.FullStack);

    private void RequestDeposit(LootId lootId, int amount, int slotIndex, int revision, LootTransferQuantityMode quantityMode)
    {
        if (!_isRaidBinding || MutationsBlocked || _mode != ScreenMode.ContainerLoot || _container == null ||
            _takeAllState.IsActive || _transferController == null || _transferController.HasRequestInFlight ||
            !IsCurrentInventorySlot(slotIndex, revision, lootId, amount) ||
            !_playerSelection.TrySelect(slotIndex, revision, _playerPanelPresenter.Slots))
        {
            RefreshPlayerPanel();
            return;
        }
        _containerSelection.Clear();
        _view.HideTransferFeedback();
        if (IsContainerDepositRestricted(lootId))
        {
            _playerSelection.Clear();
            _view.ShowTransferFeedback(NotTransferableMessage);
            RefreshTransferInteraction();
            return;
        }
        if (!TryRequestTransferWithFeedback(_lootReceiver.Id, _container.Id, lootId, quantityMode,
            slotIndex, revision))
            _view.ShowTransferFeedback("No se pudo solicitar la transferencia");
        RefreshTransferInteraction();
    }

    // Kept for legacy callers; Raid player cells must never dispatch an ID-only intention.
    private void OnPlayerSlotSelected(LootId lootId, LootTransferQuantityMode quantityMode)
    {
        if (_isRaidBinding || MutationsBlocked || _mode != ScreenMode.ContainerLoot || _container == null ||
            _takeAllState.IsActive || _transferController.HasRequestInFlight ||
            !_playerSelection.TrySelect(lootId, _playerPanelPresenter.OccupiedEntries))
        {
            return;
        }

        _containerSelection.Clear();
        _view.HideTransferFeedback();
        if (!TryRequestTransferWithFeedback(
                _lootReceiver.Id,
                _container.Id,
                lootId,
                quantityMode))
        {
            _playerSelection.Reconcile(_playerPanelPresenter.OccupiedEntries);
            _view.ShowTransferFeedback("No se pudo solicitar la transferencia");
        }

        RefreshTransferInteraction();
    }

    private void CancelActiveDrag()
    {
        _activeDrag = DragPayload.Empty;
        if (_view != null && _view.DragPreview != null) _view.DragPreview.Hide();
    }

    private void OnDragStarted(DragPayload payload)
    {
        CancelActiveDrag();
        if (MutationsBlocked || !IsCurrentDrag(payload)) return;

        HideContextMenu();
        _activeDrag = payload;
        if (_view.TooltipView != null) _view.TooltipView.Hide();
        
        if (_view.DragPreview != null)
        {
            _view.DragPreview.Show(payload.Icon, UnityEngine.Input.mousePosition);
        }
    }

    private void OnDragUpdated()
    {
        if (!IsCurrentDrag(_activeDrag)) { CancelActiveDrag(); return; }
        if (_view.DragPreview == null) return;
        _view.DragPreview.UpdatePosition(UnityEngine.Input.mousePosition);
    }

    private void OnDragEnded(bool isValidDropTarget)
    {
        CancelActiveDrag();
    }

    private void OnDropReceived(DragSlotLocation targetLocation, EquipmentSlot targetEquipmentSlot)
    {
        if (!IsCurrentDrag(_activeDrag) || MutationsBlocked) { CancelActiveDrag(); return; }
        DragPayload payload = _activeDrag;
        // Town cell-to-cell drops retain both addresses in the cell-local listener below.
        if (!_isRaidBinding && payload.Source == DragSlotLocation.Inventory && targetLocation == DragSlotLocation.Inventory) return;
        
        if (!DropPolicy.CanAttemptDrop(payload.Source, targetLocation, targetEquipmentSlot)) return;
        if (targetLocation == DragSlotLocation.Equipment && !DropPolicy.CanAttemptEquipmentDrop(in payload, targetEquipmentSlot, _view.IsEquipmentDropReserved(targetEquipmentSlot))) return;

        _view.HideTransferFeedback();

        if (payload.Source == DragSlotLocation.Inventory && targetLocation == DragSlotLocation.Container)
        {
            if (IsContainerDepositRestricted(payload.LootId))
                _view.ShowTransferFeedback(NotTransferableMessage);
            else if (_container != null && _transferController != null)
                TryRequestTransferWithFeedback(_lootReceiver.Id, _container.Id, payload.LootId, LootTransferQuantityMode.FullStack,
                    payload.SourceInventorySlotIndex, payload.ExpectedInventoryRevision);
        }
        else if (payload.Source == DragSlotLocation.Container && targetLocation == DragSlotLocation.Inventory)
        {
            if (_container != null && _transferController != null)
                TryRequestTransferWithFeedback(_container.Id, _lootReceiver.Id, payload.LootId,
                    payload.HasSourceUnitAddress ? LootTransferQuantityMode.SingleUnit : LootTransferQuantityMode.FullStack,
                    sourceUnitIndex: payload.SourceUnitIndex, sourceUnitRecord: payload.SourceUnitRecord);
        }
        else if (payload.Source == DragSlotLocation.Inventory && targetLocation == DragSlotLocation.Equipment)
        {
            if (_isRaidBinding && _equipmentController != null)
                _equipmentController.TryRequestEquip(payload.LootId, targetEquipmentSlot,
                    payload.SourceInventorySlotIndex, payload.ExpectedInventoryRevision);
            else if (!_isRaidBinding && _townEquipmentEndpoint != null)
                _townEquipmentEndpoint.TryEquip(payload.LootId, targetEquipmentSlot);
        }
        else if (payload.Source == DragSlotLocation.Equipment && targetLocation == DragSlotLocation.Inventory)
        {
            if (_isRaidBinding && _equipmentController != null)
                _equipmentController.TryRequestUnequip(payload.EquipmentSlot);
            else if (!_isRaidBinding && _townEquipmentEndpoint != null)
                _townEquipmentEndpoint.TryUnequip(payload.EquipmentSlot);
        }
        else if (payload.Source == DragSlotLocation.Container && targetLocation == DragSlotLocation.Equipment)
        {
            if (_equipmentController != null && _container != null)
                _equipmentController.TryRequestContainerEquip(_container.Id, payload.LootId, targetEquipmentSlot);
        }
        CancelActiveDrag();
    }

    private bool IsCurrentInventorySlot(int index, int revision, LootId lootId, int amount) =>
        _isRaidBinding && _lootReceiver != null && _lootCatalog != null &&
        LootTransferRequest.IsValidInventorySlotAddress(index, revision) && revision == _lootReceiver.Revision &&
        _lootReceiver.TryGetInventorySlot(index, out LootInventorySlot slot) && slot.IsValid &&
        slot.Quantity == amount && _lootCatalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition) &&
        definition.LootId == lootId;

    private bool IsCurrentDrag(in DragPayload payload) => payload.IsValid &&
        (_isRaidBinding && payload.Source == DragSlotLocation.Inventory
            ? IsCurrentInventorySlot(payload.SourceInventorySlotIndex, payload.ExpectedInventoryRevision, payload.LootId, payload.Amount)
            : !payload.HasInventorySlotAddress);

    private void InvalidateStaleInventoryInteractions()
    {
        if (!_isRaidBinding) return;
        if (_activeDrag.IsValid && !IsCurrentDrag(_activeDrag)) CancelActiveDrag();
        if (_contextActionContext.HasInventorySlotAddress &&
            !IsCurrentInventorySlot(_contextActionContext.SourceInventorySlotIndex,
                _contextActionContext.ExpectedInventoryRevision, _contextActionContext.Entry.LootId, _contextActionContext.Entry.Amount))
            HideContextMenu();
    }

    private void OnPlayerInventoryContextRequested(RaidInventorySlotData data, RectTransform anchor)
    {
        HideContextMenu();
        CancelActiveDrag();
        // The slot is ReadOnly without any of these, so a click cannot normally arrive here.
        bool available = _dropController != null && !_dropController.HasRequestInFlight &&
            _equipmentController != null && !_equipmentController.HasRequestInFlight;
        available |= _quickSlots != null && CanMutateQuickSlots();
        if (!CanActOnItems || !available || anchor == null || !TryCreateInventoryContext(data, out LootContextActionContext context) ||
            !_playerSelection.TrySelect(data.SourceInventorySlotIndex, data.ExpectedInventoryRevision, _playerPanelPresenter.Slots))
        {
            RefreshPlayerPanel();
            return;
        }
        ShowPlayerContext(context, anchor);
    }

    /// <summary>Captures one personal cell. Raid needs its current address and revision; Town identifies it by item.</summary>
    private bool TryCreateInventoryContext(in RaidInventorySlotData data, out LootContextActionContext context)
    {
        context = default;
        if (_lootCatalog == null || !data.LootId.IsValid ||
            !_lootCatalog.TryGet(data.LootId.Value, out LootDefinition definition)) return false;
        if (_isRaidBinding)
        {
            if (!IsCurrentInventorySlot(data.SourceInventorySlotIndex, data.ExpectedInventoryRevision, data.LootId, data.Amount))
                return false;
            context = new LootContextActionContext(new LootEntry(data.LootId, data.Amount), definition,
                data.SourceInventorySlotIndex, data.ExpectedInventoryRevision);
            return true;
        }

        if (!TryGetEntry(_playerPanelPresenter.OccupiedEntries, data.LootId, out LootEntry entry)) return false;
        context = new LootContextActionContext(entry, definition);
        return true;
    }

    /// <summary>Runs Ctrl + click or Alt + click through the same provider and validation as the menu entry.</summary>
    private void OnPlayerGestureRequested(ItemGesture gesture, RaidInventorySlotData data, RectTransform anchor)
    {
        if (!CanActOnItems) return;
        HideContextMenu();
        CancelActiveDrag();
        if (!TryCreateInventoryContext(data, out LootContextActionContext context))
        {
            RefreshPlayerPanel();
            return;
        }

        _gestureActions.Clear();
        for (int i = 0; i < _contextActionProviders.Count; i++)
            _contextActionProviders[i].CollectActions(context, _gestureActions);
        RunGesture(gesture, context);
    }

    private void OnContainerGestureRequested(ItemGesture gesture, RaidInventorySlotData data, RectTransform anchor)
    {
        if (!CanActOnItems || _mode != ScreenMode.ContainerLoot || _container == null) return;
        HideContextMenu();
        if (!TryCreateContainerContext(data.LootId, out LootContextActionContext context)) return;
        _gestureActions.Clear();
        _containerEquipProvider.CollectActions(context, _gestureActions);
        RunGesture(gesture, context);
    }

    private void RunGesture(ItemGesture gesture, in LootContextActionContext context)
    {
        int index = gesture == ItemGesture.Split
            ? ItemShortcutActions.IndexOf(_gestureActions, LootSplitContextActionProvider.SplitId)
            : ItemShortcutActions.FindEquipOrUse(_gestureActions, IsEquipmentSlotOccupied);
        if (index < 0)
        {
            ShowNotApplicable(gesture);
            return;
        }

        LootContextActionDescriptor action = _gestureActions[index];
        _view.HideTransferFeedback();
        if (!action.IsEnabled) _view.ShowTransferFeedback(UnavailableMessage(gesture, action, context));
        else if (!action.Provider.TryExecute(action.Id, context)) _view.ShowTransferFeedback("No se pudo solicitar la acción");
        RefreshTransferInteraction();
    }

    private void ShowNotApplicable(ItemGesture gesture) =>
        _view.ShowTransferFeedback(ItemGestures.NotApplicableMessage(gesture));

    private string UnavailableMessage(ItemGesture gesture, in LootContextActionDescriptor action, in LootContextActionContext context)
    {
        if (gesture == ItemGesture.Split)
        {
            bool divisible = context.Entry.Amount > 1 && !EquipmentSlotRules.IsEquippableCategory(context.Definition.Category);
            return divisible && !TryGetSplitDestination(out _)
                ? "No hay un espacio libre para dividir"
                : ItemGestures.NotApplicableMessage(gesture);
        }

        if (action.EquipDestination == EquipmentSlot.None) return "No se pudo solicitar la acción";
        if (!_isRaidBinding && _townEquipmentEndpoint?.CanMutate != true) return "No se puede modificar Equipment mientras estás Listo";
        return IsEquipmentSlotOccupied(action.EquipDestination)
            ? "El slot ya está ocupado"
            : "No puedes equipar este objeto ahora";
    }

    private bool IsEquipmentSlotOccupied(EquipmentSlot slot) => TryGetEquipmentEntry(slot, out _);

    private void OnTownSlotMoveRequested(LootId lootId, LootTransferQuantityMode quantityMode)
    {
        if (CanActOnItems) ShowNotApplicable(ItemGesture.MoveToOtherPanel);
    }

    private void OnContainerStackContextRequested(LootId lootId, RectTransform anchor) =>
        ShowContainerContext(lootId, default, anchor);

    private void OnContainerContextRequested(RaidInventorySlotData data, RectTransform anchor) =>
        ShowContainerContext(data.LootId, data, anchor);

    /// <summary><paramref name="unit"/> carries the exact equipment unit; it is empty for a stack.</summary>
    private void ShowContainerContext(LootId lootId, RaidInventorySlotData unit, RectTransform anchor)
    {
        HideContextMenu();
        CancelActiveDrag();
        if (!CanActOnItems || _mode != ScreenMode.ContainerLoot || _container == null || anchor == null ||
            !TryCreateContainerContext(lootId, out LootContextActionContext context))
        {
            return;
        }

        _contextSource = ItemContextSource.Container;
        _contextActionContext = context;
        _takeActionProvider.Bind(() => CanActOnItems, _ =>
        {
            if (unit.HasSourceUnitAddress) OnContainerUnitSelected(unit, LootTransferQuantityMode.SingleUnit);
            else OnContainerSlotSelected(lootId, LootTransferQuantityMode.FullStack);
        });
        _contextActions.Clear();
        _takeActionProvider.CollectActions(context, _contextActions);
        _containerEquipProvider.CollectActions(context, _contextActions);
        ItemShortcutActions.MarkEquipOrUse(_contextActions, IsEquipmentSlotOccupied);
        _view.HideTransferFeedback();
        if (!_view.ContextMenu.Show(_contextActions, anchor)) HideContextMenu();
    }

    private bool TryCreateContainerContext(LootId lootId, out LootContextActionContext context)
    {
        context = default;
        if (_lootCatalog == null || !TryGetEntry(_containerPanelPresenter.OccupiedEntries, lootId, out LootEntry entry) ||
            !_lootCatalog.TryGet(lootId.Value, out LootDefinition definition)) return false;
        context = new LootContextActionContext(entry, definition);
        return true;
    }

    private bool CanEquipFromContainer(LootId lootId, EquipmentSlot slot) =>
        _container != null && _equipmentController != null && !_equipmentController.HasRequestInFlight &&
        _equipmentController.CanEquip(lootId, slot);

    private bool TryEquipFromContainer(LootId lootId, EquipmentSlot slot) =>
        _container != null && _equipmentController != null &&
        _equipmentController.TryRequestContainerEquip(_container.Id, lootId, slot);

    /// <summary>Releasing an Inventory item outside every panel drops its full stack, like "Soltar todo".</summary>
    private void OnDroppedOutside()
    {
        DragPayload payload = _activeDrag;
        if (!IsItemScreenOpen || MutationsBlocked || !IsCurrentDrag(payload)) return;
        if (payload.Source == DragSlotLocation.Equipment)
        {
            _view.ShowTransferFeedback("Desequipa el objeto antes de soltarlo");
            return;
        }

        if (payload.Source != DragSlotLocation.Inventory) return;
        if (!_isRaidBinding)
        {
            _view.ShowTransferFeedback("En el pueblo no se pueden soltar objetos");
            return;
        }

        if (!_lootCatalog.TryGet(payload.LootId.Value, out LootDefinition definition)) return;
        var context = new LootContextActionContext(new LootEntry(payload.LootId, payload.Amount), definition,
            payload.SourceInventorySlotIndex, payload.ExpectedInventoryRevision);
        _view.HideTransferFeedback();
        if (!LootInventoryRules.CanDiscardItem(definition)) _view.ShowTransferFeedback("Este objeto no se puede soltar");
        else if (!_dropActionProvider.TryExecute(LootDropContextActionProvider.DropAllId, context))
            _view.ShowTransferFeedback("No se pudo solicitar la acción");
    }

    private void OnPlayerSlotContextRequested(LootId lootId, RectTransform anchor)
    {
        if (_isRaidBinding) return;
        HideContextMenu();
        bool contextActionsAvailable = _townEquipmentEndpoint != null && _townEquipmentEndpoint.CanMutate;
        // Quick Slot bindings never move items, so they stay available when equipment changes are not.
        contextActionsAvailable |= _quickSlots != null && CanMutateQuickSlots();
        contextActionsAvailable |= _gemSession != null && !_gemSession.LocksMutations;
        if (MutationsBlocked || _mode != ScreenMode.Personal || !contextActionsAvailable ||
            !_playerSelection.TrySelect(lootId, _playerPanelPresenter.OccupiedEntries) ||
            !TryGetEntry(_playerPanelPresenter.OccupiedEntries, lootId, out LootEntry entry) ||
            _lootCatalog == null || !_lootCatalog.TryGet(lootId.Value, out LootDefinition definition))
        {
            HideContextMenu();
            RefreshTransferInteraction();
            return;
        }

        if (_gemSession != null)
        {
            int sourceSlot = -1;
            for (int i = 0; i < _view.PlayerPanel.AuthoredSlotCount; i++)
                if (_view.PlayerPanel.GetAuthoredSlot(i)?.transform == anchor) { sourceSlot = i; break; }
            _gemActionProvider.Bind(_gemSession, InventoryList.Loadout, sourceSlot);
        }
        ShowPlayerContext(new LootContextActionContext(entry, definition), anchor);
    }

    private void ShowPlayerContext(in LootContextActionContext context, RectTransform anchor)
    {
        _contextSource = ItemContextSource.Inventory;
        _contextActionContext = context;
        _contextActions.Clear();
        if (_mode == ScreenMode.ContainerLoot) _depositActionProvider.CollectActions(context, _contextActions);
        for (int i = 0; i < _contextActionProviders.Count; i++)
        {
            _contextActionProviders[i].CollectActions(_contextActionContext, _contextActions);
        }
        ItemShortcutActions.MarkEquipOrUse(_contextActions, IsEquipmentSlotOccupied);

        _view.HideTransferFeedback();
        if (!_view.ContextMenu.Show(_contextActions, anchor))
        {
            HideContextMenu();
        }

        RefreshTransferInteraction();
    }

    private void OnContextActionRequested(LootContextActionId actionId)
    {
        if (!CanActOnItems || _view.ContextMenu == null || !_view.ContextMenu.IsOpen ||
            !_contextActionContext.IsValid || !TryResolveCurrentContextEntry(out LootEntry currentEntry))
        {
            HideContextMenu();
            RefreshTransferInteraction();
            return;
        }

        LootContextActionContext currentContext = _contextActionContext.HasInventorySlotAddress
            ? _contextActionContext
            : new LootContextActionContext(currentEntry, _contextActionContext.Definition);
        bool executed = false;
        for (int i = 0; i < _contextActions.Count; i++)
        {
            LootContextActionDescriptor descriptor = _contextActions[i];
            if (descriptor.Id == actionId && descriptor.IsEnabled && descriptor.Provider != null)
            {
                executed = descriptor.Provider.TryExecute(actionId, currentContext);
                break;
            }
        }

        HideContextMenu();
        if (!executed)
        {
            _view.ShowTransferFeedback("No se pudo solicitar la acción");
        }

        RefreshTransferInteraction();
    }

    private bool TryGetSplitDestination(out int destination)
    {
        destination = -1;
        if (_lootReceiver == null || _lootReceiver.OccupiedSlotCount >= _lootReceiver.SlotCapacity) return false;
        for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
        {
            if (!_lootReceiver.TryGetInventorySlot(index, out LootInventorySlot slot)) return false;
            if (!slot.IsEmpty) continue;
            destination = index;
            return true;
        }
        return false;
    }

    private bool OnSplitRequested(LootContextActionContext context) =>
        OpenQuantityDialog("Dividir", context, amount => _splitController != null &&
            _lootReceiver.Revision == context.ExpectedInventoryRevision && TryGetSplitDestination(out int destination) &&
            _splitController.TryRequestSplit(context.SourceInventorySlotIndex, amount, destination,
                context.ExpectedInventoryRevision));

    private void OnSplitConfirmed(LootTransferFailureReason reason)
    {
        RefreshPlayerPanel();
        if (IsItemScreenOpen)
        {
            if (reason == LootTransferFailureReason.None) _view.HideTransferFeedback();
            else _view.ShowTransferFeedback(reason switch
            {
                LootTransferFailureReason.InventoryFull or LootTransferFailureReason.DestinationNotFound =>
                    "No hay un espacio libre para dividir",
                LootTransferFailureReason.InvalidAmount => "La cantidad no es válida",
                LootTransferFailureReason.ContainerUnavailable => "El inventario cambió; vuelve a intentarlo",
                LootTransferFailureReason.InsufficientAmount => "El stack ya no está disponible",
                LootTransferFailureReason.PlayerUnavailable => "No se puede dividir en este estado",
                LootTransferFailureReason.InvalidLoot => "El objeto no se puede dividir",
                _ => "No se pudo dividir el stack"
            });
        }
        RefreshTransferInteraction();
    }

    private bool OnPartialDropRequested(LootContextActionContext context)
    {
        PlayerLootDropNetworkController controller = _dropController;
        return OpenQuantityDialog("Soltar cantidad", context, amount => controller != null &&
            controller.TryRequestPartialDrop(context.Entry.LootId, amount,
                context.SourceInventorySlotIndex, context.ExpectedInventoryRevision));
    }

    /// <summary>Opens the selector for one addressed slot; the commit runs only if that slot is still current.</summary>
    private bool OpenQuantityDialog(string title, in LootContextActionContext context, Func<int, bool> commit)
    {
        QuantitySelectorDialogView dialog = ResolveQuantityDialog();
        if (!CanActOnItems || dialog == null || !context.HasInventorySlotAddress ||
            !dialog.Open(title, context.Entry.Amount))
        {
            ClearPendingQuantity();
            return false;
        }

        _pendingQuantityContext = context;
        _pendingQuantityCommit = commit;
        return true;
    }

    private QuantitySelectorDialogView ResolveQuantityDialog()
    {
        QuantitySelectorDialogView dialog = _view != null ? _view.QuantityDialog : null;
        if (dialog != null && dialog != _subscribedQuantityDialog)
        {
            UnsubscribeQuantityDialog();
            dialog.ConfirmRequested += OnQuantityConfirmed;
            dialog.CancelRequested += ClearPendingQuantity;
            _subscribedQuantityDialog = dialog;
        }

        return dialog;
    }

    private void UnsubscribeQuantityDialog()
    {
        if (_subscribedQuantityDialog != null)
        {
            _subscribedQuantityDialog.ConfirmRequested -= OnQuantityConfirmed;
            _subscribedQuantityDialog.CancelRequested -= ClearPendingQuantity;
        }

        _subscribedQuantityDialog = null;
        ClearPendingQuantity();
    }

    private void OnQuantityConfirmed(int amount)
    {
        Func<int, bool> commit = _pendingQuantityCommit;
        bool current = IsPendingQuantitySlotCurrent();
        ClearPendingQuantity();
        if (commit == null || !CanActOnItems || !current || !commit(amount))
        {
            _view?.ShowTransferFeedback("No se pudo solicitar la acción");
        }

        RefreshTransferInteraction();
    }

    private bool IsPendingQuantitySlotCurrent() =>
        _pendingQuantityContext.IsValid && IsCurrentInventorySlot(_pendingQuantityContext.SourceInventorySlotIndex,
            _pendingQuantityContext.ExpectedInventoryRevision, _pendingQuantityContext.Entry.LootId,
            _pendingQuantityContext.Entry.Amount);

    private void CloseQuantityDialog()
    {
        ClearPendingQuantity();
        _view?.CloseQuantityDialog();
    }

    private void ClearPendingQuantity()
    {
        _pendingQuantityContext = default;
        _pendingQuantityCommit = null;
    }

    private void OnContextMenuDismissRequested()
    {
        HideContextMenu();
        RefreshTransferInteraction();
    }

    private void OnDropRequestInFlightChanged(bool hasRequestInFlight)
    {
        if (hasRequestInFlight)
        {
            HideContextMenu();
        }

        RefreshTransferInteraction();
    }

    private void OnEquipRequestResolved(EquipmentOperationResult result)
    {
        RefreshPlayerPanel();
        RefreshEquipmentSlots();
        if (IsItemScreenOpen)
        {
            if (result == EquipmentOperationResult.Succeeded)
            {
                _view.HideTransferFeedback();
            }
            else
            {
                _view.ShowTransferFeedback(GetEquipFailureMessage(result));
            }
        }

        RefreshTransferInteraction();
    }

    private static string GetEquipFailureMessage(EquipmentOperationResult result)
    {
        return result switch
        {
            EquipmentOperationResult.ReservedLegacyNoFreeWeaponSlot => "La solicitud usa un contrato de Equipment obsoleto",
            EquipmentOperationResult.SlotOccupied => "El slot ya está ocupado",
            EquipmentOperationResult.EmptySlot => "El slot está vacío",
            EquipmentOperationResult.InventoryFull => "El inventario está lleno",
            EquipmentOperationResult.ItemNotOwned => "El objeto ya no está disponible",
            EquipmentOperationResult.PlayerUnavailable => "No se puede equipar en este estado",
            EquipmentOperationResult.InvalidEquipment => "La configuración del objeto no es válida",
            EquipmentOperationResult.AttributeRequirementsNotMet =>
                "Tus atributos no cumplen los requisitos del arma",
            _ => "No se pudo completar la operación"
        };
    }

    private void OnEquipmentUnequipRequested(EquipmentSlot slot)
    {
        if (!CanActOnItems)
        {
            _view.ShowTransferFeedback("No se pudo solicitar desequipar");
            return;
        }

        bool accepted = TryRequestEquipmentUnequip(slot);
        if (!accepted)
        {
            _view.ShowTransferFeedback(
                !_isRaidBinding && _townEquipmentEndpoint != null && !_townEquipmentEndpoint.CanMutate
                    ? "No se puede modificar Equipment mientras estás Listo"
                    : "No se pudo solicitar desequipar");
            return;
        }

        _view.HideTransferFeedback();
        if (_isRaidBinding)
        {
            RefreshEquipmentSlots();
        }
    }

    private void OnEquipmentSlotContextRequested(EquipmentSlot slot, RectTransform anchor)
    {
        HideContextMenu();
        CancelActiveDrag();
        if (!CanActOnItems || anchor == null ||
            !TryGetEquipmentEntry(slot, out LootEntry entry) ||
            !_lootCatalog.TryGet(entry.LootId.Value, out LootDefinition definition))
        {
            HideContextMenu();
            return;
        }

        _contextSource = ItemContextSource.Equipment;
        _equipmentContextSlot = slot;
        _contextActionContext = new LootContextActionContext(entry, definition);
        _unequipActionProvider.Bind(slot, CanRequestEquipmentUnequip, TryRequestEquipmentUnequip);
        _contextActions.Clear();
        _unequipActionProvider.CollectActions(_contextActionContext, _contextActions);
        if (!_view.ContextMenu.Show(_contextActions, anchor))
        {
            HideContextMenu();
        }
    }

    private bool CanRequestEquipmentUnequip(EquipmentSlot slot)
    {
        return CanActOnItems && TryGetEquipmentEntry(slot, out _) &&
            (_isRaidBinding
                ? _equipmentController != null && !_equipmentController.HasRequestInFlight
                : _townEquipmentEndpoint != null && _townEquipmentEndpoint.CanMutate);
    }

    private bool TryRequestEquipmentUnequip(EquipmentSlot slot)
    {
        if (!CanRequestEquipmentUnequip(slot))
        {
            return false;
        }

        return _isRaidBinding
            ? _equipmentController.TryRequestUnequip(slot)
            : _townEquipmentEndpoint.TryUnequip(slot) == StashOperationResult.Success;
    }

    private bool TryGetEquipmentEntry(EquipmentSlot slot, out LootEntry entry)
    {
        entry = default;
        if (_isRaidBinding)
        {
            return _equipmentController != null && _equipmentController.TryGetSlotLoot(slot, out entry);
        }

        if (_preparedEquipmentSource == null ||
            !_preparedEquipmentSource.TryGetPreparedEquipment(out PreparedEquipmentLoadout prepared))
        {
            return false;
        }

        LootId lootId = prepared.Get(slot);
        if (!lootId.IsValid)
        {
            return false;
        }

        entry = new LootEntry(lootId, 1);
        return true;
    }

    private bool TryResolveCurrentContextEntry(out LootEntry entry)
    {
        if (_contextActionContext.HasInventorySlotAddress)
        {
            entry = _contextActionContext.Entry;
            return IsCurrentInventorySlot(_contextActionContext.SourceInventorySlotIndex,
                _contextActionContext.ExpectedInventoryRevision, entry.LootId, entry.Amount);
        }

        LootId lootId = _contextActionContext.Entry.LootId;
        switch (_contextSource)
        {
            case ItemContextSource.Equipment:
                return TryGetEquipmentEntry(_equipmentContextSlot, out entry) && entry.LootId == lootId;
            case ItemContextSource.Container:
                return TryGetEntry(_containerPanelPresenter.OccupiedEntries, lootId, out entry);
            case ItemContextSource.QuickSlot:
                entry = _contextActionContext.Entry;
                return _quickSlots != null && _quickSlots.Bindings.Get(_quickSlotContextIndex) == lootId;
            default:
                // An unaddressed Raid cell never dispatches by item alone.
                entry = default;
                return !_isRaidBinding && TryGetEntry(_playerPanelPresenter.OccupiedEntries, lootId, out entry);
        }
    }

    private void RefreshEquipmentSlots()
    {
        if (_view == null)
        {
            return;
        }

        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        if (_equipmentSlotData == null || _equipmentSlotData.Length != slots.Length)
        {
            _equipmentSlotData = new RaidInventorySlotData[slots.Length];
        }

        PreparedEquipmentLoadout prepared = default;
        bool hasPreparedSnapshot = _isRaidBinding ||
            (_preparedEquipmentSource != null &&
                _preparedEquipmentSource.TryGetPreparedEquipment(out prepared));
        for (int index = 0; index < slots.Length; index++)
        {
            _equipmentSlotData[index] = hasPreparedSnapshot
                ? CreateEquipmentSlotData(slots[index], in prepared)
                : RaidInventorySlotData.Empty;
        }

        bool canUnequip = IsItemScreenOpen && !MutationsBlocked &&
            (_isRaidBinding
                ? _equipmentController != null && !_equipmentController.HasRequestInFlight
                : _townEquipmentEndpoint != null && _townEquipmentEndpoint.CanMutate);
        WeaponSetSlot activeSlot = WeaponSetSlot.None;
        bool setAOffHandBlocked = false;
        bool setBOffHandBlocked = false;
        if (_isRaidBinding && _equipmentController != null)
        {
            _observedEquipmentRevision = _equipmentController.ObservedEquipmentRevision;
            activeSlot = _equipmentController.ActiveWeaponSetSlot;
            setAOffHandBlocked = _equipmentController.IsOffHandBlocked(WeaponSetSlot.SetA);
            setBOffHandBlocked = _equipmentController.IsOffHandBlocked(WeaponSetSlot.SetB);
        }
        else if (hasPreparedSnapshot)
        {
            setAOffHandBlocked = PreparedEquipmentLoadout.IsOffHandBlocked(prepared, WeaponSetSlot.SetA, _lootCatalog);
            setBOffHandBlocked = PreparedEquipmentLoadout.IsOffHandBlocked(prepared, WeaponSetSlot.SetB, _lootCatalog);
        }
        _view.PresentEquipmentSlots(
            _equipmentSlotData,
            activeSlot,
            canUnequip,
            setAOffHandBlocked,
            setBOffHandBlocked);
    }

    private RaidInventorySlotData CreateEquipmentSlotData(
        EquipmentSlot slot,
        in PreparedEquipmentLoadout prepared)
    {
        LootEntry entry;
        if (_isRaidBinding)
        {
            if (_equipmentController == null || !_equipmentController.TryGetSlotLoot(slot, out entry))
            {
                return RaidInventorySlotData.Empty;
            }
        }
        else
        {
            LootId lootId = prepared.Get(slot);
            if (!lootId.IsValid)
            {
                return RaidInventorySlotData.Empty;
            }

            entry = new LootEntry(lootId, 1);
        }

        if (!entry.IsValid)
        {
            return RaidInventorySlotData.Empty;
        }

        _lootCatalog.TryGet(entry.LootId.Value, out LootDefinition definition);
        if (_isRaidBinding)
        {
            _equipmentController.TryGetSlotRecord(slot, out EquipmentUnitNetworkData record);
            return RaidInventorySlotData.CreateEquipped(entry, definition, record, ReadRaidAttributes(), _lootCatalog,
                ResolveGemEffects(definition, null));
        }

        EquipmentInstance instance = prepared.GetInstance(slot);
        return RaidInventorySlotData.Create(entry, definition, null, instance, _readTownAttributes?.Invoke(), _lootCatalog,
            ResolveGemEffects(definition, instance));
    }

    private void OnDropTransportRejected(LootTransferTransportRejectionReason reason)
    {
        if (IsItemScreenOpen)
        {
            _view.ShowTransferFeedback(GetDropTransportRejectionMessage(reason));
        }

        RefreshTransferInteraction();
    }

    private void OnDropConfirmed(LootDropConfirmation confirmation)
    {
        RefreshPlayerPanel();
        if (IsItemScreenOpen)
        {
            if (confirmation.Result.Success)
            {
                _view.HideTransferFeedback();
            }
            else
            {
                _view.ShowTransferFeedback(GetDropFailureMessage(confirmation.Result.FailureReason));
            }
        }

        RefreshTransferInteraction();
    }

    private void OnConsumeConfirmed(LootId _)
    {
        RefreshPlayerPanel();
        if (IsItemScreenOpen)
        {
            _view.ShowTransferFeedback("Consumible usado.");
        }

        RefreshTransferInteraction();
    }

    private void OnConsumeRejected(ConsumableFailureReason reason)
    {
        if (IsItemScreenOpen)
        {
            _view.ShowTransferFeedback(ConsumeRejectionMessage(reason));
        }

        RefreshTransferInteraction();
    }

    internal static string ConsumeRejectionMessage(ConsumableFailureReason reason) => reason switch
    {
        ConsumableFailureReason.Downed => "Estás abatido.",
        ConsumableFailureReason.Stunned => "Estás aturdido.",
        ConsumableFailureReason.AbilityInProgress => "Hay una habilidad en curso.",
        ConsumableFailureReason.ConsumptionInProgress => "Ya estás consumiendo un objeto.",
        ConsumableFailureReason.Interrupted => "Consumo interrumpido.",
        ConsumableFailureReason.TargetDead => "Estás muerto.",
        ConsumableFailureReason.HealthFull => "Tu salud ya está al máximo.",
        ConsumableFailureReason.ManaFull => "Tu maná ya está al máximo.",
        ConsumableFailureReason.InsufficientAmount => "No tienes suficientes consumibles.",
        ConsumableFailureReason.CooldownActive => "El objeto está en enfriamiento.",
        _ => "No se pudo usar el objeto."
    };

    private void OnRequestInFlightChanged(bool _)
    {
        RefreshTransferInteraction();
    }

    private void OnTransportRejected(LootTransferTransportRejectionReason reason)
    {
        _playerTransferFeedback.CompleteRequest(null, false);
        _containerTransferFeedback.CompleteRequest(null, false);
        if (_mode != ScreenMode.ContainerLoot)
        {
            return;
        }

        PlayTransferSound(_transferRejectedSound);

        if (_takeAllState.IsAwaitingCompletion)
        {
            LootId completedLootId = _takeAllState.CurrentLootId;
            RecordTakeAllFailure(GetTransportRejectionMessage(reason));
            RefreshPlayerPanel();
            RefreshContainerPanel();
            AdvanceTakeAll(completedLootId);
            TryStartNextTakeAllTransfer();
        }
        else
        {
            _view.ShowTransferFeedback(GetTransportRejectionMessage(reason));
        }

        RefreshTransferInteraction();
    }

    // State Authority rejects these deposits too; the local check only avoids a doomed request.
    private bool IsContainerDepositRestricted(LootId lootId) =>
        _lootCatalog != null && _lootCatalog.TryGet(lootId.Value, out LootDefinition definition) &&
        !LootInventoryRules.CanTransferItem(definition);

    private bool TryRequestTransferWithFeedback(
        EntityId sourceId, EntityId destinationId, LootId lootId, LootTransferQuantityMode mode,
        int sourceInventorySlotIndex = -1, int expectedInventoryRevision = -1,
        int sourceUnitIndex = -1, EquipmentUnitNetworkData sourceUnitRecord = default)
    {
        // Capture the displayed destination before either snapshots or confirmation can arrive.
        LootTransferFeedbackState feedback = destinationId == _container.Id
            ? _containerTransferFeedback : _playerTransferFeedback;
        if (_transferController.HasRequestInFlight) return false;
        feedback.CaptureRequest(lootId);
        bool addressed = sourceInventorySlotIndex != -1 || expectedInventoryRevision != -1;
        bool accepted = sourceUnitIndex != -1
            ? _transferController.TryRequestUnitTransfer(sourceId, destinationId, lootId,
                sourceUnitIndex, sourceUnitRecord)
            : addressed
                ? _transferController.TryRequestTransfer(sourceId, destinationId, lootId, mode,
                    sourceInventorySlotIndex, expectedInventoryRevision)
                : _transferController.TryRequestTransfer(sourceId, destinationId, lootId, mode);
        if (accepted) return true;
        feedback.CompleteRequest(null, false);
        return false;
    }

    private void PresentTransferFeedback(
        LootTransferFeedbackState feedback, RaidLootPanelPresenter presenter, RaidLootPanelView panel)
    {
        IReadOnlyList<LootId> ready = feedback.Observe(presenter.OccupiedEntries);
        if (_mode != ScreenMode.ContainerLoot) return;
        bool presented = false;
        for (int i = 0; i < ready.Count; i++) presented |= panel.ShowTransferSuccess(ready[i]);
        if (presented) PlayTransferSound(_transferSuccessSound);
    }

    private void PlayTransferSound(AudioClip clip)
    {
        if (clip == null || AudioManager.Instance == null || Time.unscaledTime < _nextTransferSoundTime) return;
        AudioManager.Instance.PlaySfx(clip);
        _nextTransferSoundTime = Time.unscaledTime + 0.2f;
    }

    private void OnTransferConfirmed(LootTransferConfirmation confirmation)
    {
        bool isBoundTransfer = _mode == ScreenMode.ContainerLoot && _container != null &&
            _lootReceiver != null &&
            ((confirmation.SourceId == _container.Id && confirmation.DestinationId == _lootReceiver.Id) ||
             (confirmation.SourceId == _lootReceiver.Id && confirmation.DestinationId == _container.Id));
        if (isBoundTransfer)
        {
            LootTransferFeedbackState feedback = confirmation.DestinationId == _container.Id
                ? _containerTransferFeedback : _playerTransferFeedback;
            feedback.CompleteRequest(confirmation.ResolvedLootId, confirmation.Result.Success);
        }
        RefreshPlayerPanel();
        if (_mode == ScreenMode.ContainerLoot && _container != null &&
            (confirmation.SourceId == _container.Id || confirmation.DestinationId == _container.Id))
        {
            bool completesTakeAll = IsCurrentTakeAllConfirmation(confirmation);
            if (confirmation.Result.Success)
            {
                if (!completesTakeAll || !_takeAllHadFailure)
                {
                    if (isBoundTransfer && confirmation.DestinationId == _lootReceiver.Id)
                        _view.ShowTransferFeedback("Transferencia completada.");
                    else
                        _view.HideTransferFeedback();
                }
            }
            else
            {
                PlayTransferSound(_transferRejectedSound);
                bool isDeposit = confirmation.DestinationId == _container.Id;
                bool isCapacityRejection =
                    confirmation.Result.FailureReason == LootTransferFailureReason.InventoryFull;
                string failureMessage = GetDirectionalTransferFailureMessage(
                    confirmation.Result.FailureReason,
                    isDeposit);
                if (isCapacityRejection)
                {
                    RaidLootPanelView destinationPanel = isDeposit
                        ? _view.ContainerPanel
                        : _view.PlayerPanel;
                    destinationPanel?.ShowCapacityRejection();
                    _view.HideTransferFeedback();
                }

                if (completesTakeAll)
                {
                    RecordTakeAllFailure(
                        isCapacityRejection ? null : failureMessage,
                        !isCapacityRejection);
                }
                else if (!isCapacityRejection)
                {
                    _view.ShowTransferFeedback(failureMessage);
                }
            }

            RefreshContainerPanel();
            if (completesTakeAll)
            {
                LootId completedLootId = _takeAllState.CurrentLootId;
                AdvanceTakeAll(completedLootId);
                TryStartNextTakeAllTransfer();
            }
        }
    }

    private void OnTakeAllRequested()
    {
        if (MutationsBlocked || _mode != ScreenMode.ContainerLoot || _container == null ||
            _transferController == null || _transferController.HasRequestInFlight ||
            _takeAllState.IsActive ||
            !_takeAllState.TryBegin(_containerPanelPresenter.TakeAllSlots))
        {
            RefreshTransferInteraction();
            return;
        }

        _playerSelection.Clear();
        _containerSelection.Clear();
        _takeAllHadFailure = false;
        _takeAllLastFailureMessage = null;
        _view.HideTransferFeedback();
        RefreshTransferInteraction();
        TryStartNextTakeAllTransfer();
    }

    private void TryStartNextTakeAllTransfer()
    {
        if (MutationsBlocked)
        {
            CancelTakeAll();
            return;
        }

        while (_takeAllState.IsActive && !_takeAllState.IsAwaitingCompletion)
        {
            if (_mode != ScreenMode.ContainerLoot || _container == null ||
                _lootReceiver == null || _transferController == null)
            {
                CancelTakeAll();
                break;
            }

            LootId lootId = _takeAllState.CurrentLootId;
            bool unit = _takeAllState.CurrentHasUnitAddress;
            if (TryRequestTransferWithFeedback(
                    _container.Id,
                    _lootReceiver.Id,
                    lootId,
                    unit ? LootTransferQuantityMode.SingleUnit : LootTransferQuantityMode.FullStack,
                    sourceUnitIndex: _takeAllState.CurrentUnitIndex,
                    sourceUnitRecord: _takeAllState.CurrentUnitRecord))
            {
                if (!_takeAllState.TryMarkRequestSent(lootId))
                {
                    Debug.LogError(
                        $"{nameof(RaidInventoryPresenter)} could not track an accepted take-all request.",
                        this);
                    CancelTakeAll();
                }

                break;
            }

            RecordTakeAllFailure("No se pudo solicitar la transferencia");
            AdvanceTakeAll(lootId);
        }

        RefreshTransferInteraction();
    }

    private bool IsCurrentTakeAllConfirmation(in LootTransferConfirmation confirmation)
    {
        return _takeAllState.IsAwaitingCompletion && _container != null && _lootReceiver != null &&
            confirmation.SourceId == _container.Id && confirmation.DestinationId == _lootReceiver.Id &&
            confirmation.ResolvedLootId.HasValue &&
            confirmation.ResolvedLootId.Value == _takeAllState.CurrentLootId;
    }

    private void RecordTakeAllFailure(string message, bool showText = true)
    {
        _takeAllHadFailure = true;
        _takeAllLastFailureMessage = message;
        if (showText)
        {
            _view.ShowPersistentTransferFeedback(message);
        }
    }

    private void AdvanceTakeAll(LootId completedLootId)
    {
        _takeAllState.TryAdvance(completedLootId);
        if (!_takeAllState.IsActive && _takeAllHadFailure)
        {
            if (string.IsNullOrWhiteSpace(_takeAllLastFailureMessage))
            {
                _view.HideTransferFeedback();
            }
            else
            {
                _view.ShowTransferFeedback(_takeAllLastFailureMessage);
            }
        }
    }

    private static string GetTransferFailureMessage(LootTransferFailureReason reason)
    {
        return GetDirectionalTransferFailureMessage(reason, false);
    }

    private static string GetDirectionalTransferFailureMessage(
        LootTransferFailureReason reason,
        bool isDeposit)
    {
        return reason switch
        {
            LootTransferFailureReason.InvalidLoot => "Loot no válido",
            LootTransferFailureReason.InvalidAmount => "Cantidad no válida",
            LootTransferFailureReason.SourceNotFound => isDeposit
                ? "Inventario no disponible"
                : "Contenedor no encontrado",
            LootTransferFailureReason.DestinationNotFound => isDeposit
                ? "Contenedor no encontrado"
                : "Inventario no disponible",
            LootTransferFailureReason.InsufficientAmount => "El stack ya no está disponible",
            LootTransferFailureReason.InventoryFull => isDeposit ? "Contenedor lleno" : "Inventario lleno",
            LootTransferFailureReason.OutOfRange => "Fuera de alcance",
            LootTransferFailureReason.MissingAuthority => "Transferencia sin autoridad",
            LootTransferFailureReason.ContainerUnavailable => "Contenedor no disponible",
            LootTransferFailureReason.PlayerUnavailable => "Jugador no disponible",
            LootTransferFailureReason.Overflow => "La cantidad excede el límite",
            LootTransferFailureReason.MaxTransportableExceeded => "Límite transportable alcanzado",
            LootTransferFailureReason.NotTransferable => NotTransferableMessage,
            _ => isDeposit ? "No se pudo depositar el loot" : "No se pudo retirar el loot"
        };
    }

    private static string GetTransportRejectionMessage(LootTransferTransportRejectionReason reason)
    {
        return reason switch
        {
            LootTransferTransportRejectionReason.BusyWithDifferentSequence => "Hay otra transferencia en curso",
            LootTransferTransportRejectionReason.StaleSequence => "La solicitud de transferencia venció",
            LootTransferTransportRejectionReason.DependenciesUnavailable => "Transferencia no disponible",
            _ => "No se pudo completar la transferencia"
        };
    }

    private static string GetDropFailureMessage(LootDropFailureReason reason)
    {
        return reason switch
        {
            LootDropFailureReason.PlayerUnavailable => "Jugador no disponible",
            LootDropFailureReason.InvalidLoot => "Loot no válido",
            LootDropFailureReason.InvalidAmount => "Cantidad no válida",
            LootDropFailureReason.InsufficientAmount => "El stack ya no está disponible",
            LootDropFailureReason.NoValidPosition => "No hay espacio para soltar el objeto",
            LootDropFailureReason.SpawnFailed => "No se pudo crear el pickup",
            LootDropFailureReason.MissingAuthority => "Drop sin autoridad",
            LootDropFailureReason.NotDiscardable => "Este objeto no se puede soltar",
            _ => "No se pudo soltar el loot"
        };
    }

    private static string GetDropTransportRejectionMessage(
        LootTransferTransportRejectionReason reason)
    {
        return reason switch
        {
            LootTransferTransportRejectionReason.BusyWithDifferentSequence =>
                "Hay otra solicitud de drop en curso",
            LootTransferTransportRejectionReason.StaleSequence =>
                "La solicitud de drop venció",
            LootTransferTransportRejectionReason.DependenciesUnavailable =>
                "El drop no está disponible",
            _ => "No se pudo solicitar el drop"
        };
    }

    private void RefreshPlayerPanel()
    {
        if (!_isBound || _inventorySource == null || _view == null || _view.PlayerPanel == null)
        {
            return;
        }

        // A quantity choice is bound to one observed slot revision; any change invalidates it.
        if (_pendingQuantityCommit != null && !IsPendingQuantitySlotCurrent())
        {
            CloseQuantityDialog();
        }

        InvalidateStaleInventoryInteractions();
        int currentSequence = _inventorySource.Revision;
        if (currentSequence != _observedPlayerLootSequence)
        {
            _playerValueFailureReported = false;
        }

        _observedPlayerLootSequence = currentSequence;
        long value = 0;
        bool hasTotalValue = _inventorySource.TryGetLootContent(out IReadOnlyList<LootEntry> content) &&
            LootInventoryValueCalculator.TryCalculate(content, _lootCatalog, out value);
        long? totalValue = hasTotalValue ? value : null;
        _playerValueRefreshPending = !hasTotalValue;
        if (hasTotalValue)
        {
            _playerValueFailureReported = false;
        }
        else
        {
            ReportPlayerValueFailureOnce();
        }

        bool transferInteractive = !MutationsBlocked && _mode == ScreenMode.ContainerLoot &&
            IsContainerObjectValid() &&
            _container.IsInitialized && _container.IsAvailable &&
            _transferController != null && !_transferController.HasRequestInFlight &&
            !_takeAllState.IsActive;
        RaidLootSlotInteractionMode interactionMode = !MutationsBlocked && _mode == ScreenMode.Personal &&
            (_isRaidBinding
                ? _dropController != null && !_dropController.HasRequestInFlight &&
                    _equipmentController != null && !_equipmentController.HasRequestInFlight
                : _townEquipmentEndpoint != null && (_townEquipmentEndpoint.CanMutate || _gemSession != null))
                ? RaidLootSlotInteractionMode.ContextMenu
                : transferInteractive
                    ? RaidLootSlotInteractionMode.Transfer
                    : RaidLootSlotInteractionMode.ReadOnly;
        UpdateSortInteractable();
        bool refreshed = _isRaidBinding
            ? _playerPanelPresenter.RefreshInventory(_lootReceiver, _lootCatalog, _view.PlayerPanel,
                totalValue, interactionMode, _playerSelection.SelectedLootId, _playerSelection.SelectedInventorySlotIndex,
                ReadRaidAttributes(), ResolveGemEffects)
            : _playerPanelPresenter.Refresh(_inventorySource, _lootCatalog, _view.PlayerPanel,
                totalValue, false, interactionMode, _playerSelection.SelectedLootId, this,
                ResolveGemEffects);

        if (!refreshed)
        {
            _playerSelection.Clear();
            return;
        }

        if (_isRaidBinding) _playerSelection.Reconcile(_playerPanelPresenter.Slots);
        else _playerSelection.Reconcile(_playerPanelPresenter.OccupiedEntries);
        RefreshTransferInteraction();
        PresentTransferFeedback(_playerTransferFeedback, _playerPanelPresenter, _view.PlayerPanel);
        if (_view.ContextMenu != null && _view.ContextMenu.IsOpen && !_playerSelection.HasSelection)
        {
            HideContextMenu();
        }
    }

    private void BindTownCells()
    {
        var panel = _view.PlayerPanel;
        for (int i = 0; i < panel.AuthoredSlotCount; i++)
        {
            int index = i;
            var cell = panel.GetAuthoredSlot(i);
            if (cell == null) continue;
            Action<DragPayload> drag = payload => { if (payload.IsValid && !MutationsBlocked) _townDragSlot = index; };
            Action<DragSlotLocation, EquipmentSlot> drop = (_, __) => OnTownCellDrop(index);
            cell.DragStarted += drag;
            cell.DropReceived += drop;
            _townCellUnbind.Add(() => { if (cell != null) { cell.DragStarted -= drag; cell.DropReceived -= drop; } });
        }
    }
    private void OnTownCellDrop(int target)
    {
        if (_isRaidBinding || MutationsBlocked || !_activeDrag.IsValid || _townDragSlot < 0 ||
            _activeDrag.Source != DragSlotLocation.Inventory) return;
        int source = _townDragSlot;
        var id = _activeDrag.LootId;
        CancelActiveDrag(); _townDragSlot = -1;
        if (_gemSession != null && _gemSession.Drop(InventoryList.Loadout, source, InventoryList.Loadout, target)) return;
        if (_townSortCoordinator != null) _ = MoveTownAsync(source, target, id);
    }
    private async System.Threading.Tasks.Task MoveTownAsync(int source, int target, LootId id)
    {
        var result = await _townSortCoordinator.MoveAsync(InventoryList.Loadout, source, InventoryList.Loadout, target, id);
        if (this != null && !result.IsSuccess) _view.ShowTransferFeedback("No se pudo mover el objeto");
    }
    /// <summary>State Authority resolved a Raid socket request without failure: the ceremony plays on the target backpack cell.</summary>
    private void OnRaidGemSocketed(int targetSlot, GemType gem) => PlayEnhancementApplyOnPlayerCell(targetSlot, gem);

    /// <summary>The backend accepted a Town gem install: the ceremony plays on the loadout cell of the piece.</summary>
    private void OnTownGemInstalled(InventoryList list, int slot, GemType gem)
    {
        if (list == InventoryList.Loadout) PlayEnhancementApplyOnPlayerCell(slot, gem);
    }

    // Raid cells carry the physical slot they show; the Town personal panel has no slot address, its cell index IS the loadout slot.
    private void PlayEnhancementApplyOnPlayerCell(int slot, GemType gem)
    {
        RaidLootPanelView panel = _view != null ? _view.PlayerPanel : null;
        if (panel == null) return;
        if (!_isRaidBinding)
        {
            RaidInventorySlotView townCell = slot >= 0 && slot < panel.AuthoredSlotCount ? panel.GetAuthoredSlot(slot) : null;
            if (townCell != null) townCell.PlayEnhancementApply(gem);
            return;
        }

        for (int i = 0; i < panel.AuthoredSlotCount; i++)
        {
            RaidInventorySlotView cell = panel.GetAuthoredSlot(i);
            if (cell != null && cell.SourceInventorySlotIndex == slot) { cell.PlayEnhancementApply(gem); return; }
        }
    }

    private void BindRaidGemSocketing(PlayerLootReceiver receiver)
    {
        if (_raidGemSession != null || receiver == null || _lootCatalog == null) return;
        _raidGemSession = new RaidGemSocketSession(receiver, _lootCatalog);
        _raidGemSession.Changed += OnRaidGemChanged;
        _raidGemSession.Rejected += OnRaidGemRejected;
        _raidGemSession.Socketed += OnRaidGemSocketed;
        _raidGemView = _view != null ? _view.GemInstallView : null;
        if (_raidGemView != null)
        {
            _raidGemView.ConfirmRequested += OnRaidGemConfirm;
            _raidGemView.CancelRequested += OnRaidGemCancel;
            _raidGemView.CloseRequested += OnRaidGemClose;
        }
        var panel = _view.PlayerPanel;
        for (int i = 0; i < panel.AuthoredSlotCount; i++)
        {
            var cell = panel.GetAuthoredSlot(i);
            if (cell == null) continue;
            // The panel-level drop handler ends the drag first, so the cell keeps its own copy of the payload.
            Action<DragPayload> drag = payload => _raidGemDrag = payload.IsValid && !MutationsBlocked ? payload : default;
            Action<DragSlotLocation, EquipmentSlot> drop = (_, __) => OnRaidCellDrop(cell.SourceInventorySlotIndex);
            cell.DragStarted += drag;
            cell.DropReceived += drop;
            _townCellUnbind.Add(() => { if (cell != null) { cell.DragStarted -= drag; cell.DropReceived -= drop; } });
        }
    }

    private void UnbindRaidGemSocketing()
    {
        if (_raidGemView != null)
        {
            _raidGemView.ConfirmRequested -= OnRaidGemConfirm;
            _raidGemView.CancelRequested -= OnRaidGemCancel;
            _raidGemView.CloseRequested -= OnRaidGemClose;
            _raidGemView.PresentRaid(null);
        }
        _raidGemView = null;
        _raidGemDrag = default;
        if (_raidGemSession == null) return;
        _raidGemSession.Changed -= OnRaidGemChanged;
        _raidGemSession.Rejected -= OnRaidGemRejected;
        _raidGemSession.Socketed -= OnRaidGemSocketed;
        _raidGemSession.Dispose();
        _raidGemSession = null;
    }

    private void OnRaidCellDrop(int targetSlot)
    {
        DragPayload payload = _raidGemDrag;
        _raidGemDrag = default;
        if (_raidGemSession == null || !_isRaidBinding || targetSlot < 0 || !payload.IsValid ||
            payload.Source != DragSlotLocation.Inventory || !payload.HasInventorySlotAddress) return;
        _raidGemSession.Drop(payload.SourceInventorySlotIndex, payload.LootId, targetSlot);
    }

    private void OnRaidGemConfirm() => _raidGemSession?.Confirm();
    private void OnRaidGemCancel() => _raidGemSession?.Cancel();
    private void OnRaidGemClose() => _raidGemSession?.DismissResult();

    private void OnRaidGemRejected(string message) => _hudNotice?.Invoke(message);

    private void OnRaidGemChanged()
    {
        CancelActiveDrag(); HideContextMenu();
        RefreshPlayerPanel(); RefreshEquipmentSlots(); RefreshQuickSlots();
        if (_raidGemSession == null) return;
        if (_raidGemSession.IsPending) _view.ShowPersistentTransferFeedback(_raidGemSession.Message);
        else if (!string.IsNullOrEmpty(_raidGemSession.Message)) _view.ShowTransferFeedback(_raidGemSession.Message);
        else _view.HideTransferFeedback();
        _raidGemView?.PresentRaid(_raidGemSession);
    }

    private void OnTownGemChanged()
    {
        CancelActiveDrag(); HideContextMenu();
        RefreshPlayerPanel(); RefreshEquipmentSlots(); RefreshQuickSlots();
        if (_gemSession == null) return;
        if (_gemSession.IsPending || _gemSession.IsSelecting) _view.ShowPersistentTransferFeedback(_gemSession.Message);
        else if (!string.IsNullOrEmpty(_gemSession.Message)) _view.ShowTransferFeedback(_gemSession.Message);
        else _view.HideTransferFeedback();
        _gemBinding?.RefreshPanel(_view.PlayerPanel, InventoryList.Loadout);
    }

    private bool CanSortInventory => _isBound && !MutationsBlocked &&
        (_isRaidBinding
            ? (_mode == ScreenMode.Personal || _mode == ScreenMode.ContainerLoot) &&
              _lootReceiver != null && !_lootReceiver.HasSortRequestInFlight &&
              !_lootReceiver.HasSocketRequestInFlight && !_takeAllState.IsActive &&
              (_transferController == null || !_transferController.HasRequestInFlight) &&
              (_dropController == null || !_dropController.HasRequestInFlight) &&
              (_splitController == null || !_splitController.HasRequestInFlight) &&
              (_equipmentController == null || !_equipmentController.HasRequestInFlight)
            : _mode == ScreenMode.Personal && !_sortPending &&
              _townSortCoordinator != null && _canSortTown != null && _canSortTown());

    private void UpdateSortInteractable()
    {
        _view?.SetSortVisible(true);
        _view?.SetSortInteractable(CanSortInventory);
    }

    private void OnSortRequested()
    {
        if (!CanSortInventory) return;
        if (_isRaidBinding)
        {
            CancelActiveDrag();
            HideContextMenu();
            CloseQuantityDialog();
            _lootReceiver.TryRequestSort(_lootReceiver.Revision);
            UpdateSortInteractable();
            return;
        }
        _ = SortTownAsync();
    }

    private void OnRaidSortResolved(LootTransferFailureReason reason)
    {
        RefreshPlayerPanel();
        UpdateSortInteractable();
        if (reason != LootTransferFailureReason.None)
            _view?.ShowTransferFeedback("No se pudo ordenar el inventario");
    }

    private async System.Threading.Tasks.Task SortTownAsync()
    {
        _sortPending = true;
        UpdateSortInteractable();
        try
        {
            StashTransferOutcome result = await _townSortCoordinator.SortAsync(InventoryList.Loadout, _lootCatalog);
            if (!result.IsSuccess) Debug.LogWarning($"[{nameof(RaidInventoryPresenter)}] Sort did not complete: {result}.", this);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception, this);
        }
        finally
        {
            _sortPending = false;
            if (this != null)
            {
                RefreshPlayerPanel();
                UpdateSortInteractable();
            }
        }
    }

    private void RetryPlayerValue()
    {
        if (_inventorySource == null || _view == null || _view.PlayerPanel == null)
        {
            return;
        }

        if (!_inventorySource.TryGetLootContent(out IReadOnlyList<LootEntry> content) ||
            !LootInventoryValueCalculator.TryCalculate(content, _lootCatalog, out long value))
        {
            ReportPlayerValueFailureOnce();
            return;
        }

        _view.PlayerPanel.PresentTotalValue(value);
        _playerValueRefreshPending = false;
        _playerValueFailureReported = false;
    }

    private void ReportPlayerValueFailureOnce()
    {
        if (_playerValueFailureReported)
        {
            return;
        }

        Debug.LogError(
            $"{nameof(RaidInventoryPresenter)} could not read a complete loot value. The inventory will retry without showing a subtotal.",
            this);
        _playerValueFailureReported = true;
    }

    private void RefreshContainerPanel()
    {
        if (_container == null || _view == null || _view.ContainerPanel == null)
        {
            return;
        }

        _observedContainerLootSequence = _container.LootChangeSequence;
        if (_contextSource == ItemContextSource.Container) HideContextMenu();
        bool interactive = !MutationsBlocked && !_transferController.HasRequestInFlight && !_takeAllState.IsActive;
        RaidLootSlotInteractionMode mode = interactive ? RaidLootSlotInteractionMode.Transfer : RaidLootSlotInteractionMode.ReadOnly;
        bool isCorpse = _container.SupportsFullPlayerInventory && _view.HasCorpseEquipmentSlots;
        bool refreshed;
        if (isCorpse)
        {
            refreshed = _containerPanelPresenter.RefreshCorpseContainer(
                _container,
                _lootCatalog,
                _view.ContainerPanel,
                true,
                mode,
                _containerSelection.SelectedLootId,
                ReadRaidAttributes(),
                this,
                out bool setAOffHandBlocked,
                out bool setBOffHandBlocked,
                ResolveGemEffects);
            if (refreshed)
            {
                _view.PresentCorpseEquipmentSlots(
                    _containerPanelPresenter.CorpseEquipmentSlots,
                    interactive,
                    setAOffHandBlocked,
                    setBOffHandBlocked);
            }
        }
        else
        {
            refreshed = _containerPanelPresenter.RefreshContainer(
                _container,
                _lootCatalog,
                _view.ContainerPanel,
                true,
                mode,
                _containerSelection.SelectedLootId,
                ReadRaidAttributes(),
                this,
                ResolveGemEffects);
        }

        if (!refreshed)
        {
            _containerSelection.Clear();
            return;
        }

        _containerSelection.Reconcile(_containerPanelPresenter.OccupiedEntries);
        PresentTransferFeedback(_containerTransferFeedback, _containerPanelPresenter, _view.ContainerPanel);
        RefreshTransferInteraction();
    }

    /// <summary>The local participant's confirmed attributes for Raid weapon tooltips, when admitted.</summary>
    private CharacterAttributeState? ReadRaidAttributes() =>
        _isRaidBinding && _lootReceiver != null &&
        _lootReceiver.TryGetComponent(out RaidAvatarParticipantLink link) &&
        link.TryGetCharacterAttributeState(out CharacterAttributeState attributes)
            ? attributes
            : null;

    private void RefreshTransferInteraction()
    {
        if (_view == null || _view.PlayerPanel == null || _view.ContainerPanel == null)
        {
            return;
        }

        bool interactive = !MutationsBlocked && _mode == ScreenMode.ContainerLoot &&
            IsContainerObjectValid() &&
            _container.IsInitialized && _container.IsAvailable &&
            _transferController != null && !_transferController.HasRequestInFlight &&
            !_takeAllState.IsActive;
        RaidLootSlotInteractionMode playerMode = !MutationsBlocked && _mode == ScreenMode.Personal &&
            (_isRaidBinding
                ? _dropController != null && !_dropController.HasRequestInFlight &&
                    _equipmentController != null && !_equipmentController.HasRequestInFlight
                : _townEquipmentEndpoint != null && (_townEquipmentEndpoint.CanMutate || _gemSession != null))
                ? RaidLootSlotInteractionMode.ContextMenu
                : interactive
                    ? RaidLootSlotInteractionMode.Transfer
                    : RaidLootSlotInteractionMode.ReadOnly;
        _view.PlayerPanel.RefreshInteraction(playerMode, _playerSelection.SelectedLootId,
            _playerSelection.SelectedInventorySlotIndex);
        _view.ContainerPanel.RefreshInteraction(
            interactive
                ? RaidLootSlotInteractionMode.Transfer
                : RaidLootSlotInteractionMode.ReadOnly,
            _containerSelection.SelectedLootId);
        if (_container != null && _container.SupportsFullPlayerInventory && _view.HasCorpseEquipmentSlots)
        {
            _view.RefreshCorpseEquipmentInteraction(interactive);
        }
        _view.SetTakeAllInteractable(
            interactive && HasTransferableEntries(_containerPanelPresenter.OccupiedEntries));
        _gemBinding?.RefreshPanel(_view.PlayerPanel, InventoryList.Loadout);
    }

    private static bool HasTransferableEntries(System.Collections.Generic.IReadOnlyList<LootEntry> entries)
    {
        if (entries == null)
        {
            return false;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].IsValid)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsContainerObjectValid() =>
        _container != null && _container.Object != null && _container.Object.IsValid;

    private bool IsContainerBindingValidAndInRange()
    {
        if (_runner == null || _containerNetworkObject == null || !IsContainerObjectValid() ||
            _containerInteractable == null ||
            !_runner.TryFindObject(_containerNetworkId, out NetworkObject resolved) ||
            !ReferenceEquals(resolved, _containerNetworkObject) ||
            !_container.IsInitialized || !_container.IsAvailable)
        {
            return false;
        }

        Vector2 playerPosition = _localPlayerTransform.position;
        float minimumDistance = float.PositiveInfinity;
        bool hasUsableCollider = false;
        for (int i = 0; i < _containerColliders.Length; i++)
        {
            Collider2D collider = _containerColliders[i];
            if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy)
            {
                continue;
            }

            hasUsableCollider = true;
            float distance = Vector2.Distance(playerPosition, collider.ClosestPoint(playerPosition));
            if (distance < minimumDistance)
            {
                minimumDistance = distance;
            }
        }

        return hasUsableCollider && minimumDistance <= _interactionConfig.MaximumDistance;
    }

    private void EnsureInputSuppression()
    {
        if (_isExternallyHosted)
        {
            return;
        }

        if (_inputSuppression == null)
        {
            _inputSuppression = _inputReader.AcquireGameplayInputSuppression();
        }
    }

    private void ReleaseInputSuppression()
    {
        _inputSuppression?.Dispose();
        _inputSuppression = null;
    }

    private void ClearContainerBinding()
    {
        CancelActiveDrag();
        HideContextMenu();
        _playerTransferFeedback.Clear();
        _containerTransferFeedback.Clear();
        _view?.PlayerPanel?.ClearTransferFeedback();
        _view?.ContainerPanel?.ClearTransferFeedback();
        CancelTakeAll();
        _playerSelection.Clear();
        _containerSelection.Clear();
        _containerPanelPresenter.Clear();
        _view?.ContainerPanel?.ClearContent();
        _view?.SetContainerCorpseMode(false);
        _containerNetworkId = default;
        _pendingChestOpening = null;
        _containerNetworkObject = null;
        _container = null;
        _containerInteractable = null;
        _containerColliders = Array.Empty<Collider2D>();
        _observedContainerLootSequence = 0;
    }

    private void HideContextMenu()
    {
        _view?.ContextMenu?.Hide();
        _contextActions.Clear();
        _contextActionContext = default;
        _contextSource = ItemContextSource.Inventory;
        _quickSlotContextIndex = -1;
        _equipmentContextSlot = EquipmentSlot.None;
        _unequipActionProvider.Clear();
        _playerSelection.Clear();
    }

    private static bool TryGetEntry(
        IReadOnlyList<LootEntry> entries,
        LootId lootId,
        out LootEntry entry)
    {
        if (entries != null)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].IsValid && entries[i].LootId == lootId)
                {
                    entry = entries[i];
                    return true;
                }
            }
        }

        entry = default;
        return false;
    }

    private void CancelTakeAll()
    {
        _takeAllState.Cancel();
        _takeAllHadFailure = false;
        _takeAllLastFailureMessage = null;
        _view?.SetTakeAllInteractable(false);
    }

    private void AttachQuickSlots(QuickSlotController quickSlots)
    {
        _quickSlots = quickSlots;
        if (quickSlots == null)
        {
            return;
        }

        _quickSlotActionProvider.Bind(quickSlots, CanMutateQuickSlots);
        _contextActionProviders.Add(_quickSlotActionProvider);
    }

    private bool CanMutateQuickSlots() => !MutationsBlocked;

    private void OnQuickSlotsChanged() => RefreshQuickSlots();

    private void RefreshQuickSlots()
    {
        if (_view == null || _quickSlots == null)
        {
            return;
        }

        QuickSlotBindings bindings = _quickSlots.Bindings;
        bool canClear = CanMutateQuickSlots();
        for (int slot = 0; slot < QuickSlotBindings.SlotCount; slot++)
        {
            LootId lootId = bindings.Get(slot);
            if (!lootId.IsValid)
            {
                _view.PresentQuickSlot(slot, false, default, null, null, 0, false);
                continue;
            }

            LootDefinition definition = null;
            if (_lootCatalog != null)
            {
                _lootCatalog.TryGet(lootId.Value, out definition);
            }

            _view.PresentQuickSlot(
                slot,
                true,
                lootId,
                definition != null ? definition.Icon : null,
                definition != null ? definition.DisplayName : lootId.Value,
                _quickSlots.GetAvailableAmount(lootId),
                canClear,
                EquipmentTooltipPresentationBuilder.Build(definition));
        }
    }

    private void OnQuickSlotDropReceived(int slotIndex)
    {
        if (!IsCurrentDrag(_activeDrag)) { CancelActiveDrag(); return; }
        if (_quickSlots == null || !CanMutateQuickSlots() ||
            !DropPolicy.CanAttemptDrop(_activeDrag.Source, DragSlotLocation.QuickSlot, EquipmentSlot.None))
        {
            return;
        }

        AssignQuickSlot(slotIndex, _activeDrag.LootId);
    }

    /// <summary>A Quick Slot key assigns the Inventory item under the cursor. It never uses the item.</summary>
    private void OnQuickSlotKeyPressed(int slotIndex)
    {
        if (!IsItemScreenOpen || _quickSlots == null || !CanMutateQuickSlots() || _activeDrag.IsValid ||
            _view.IsQuantityDialogOpen)
        {
            return;
        }

        if (_view.PlayerPanel.TryGetHoveredItem(out LootId lootId)) AssignQuickSlot(slotIndex, lootId);
        else if (_view.IsForeignItemHovered) _view.ShowTransferFeedback("Solo puedes asignar objetos de tu Inventario");
    }

    private void AssignQuickSlot(int slotIndex, LootId lootId)
    {
        QuickSlotAssignmentResult result = _quickSlots.TryAssign(slotIndex, lootId);
        string message = result switch
        {
            QuickSlotAssignmentResult.NotCompatible => "Este objeto no se puede asignar a un Quick Slot.",
            QuickSlotAssignmentResult.NotInInventory => "El objeto no est\u00e1 en tu Inventario.",
            QuickSlotAssignmentResult.Success or QuickSlotAssignmentResult.Unchanged => null,
            QuickSlotAssignmentResult.AlreadyAssigned => "Este objeto ya est\u00e1 asignado a otro Quick Slot.",
            _ => "No se pudo asignar el Quick Slot."
        };

        if (message == null)
        {
            _view.HideTransferFeedback();
            return;
        }

        _view.ShowTransferFeedback(message);
    }

    private void OnQuickSlotContextRequested(int slotIndex, RectTransform anchor)
    {
        HideContextMenu();
        CancelActiveDrag();
        LootId lootId = _quickSlots != null ? _quickSlots.Bindings.Get(slotIndex) : default;
        if (!IsItemScreenOpen || !CanMutateQuickSlots() || anchor == null || !lootId.IsValid || _lootCatalog == null ||
            !_lootCatalog.TryGet(lootId.Value, out LootDefinition definition))
        {
            return;
        }

        _view.TooltipView?.Hide();
        _contextSource = ItemContextSource.QuickSlot;
        _quickSlotContextIndex = slotIndex;
        // The binding names an item type, which stays assigned with no units left.
        _contextActionContext = new LootContextActionContext(new LootEntry(lootId, 1), definition);
        _quickSlotClearProvider.Bind(slotIndex, CanMutateQuickSlots, TryClearQuickSlot);
        _contextActions.Clear();
        _quickSlotClearProvider.CollectActions(_contextActionContext, _contextActions);
        if (!_view.ContextMenu.Show(_contextActions, anchor)) HideContextMenu();
    }

    private bool TryClearQuickSlot(int slotIndex) => _quickSlots != null && CanMutateQuickSlots() &&
        _quickSlots.TryClear(slotIndex) == QuickSlotAssignmentResult.Success;

    private void ClearBindingReferences()
    {
        _boundPlayerCharacter = null;
        _readDowned = null;
        _downedReadOnly = false;
        _inventorySource = null;
        _preparedEquipmentSource = null;
        _readTownAttributes = null;
        _townEquipmentEndpoint = null;
        _townEquipActionProvider.Bind(null);
        _lootReceiver = null;
        _hudNotice = null;
        _inputReader = null;
        _interactionController = null;
        _transferController = null;
        _dropController = null;
        _splitController = null;
        _splitActionProvider.Bind(null, null);
        _splitActionProvider.SetSplitHandler(null);
        _dropActionProvider.Bind(null);
        _dropActionProvider.SetPartialDropHandler(null);
        _consumableController = null;
        _consumeActionProvider.Bind(null);
        _equipmentController = null;
        _equipActionProvider.Bind(null);
        _depositActionProvider.Bind(null, null);
        _takeActionProvider.Bind(null, null);
        _containerEquipProvider.Bind(null, null);
        _quickSlotClearProvider.Bind(-1, null, null);
        _quickSlots = null;
        _quickSlotActionProvider.Clear();
        _contextActionProviders.Clear();
        _runner = null;
        _localPlayerTransform = null;
        _registry = null;
    }
}
