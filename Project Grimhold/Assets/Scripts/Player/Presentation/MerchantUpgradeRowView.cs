using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// One inventory-style slot of the Mejoras item grid. It draws only the item icon, a selection border, an
/// availability corner marker and an equipped badge; the name and details come from the shared equipment tooltip
/// on hover or keyboard/gamepad focus. Maps <see cref="MerchantUpgradeRowViewModel"/> to visuals only.
/// </summary>
[DisallowMultipleComponent]
public sealed class MerchantUpgradeRowView : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, ISelectHandler, IDeselectHandler
{
    [SerializeField] private Button _button;
    [SerializeField] private Image _icon;
    [SerializeField] private Image _selectedHighlight;
    [SerializeField] private Image _availabilityMarker;
    [SerializeField] private GameObject _equippedBadge;

    private MerchantUpgradeRowViewModel _row;
    private bool _tooltipOpen;

    public Button Button => _button;

    public event Action<EquipmentTooltipPresentation, RectTransform> TooltipRequested;
    public event Action<RectTransform> TooltipDismissRequested;

    public void Show(MerchantUpgradeRowViewModel row)
    {
        _row = row;
        if (_icon != null)
        {
            _icon.sprite = row.Icon;
            _icon.enabled = row.Icon != null;
        }
        if (_availabilityMarker != null) _availabilityMarker.color = UpgradeUiPalette.ForAvailability(row.IsAvailable);
        if (_equippedBadge != null) _equippedBadge.SetActive(row.IsEquipped);
        if (_selectedHighlight != null)
            _selectedHighlight.color = row.IsSelected ? UpgradeUiPalette.SelectedSlotBorder : UpgradeUiPalette.NoHighlight;
        if (_tooltipOpen) RequestTooltip();
    }

    public void OnPointerEnter(PointerEventData eventData) => RequestTooltip();

    public void OnPointerExit(PointerEventData eventData) => DismissTooltip();

    public void OnSelect(BaseEventData eventData) => RequestTooltip();

    public void OnDeselect(BaseEventData eventData) => DismissTooltip();

    private void OnDisable() => DismissTooltip();

    private void RequestTooltip()
    {
        _tooltipOpen = true;
        // The status only gates whether the shared tooltip may show; the text is the slot's own name and detail lines.
        TooltipRequested?.Invoke(new EquipmentTooltipPresentation(EquipmentTooltipPresentationStatus.FunctionalStatistics,
            _row.TooltipTitle, _row.TooltipBody), transform as RectTransform);
    }

    private void DismissTooltip()
    {
        if (!_tooltipOpen) return;
        _tooltipOpen = false;
        TooltipDismissRequested?.Invoke(transform as RectTransform);
    }
}
