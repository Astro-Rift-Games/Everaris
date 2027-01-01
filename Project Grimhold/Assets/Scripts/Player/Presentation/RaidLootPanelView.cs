using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Renders one reusable read-only or selectable loot collection with a stable slot pool.
/// </summary>
[DisallowMultipleComponent]
public sealed class RaidLootPanelView : MonoBehaviour
{
    [SerializeField]
    private GameObject _panelRoot;

    [SerializeField]
    private RectTransform _slotContainer;

    [Tooltip("Every slot this panel can ever show, authored in the prefab. Nothing is created at runtime.")]
    [SerializeField]
    private RaidInventorySlotView[] _authoredSlots = Array.Empty<RaidInventorySlotView>();

    [SerializeField]
    private TMP_Text _totalValueText;

    [Tooltip("Optional 'occupied / capacity' label of the header. Only the personal inventory authors it.")]
    [SerializeField]
    private TMP_Text _slotCountText;

    [SerializeField]
    private GameObject _unavailableRoot;

    [SerializeField]
    private GameObject _emptyRoot;

    [SerializeField]
    private Sprite _placeholderIcon;

    [SerializeField]
    private GameObject _capacityFeedbackRoot;

    [SerializeField]
    private TMP_Text _capacityFeedbackText;

    [SerializeField, Min(0.01f)]
    private float _capacityPulseDuration = 0.35f;

    [SerializeField, Min(1f)]
    private float _capacityPulseScale = 1.03f;

    [Tooltip("When enabled, EnsureSlotCount resizes the panel vertically to match the active GridLayoutGroup row count.")]
    [SerializeField]
    private bool _fitHeightToSlotRows;

    /// <summary>The authored slots currently shown, always a prefix of <c>_authoredSlots</c>.</summary>
    private readonly List<RaidInventorySlotView> _slots = new();
    private float _capacityPulseRemaining;
    private Vector3 _basePanelScale = Vector3.one;
    private bool _hasBoundAuthoredSlots;
    private bool _hasReportedSlotShortage;
    private bool _externalLayoutManaged;
    private bool _hasCachedVerticalChrome;
    private float _cachedTopToGrid;
    private float _cachedBottomBelowGrid;

    public event Action<LootId, LootTransferQuantityMode> SelectionRequested;
    public event Action<LootId, RectTransform> ContextRequested;
    public event Action<RaidInventorySlotData, LootTransferQuantityMode> InventorySelectionRequested;
    public event Action<RaidInventorySlotData, RectTransform> InventoryContextRequested;
    public event Action<ItemGesture, RaidInventorySlotData, RectTransform> GestureRequested;
    public event Action<EquipmentTooltipPresentation, RectTransform> TooltipRequested;
    public event Action<RectTransform> TooltipDismissRequested;

    public event Action<DragPayload> DragStarted;
    public event Action DragUpdated;
    public event Action<Vector2> DragReleased;
    public event Action<bool> DragEnded;
    public event Action<DragSlotLocation, EquipmentSlot> DropReceived;

    public Sprite PlaceholderIcon => _placeholderIcon;
    public RectTransform SlotContainer => _slotContainer;
    public int SlotCount => _slots.Count;

    /// <summary>The complete slot pool authored in the prefab, shown or hidden but never created.</summary>
    public int AuthoredSlotCount => _authoredSlots?.Length ?? 0;
    public RaidInventorySlotView GetAuthoredSlot(int index) =>
        index >= 0 && index < AuthoredSlotCount ? _authoredSlots[index] : null;

    /// <summary>The occupied cell under the cursor, if any.</summary>
    public bool TryGetHoveredItem(out LootId lootId)
    {
        for (int i = 0; i < _slots.Count; i++)
        {
            if (!_slots[i].IsHovered || !_slots[i].IsOccupied) continue;
            lootId = _slots[i].LootId;
            return true;
        }

        lootId = default;
        return false;
    }

