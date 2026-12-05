using System;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Pointer source for one equipment summary icon of a preparation card: it only reports hover and carries the
/// presented definition, so the panel can show the shared inventory tooltip for it (S3).
/// </summary>
[DisallowMultipleComponent]
public sealed class TownRaidPreparationEquipmentHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    private bool _hovered;

    /// <summary>The prepared item shown by this icon; null for an empty slot (no tooltip).</summary>
    public LootDefinition Definition { get; private set; }

    public RectTransform Anchor => transform as RectTransform;
    public event Action<TownRaidPreparationEquipmentHover> HoverStarted;
    public event Action<TownRaidPreparationEquipmentHover> HoverEnded;

    public void SetDefinition(LootDefinition definition) => Definition = definition;

    public void OnPointerEnter(PointerEventData eventData)
    {
        _hovered = true;
        HoverStarted?.Invoke(this);
    }

    public void OnPointerExit(PointerEventData eventData) => EndHover();

    private void OnDisable() => EndHover();

    private void EndHover()
    {
        if (!_hovered) return;
        _hovered = false;
        HoverEnded?.Invoke(this);
    }
}
