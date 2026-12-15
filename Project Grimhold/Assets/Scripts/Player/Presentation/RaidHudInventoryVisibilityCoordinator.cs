using UnityEngine;

/// <summary>
/// Hides peripheral Raid HUD blocks via <see cref="CanvasGroup"/> while the inventory or container panel overlaps them,
/// without mutating GameObject activation state.
/// </summary>
[DisallowMultipleComponent]
public sealed class RaidHudInventoryVisibilityCoordinator : MonoBehaviour
{
    [SerializeField]
    private RaidInventoryView _inventoryView;

    [SerializeField]
    private CanvasGroup _rightPanelCanvasGroup;

    [SerializeField]
    private CanvasGroup _duoHudCanvasGroup;

    private bool _isSubscribed;

    /// <summary>
    /// Assigns dependencies explicitly for tests or dynamic composition.
    /// </summary>
    public void Configure(
        RaidInventoryView inventoryView,
        CanvasGroup rightPanelCanvasGroup,
        CanvasGroup duoHudCanvasGroup)
    {
        Unsubscribe();
        _inventoryView = inventoryView;
        _rightPanelCanvasGroup = rightPanelCanvasGroup;
        _duoHudCanvasGroup = duoHudCanvasGroup;

        if (isActiveAndEnabled)
        {
            SubscribeAndSync();
        }
    }

    private void OnEnable()
    {
        SubscribeAndSync();
    }

    private void OnDisable()
    {
        Unsubscribe();
        ApplyVisibility(false, false);
    }

    private void SubscribeAndSync()
    {
        if (_inventoryView == null)
        {
            ApplyVisibility(false, false);
            return;
        }

        if (!_isSubscribed)
        {
            _inventoryView.ScreenVisibilityChanged += OnScreenVisibilityChanged;
            _inventoryView.ContainerVisibilityChanged += OnContainerVisibilityChanged;
            _isSubscribed = true;
        }

        ApplyVisibility(_inventoryView.IsOpen, _inventoryView.IsContainerPanelVisible);
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed)
        {
            return;
        }

        if (_inventoryView != null)
        {
            _inventoryView.ScreenVisibilityChanged -= OnScreenVisibilityChanged;
            _inventoryView.ContainerVisibilityChanged -= OnContainerVisibilityChanged;
        }

        _isSubscribed = false;
    }

    private void OnScreenVisibilityChanged(bool screenOpen)
    {
        bool containerVisible = _inventoryView != null && _inventoryView.IsContainerPanelVisible;
        ApplyVisibility(screenOpen, containerVisible);
    }

    private void OnContainerVisibilityChanged(bool containerVisible)
    {
        bool screenOpen = _inventoryView != null && _inventoryView.IsOpen;
        ApplyVisibility(screenOpen, containerVisible);
    }

    private void ApplyVisibility(bool screenOpen, bool containerVisible)
    {
        SetCanvasGroupVisible(_rightPanelCanvasGroup, !screenOpen);
        SetCanvasGroupVisible(_duoHudCanvasGroup, !(screenOpen && containerVisible));
    }

    private static void SetCanvasGroupVisible(CanvasGroup group, bool visible)
    {
        if (group == null)
        {
            return;
        }

        group.alpha = visible ? 1f : 0f;
        group.blocksRaycasts = visible;
        group.interactable = visible;
    }
}
