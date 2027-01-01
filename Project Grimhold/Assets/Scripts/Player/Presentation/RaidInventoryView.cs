using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;

/// <summary>
/// Owns the combined raid inventory screen and composes player and container panel views.
/// </summary>
[DisallowMultipleComponent]
public sealed class RaidInventoryView : MonoBehaviour
{
    [SerializeField]
    private GameObject _screenRoot;

    [SerializeField]
    private RaidLootPanelView _playerPanel;

    [SerializeField]
    private RaidLootPanelView _containerPanel;

    [SerializeField]
    private GameObject _transferFeedbackRoot;

    [SerializeField]
    private TMP_Text _transferFeedbackText;

    [SerializeField]
    private Button _takeAllButton;

    [SerializeField]
    private Button _sortButton;

    [SerializeField]
    private RaidLootContextMenuView _contextMenu;

    [SerializeField]
    private EquipmentTooltipView _tooltipView;

    [SerializeField]
    private DragPreviewView _dragPreview;

    [SerializeField] private GemInstallConfirmationView _gemInstallView;
    public GemInstallConfirmationView GemInstallView => _gemInstallView;

    [SerializeField] private QuantitySelectorDialogView _quantityDialogPrefab;
    [SerializeField] private RectTransform _quantityDialogParent;
    private QuantitySelectorDialogView _quantityDialog;

    /// <summary>Instantiates the authored quantity selector over the inventory canvas on first use.</summary>
    public QuantitySelectorDialogView QuantityDialog
    {
        get
        {
            if (_quantityDialog == null && _quantityDialogPrefab != null && _quantityDialogParent != null)
            {
                _quantityDialog = Instantiate(_quantityDialogPrefab, _quantityDialogParent);
            }

            return _quantityDialog;
        }
    }

    public bool IsQuantityDialogOpen => _quantityDialog != null && _quantityDialog.IsOpen;
    public void CloseQuantityDialog()
    {
        if (_quantityDialog != null) _quantityDialog.Close();
    }

    [SerializeField]
    private GameObject _equipmentPanelRoot;

    [Header("Equipment slots (authored in the prefab, never created at runtime)")]
    [FormerlySerializedAs("_weaponSlot1View"), SerializeField]
    private RaidInventorySlotView _weaponSetAMainHandView;

    [FormerlySerializedAs("_weaponSlot2View"), SerializeField]
    private RaidInventorySlotView _weaponSetBMainHandView;

    [SerializeField]
    private RaidInventorySlotView _weaponSetAOffHandView;

    [SerializeField]
    private RaidInventorySlotView _weaponSetBOffHandView;

    [SerializeField]
    private RaidInventorySlotView _helmetView;

    [SerializeField]
    private RaidInventorySlotView _armorView;

    [SerializeField]
    private RaidInventorySlotView _glovesView;

    [SerializeField]
    private RaidInventorySlotView _bootsView;

    [SerializeField]
    private RaidInventorySlotView _necklaceView;

    [Header("Corpse Equipment panel & slots (authored on LocalGameplayHud, never created at runtime)")]
    [SerializeField]
    private GameObject _corpseEquipmentPanelRoot;

    [SerializeField]
    private RaidInventorySlotView _corpseWeaponSetAMainHandView;

    [SerializeField]
    private RaidInventorySlotView _corpseWeaponSetBMainHandView;

    [SerializeField]
    private RaidInventorySlotView _corpseWeaponSetAOffHandView;

    [SerializeField]
    private RaidInventorySlotView _corpseWeaponSetBOffHandView;

    [SerializeField]
    private RaidInventorySlotView _corpseHelmetView;

    [SerializeField]
    private RaidInventorySlotView _corpseArmorView;

    [SerializeField]
    private RaidInventorySlotView _corpseGlovesView;

    [SerializeField]
    private RaidInventorySlotView _corpseBootsView;

    [SerializeField]
    private RaidInventorySlotView _corpseNecklaceView;

    [Header("Quick Slots (authored in the prefab, never created at runtime)")]
    [SerializeField]
    private RaidInventorySlotView _quickSlot1View;

    [SerializeField]
    private RaidInventorySlotView _quickSlot2View;

    [SerializeField]
    private RaidInventorySlotView _quickSlot3View;

    [SerializeField]
    private RaidInventorySlotView _quickSlot4View;

    [SerializeField, Min(0f)]
    private float _transferFeedbackDuration = 1.5f;

