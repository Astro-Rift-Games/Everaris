using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Gives a preparation button its role colour and keeps a disabled button quieter than an enabled one (S4g).
/// The Charcoal <c>button_disabled</c> frame is lighter than <c>button_normal</c>, so the sprite swap alone makes
/// a disabled button more prominent; the label and the frame tint compensate. Polls the interactable flag like
/// <see cref="UiButtonFeedback"/> does, so every code path that flips <c>interactable</c> is covered.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Selectable))]
public sealed class TownRaidPreparationButtonStyle : MonoBehaviour
{
    private static readonly Color DisabledLabel = new(0.45f, 0.42f, 0.38f, 0.8f);
    private static readonly Color DisabledFrame = new(0.62f, 0.62f, 0.62f, 1f);

    [SerializeField] private TownRaidPreparationButtonRole _role;
    [SerializeField] private TMP_Text _label;

    private Selectable _selectable;
    private Graphic _frame;
    private bool _applied;
    private bool _appliedInteractable;

    public TownRaidPreparationButtonRole Role => _role;

    public static Color LabelColor(TownRaidPreparationButtonRole role, bool interactable)
    {
        if (!interactable) return DisabledLabel;
        return role switch
        {
            TownRaidPreparationButtonRole.Primary => TownRaidPreparationTextStyle.Accent,
            TownRaidPreparationButtonRole.Destructive => new Color(0xC0 / 255f, 0x62 / 255f, 0x4F / 255f, 1f),
            _ => TownRaidPreparationTextStyle.PrimaryText
        };
    }

    public static Color FrameTint(bool interactable) => interactable ? Color.white : DisabledFrame;

    private void Awake()
    {
        _selectable = GetComponent<Selectable>();
        _frame = _selectable.targetGraphic;
        if (_label == null) _label = GetComponentInChildren<TMP_Text>(true);
    }

    private void OnEnable() => Refresh();

    private void Update()
    {
        if (_selectable == null || (_applied && _appliedInteractable == _selectable.interactable)) return;
        Refresh();
    }

    /// <summary>Applies the label colour and frame tint for the current interactable state.</summary>
    public void Refresh()
    {
        if (_selectable == null) Awake();
        bool interactable = _selectable.interactable;
        if (_label != null) _label.color = LabelColor(_role, interactable);
        if (_frame != null) _frame.color = FrameTint(interactable);
        _applied = true;
        _appliedInteractable = interactable;
    }
}
