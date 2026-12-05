using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Read-only authored member card: layered portrait, name, state and the equipment summary row (main hand,
/// off hand, armor). Hovering an occupied summary icon is reported so the panel can show the shared tooltip.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownRaidPreparationMemberCardView : MonoBehaviour
{
    // Without the equipment summary row the identity-only card is just the portrait and its label.
    private const float IdentityHeight = 100f;

    [SerializeField] private TMP_Text _nameText;
    [SerializeField] private TMP_Text _stateText;
    [SerializeField] private GameObject _hostIndicator;
    [SerializeField] private Image _stateIndicator;
    [SerializeField] private GameObject _summaryRoot;
    [SerializeField] private Image _mainHandIcon;
    [SerializeField] private Image _offHandIcon;
    [SerializeField] private Image _armorIcon;
    [SerializeField] private TownRaidPreparationEquipmentHover _mainHandHover;
    [SerializeField] private TownRaidPreparationEquipmentHover _offHandHover;
    [SerializeField] private TownRaidPreparationEquipmentHover _armorHover;
    [SerializeField] private EquipmentSlotIconPresentation _mainHandCategory = new();
    [SerializeField] private EquipmentSlotIconPresentation _offHandCategory = new();
    [SerializeField] private EquipmentSlotIconPresentation _armorCategory = new();
    [SerializeField] private Image _baseHead;
    [SerializeField] private Image _baseBody;
    [SerializeField] private Image _baseLeftHand;
    [SerializeField] private Image _baseRightHand;
    [SerializeField] private Image _baseLegs;
    [SerializeField] private Image _helmet;
    [SerializeField] private Image _armor;
    [SerializeField] private Image _leftGlove;
    [SerializeField] private Image _rightGlove;
    [SerializeField] private Image _boots;

    private bool _valid;
    private bool _initialized;
    // The compact card authors its state text inactive (the dot says it); the big card shows it.
    private bool _stateTextAuthoredActive;
    private float _authoredHeight;
    private TextAlignmentOptions _authoredNameAlignment;

    /// <summary>An occupied or reserved equipment icon of this card gained the pointer.</summary>
    public event Action<TownRaidPreparationEquipmentHover> EquipmentHoverStarted;

    public event Action<TownRaidPreparationEquipmentHover> EquipmentHoverEnded;

    private void Awake() => Initialize();

    // Idempotent: a card instantiated under an inactive parent is presented before its Awake has run.
    private void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        _valid = _nameText != null && _stateText != null && _hostIndicator != null && _stateIndicator != null &&
            _summaryRoot != null && _mainHandIcon != null && _offHandIcon != null && _armorIcon != null &&
            _mainHandHover != null && _offHandHover != null && _armorHover != null &&
            _baseHead != null && _baseBody != null && _baseLeftHand != null && _baseRightHand != null &&
            _baseLegs != null && _helmet != null && _armor != null && _leftGlove != null &&
            _rightGlove != null && _boots != null;
        if (!_valid)
        {
            Debug.LogError("TownRaidPreparationMemberCardView requires all serialized text, state, summary root and icon, hover and body layer references.", this);
            return;
        }

        _stateTextAuthoredActive = _stateText.gameObject.activeSelf;
        _authoredHeight = ((RectTransform)transform).sizeDelta.y;
        _authoredNameAlignment = _nameText.alignment;
        Subscribe(_mainHandHover);
        Subscribe(_offHandHover);
        Subscribe(_armorHover);
        // The Host crown is a procedural glyph, so it is applied here rather than baked into the prefab.
        if (_hostIndicator.TryGetComponent(out Image crown))
        {
            crown.sprite = TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Crown);
            crown.color = TownRaidPreparationTextStyle.Accent;
            crown.preserveAspect = true;
        }
    }

    private void OnDestroy()
    {
        Unsubscribe(_mainHandHover);
        Unsubscribe(_offHandHover);
        Unsubscribe(_armorHover);
    }

    /// <summary>
    /// Shows only the layered portrait (with the member's prepared equipment when it has any) and a label: no state, no
    /// Host crown, no equipment summary and so no tooltip source. Used where readiness is not the subject ("Conectando").
    /// </summary>
    public void PresentPortrait(in TownRaidPreparationPresentation.Member member)
    {
        Initialize();
        if (!_valid) return;
        Present(member);
        HideDetails();
    }

    /// <summary>
    /// Shows only the bare portrait and a label (the "Tu Party" block: the party summary carries names, not equipment).
    /// </summary>
    public void PresentIdentity(string label)
    {
        Initialize();
        if (!_valid) return;
        Present(new TownRaidPreparationPresentation.Member(label, false, false));
        HideDetails();
    }

    private void HideDetails()
    {
        _stateText.gameObject.SetActive(false);
        _stateIndicator.gameObject.SetActive(false);
        _hostIndicator.SetActive(false);
        _summaryRoot.SetActive(false);
        SetHeight(IdentityHeight);
        _nameText.alignment = TextAlignmentOptions.Center;
    }

    public void Present(in TownRaidPreparationPresentation.Member member)
    {
        Initialize();
        if (!_valid) return;
        _stateText.gameObject.SetActive(_stateTextAuthoredActive);
        _stateIndicator.gameObject.SetActive(true);
        _summaryRoot.SetActive(true);
        SetHeight(_authoredHeight);
        _nameText.alignment = _authoredNameAlignment;
        _nameText.text = member.DisplayName;
        _stateText.text = TownRaidPreparationPanelRules.MemberStateText(member);
        Color tone = TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationPanelRules.MemberStateTone(member));
        _stateText.color = tone;
        _stateIndicator.color = tone;
        _hostIndicator.SetActive(member.IsHost);
        PresentSummary(_mainHandIcon, _mainHandCategory, _mainHandHover, member, EquipmentSlot.WeaponSetAMainHand);
        PresentSummary(_offHandIcon, _offHandCategory, _offHandHover, member, EquipmentSlot.WeaponSetAOffHand);
        PresentSummary(_armorIcon, _armorCategory, _armorHover, member, EquipmentSlot.Armor);
        PresentOverlay(_helmet, _baseHead, member, EquipmentSlot.Helmet);
        PresentOverlay(_armor, _baseBody, member, EquipmentSlot.Armor);
        PresentOverlay(_leftGlove, _baseLeftHand, member, EquipmentSlot.Gloves);
        PresentOverlay(_rightGlove, _baseRightHand, member, EquipmentSlot.Gloves);
        PresentOverlay(_boots, _baseLegs, member, EquipmentSlot.Boots);
    }

    private void SetHeight(float height)
    {
        var rect = (RectTransform)transform;
        rect.sizeDelta = new Vector2(rect.sizeDelta.x, height);
    }

    private void Subscribe(TownRaidPreparationEquipmentHover hover)
    {
        if (hover == null) return;
        hover.HoverStarted += ForwardHoverStarted;
        hover.HoverEnded += ForwardHoverEnded;
    }

    private void Unsubscribe(TownRaidPreparationEquipmentHover hover)
    {
        if (hover == null) return;
        hover.HoverStarted -= ForwardHoverStarted;
        hover.HoverEnded -= ForwardHoverEnded;
    }

    private void ForwardHoverStarted(TownRaidPreparationEquipmentHover hover) => EquipmentHoverStarted?.Invoke(hover);

    private void ForwardHoverEnded(TownRaidPreparationEquipmentHover hover) => EquipmentHoverEnded?.Invoke(hover);

    private static void PresentSummary(Image image, EquipmentSlotIconPresentation category,
        TownRaidPreparationEquipmentHover hover, in TownRaidPreparationPresentation.Member member, EquipmentSlot slot)
    {
        var definition = TownRaidPreparationMemberCardRules.ResolveSummarySlot(member, slot, out bool reserved);
        // An empty slot shows its category glyph and no tooltip; a reserved off hand repeats the two-handed weapon.
        hover.SetDefinition(definition);
        if (category?.TryPresent(image, definition != null ? definition.Icon : null,
            definition == null && !reserved, reserved ? 0.35f : 1f) == true) return;
        image.sprite = definition != null ? definition.Icon : null;
        image.enabled = image.sprite != null;
        image.color = reserved ? new Color(1f, 1f, 1f, 0.35f) : Color.white;
    }

    private static void PresentOverlay(Image overlay, Image baseLayer,
        in TownRaidPreparationPresentation.Member member, EquipmentSlot slot)
    {
        member.TryGetEquipment(slot, out LootDefinition definition);
        overlay.enabled = TownRaidPreparationMemberCardRules.ResolveOverlay(baseLayer.sprite, definition, out Sprite sprite, out Color color);
        overlay.sprite = sprite;
        overlay.color = color;
    }
}