    private float _transferFeedbackRemaining;
    private bool _downedReadOnly;
    private const string DownedReadOnlyReason = "Estás abatido: el inventario es de solo lectura.";

    public void SetDownedReadOnly(bool readOnly)
    {
        _downedReadOnly = readOnly;
        if (readOnly) SetTransferFeedback(DownedReadOnlyReason, false);
        else
        {
            HideTransferFeedback();
            if (_transferFeedbackText != null) _transferFeedbackText.text = string.Empty;
        }
    }

    /// <summary>
    /// The nine serialized views in <see cref="EquipmentSlotRules.AllSlots"/>
    /// order. Built once from the named fields so the Inspector mapping cannot be mis-ordered.
    /// </summary>
    private RaidInventorySlotView[] _equipmentSlotViews;
    private bool _hasReportedMissingEquipmentViews;
    private RaidInventorySlotView[] _corpseEquipmentSlotViews;
    private RaidInventorySlotView[] _quickSlotViews;
    private bool _hasReportedMissingQuickSlotViews;
    private bool _isContainerPanelVisible;
    private readonly System.Collections.Generic.List<RectTransform> _panelBounds = new();
    // Releasing this close to a panel, or in the gap between two of them, cancels the drag instead of dropping the item.
    private const float PanelMargin = 24f;
    private bool _dropReceived;
    private IReadOnlyList<RaidInventorySlotData> _equippedSlotData;
    private WeaponSetSlot _comparisonSet;
    private bool _isCorpseContainerMode;
    private bool _hasCapturedContainerLayout;
    private Vector2 _authoredContainerAnchorMin;
    private Vector2 _authoredContainerAnchorMax;
    private Vector2 _authoredContainerPivot;
    private Vector2 _authoredContainerAnchoredPosition;
    private Vector2 _authoredContainerSizeDelta;
    private Vector2 _authoredContainerGridCellSize;
    private Vector2 _authoredContainerGridSpacing;
    private Vector2 _authoredContainerGridSizeDelta;

    /// <summary>Local-only intention emitted when the enabled take-all control is activated.</summary>
    public event Action TakeAllRequested;
    public event Action SortRequested;

    public void SetSortInteractable(bool interactable)
    {
        if (_sortButton != null) _sortButton.interactable = interactable;
    }

    public void SetSortVisible(bool visible)
    {
        if (_sortButton != null) _sortButton.gameObject.SetActive(visible);
    }

    private void OnSortClicked()
    {
        if (isActiveAndEnabled && _sortButton != null && _sortButton.interactable)
            SortRequested?.Invoke();
    }
    public event Action<EquipmentSlot> EquipmentUnequipRequested;
    public event Action<EquipmentSlot, RectTransform> EquipmentContextRequested;
    public event Action<RaidInventorySlotData, LootTransferQuantityMode> CorpseEquipmentUnitSelected;
    public event Action<RaidInventorySlotData, RectTransform> CorpseEquipmentContextRequested;
    public event Action<ItemGesture, RaidInventorySlotData, RectTransform> CorpseEquipmentGestureRequested;

    public event Action<DragPayload> DragStarted;
    public event Action DragUpdated;
    /// <summary>Raised before <see cref="DragEnded"/> when the player releases an item away from every visible panel.</summary>
    public event Action DroppedOutside;
    public event Action<bool> DragEnded;
    public event Action<DragSlotLocation, EquipmentSlot> DropReceived;

    /// <summary>Local intention: a dragged definition was dropped on the zero-based Quick Slot.</summary>
    public event Action<int> QuickSlotDropReceived;

    /// <summary>Local intention: open the menu of the zero-based Quick Slot, anchored to its cell.</summary>
    public event Action<int, RectTransform> QuickSlotContextRequested;

    public event Action<bool> ScreenVisibilityChanged;
    public event Action<bool> ContainerVisibilityChanged;

    public bool IsOpen => UiPanelVisibility.IsVisible(_screenRoot);
    public bool IsContainerPanelVisible => _isContainerPanelVisible;

    /// <summary>The screen content a host may reparent into its own window.</summary>
    public RectTransform ScreenRootRect => _screenRoot != null ? _screenRoot.transform as RectTransform : null;
    public RaidLootPanelView PlayerPanel => _playerPanel;
    public RaidLootPanelView ContainerPanel => _containerPanel;
    public GameObject CorpseEquipmentPanelRoot => _corpseEquipmentPanelRoot;
    public bool HasCorpseEquipmentSlots => EnsureCorpseEquipmentSlotViews();