    /// <summary>Marks one presented cell as non-depositable into containers; out-of-range indices are ignored.</summary>
    public void SetTransferRestricted(int index, bool restricted)
    {
        if (index >= 0 && index < _slots.Count) _slots[index].SetTransferRestricted(restricted);
    }

    /// <summary>An ID-only confirmation cannot identify a physical destination cell.</summary>
    public bool ShowTransferSuccess(LootId lootId)
    {
        for (int i = 0; i < _slots.Count; i++)
            if (_slots[i].SourceInventorySlotIndex != -1) return false;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (_slots[i].IsOccupied && _slots[i].LootId == lootId)
            {
                _slots[i].ShowTransferSuccess();
                return true;
            }
        }
        return false;
    }

    public void ClearTransferFeedback()
    {
        for (int i = 0; i < _slots.Count; i++) _slots[i].ClearTransferFeedback();
    }

    /// <summary>Gets the panel-local capacity feedback label.</summary>
    public TMP_Text CapacityFeedbackText => _capacityFeedbackText;

    private void Awake()
    {
        if (_panelRoot != null)
        {
            _basePanelScale = _panelRoot.transform.localScale;
        }
        HideCapacityRejection();
    }

    private void Update()
    {
        if (_capacityPulseRemaining <= 0f || _panelRoot == null)
        {
            return;
        }

        _capacityPulseRemaining = Mathf.Max(0f, _capacityPulseRemaining - Time.deltaTime);
        float progress = 1f - _capacityPulseRemaining / _capacityPulseDuration;
        float pulse = Mathf.Sin(progress * Mathf.PI);
        _panelRoot.transform.localScale = _basePanelScale *
            Mathf.Lerp(1f, _capacityPulseScale, pulse);

        if (_capacityPulseRemaining <= 0f)
        {
            HideCapacityRejection();
        }
    }

    /// <summary>Gets the panel-local total value label for presentation verification.</summary>
    public TMP_Text TotalValueText => _totalValueText;

    /// <summary>Gets the header 'occupied / capacity' label; null on panels that author none.</summary>
    public TMP_Text SlotCountText => _slotCountText;

    /// <summary>Shows how many cells hold an item out of the inventory slot capacity. No-op without the label.</summary>
    public void PresentSlotCount(int occupied, int capacity)
    {
        if (_slotCountText == null) return;
        string text = $"{occupied} / {capacity}";
        if (_slotCountText.text != text) _slotCountText.text = text;
    }

    /// <summary>Empties the 'occupied / capacity' label while the panel has no valid content.</summary>
    public void ClearSlotCount()
    {
        if (_slotCountText != null && _slotCountText.text.Length > 0)
        {
            _slotCountText.text = string.Empty;
        }
    }

    /// <summary>Suppresses or restores automatic row-height fitting when an outer layout mode (e.g. player corpse) owns this panel.</summary>
    public void SetExternalLayoutManaged(bool managed)
    {
        _externalLayoutManaged = managed;
    }

    public void SetVisible(bool visible)
    {
        UiPanelVisibility.SetVisible(_panelRoot, visible);
    }

    public void SetDragLocation(DragSlotLocation location)
    {
        if (_authoredSlots == null) return;
        for (int i = 0; i < _authoredSlots.Length; i++)
        {
            if (_authoredSlots[i] != null)
            {
                _authoredSlots[i].SetDragLocation(location);
            }
        }
    }

    /// <summary>
    /// Shows the first <paramref name="slotCount"/> authored slots and hides the rest. If a request
    /// exceeds the authored pool, additional slots are dynamically instantiated to preserve presentation.
    /// </summary>
    public bool EnsureSlotCount(int slotCount)
    {
        if (slotCount <= 0 || !BindAuthoredSlots())
        {
            return false;
        }

        if (slotCount > _authoredSlots.Length)
        {
            if (_slotContainer != null && _authoredSlots.Length > 0 && _authoredSlots[0] != null)
            {
                int currentCount = _authoredSlots.Length;
                int needed = slotCount - currentCount;
                var expanded = new List<RaidInventorySlotView>(_authoredSlots);
                RaidInventorySlotView template = _authoredSlots[0];
                for (int i = 0; i < needed; i++)
                {
                    RaidInventorySlotView newSlot = Instantiate(template, _slotContainer);
                    newSlot.name = $"Slot{currentCount + i:D2}";
                    SubscribeSlot(newSlot);
                    newSlot.Clear();
                    expanded.Add(newSlot);
                }
                _authoredSlots = expanded.ToArray();
            }
            else
            {
                if (!_hasReportedSlotShortage)
                {
                    _hasReportedSlotShortage = true;
                    Debug.LogError(
                        $"{name} needs {slotCount} slots but only {_authoredSlots.Length} are authored in the prefab.",
                        this);
                }

                return false;
            }
        }

        _slots.Clear();
        for (int index = 0; index < _authoredSlots.Length; index++)
        {
            RaidInventorySlotView slot = _authoredSlots[index];
            bool used = index < slotCount;
            if (slot.gameObject.activeSelf != used)
            {
                slot.gameObject.SetActive(used);
            }

            if (used)
            {
                _slots.Add(slot);
            }
        }

        if (_fitHeightToSlotRows && !_externalLayoutManaged)
        {
            FitHeightToSlotRows(slotCount);
        }

        return true;
    }

    private void FitHeightToSlotRows(int slotCount)
    {
        var panelRt = _panelRoot != null ? _panelRoot.transform as RectTransform : transform as RectTransform;
        if (panelRt == null || _slotContainer == null ||
            !Mathf.Approximately(panelRt.anchorMin.y, panelRt.anchorMax.y) ||
            !Mathf.Approximately(_slotContainer.anchorMin.y, _slotContainer.anchorMax.y))
        {
            return;
        }

        GridLayoutGroup grid = _slotContainer.GetComponent<GridLayoutGroup>();
        if (grid == null)
        {
            return;
        }

        if (!_hasCachedVerticalChrome)
        {
            _cachedTopToGrid = Mathf.Max(0f, -_slotContainer.anchoredPosition.y);
            _cachedBottomBelowGrid = Mathf.Max(0f, panelRt.sizeDelta.y - _cachedTopToGrid - _slotContainer.sizeDelta.y);
            _hasCachedVerticalChrome = true;
        }

        int columns = grid.constraint == GridLayoutGroup.Constraint.FixedColumnCount && grid.constraintCount > 0
            ? grid.constraintCount
            : 6;
        int rows = Mathf.Max(1, Mathf.CeilToInt(slotCount / (float)columns));
        float gridHeight = grid.padding.top + grid.padding.bottom +
            rows * grid.cellSize.y + Mathf.Max(0, rows - 1) * grid.spacing.y;

        _slotContainer.sizeDelta = new Vector2(_slotContainer.sizeDelta.x, gridHeight);
        panelRt.sizeDelta = new Vector2(panelRt.sizeDelta.x, _cachedTopToGrid + gridHeight + _cachedBottomBelowGrid);
    }

    /// <summary>Subscribes the authored slots exactly once.</summary>
    private bool BindAuthoredSlots()
    {
        if (_hasBoundAuthoredSlots)
        {
            return true;
        }

        if (_authoredSlots == null || _authoredSlots.Length == 0)
        {
            Debug.LogError($"{name} has no authored slots assigned.", this);
            return false;
        }

        for (int index = 0; index < _authoredSlots.Length; index++)
        {
            if (_authoredSlots[index] == null)
            {
                Debug.LogError($"{name} has an unassigned authored slot at index {index}.", this);
                return false;
            }
        }

        for (int index = 0; index < _authoredSlots.Length; index++)
        {
            SubscribeSlot(_authoredSlots[index]);
            _authoredSlots[index].Clear();
        }

        _hasBoundAuthoredSlots = true;
        return true;
    }

    private void SubscribeSlot(RaidInventorySlotView slot)
    {
        slot.SelectionRequested += OnSlotSelectionRequested;
        slot.ContextRequested += OnSlotContextRequested;
        slot.InventorySelectionRequested += OnInventorySelectionRequested;
        slot.InventoryContextRequested += OnInventoryContextRequested;
        slot.GestureRequested += OnSlotGestureRequested;
        slot.TooltipRequested += OnSlotTooltipRequested;
        slot.TooltipDismissRequested += OnSlotTooltipDismissRequested;
        
        slot.DragStarted += OnSlotDragStarted;
        slot.DragUpdated += OnSlotDragUpdated;
        slot.DragReleased += OnSlotDragReleased;
        slot.DragEnded += OnSlotDragEnded;
        slot.DropReceived += OnSlotDropReceived;
    }

    public bool Present(
        IReadOnlyList<RaidInventorySlotData> slots,
        long? totalValue,
        bool showEmpty,
        bool interactive,
        LootId selectedLootId)
    {
        return Present(
            slots,
            totalValue,
            showEmpty,
            interactive
                ? RaidLootSlotInteractionMode.Transfer
                : RaidLootSlotInteractionMode.ReadOnly,
            selectedLootId);
    }

    public bool Present(
        IReadOnlyList<RaidInventorySlotData> slots,
        long? totalValue,
        bool showEmpty,
        RaidLootSlotInteractionMode interactionMode,
        LootId selectedLootId,
        int selectedInventorySlotIndex = -1)
    {
        if (slots == null || slots.Count != _slots.Count)
        {
            return false;
        }

        for (int i = 0; i < slots.Count; i++)
        {
            RaidInventorySlotData data = slots[i];
            _slots[i].Present(in data);
            _slots[i].SetInteraction(
                data.IsOccupied ? interactionMode : RaidLootSlotInteractionMode.ReadOnly,
                data.IsOccupied && data.LootId == selectedLootId &&
                (!data.HasInventorySlotAddress || data.SourceInventorySlotIndex == selectedInventorySlotIndex));
        }

        PresentTotalValue(totalValue);

        SetState(_unavailableRoot, false);
        SetState(_emptyRoot, showEmpty);
        return true;
    }

    public void RefreshInteraction(bool interactive, LootId selectedLootId)
    {
        RefreshInteraction(
            interactive
                ? RaidLootSlotInteractionMode.Transfer
                : RaidLootSlotInteractionMode.ReadOnly,
            selectedLootId);
    }

    public void RefreshInteraction(
        RaidLootSlotInteractionMode interactionMode,
        LootId selectedLootId,
        int selectedInventorySlotIndex = -1)
    {
        for (int i = 0; i < _slots.Count; i++)
        {
            RaidInventorySlotView slot = _slots[i];
            slot.SetInteraction(
                slot.IsOccupied ? interactionMode : RaidLootSlotInteractionMode.ReadOnly,
                slot.IsOccupied && slot.LootId == selectedLootId &&
                (slot.SourceInventorySlotIndex == -1 || slot.SourceInventorySlotIndex == selectedInventorySlotIndex));
        }
    }

    /// <summary>Presents the complete total value or an unavailable placeholder.</summary>
    public void PresentTotalValue(long? totalValue)
    {
        if (_totalValueText == null)
        {
            return;
        }

        string text = totalValue.HasValue ? $"Valor: {totalValue.Value}" : "Valor: —";
        if (_totalValueText.text != text)
        {
            _totalValueText.text = text;
        }
    }

    public void ShowUnavailable()
    {
        ClearContent();
        SetState(_unavailableRoot, true);
    }

    public void ClearContent()
    {
        for (int i = 0; i < _slots.Count; i++)
        {
            _slots[i].Clear();
        }

        PresentTotalValue(null);
        ClearSlotCount();

        SetState(_unavailableRoot, false);
        SetState(_emptyRoot, false);
        HideCapacityRejection();
    }

    /// <summary>Shows a compact local-only capacity rejection on this destination panel.</summary>
    public void ShowCapacityRejection()
    {
        if (_capacityFeedbackText != null)
        {
            _capacityFeedbackText.text = "Lleno";
        }

        SetState(_capacityFeedbackRoot, true);
        _capacityPulseRemaining = _capacityPulseDuration;
    }

    /// <summary>Clears the contextual capacity feedback and restores the panel pose.</summary>
    public void HideCapacityRejection()
    {
        _capacityPulseRemaining = 0f;
        if (_panelRoot != null)
        {
            _panelRoot.transform.localScale = _basePanelScale;
        }
        SetState(_capacityFeedbackRoot, false);
    }

    private void OnDestroy()
    {
        HideCapacityRejection();
        if (_authoredSlots == null)
        {
            return;
        }

        for (int i = 0; i < _authoredSlots.Length; i++)
        {
            if (_authoredSlots[i] != null)
            {
                _authoredSlots[i].SelectionRequested -= OnSlotSelectionRequested;
                _authoredSlots[i].ContextRequested -= OnSlotContextRequested;
                _authoredSlots[i].InventorySelectionRequested -= OnInventorySelectionRequested;
                _authoredSlots[i].InventoryContextRequested -= OnInventoryContextRequested;
                _authoredSlots[i].GestureRequested -= OnSlotGestureRequested;
                _authoredSlots[i].TooltipRequested -= OnSlotTooltipRequested;
                _authoredSlots[i].TooltipDismissRequested -= OnSlotTooltipDismissRequested;
                
                _authoredSlots[i].DragStarted -= OnSlotDragStarted;
                _authoredSlots[i].DragUpdated -= OnSlotDragUpdated;
                _authoredSlots[i].DragReleased -= OnSlotDragReleased;
                _authoredSlots[i].DragEnded -= OnSlotDragEnded;
                _authoredSlots[i].DropReceived -= OnSlotDropReceived;
            }
        }
    }

    private void OnSlotSelectionRequested(LootId lootId, LootTransferQuantityMode quantityMode)
    {
        SelectionRequested?.Invoke(lootId, quantityMode);
    }

    private void OnSlotContextRequested(LootId lootId, RectTransform anchor)
    {
        ContextRequested?.Invoke(lootId, anchor);
    }

    private void OnInventorySelectionRequested(RaidInventorySlotData data, LootTransferQuantityMode mode) =>
        InventorySelectionRequested?.Invoke(data, mode);

    private void OnInventoryContextRequested(RaidInventorySlotData data, RectTransform anchor) =>
        InventoryContextRequested?.Invoke(data, anchor);

    private void OnSlotGestureRequested(ItemGesture gesture, RaidInventorySlotData data, RectTransform anchor) =>
        GestureRequested?.Invoke(gesture, data, anchor);

    private void OnSlotTooltipRequested(EquipmentTooltipPresentation presentation, RectTransform anchor) =>
        TooltipRequested?.Invoke(presentation, anchor);

    private void OnSlotTooltipDismissRequested(RectTransform anchor) =>
        TooltipDismissRequested?.Invoke(anchor);

    private void OnSlotDragStarted(DragPayload payload) => DragStarted?.Invoke(payload);
    
    private void OnSlotDragUpdated() => DragUpdated?.Invoke();
    
    private void OnSlotDragReleased(Vector2 screenPoint) => DragReleased?.Invoke(screenPoint);

    private void OnSlotDragEnded(bool isValidDropTarget) => DragEnded?.Invoke(isValidDropTarget);
    
    private void OnSlotDropReceived(DragSlotLocation location, EquipmentSlot equipmentSlot) => DropReceived?.Invoke(location, equipmentSlot);

    private static void SetState(GameObject root, bool active)
    {
        if (root != null && root.activeSelf != active)
        {
            root.SetActive(active);
        }
    }
}
