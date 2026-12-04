using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Renders one reusable occupied or empty raid-inventory slot.
/// </summary>
[DisallowMultipleComponent]
public sealed class RaidInventorySlotView : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler,
    IBeginDragHandler, IDragHandler, IEndDragHandler, IDropHandler
{
    [SerializeField]
    private Image _icon;

    [SerializeField] private EquipmentSlotIconPresentation _emptyCategory = new();

    [SerializeField]
    private TMP_Text _nameText;

    [SerializeField]
    private TMP_Text _amountText;

    [SerializeField]
    private Button _button;

    [SerializeField]
    private Image _background;

    // Optional authored skin. Unconfigured views retain their original color-only behavior.
    [SerializeField] private Sprite _emptySprite;
    [SerializeField] private Sprite _occupiedSprite;
    [SerializeField] private Sprite _hoveredSprite;
    [SerializeField] private Sprite _selectedSprite;
    [SerializeField] private Sprite _invalidSprite;
    [SerializeField] private Sprite _reservedSprite;
    // Optional: frame of the active weapon set; unconfigured views fall back to the selected sprite.
    [SerializeField] private Sprite _activeSprite;

    // Side, in canvas units, of the square box every item icon is shown in (S11). Each sprite is drawn at its own largest
    // whole factor of its native pixel size that fits the box (see ApplyIconBox), never stretched. 0 keeps the legacy
    // fixed-rect icon. The Icon must be anchored to a point, at the centre of the box: the view only writes its sizeDelta.
    [SerializeField, Min(0)] private int _iconBoxSize;

    [SerializeField]
    private Color _normalColor = new(0.12f, 0.12f, 0.14f, 0.95f);

    [SerializeField]
    private Color _selectedColor = new(0.28f, 0.22f, 0.08f, 1f);

    private bool _isReserved;
    private bool _isInactiveSet;
    private bool _isActiveSet;
    private bool _isTransferRestricted;
    private const float ReservedIconAlpha = 0.35f;
    private const float InactiveSetAlpha = 0.45f;

    public bool IsEquipmentDropReserved => _isReserved;

    private LootId _lootId;
    private bool _isOccupied;
    private RaidLootSlotInteractionMode _interactionMode;
    private EquipmentTooltipPresentation _tooltip;
    // Empty, reserved and Quick Slot cells carry their information in the tooltip (L8): the cell shows no name.
    private bool _hasStateTooltip;
    private RaidInventorySlotData _slotData;
    private DragSlotLocation _dragLocation;
    private EquipmentSlot _assignedEquipmentSlot;
    private bool _isDragging;
    private bool _isSelected;
    private bool _isHovered;
    private DropHighlightState _dropHighlight;
    private float _transferPulseRemaining;
    private const float TransferPulseDuration = 0.2f;

    public bool IsTransferFeedbackActive => _transferPulseRemaining > 0f;

    public event Action PrimaryClicked;
    public event Action<LootId, LootTransferQuantityMode> SelectionRequested;
    public event Action<LootId, RectTransform> ContextRequested;
    public event Action<RaidInventorySlotData, LootTransferQuantityMode> InventorySelectionRequested;
    public event Action<RaidInventorySlotData, RectTransform> InventoryContextRequested;
    public event Action<EquipmentTooltipPresentation, RectTransform> TooltipRequested;
    public event Action<RectTransform> TooltipDismissRequested;
    
    public event Action<DragPayload> DragStarted;
    public event Action DragUpdated;
    public event Action<bool> DragEnded;
    public event Action<DragSlotLocation, EquipmentSlot> DropReceived;

    public LootId LootId => _lootId;
    public bool IsOccupied => _isOccupied;
    public bool IsTransferRestricted => _isTransferRestricted;
    public int SourceInventorySlotIndex => _slotData.SourceInventorySlotIndex;

    private void Awake()
    {
        // Left click transfer disabled in favor of Drag and Drop
    }

    private void OnDestroy()
    {
        // Left click transfer disabled
    }

    public void Present(in RaidInventorySlotData data)
    {
        SetTransferRestricted(false);
        if (!data.IsOccupied)
        {
            Clear();
            _slotData = data; // Empty physical cells still retain their address and snapshot token.
            return;
        }

        bool snapshotChanged = (_slotData.HasInventorySlotAddress || data.HasInventorySlotAddress) &&
            (_slotData.SourceInventorySlotIndex != data.SourceInventorySlotIndex ||
             _slotData.ExpectedInventoryRevision != data.ExpectedInventoryRevision ||
             !Nullable.Equals(_slotData.Origin, data.Origin) || _slotData.Amount != data.Amount);
        if (_isOccupied && (_lootId != data.LootId || snapshotChanged))
        {
            _isDragging = false;
            ClearTransferFeedback();
            TooltipDismissRequested?.Invoke(transform as RectTransform);
        }

        _lootId = data.LootId;
        _isOccupied = true;
        _hasStateTooltip = false;
        _tooltip = data.Tooltip; // An unresolved catalog definition shows no tooltip (RaidInventoryUIArchitecture.md).
        _slotData = data;

        if (_icon != null && _emptyCategory?.TryPresent(_icon, data.Icon, false) != true)
        {
            _icon.color = new Color(_icon.color.r, _icon.color.g, _icon.color.b, 1f);
            _icon.sprite = data.Icon;
            _icon.enabled = data.Icon != null;
        }
        ApplyIconBox(_icon, _iconBoxSize);

        // The cell shows the icon and the amount only: the item name lives in the hover tooltip (L8).
        if (_nameText != null)
        {
            _nameText.text = string.Empty;
        }

        if (_amountText != null)
        {
            _amountText.text = $"× {data.Amount}";
        }
    }

    public void PresentWeaponSetSlot(
        WeaponSetSlot slot,
        in RaidInventorySlotData data,
        bool isActive,
        bool canUnequip) =>
        PresentEquipmentSlot(EquipmentSlotRules.GetMainHandSlot(slot), in data, isActive, canUnequip);

    public void PresentEquipmentSlot(
        EquipmentSlot slot,
        in RaidInventorySlotData data,
        bool isActive,
        bool canUnequip,
        bool isBlocked = false,
        bool isInactiveSet = false)
    {
        string slotLabel = ResolveSlotLabel(slot);
        if (isBlocked)
        {
            Clear();
            _isReserved = true;
            _hasStateTooltip = true;
            _tooltip = StateTooltip(slotLabel, $"Reservado por el mismo equipamiento: {data.DisplayName}");
            if (_icon != null && _emptyCategory?.TryPresent(_icon, data.Icon, false, ReservedIconAlpha) != true)
            {
                _icon.sprite = data.Icon;
                _icon.enabled = data.Icon != null;
                _icon.color = new Color(_icon.color.r, _icon.color.g, _icon.color.b, ReservedIconAlpha);
            }
            ApplyIconBox(_icon, _iconBoxSize);
            SetWeaponSetVisual(isActive, isInactiveSet);
            return;
        }
        if (!data.IsOccupied)
        {
            Clear();
            if (EquipmentSlotRules.IsEquipmentSlot(slot))
                _emptyCategory?.TryPresent(_icon, null, true);
            ApplyIconBox(_icon, _iconBoxSize);
            _hasStateTooltip = true;
            _tooltip = StateTooltip(slotLabel, "Vacío");
            SetWeaponSetVisual(isActive, isInactiveSet);
            return;
        }

        _isReserved = false;
        Present(in data);
        // Equipment cells show the icon only: no slot name, state or quantity (L8).
        if (_amountText != null) _amountText.text = string.Empty;
        SetInteraction(
            canUnequip ? RaidLootSlotInteractionMode.TransferWithContextMenu : RaidLootSlotInteractionMode.ReadOnly,
            isActive);
        SetWeaponSetVisual(isActive, isInactiveSet);
    }

    private void SetWeaponSetVisual(bool active, bool inactive)
    {
        _isSelected = active;
        _isActiveSet = active;
        _isInactiveSet = inactive;
        RefreshBackground();
    }

    /// <summary>
    /// Presents one Quick Slot binding. A bound definition with no available units stays visible
    /// with a zero amount so the player sees it is currently unavailable.
    /// </summary>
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
        Clear();
        string slotLabel = $"Quick Slot {slotIndex + 1}";
        if (!assigned)
        {
            _hasStateTooltip = true;
            _tooltip = StateTooltip(slotLabel, "Vacío");
            return;
        }

        _lootId = lootId;
        _isOccupied = true;
        _hasStateTooltip = false;
        _tooltip = itemTooltip.CanShow
            ? new EquipmentTooltipPresentation(
                itemTooltip.Status,
                itemTooltip.Title,
                string.IsNullOrEmpty(itemTooltip.Body) ? slotLabel : $"{slotLabel}\n{itemTooltip.Body}",
                (itemTooltip.Details ?? new EquipmentTooltipDetails(string.Empty)).WithSubtitlePrefix(slotLabel))
            : StateTooltip(displayName, slotLabel);
        if (_icon != null)
        {
            _icon.sprite = icon;
            _icon.enabled = icon != null;
        }
        ApplyIconBox(_icon, _iconBoxSize);

        if (_amountText != null) _amountText.text = $"× {amount}";
        SetInteraction(canClear ? RaidLootSlotInteractionMode.Transfer : RaidLootSlotInteractionMode.ReadOnly, false);
    }

    /// <summary>
    /// Sizes <paramref name="icon"/> to fit its current sprite in a <paramref name="boxSize"/> x <paramref name="boxSize"/> box:
    /// the sprite's native pixel size times its own largest whole factor
    /// k = max(1, floor(min(box / width, box / height))). It is an integer per item, not a stretch, so pixels stay square
    /// and crisp; items of different art size end up at different pixel sizes by design. Shared by every slot view that
    /// shows an item icon. A box of 0 or no sprite leaves the authored rect untouched.
    /// </summary>
    public static void ApplyIconBox(Image icon, int boxSize)
    {
        if (icon == null || icon.sprite == null || boxSize <= 0) return;
        Vector2 native = icon.sprite.rect.size;
        int factor = Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(boxSize / native.x, boxSize / native.y)));
        icon.rectTransform.sizeDelta = native * factor;
    }

    private static string ResolveSlotLabel(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.WeaponSetAMainHand => "Set A / Mano principal",
        EquipmentSlot.WeaponSetBMainHand => "Set B / Mano principal",
        EquipmentSlot.WeaponSetAOffHand => "Set A / Mano secundaria",
        EquipmentSlot.WeaponSetBOffHand => "Set B / Mano secundaria",
        EquipmentSlot.Helmet => "Casco",
        EquipmentSlot.Armor => "Armadura",
        EquipmentSlot.Gloves => "Guantes",
        EquipmentSlot.Boots => "Botas",
        _ => "Equipamiento"
    };

    /// <summary>A state tooltip is built structured: the state text is the whole subtitle, with no sections.</summary>
    private static EquipmentTooltipPresentation StateTooltip(string title, string state) =>
        new(EquipmentTooltipPresentationStatus.NoEquipmentStatistics, title, state, new EquipmentTooltipDetails(state));

    /// <summary>
    /// Dims an occupied cell whose item cannot be deposited into containers (Doc 07 §15).
    /// Visual only: gestures toward Equipment or Quick Slots remain available.
    /// </summary>
    public void SetTransferRestricted(bool restricted)
    {
        restricted &= _isOccupied;
        if (_isTransferRestricted == restricted) return;
        _isTransferRestricted = restricted;
        if (_icon != null)
            _icon.color = new Color(_icon.color.r, _icon.color.g, _icon.color.b, restricted ? ReservedIconAlpha : 1f);
    }

    public void Clear()
    {
        SetTransferRestricted(false);
        _isReserved = false;
        _isInactiveSet = false;
        _isActiveSet = false;
        _isDragging = false;
        _transferPulseRemaining = 0f;
        _dropHighlight = DropHighlightState.None;
        if (_isOccupied || _hasStateTooltip)
        {
            TooltipDismissRequested?.Invoke(transform as RectTransform);
        }
        _lootId = default;
        _isOccupied = false;
        _hasStateTooltip = false;
        _tooltip = default;
        _slotData = default;
        if (_icon != null && _emptyCategory?.TryPresent(_icon, null, false) != true)
        {
            _icon.color = new Color(_icon.color.r, _icon.color.g, _icon.color.b, 1f);
            _icon.sprite = null;
            _icon.enabled = false;
        }

        if (_nameText != null)
        {
            _nameText.text = string.Empty;
        }

        if (_amountText != null)
        {
            _amountText.text = string.Empty;
        }
        SetInteraction(false, false);
    }

    public void SetInteraction(bool interactable, bool selected)
    {
        SetInteraction(
            interactable
                ? RaidLootSlotInteractionMode.Transfer
                : RaidLootSlotInteractionMode.ReadOnly,
            selected);
    }

    public void SetInteraction(RaidLootSlotInteractionMode mode, bool selected)
    {
        _isSelected = selected;
        _interactionMode = _isOccupied ? mode : RaidLootSlotInteractionMode.ReadOnly;
        if (_button != null)
        {
            _button.interactable = _interactionMode != RaidLootSlotInteractionMode.ReadOnly;
        }

        RefreshBackground();
    }

    /// <summary>
    /// Converts a right click on an interactive occupied slot into a full-stack intention.
    /// Left clicks do not transfer; dragging and context actions own Inventory gestures.
    /// </summary>
    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData != null && eventData.button == PointerEventData.InputButton.Left &&
            _isOccupied && _button != null && _button.interactable)
        {
            PrimaryClicked?.Invoke();
            return;
        }
        if (eventData == null || eventData.button != PointerEventData.InputButton.Right ||
            !_isOccupied || _button == null || !_button.interactable || !_lootId.IsValid)
        {
            return;
        }

        if (_interactionMode == RaidLootSlotInteractionMode.ContextMenu ||
            _interactionMode == RaidLootSlotInteractionMode.TransferWithContextMenu)
        {
            TooltipDismissRequested?.Invoke(transform as RectTransform);
            if (_slotData.HasInventorySlotAddress)
                InventoryContextRequested?.Invoke(_slotData, transform as RectTransform);
            else
                ContextRequested?.Invoke(_lootId, transform as RectTransform);
            return;
        }

        if (_interactionMode == RaidLootSlotInteractionMode.Transfer)
        {
            if (_slotData.HasInventorySlotAddress || _slotData.HasSourceUnitAddress)
                InventorySelectionRequested?.Invoke(_slotData, LootTransferQuantityMode.FullStack);
            else
                SelectionRequested?.Invoke(_lootId, LootTransferQuantityMode.FullStack);
        }
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        _isHovered = true;
        RefreshBackground();
        if ((_isOccupied || _hasStateTooltip) && _tooltip.CanShow)
        {
            TooltipRequested?.Invoke(_tooltip, transform as RectTransform);
        }
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        _isHovered = false;
        RefreshBackground();
        TooltipDismissRequested?.Invoke(transform as RectTransform);
    }

    public void SetDragLocation(DragSlotLocation location, EquipmentSlot equipmentSlot = EquipmentSlot.None)
    {
        _dragLocation = location;
        _assignedEquipmentSlot = equipmentSlot;
    }

    public void SetDropHighlight(DropHighlightState state)
    {
        _dropHighlight = _isReserved && state == DropHighlightState.Valid ? DropHighlightState.Invalid : state;
        RefreshBackground();
    }

    public void ShowTransferSuccess()
    {
        if (!_isOccupied) return;
        _transferPulseRemaining = TransferPulseDuration;
        RefreshBackground();
    }

    public void ClearTransferFeedback()
    {
        _transferPulseRemaining = 0f;
        RefreshBackground();
    }

    private void OnDisable()
    {
        _isHovered = false;
        ClearTransferFeedback();
    }

    private void Update()
    {
        if (_transferPulseRemaining <= 0f) return;
        _transferPulseRemaining = Mathf.Max(0f, _transferPulseRemaining - Time.unscaledDeltaTime);
        RefreshBackground();
    }

    private void RefreshBackground()
    {
        if (_background == null) return;
        if (_emptySprite != null)
        {
            Sprite sprite = _dropHighlight == DropHighlightState.Invalid ? _invalidSprite
                : _dropHighlight == DropHighlightState.Valid ? _hoveredSprite
                : _isReserved ? _reservedSprite
                : _isActiveSet && _activeSprite != null ? _activeSprite
                : _isSelected ? _selectedSprite
                : _isHovered && _button != null && _button.interactable ? _hoveredSprite
                : _isOccupied ? _occupiedSprite : _emptySprite;
            _background.overrideSprite = null;
            _background.sprite = sprite != null ? sprite : _emptySprite;
            Color color = Color.white;
            if (_isInactiveSet && _dropHighlight == DropHighlightState.None) color.a *= InactiveSetAlpha;
            _background.color = Color.Lerp(color, new Color(0.25f, 0.8f, 0.4f, 1f),
                _transferPulseRemaining / TransferPulseDuration);
            return;
        }
        Color restingColor = _dropHighlight switch
        {
            DropHighlightState.Valid => new Color(0.2f, 0.6f, 0.2f, 0.8f),
            DropHighlightState.Invalid => new Color(0.6f, 0.2f, 0.2f, 0.8f),
            _ => _isSelected ? _selectedColor : _normalColor
        };
        if (_isInactiveSet && _dropHighlight == DropHighlightState.None)
            restingColor.a *= InactiveSetAlpha;
        _background.color = Color.Lerp(restingColor, new Color(0.25f, 0.8f, 0.4f, 1f),
            _transferPulseRemaining / TransferPulseDuration);
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        Debug.Log($"OnBeginDrag on slot {_lootId.Value} occupied={_isOccupied} buttonInt={_button?.interactable} dragLoc={_dragLocation}");
        if (eventData.button != PointerEventData.InputButton.Left || !_isOccupied || _button == null || !_button.interactable || !_lootId.IsValid || _dragLocation == DragSlotLocation.None)
        {
            return;
        }

        _isDragging = true;
        TooltipDismissRequested?.Invoke(transform as RectTransform);
        
        var payload = DragPayload.Create(_slotData, _dragLocation, _assignedEquipmentSlot);
        DragStarted?.Invoke(payload);
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (_isDragging)
        {
            DragUpdated?.Invoke();
        }
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        if (!_isDragging) return;
        _isDragging = false;
        
        // The drop target will handle the drop if valid. We just notify end.
        DragEnded?.Invoke(eventData.pointerCurrentRaycast.gameObject != null);
    }

    public void OnDrop(PointerEventData eventData)
    {
        Debug.Log($"OnDrop on slot {_lootId.Value} dragLoc={_dragLocation}");
        if (!_isReserved && _dragLocation != DragSlotLocation.None)
        {
            DropReceived?.Invoke(_dragLocation, _assignedEquipmentSlot);
        }
    }
}