    public void SetContainerCorpseMode(bool corpseMode)
    {
        bool active = corpseMode && _corpseEquipmentPanelRoot != null;
        _isCorpseContainerMode = active;
        if (_containerPanel == null)
        {
            return;
        }

        CaptureAuthoredContainerLayout();
        var containerRt = _containerPanel.transform as RectTransform;
        RectTransform gridRt = _containerPanel.SlotContainer;
        GridLayoutGroup grid = gridRt != null ? gridRt.GetComponent<GridLayoutGroup>() : null;

        if (_corpseEquipmentPanelRoot != null)
        {
            bool shouldShow = active && (_isContainerPanelVisible || UiPanelVisibility.IsVisible(_containerPanel.gameObject));
            if (_corpseEquipmentPanelRoot.activeSelf != shouldShow)
            {
                _corpseEquipmentPanelRoot.SetActive(shouldShow);
            }
        }

        if (active)
        {
            _containerPanel.SetExternalLayoutManaged(true);
            if (containerRt != null)
            {
                containerRt.anchorMin = new Vector2(0f, 1f);
                containerRt.anchorMax = new Vector2(0f, 1f);
                containerRt.pivot = new Vector2(0f, 1f);
                containerRt.anchoredPosition = new Vector2(12f, -430f);
                containerRt.sizeDelta = new Vector2(592f, 634f);
            }
            if (grid != null)
            {
                grid.cellSize = new Vector2(90f, 90f);
                grid.spacing = new Vector2(5f, 5f);
            }
            if (gridRt != null)
            {
                gridRt.sizeDelta = new Vector2(580f, 486f);
            }
        }
        else
        {
            if (_hasCapturedContainerLayout)
            {
                if (containerRt != null)
                {
                    containerRt.anchorMin = _authoredContainerAnchorMin;
                    containerRt.anchorMax = _authoredContainerAnchorMax;
                    containerRt.pivot = _authoredContainerPivot;
                    containerRt.anchoredPosition = _authoredContainerAnchoredPosition;
                    containerRt.sizeDelta = _authoredContainerSizeDelta;
                }
                if (grid != null)
                {
                    grid.cellSize = _authoredContainerGridCellSize;
                    grid.spacing = _authoredContainerGridSpacing;
                }
                if (gridRt != null)
                {
                    gridRt.sizeDelta = _authoredContainerGridSizeDelta;
                }
            }
            _containerPanel.SetExternalLayoutManaged(false);
        }
    }

    public void PresentCorpseEquipmentSlots(
        IReadOnlyList<RaidInventorySlotData> slotData,
        bool interactive,
        bool setAOffHandBlocked = false,
        bool setBOffHandBlocked = false)
    {
        if (slotData == null || !EnsureCorpseEquipmentSlotViews())
        {
            return;
        }

        PresentEquipmentSlotArray(
            _corpseEquipmentSlotViews,
            slotData,
            WeaponSetSlot.None,
            interactive,
            setAOffHandBlocked,
            setBOffHandBlocked,
            RaidLootSlotInteractionMode.Transfer);
    }

    public void RefreshCorpseEquipmentInteraction(bool interactive)
    {
        if (!EnsureCorpseEquipmentSlotViews())
        {
            return;
        }

        RaidLootSlotInteractionMode mode = interactive
            ? RaidLootSlotInteractionMode.Transfer
            : RaidLootSlotInteractionMode.ReadOnly;
        for (int index = 0; index < _corpseEquipmentSlotViews.Length; index++)
        {
            RaidInventorySlotView view = _corpseEquipmentSlotViews[index];
            if (view != null && view.IsOccupied)
            {
                view.SetInteraction(mode, false);
            }
        }
    }

    private void CaptureAuthoredContainerLayout()
    {
        if (_hasCapturedContainerLayout || _containerPanel == null)
        {
            return;
        }

        if (_containerPanel.transform is RectTransform containerRt)
        {
            _authoredContainerAnchorMin = containerRt.anchorMin;
            _authoredContainerAnchorMax = containerRt.anchorMax;
            _authoredContainerPivot = containerRt.pivot;
            _authoredContainerAnchoredPosition = containerRt.anchoredPosition;
            _authoredContainerSizeDelta = containerRt.sizeDelta;
        }

        RectTransform gridRt = _containerPanel.SlotContainer;
        GridLayoutGroup grid = gridRt != null ? gridRt.GetComponent<GridLayoutGroup>() : null;
        if (grid != null)
        {
            _authoredContainerGridCellSize = grid.cellSize;
            _authoredContainerGridSpacing = grid.spacing;
        }
        if (gridRt != null)
        {
            _authoredContainerGridSizeDelta = gridRt.sizeDelta;
        }
        _hasCapturedContainerLayout = true;
    }

