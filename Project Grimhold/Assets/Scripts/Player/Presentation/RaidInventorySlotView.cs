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

    // Optional: the ONE shared prefab of the enhancement effect layers over and around the item icon (element recolor, grade shine,
    // gem twinkles and orbit, frame corners, socketing ring), drawn from RaidInventorySlotData.Enhancement. The layers are
    // instantiated on demand, the first time this cell has something to draw, and kept; views without the prefab show none.
    [SerializeField] private ItemEnhancementBadgeView _enhancementEffectsPrefab;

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
    // The effect layers of this cell: null until it first shows an enhanced item or plays the socketing ceremony. Serialized only so a
    // clone of a live cell (RaidLootPanelView.EnsureSlotCount) is remapped to the copy of the layers it received, never left unaware of
    // them; the prefab assets keep it empty.
    [SerializeField, HideInInspector] private ItemEnhancementBadgeView _enhancementEffects;
    private RaidLootSlotInteractionMode _interactionMode;
    private EquipmentTooltipPresentation _tooltip;
    // Empty, reserved and Quick Slot cells carry their information in the tooltip (L8): the cell shows no name.
    private bool _hasStateTooltip;
    private RaidInventorySlotData _slotData;
    private DragSlotLocation _dragLocation;
    private EquipmentSlot _assignedEquipmentSlot;
    private bool _isDragging;
    private bool _isSelected;
    // The caller picked this cell (SetInteraction with selected). _isSelected also marks the active weapon set, which is not a pick.
    private bool _isPicked;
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

    /// <summary>The effect layers of this cell: null until the first enhanced item or ceremony creates them.</summary>
    public ItemEnhancementBadgeView EnhancementBadge => _enhancementEffects;

    /// <summary>
    /// Plays the socketing ceremony on this cell (presentation only; the caller reports a CONFIRMED socket result). An empty cell has
    /// nothing to put the ring around and creates nothing.
    /// </summary>
    public void PlayEnhancementApply(GemType gem)
    {
        if (!_isOccupied || !EnsureEnhancementEffects()) return;
        _enhancementEffects.PlayApply(gem, _icon);
    }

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

        bool styled = _icon != null && _emptyCategory?.TryPresent(_icon, data.Icon, false) == true;
        if (_icon != null && !styled)
        {
            _icon.color = new Color(_icon.color.r, _icon.color.g, _icon.color.b, 1f);
            _icon.sprite = data.Icon;
            _icon.enabled = data.Icon != null;
        }
        FitIconToBox(_icon);

        // The cell shows the icon and the amount only: the item name lives in the hover tooltip (L8).
        if (_nameText != null)
        {
            _nameText.text = string.Empty;
        }

        if (_amountText != null)
        {
            _amountText.text = data.ShowsAmount ? $"× {data.Amount}" : string.Empty;
        }

        // Every present re-reads the item's state: a refreshed cell may now hold another instance of the same definition.
        UpdateEnhancementHighlight();
        ShowEnhancement(data.Enhancement);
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
            bool reservedStyled = _icon != null && _emptyCategory?.TryPresent(_icon, data.Icon, false, ReservedIconAlpha) == true;
            if (_icon != null && !reservedStyled)
            {
                _icon.sprite = data.Icon;
                _icon.enabled = data.Icon != null;
                _icon.color = new Color(_icon.color.r, _icon.color.g, _icon.color.b, ReservedIconAlpha);
            }
            FitIconToBox(_icon);
            SetWeaponSetVisual(isActive, isInactiveSet);
            return;
        }
        if (!data.IsOccupied)
        {
            Clear();
            if (EquipmentSlotRules.IsEquipmentSlot(slot))
                _emptyCategory?.TryPresent(_icon, null, true);
            FitIconToBox(_icon);
            _hasStateTooltip = true;
            _tooltip = StateTooltip(slotLabel, "Vacío");
            SetWeaponSetVisual(isActive, isInactiveSet);
            return;
        }

        _isReserved = false;
        Present(in data);
        // Equipment cells show the icon only: no slot name, state or quantity (L8).
        if (_amountText != null) _amountText.text = string.Empty;
        // The active weapon set is drawn selected, but nobody picked the cell: no enhancement highlight (hover aside).
        ApplyInteraction(
            canUnequip ? RaidLootSlotInteractionMode.TransferWithContextMenu : RaidLootSlotInteractionMode.ReadOnly,
            isActive, picked: false);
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
        FitIconToBox(_icon);

        if (_amountText != null) _amountText.text = $"× {amount}";
        SetInteraction(canClear ? RaidLootSlotInteractionMode.Transfer : RaidLootSlotInteractionMode.ReadOnly, false);
    }

    /// <summary>
    /// Draws <paramref name="icon"/>'s current sprite at its own largest whole factor of its native pixel size that fits the
    /// icon box: k = max(1, floor(min(box.x / width, box.y / height))). The box is the Icon RectTransform exactly as the layout
    /// authored it (S12), or the active <c>EquipmentSlotIconPresentation</c> style's sizeDelta on styled equipment states, which
    /// the style reapplies on every present. This method never writes the rect: it leaves it as the box, so clones, pooled
    /// views and style switches always read the authored box live. The fit is a uniform localScale: the Simple, preserveAspect
    /// Image draws the sprite fitted into the rect at min(box.x / w, box.y / h), and the scale lowers that to exactly k, so
    /// the sprite is an integer multiple, point-filtered, centred on the rect pivot and never stretched. The Icon must be
    /// anchored to a point, have no children and not be a raycast target. A box with a non-positive side (a stretched rect
    /// or an unauthored one) or no sprite leaves the legacy full-rect drawing (scale 1). Shared by every slot view that shows
    /// an item icon; there are no per-item overrides.
    /// </summary>
    public static void FitIconToBox(Image icon)
    {
        if (icon == null) return;
        RectTransform rect = icon.rectTransform;
        Vector2 box = rect.rect.size;
        if (icon.sprite == null || box.x <= 0f || box.y <= 0f)
        {
            rect.localScale = Vector3.one;
            return;
        }

        Vector2 native = icon.sprite.rect.size;
        float fitted = Mathf.Min(box.x / native.x, box.y / native.y);
        float factor = Mathf.Max(1, Mathf.FloorToInt(fitted));
        float scale = factor / fitted;
        rect.localScale = new Vector3(scale, scale, 1f);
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
        if (_enhancementEffects != null) _enhancementEffects.Hide();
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

    public void SetInteraction(RaidLootSlotInteractionMode mode, bool selected) => ApplyInteraction(mode, selected, selected);

    private void ApplyInteraction(RaidLootSlotInteractionMode mode, bool selected, bool picked)
    {
        _isSelected = selected;
        _isPicked = picked;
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

    // Hovered or picked by the player: the item gets its cream outline and its gem orbit. The active weapon set is neither. The
    // states themselves (background, colors) are computed and drawn as before.
    private void UpdateEnhancementHighlight()
    {
        if (_enhancementEffects != null) _enhancementEffects.SetHighlighted(_isOccupied && (_isHovered || _isPicked));
    }

    // A plain item or an empty cell never instantiates the layers; the first enhanced item does, once, and the cell keeps them.
    private void ShowEnhancement(in EquipmentEnhancementState state)
    {
        if (_enhancementEffects == null)
        {
            if (_enhancementEffectsPrefab == null || !_enhancementEffectsPrefab.WouldShow(in state) || !EnsureEnhancementEffects()) return;
        }

        _enhancementEffects.Show(in state, _icon);
    }

    // Creates the layers of this cell the first time they are needed. False when the cell cannot show them (no prefab, no icon).
    private bool EnsureEnhancementEffects()
    {
        if (_enhancementEffects != null) return true;
        if (_enhancementEffectsPrefab == null || _icon == null) return false;
        ItemEnhancementBadgeView effects = Instantiate(_enhancementEffectsPrefab, transform, false);
        effects.name = _enhancementEffectsPrefab.name;
        effects.AttachTo((RectTransform)transform, _icon);
        _enhancementEffects = effects;
        // A hover or a pick that happened before the layers existed applies as soon as they do.
        UpdateEnhancementHighlight();
        return true;
    }

    private void RefreshBackground()
    {
        UpdateEnhancementHighlight();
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
