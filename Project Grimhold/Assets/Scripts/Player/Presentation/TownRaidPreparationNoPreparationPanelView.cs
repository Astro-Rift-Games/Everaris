using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The no-preparation region of the preparation panel ("Tablón de la expedición": create or join a Raid by code, the
/// notice line, the "Tu Party" block and the reconnect actions). It only paints what
/// <see cref="TownRaidPreparationView"/> and the pure <see cref="TownRaidPreparationNoPreparationRules"/> decide; the
/// view keeps owning the buttons, the code field and every intention. Authored by TownRaidPreparationPanelComposition.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownRaidPreparationNoPreparationPanelView : MonoBehaviour
{
    [Header("Regions")]
    [SerializeField] private GameObject _columnsRoot;
    [SerializeField] private Image _createIcon;
    [SerializeField] private GameObject _reconnectRoot;

    [Header("Notice")]
    [SerializeField] private GameObject _noticeRoot;
    [SerializeField] private Image _noticeIcon;
    [SerializeField] private TMP_Text _noticeText;

    [Header("Join")]
    [SerializeField] private TownRaidPreparationCodeCellsView _codeCells;
    [SerializeField] private TMP_Text _codeHelperText;

    [Header("Party")]
    [SerializeField] private GameObject _partyRoot;
    [SerializeField] private Image _partyKindIcon;
    [SerializeField] private TMP_Text _partyHeadlineText;
    [SerializeField] private TMP_Text _partyRuleText;
    [SerializeField] private RectTransform _partyCardContainer;
    [SerializeField] private TownRaidPreparationMemberCardView _partyCardPrefab;

    private readonly List<TownRaidPreparationMemberCardView> _partyCards = new();
    private bool _valid;
    private bool _initialized;
    private bool _reconnect;
    private bool _partyShown;

    public TMP_Text NoticeText => _noticeText;
    public bool IsValid => _valid;

    private void Awake() => Initialize();

    // Idempotent: the panel is driven before its first activation when the view opens while it is hidden.
    private void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        _valid = _columnsRoot != null && _createIcon != null && _reconnectRoot != null && _noticeRoot != null && _noticeIcon != null &&
            _noticeText != null && _codeCells != null && _codeHelperText != null && _partyRoot != null &&
            _partyKindIcon != null && _partyHeadlineText != null && _partyRuleText != null &&
            _partyCardContainer != null && _partyCardPrefab != null;
        if (!_valid)
        {
            Debug.LogError("TownRaidPreparationNoPreparationPanelView requires every serialized region, notice, code and party reference.", this);
            return;
        }

        _createIcon.sprite = TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Crown);
        _codeCells.Edited += ClearCodeError;
    }

    private void OnDestroy()
    {
        if (_codeCells != null) _codeCells.Edited -= ClearCodeError;
    }

    /// <summary>Shows or hides the notice line and tints it for <paramref name="tone"/>; the text is written by the view.</summary>
    public void PresentNotice(string text, TownRaidPreparationTone tone)
    {
        Initialize();
        if (!_valid) return;
        bool visible = TownRaidPreparationNoPreparationRules.ShowsNotice(text);
        _noticeRoot.SetActive(visible);
        if (!visible) return;
        Color color = TownRaidPreparationTextStyle.ToneColor(tone);
        _noticeText.color = color;
        _noticeIcon.sprite = TownRaidPreparationIcons.ForToneSprite(tone);
        _noticeIcon.color = color;
    }

    /// <summary>Shows the validation under the code field, in the failed tone, until the code is edited again.</summary>
    public void ShowCodeError(string message)
    {
        Initialize();
        if (!_valid) return;
        _codeHelperText.text = message;
        _codeHelperText.color = TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Failed);
    }

    public void ClearCodeError()
    {
        Initialize();
        if (!_valid) return;
        _codeHelperText.text = TownRaidPreparationNoPreparationRules.CodeHelper;
        _codeHelperText.color = TownRaidPreparationTextStyle.TextColor(TownRaidPreparationTextRole.Caption);
    }

    /// <summary>The reconnect opportunity replaces the create/join columns and the party block with its two actions.</summary>
    public void SetReconnectMode(bool reconnect)
    {
        Initialize();
        if (!_valid) return;
        _reconnect = reconnect;
        _columnsRoot.SetActive(!reconnect);
        _reconnectRoot.SetActive(reconnect);
        _partyRoot.SetActive(_partyShown && !reconnect);
    }

    /// <summary>Paints "Tu Party": the headline, the portraits of the Town party and the rule; hidden without a party.</summary>
    public void PresentParty(in TownRaidPreparationPartySummary summary)
    {
        Initialize();
        if (!_valid) return;
        _partyShown = TownRaidPreparationNoPreparationRules.ShowParty(summary);
        _partyRoot.SetActive(_partyShown && !_reconnect);
        int portraits = TownRaidPreparationNoPreparationRules.PortraitCount(summary);
        if (_partyShown)
        {
            _partyHeadlineText.text = TownRaidPreparationNoPreparationRules.PartyHeadline(summary);
            _partyKindIcon.sprite = TownRaidPreparationIcons.ForTeamKind(
                summary.Kind == TownRaidPreparationPartySummaryKind.Duo
                    ? TownRaidPreparationTeamKind.Duo
                    : TownRaidPreparationTeamKind.Solo);
        }

        for (int index = 0; index < portraits; index++)
        {
            if (index == _partyCards.Count) _partyCards.Add(Instantiate(_partyCardPrefab, _partyCardContainer));
            _partyCards[index].gameObject.SetActive(true);
            _partyCards[index].PresentIdentity(index == 0
                ? TownRaidPreparationNoPreparationRules.LocalPortraitLabel(summary)
                : TownRaidPreparationNoPreparationRules.CompanionPortraitLabel(summary));
        }

        for (int index = portraits; index < _partyCards.Count; index++)
        {
            _partyCards[index].gameObject.SetActive(false);
        }
    }
}