    /// <summary>Gets the contextual transfer-feedback label for presentation verification.</summary>
    public TMP_Text TransferFeedbackText => _transferFeedbackText;

    /// <summary>Gets the container take-all control for presentation verification.</summary>
    public Button TakeAllButton => _takeAllButton;
    public Button SortButton => _sortButton;
    public RaidLootContextMenuView ContextMenu => _contextMenu;
    public EquipmentTooltipView TooltipView => _tooltipView;
    public DragPreviewView DragPreview => _dragPreview;

    private void Awake()
    {
        if (_sortButton != null) _sortButton.onClick.AddListener(OnSortClicked);
        if (_takeAllButton != null)
        {
            _takeAllButton.onClick.AddListener(OnTakeAllClicked);
        }
        BindPanelTooltipEvents(_playerPanel);
        BindPanelTooltipEvents(_containerPanel);
        
        if (_playerPanel != null) { _playerPanel.SetDragLocation(DragSlotLocation.Inventory); _playerPanel.DragStarted += p => DragStarted?.Invoke(p); _playerPanel.DragUpdated += () => DragUpdated?.Invoke(); _playerPanel.DragReleased += OnDragReleased; _playerPanel.DragEnded += b => DragEnded?.Invoke(b); _playerPanel.DropReceived += OnDropReceived; }
        if (_containerPanel != null) { _containerPanel.SetDragLocation(DragSlotLocation.Container); _containerPanel.DragStarted += p => DragStarted?.Invoke(p); _containerPanel.DragUpdated += () => DragUpdated?.Invoke(); _containerPanel.DragReleased += OnDragReleased; _containerPanel.DragEnded += b => DragEnded?.Invoke(b); _containerPanel.DropReceived += OnDropReceived; }
        
        EnsureEquipmentSlotViews();
        EnsureCorpseEquipmentSlotViews();
    }

    private void Update()
    {
        if (_transferFeedbackRemaining <= 0f)
        {
            return;
        }

        _transferFeedbackRemaining -= Time.deltaTime;
        if (_transferFeedbackRemaining <= 0f)
        {
            HideTransferFeedback();
        }
    }

    private void OnDisable()
    {
        HideTransferFeedback();
        _tooltipView?.Hide();
    }

    private void OnDestroy()
    {
        if (_sortButton != null) _sortButton.onClick.RemoveListener(OnSortClicked);
        if (_takeAllButton != null)
        {
            _takeAllButton.onClick.RemoveListener(OnTakeAllClicked);
        }
        UnbindPanelTooltipEvents(_playerPanel);
        UnbindPanelTooltipEvents(_containerPanel);

        if (_equipmentSlotViews != null)
        {
            for (int index = 0; index < _equipmentSlotViews.Length; index++)
            {
                UnbindEquipmentTooltipEvents(_equipmentSlotViews[index]);
            }
        }

        if (_corpseEquipmentSlotViews != null)
        {
            for (int index = 0; index < _corpseEquipmentSlotViews.Length; index++)
            {
                UnbindEquipmentTooltipEvents(_corpseEquipmentSlotViews[index]);
            }
        }

        if (_quickSlotViews != null)
        {
            for (int index = 0; index < _quickSlotViews.Length; index++)
            {
                UnbindEquipmentTooltipEvents(_quickSlotViews[index]);
            }
        }
    }

    public void SetScreenVisible(bool visible)
    {
        if (!visible)
        {
            _tooltipView?.Hide();
        }
        UiPanelVisibility.SetVisible(_screenRoot, visible);
        ScreenVisibilityChanged?.Invoke(visible);
    }

    public void SetContainerPanelVisible(bool visible)
    {
        _isContainerPanelVisible = visible;
        if (!visible)
        {
            _tooltipView?.Hide();
        }
        _containerPanel?.SetVisible(visible);
        if (_corpseEquipmentPanelRoot != null)
        {
            bool showCorpseEq = visible && _isCorpseContainerMode;
            if (_corpseEquipmentPanelRoot.activeSelf != showCorpseEq)
            {
                _corpseEquipmentPanelRoot.SetActive(showCorpseEq);
            }
        }
        if (!visible)
        {
            SetTakeAllInteractable(false);
        }
        ContainerVisibilityChanged?.Invoke(visible);
    }

    public void SetEquipmentPanelVisible(bool visible)
    {
        if (!visible)
        {
            _tooltipView?.Hide();
        }
        if (_equipmentPanelRoot != null && _equipmentPanelRoot.activeSelf != visible)
        {
            _equipmentPanelRoot.SetActive(visible);
        }
    }

    /// <summary>Updates whether the local take-all intention can be started.</summary>
    public void SetTakeAllInteractable(bool interactable)
    {
        if (_takeAllButton != null)
        {
            _takeAllButton.interactable = interactable;
        }
    }

    public void ClearContent()
    {
        _playerPanel?.ClearContent();
        _containerPanel?.ClearContent();
        _contextMenu?.Hide();
        _tooltipView?.Hide();
        if (EnsureEquipmentSlotViews())
        {
            for (int index = 0; index < _equipmentSlotViews.Length; index++)
            {
                _equipmentSlotViews[index]?.Clear();
            }
        }
        if (EnsureCorpseEquipmentSlotViews())
        {
            for (int index = 0; index < _corpseEquipmentSlotViews.Length; index++)
            {
                _corpseEquipmentSlotViews[index]?.Clear();
            }
        }
        if (EnsureQuickSlotViews())
        {
            for (int index = 0; index < _quickSlotViews.Length; index++)
            {
                _quickSlotViews[index].Clear();
            }
        }
        HideTransferFeedback();
    }

    /// <summary>Projects one Quick Slot binding into its authored slot view.</summary>
    public void PresentQuickSlot(
        int slotIndex,
        bool assigned,
        LootId lootId,
        Sprite icon,
        string displayName,
        int amount,
        bool canClear,
        EquipmentTooltipPresentation itemTooltip = default)
    {
        if (!QuickSlotBindings.IsValidSlotIndex(slotIndex) || !EnsureQuickSlotViews())
        {
            return;
        }

        _quickSlotViews[slotIndex].PresentQuickSlot(
            slotIndex, assigned, lootId, icon, displayName, amount, canClear, itemTooltip);
    }

    /// <summary>
    /// Projects the nine Equipment slots. Both hands carry their Set's active state;
    /// the armor slots and necklace show occupancy and offer the unequip intention.
    /// </summary>
    public void PresentEquipmentSlots(
        IReadOnlyList<RaidInventorySlotData> slotData,
        WeaponSetSlot activeSlot,
        bool canUnequip,
        bool setAOffHandBlocked = false,
        bool setBOffHandBlocked = false)
    {
        if (slotData == null || !EnsureEquipmentSlotViews())
        {
            return;
        }

        _equippedSlotData = slotData;
        _comparisonSet = activeSlot;
        PresentEquipmentSlotArray(
            _equipmentSlotViews,
            slotData,
            activeSlot,
            canUnequip,
            setAOffHandBlocked,
            setBOffHandBlocked,
            RaidLootSlotInteractionMode.TransferWithContextMenu);
    }

    private void PresentEquipmentSlotArray(
        RaidInventorySlotView[] views,
        IReadOnlyList<RaidInventorySlotData> slotData,
        WeaponSetSlot activeSlot,
        bool canUnequip,
        bool setAOffHandBlocked,
        bool setBOffHandBlocked,
        RaidLootSlotInteractionMode occupiedMode)
    {
        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        int count = Mathf.Min(slots.Length, slotData.Count);
        for (int index = 0; index < count; index++)
        {
            RaidInventorySlotView view = views[index];
            if (view == null)
            {
                continue;
            }

            EquipmentSlot slot = slots[index];
            RaidInventorySlotData data = slotData[index];
            bool blocked = slot == EquipmentSlot.WeaponSetAOffHand && setAOffHandBlocked ||
                           slot == EquipmentSlot.WeaponSetBOffHand && setBOffHandBlocked;
            if (blocked)
            {
                EquipmentSlot mainHand = EquipmentSlotRules.GetMainHandSlot(EquipmentSlotRules.GetWeaponSet(slot));
                int mainIndex = System.Array.IndexOf(slots, mainHand);
                data = mainIndex >= 0 && mainIndex < slotData.Count ? slotData[mainIndex] : RaidInventorySlotData.Empty;
            }
            view.PresentEquipmentSlot(
                slot,
                in data,
                EquipmentSlotRules.GetWeaponSet(slot) == activeSlot && activeSlot != WeaponSetSlot.None,
                canUnequip,
                blocked,
                activeSlot != WeaponSetSlot.None && EquipmentSlotRules.GetWeaponSet(slot) != WeaponSetSlot.None &&
                    EquipmentSlotRules.GetWeaponSet(slot) != activeSlot,
                occupiedMode);
        }
    }

    private bool EnsureCorpseEquipmentSlotViews()
    {
        if (_corpseEquipmentSlotViews != null)
        {
            return true;
        }

        if (_corpseEquipmentPanelRoot == null)
        {
            return false;
        }

        var views = new RaidInventorySlotView[]
        {
            _corpseWeaponSetAMainHandView, _corpseWeaponSetBMainHandView, _corpseHelmetView,
            _corpseArmorView, _corpseGlovesView, _corpseBootsView,
            _corpseWeaponSetAOffHandView, _corpseWeaponSetBOffHandView,
            _corpseNecklaceView
        };

        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        if (views.Length != slots.Length)
        {
            return false;
        }

        for (int index = 0; index < views.Length; index++)
        {
            if (views[index] == null)
            {
                return false;
            }
        }

        for (int index = 0; index < views.Length; index++)
        {
            views[index].SetDragLocation(DragSlotLocation.Container);
            views[index].InventorySelectionRequested += (data, mode) => CorpseEquipmentUnitSelected?.Invoke(data, mode);
            views[index].InventoryContextRequested += (data, anchor) => CorpseEquipmentContextRequested?.Invoke(data, anchor);
            views[index].GestureRequested += (gesture, data, anchor) =>
                CorpseEquipmentGestureRequested?.Invoke(gesture, data, anchor);
            views[index].DragStarted += p => DragStarted?.Invoke(p);
            views[index].DragUpdated += () => DragUpdated?.Invoke();
            views[index].DragReleased += OnDragReleased;
            views[index].DragEnded += b => DragEnded?.Invoke(b);
            views[index].TooltipRequested += OnComparableTooltipRequested;
            views[index].TooltipDismissRequested += OnTooltipDismissRequested;
        }

        _corpseEquipmentSlotViews = views;
        return true;
    }

    private void ShowNotApplicable(ItemGesture gesture) =>
        ShowTransferFeedback(ItemGestures.NotApplicableMessage(gesture));

    /// <summary>Whether the cursor is over an occupied cell that is not a personal Inventory cell.</summary>
    public bool IsForeignItemHovered =>
        _isContainerPanelVisible && _containerPanel != null && _containerPanel.TryGetHoveredItem(out _) ||
        HasHoveredItem(_equipmentSlotViews) || HasHoveredItem(_quickSlotViews) ||
        _isContainerPanelVisible && _isCorpseContainerMode && HasHoveredItem(_corpseEquipmentSlotViews);

    private static bool HasHoveredItem(RaidInventorySlotView[] views)
    {
        if (views == null) return false;
        for (int index = 0; index < views.Length; index++)
            if (views[index] != null && views[index].IsHovered && views[index].IsOccupied) return true;
        return false;
    }

    private void OnDropReceived(DragSlotLocation location, EquipmentSlot targetSlot)
    {
        _dropReceived = true;
        DropReceived?.Invoke(location, targetSlot);
    }

    private void OnDragReleased(Vector2 screenPoint)
    {
        // A cell that received the drop already answered it. Unity sends the drop before the end of the drag.
        bool received = _dropReceived;
        _dropReceived = false;
        if (received) return;
        if (!IsOverVisiblePanel(screenPoint)) DroppedOutside?.Invoke();
    }

    private bool IsOverVisiblePanel(Vector2 screenPoint)
    {
        _panelBounds.Clear();
        AddPanelBounds(_playerPanel);
        if (_equipmentPanelRoot != null) AddPanelBounds(_equipmentPanelRoot.transform);
        if (_quickSlotViews != null)
            for (int index = 0; index < _quickSlotViews.Length; index++) AddPanelBounds(_quickSlotViews[index]);
        if (_isContainerPanelVisible)
        {
            AddPanelBounds(_containerPanel);
            if (_corpseEquipmentPanelRoot != null) AddPanelBounds(_corpseEquipmentPanelRoot.transform);
        }

        return UiPanelBounds.ContainsAny(_panelBounds, screenPoint, UiPanelBounds.ResolveCamera(this), PanelMargin);
    }

    private void AddPanelBounds(Component panel)
    {
        if (panel != null && panel.transform is RectTransform rect) _panelBounds.Add(rect);
    }

    public bool IsEquipmentDropReserved(EquipmentSlot slot)
    {
        int index = System.Array.IndexOf(EquipmentSlotRules.AllSlots, slot);
        return _equipmentSlotViews != null && index >= 0 && index < _equipmentSlotViews.Length &&
            _equipmentSlotViews[index] != null && _equipmentSlotViews[index].IsEquipmentDropReserved;
    }

    /// <summary>
    /// Binds the serialized Equipment views once. Nothing is instantiated: the panel and its nine
    /// slots are authored in the prefab so the layout stays fully editable in the Inspector.
    /// </summary>
    private bool EnsureEquipmentSlotViews()
    {
        if (_equipmentSlotViews != null)
        {
            return true;
        }

        // One entry per slot of EquipmentSlotRules.AllSlots, in that order: the Necklace is the ninth slot.
        var views = new RaidInventorySlotView[]
        {
            _weaponSetAMainHandView, _weaponSetBMainHandView, _helmetView,
            _armorView, _glovesView, _bootsView,
            _weaponSetAOffHandView, _weaponSetBOffHandView,
            _necklaceView
        };

        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        if (views.Length != slots.Length)
        {
            Debug.LogError($"{nameof(RaidInventoryView)} exposes {views.Length} equipment views for {slots.Length} slots.", this);
            return false;
        }

        for (int index = 0; index < views.Length; index++)
        {
            if (views[index] == null)
            {
                ReportMissingEquipmentViews(slots[index]);
                continue;
            }

            EquipmentSlot slot = slots[index];
            views[index].SetDragLocation(DragSlotLocation.Equipment, slot);
            
            views[index].SelectionRequested += (_, __) => ShowNotApplicable(ItemGesture.MoveToOtherPanel);
            views[index].GestureRequested += (gesture, _, __) =>
            {
                if (gesture == ItemGesture.EquipOrUse) EquipmentUnequipRequested?.Invoke(slot);
                else ShowNotApplicable(gesture);
            };
            views[index].ContextRequested += (_, anchor) =>
            {
                _tooltipView?.Hide();
                EquipmentContextRequested?.Invoke(slot, anchor);
            };
            
            views[index].DragStarted += p => DragStarted?.Invoke(p);
            views[index].DragUpdated += () => DragUpdated?.Invoke();
            views[index].DragReleased += OnDragReleased;
            views[index].DragEnded += b => DragEnded?.Invoke(b);
            views[index].DropReceived += OnDropReceived;

            BindEquipmentTooltipEvents(views[index]);
        }

        _equipmentSlotViews = views;
        return true;
    }

    /// <summary>Binds the four serialized Quick Slot views once. Nothing is instantiated.</summary>
    private bool EnsureQuickSlotViews()
    {
        if (_quickSlotViews != null)
        {
            return true;
        }

        var views = new[] { _quickSlot1View, _quickSlot2View, _quickSlot3View, _quickSlot4View };
        for (int index = 0; index < views.Length; index++)
        {
            if (views[index] != null)
            {
                continue;
            }

            if (!_hasReportedMissingQuickSlotViews)
            {
                _hasReportedMissingQuickSlotViews = true;
                Debug.LogError($"{nameof(RaidInventoryView)} is missing Quick Slot {index + 1} view.", this);
            }

            return false;
        }

        for (int index = 0; index < views.Length; index++)
        {
            int slotIndex = index;
            views[index].SetDragLocation(DragSlotLocation.QuickSlot);
            views[index].ContextRequested += (_, anchor) => QuickSlotContextRequested?.Invoke(slotIndex, anchor);
            views[index].SelectionRequested += (_, __) => ShowNotApplicable(ItemGesture.MoveToOtherPanel);
            views[index].GestureRequested += (gesture, _, __) => ShowNotApplicable(gesture);
            views[index].DropReceived += (_, __) =>
            {
                _dropReceived = true;
                QuickSlotDropReceived?.Invoke(slotIndex);
            };
            BindEquipmentTooltipEvents(views[index]);
        }

        _quickSlotViews = views;
        return true;
    }

    private void BindPanelTooltipEvents(RaidLootPanelView panel)
    {
        if (panel == null)
        {
            return;
        }

        panel.TooltipRequested += OnComparableTooltipRequested;
        panel.TooltipDismissRequested += OnTooltipDismissRequested;
    }

    private void UnbindPanelTooltipEvents(RaidLootPanelView panel)
    {
        if (panel == null)
        {
            return;
        }

        panel.TooltipRequested -= OnComparableTooltipRequested;
        panel.TooltipDismissRequested -= OnTooltipDismissRequested;
    }

    private void BindEquipmentTooltipEvents(RaidInventorySlotView view)
    {
        if (view == null)
        {
            return;
        }

        view.TooltipRequested += OnTooltipRequested;
        view.TooltipDismissRequested += OnTooltipDismissRequested;
    }

    private void UnbindEquipmentTooltipEvents(RaidInventorySlotView view)
    {
        if (view == null)
        {
            return;
        }

        view.TooltipRequested -= OnTooltipRequested;
        view.TooltipRequested -= OnComparableTooltipRequested;
        view.TooltipDismissRequested -= OnTooltipDismissRequested;
    }

    private void OnTooltipRequested(
        EquipmentTooltipPresentation presentation,
        RectTransform anchor) =>
        _tooltipView?.Show(in presentation, anchor);

    /// <summary>A piece that is not equipped shows what would change against the equipped one.</summary>
    private void OnComparableTooltipRequested(EquipmentTooltipPresentation presentation, RectTransform anchor)
    {
        EquipmentTooltipPresentation compared = presentation.WithComparison(
            EquipmentComparisonText.Build(presentation.Stats, EquippedStats, _comparisonSet));
        _tooltipView?.Show(in compared, anchor);
    }

    private EquipmentStatSheet EquippedStats(EquipmentSlot slot)
    {
        int index = Array.IndexOf(EquipmentSlotRules.AllSlots, slot);
        return _equippedSlotData != null && index >= 0 && index < _equippedSlotData.Count
            ? _equippedSlotData[index].Tooltip.Stats
            : null;
    }

    private void OnTooltipDismissRequested(RectTransform anchor)
    {
        if (_tooltipView != null && _tooltipView.CurrentAnchor == anchor)
        {
            _tooltipView.Hide();
        }
    }

    private void ReportMissingEquipmentViews(EquipmentSlot slot)
    {
        if (_hasReportedMissingEquipmentViews)
        {
            return;
        }

        _hasReportedMissingEquipmentViews = true;
        Debug.LogError(
            $"{nameof(RaidInventoryView)} has no serialized view for {slot}. Assign every Equipment slot view on the prefab.",
            this);
    }

    /// <summary>Shows a temporary, local-only reason for a rejected transfer request.</summary>
    public void ShowTransferFeedback(string message)
    {
        SetTransferFeedback(message, true);
        if (!string.IsNullOrWhiteSpace(message))
        {
            UiFeedbackPulse.Play(_transferFeedbackRoot, UiPulseKind.Rejection);
        }
    }

    /// <summary>Shows local transfer feedback until it is explicitly replaced or cleared.</summary>
    public void ShowPersistentTransferFeedback(string message)
    {
        SetTransferFeedback(message, false);
    }

    private void SetTransferFeedback(string message, bool autoHide)
    {
        if (_downedReadOnly)
        {
            message = DownedReadOnlyReason;
            autoHide = false;
        }
        if (_transferFeedbackText != null)
        {
            _transferFeedbackText.text = message ?? string.Empty;
        }

        if (_transferFeedbackRoot != null)
        {
            _transferFeedbackRoot.SetActive(!string.IsNullOrWhiteSpace(message));
        }

        _transferFeedbackRemaining = string.IsNullOrWhiteSpace(message) || !autoHide
            ? 0f
            : _transferFeedbackDuration;
    }

    /// <summary>Clears contextual transfer feedback without changing inventory state.</summary>
    public void HideTransferFeedback()
    {
        if (_downedReadOnly)
        {
            SetTransferFeedback(DownedReadOnlyReason, false);
            return;
        }
        _transferFeedbackRemaining = 0f;
        if (_transferFeedbackRoot != null)
        {
            _transferFeedbackRoot.SetActive(false);
        }
    }

    private void OnTakeAllClicked()
    {
        if (_takeAllButton != null && _takeAllButton.interactable)
        {
            TakeAllRequested?.Invoke();
        }
    }
}
