using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The Waiting-state region of the preparation panel (header, ready row, local team, checklist, other teams and
/// footer), the launch overlay that locks it and the "Conectando" view that replaces it. It renders a
/// <see cref="TownRaidPreparationPresentation"/> through the pure panel and launch rules, owns the equipment tooltip
/// shown over card icons and exposes its buttons to <see cref="TownRaidPreparationView"/>, which keeps owning every
/// intention and the busy/awaiting state. Authored by TownRaidPreparationPanelComposition.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownRaidPreparationWaitingPanelView : MonoBehaviour
{
    [Header("Frame")]
    [SerializeField] private Image _frame;
    [SerializeField] private GameObject _contentRoot;
    [SerializeField] private CanvasGroup _contentGroup;

    [Header("Header")]
    [SerializeField] private TMP_Text _codeText;
    [SerializeField] private Button _copyButton;
    [SerializeField] private Button _closeButton;
    [SerializeField] private Image _hostCrown;
    [SerializeField] private TMP_Text _hostNameText;
    [SerializeField] private TMP_Text _hostCaptionText;

    [Header("Ready row")]
    [SerializeField] private TMP_Text _readySummaryText;
    [SerializeField] private RectTransform _segmentContainer;
    [SerializeField] private Image _segmentTemplate;
    [SerializeField] private TMP_Text _capacityValueText;

    [Header("Local team")]
    [SerializeField] private Image _localTeamKindIcon;
    [SerializeField] private TMP_Text _localTeamKindText;
    [SerializeField] private RectTransform _localCardContainer;
    [SerializeField] private TownRaidPreparationMemberCardView _localCardPrefab;
    [SerializeField] private TMP_Text _localTeamTitleText;

    [Header("Checklist")]
    [SerializeField] private Image[] _checklistIcons;
    [SerializeField] private TMP_Text[] _checklistTexts;
    [SerializeField] private Button _friendlyFireButton;

    [Header("Other teams")]
    [SerializeField] private TMP_Text _otherTeamsTitleText;
    [SerializeField] private TMP_Text _otherTeamsSummaryText;
    [SerializeField] private ScrollRect _otherTeamsScroll;
    [SerializeField] private RectTransform _otherTeamsContainer;
    [SerializeField] private TownRaidPreparationTeamBoxView _teamBoxPrefab;

    [Header("Footer")]
    [SerializeField] private Image _statusIcon;
    [SerializeField] private TMP_Text _statusText;
    [SerializeField] private TMP_Text _captionText;
    [SerializeField] private Button _leaveButton;
    [SerializeField] private Button _readyButton;
    [SerializeField] private Button _startButton;
    [SerializeField] private GameObject _waitingForHostRoot;

    [Header("Launch overlay")]
    // A dark veil over the content, never CanvasGroup alpha: a layered portrait (body plus equipment) faded graphic by
    // graphic lets the body show through its own armor.
    [SerializeField] private GameObject _dimOverlay;
    [SerializeField] private GameObject _launchOverlay;
    [SerializeField] private TMP_Text _launchTeamsText;
    [SerializeField] private TMP_Text _launchProgressText;
    [SerializeField] private RectTransform _launchBarFill;

    [Header("Connecting")]
    [SerializeField] private GameObject _connectingRoot;
    [SerializeField] private TMP_Text _connectingSubtitleText;
    [SerializeField] private RectTransform _connectingCardContainer;
    [SerializeField] private TownRaidPreparationMemberCardView _compactCardPrefab;
    [SerializeField] private Image[] _connectingIcons;
    [SerializeField] private TMP_Text[] _connectingTexts;
    [SerializeField] private RectTransform _connectingBarFill;

    [Header("Tooltip")]
    [SerializeField] private EquipmentTooltipView _tooltip;

    private readonly List<Image> _segments = new();
    private readonly List<TownRaidPreparationMemberCardView> _localCards = new();
    private readonly List<TownRaidPreparationTeamBoxView> _teamBoxes = new();
    private readonly List<TownRaidPreparationMemberCardView> _connectingCards = new();
    private TownRaidPreparationEquipmentHover _hoveredIcon;
    private bool _valid;
    private bool _initialized;

    public Button CopyButton => _copyButton;
    public Button CloseButton => _closeButton;
    public Button FriendlyFireButton => _friendlyFireButton;
    public Button LeaveButton => _leaveButton;
    public Button ReadyButton => _readyButton;
    public Button StartButton => _startButton;
    public TMP_Text StatusText => _statusText;
    public bool IsValid => _valid;

    private void Awake() => Initialize();

    // Idempotent: the panel is presented before its first activation when the preparation arrives while closed.
    private void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        _valid = _frame != null && _contentRoot != null && _contentGroup != null && _localTeamTitleText != null &&
            _otherTeamsTitleText != null && _captionText != null && _dimOverlay != null && _launchOverlay != null && _launchTeamsText != null &&
            _launchProgressText != null && _launchBarFill != null && _connectingRoot != null &&
            _connectingSubtitleText != null && _connectingCardContainer != null && _compactCardPrefab != null &&
            _connectingIcons != null && _connectingTexts != null && _connectingIcons.Length == _connectingTexts.Length &&
            _connectingIcons.Length >= 3 && _connectingBarFill != null &&
            _codeText != null && _copyButton != null && _closeButton != null && _hostCrown != null &&
            _hostNameText != null && _hostCaptionText != null && _readySummaryText != null &&
            _segmentContainer != null && _segmentTemplate != null && _capacityValueText != null &&
            _localTeamKindIcon != null && _localTeamKindText != null && _localCardContainer != null &&
            _localCardPrefab != null && _checklistIcons != null && _checklistTexts != null &&
            _checklistIcons.Length == _checklistTexts.Length && _checklistIcons.Length >= 4 &&
            _friendlyFireButton != null && _otherTeamsSummaryText != null && _otherTeamsScroll != null &&
            _otherTeamsContainer != null && _teamBoxPrefab != null && _statusIcon != null && _statusText != null &&
            _leaveButton != null && _readyButton != null && _startButton != null && _waitingForHostRoot != null &&
            _tooltip != null;
        if (!_valid)
        {
            Debug.LogError("TownRaidPreparationWaitingPanelView requires every serialized region reference, the four checklist rows, the dim and launch overlays, the three connecting rows and the tooltip.", this);
            return;
        }

        _hostCrown.sprite = TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Crown);
        _segmentTemplate.gameObject.SetActive(false);
    }

    private void OnDisable() => HideTooltip();

    /// <summary>Renders the whole Waiting-state panel for <paramref name="presentation"/>.</summary>
    public void Present(in TownRaidPreparationPresentation presentation, TownRaidPreparationFooterStatus status)
    {
        Initialize();
        if (!_valid) return;
        HideTooltip();

        _codeText.text = TownRaidPreparationPanelRules.FormatCode(presentation.Snapshot.RaidCode.Value);
        _hostNameText.text = TownRaidPreparationPanelRules.HostName(presentation);
        _hostCaptionText.text = TownRaidPreparationPanelRules.HostCaption(presentation.IsHost);

        int total = presentation.Members.Count;
        _readySummaryText.text = TownRaidPreparationPanelRules.ReadySummary(
            TownRaidPreparationPanelRules.ReadyCount(presentation), total);
        _capacityValueText.text = TownRaidPreparationPanelRules.CapacityText(total);
        PresentSegments(TownRaidPreparationPanelRules.ReadySegments(presentation));

        PresentTeams(presentation);
        PresentChecklist(presentation);
        PresentLaunchState(presentation);

        PresentFooter(status);
        _captionText.text = TownRaidPreparationFooterRules.CaptionFor(presentation);
        SetButtonLabel(_readyButton, TownRaidPreparationFooterRules.ReadyButtonLabel(presentation.LocalReady));
        _startButton.gameObject.SetActive(TownRaidPreparationFooterRules.ShowStartButton(presentation));
        _waitingForHostRoot.SetActive(TownRaidPreparationFooterRules.ShowWaitingForHost(presentation));
    }

    /// <summary>
    /// Locks and dims the panel while launching (the roster and checklist stay readable under a dark veil), lays the
    /// confirmation overlay over it and, once every member confirmed, swaps the whole window for the small "Conectando" view.
    /// </summary>
    private void PresentLaunchState(in TownRaidPreparationPresentation presentation)
    {
        bool launching = presentation.IsLaunching;
        bool connecting = TownRaidPreparationLaunchRules.IsConnecting(presentation);
        _frame.enabled = !connecting;
        _contentRoot.SetActive(!connecting);
        _contentGroup.alpha = 1f;
        _contentGroup.interactable = !launching;
        _contentGroup.blocksRaycasts = !launching;
        _localTeamTitleText.text = TownRaidPreparationLaunchRules.LocalTeamTitle(launching);
        _otherTeamsTitleText.text = TownRaidPreparationLaunchRules.OtherTeamsTitle(launching);
        _dimOverlay.SetActive(launching && !connecting);
        _launchOverlay.SetActive(launching && !connecting);
        _connectingRoot.SetActive(connecting);
        if (launching && !connecting) PresentLaunchOverlay(presentation);
        if (connecting) PresentConnecting(presentation);
    }

    private void PresentLaunchOverlay(in TownRaidPreparationPresentation presentation)
    {
        int total = presentation.Members.Count;
        int acknowledged = presentation.AcknowledgedCount;
        _launchTeamsText.text = TownRaidPreparationLaunchRules.TeamsFixedText(presentation.Teams.Count, total);
        _launchProgressText.text = TownRaidPreparationLaunchRules.ConfirmingText(acknowledged, total);
        SetBarFill(_launchBarFill, TownRaidPreparationLaunchRules.ProgressFraction(acknowledged, total));
    }

    private void PresentConnecting(in TownRaidPreparationPresentation presentation)
    {
        _connectingSubtitleText.text = TownRaidPreparationLaunchRules.ConnectingSubtitle(presentation);
        SetBarFill(_connectingBarFill, TownRaidPreparationLaunchRules.ProgressFraction(
            presentation.AcknowledgedCount, presentation.Members.Count));

        TownRaidPreparationChecklistItem[] items = TownRaidPreparationLaunchRules.ConnectingChecklist(presentation);
        for (int index = 0; index < _connectingTexts.Length; index++)
        {
            bool used = index < items.Length;
            _connectingTexts[index].gameObject.SetActive(used);
            _connectingIcons[index].gameObject.SetActive(used);
            if (!used) continue;

            Color tone = TownRaidPreparationTextStyle.ToneColor(items[index].Tone);
            _connectingTexts[index].text = items[index].Text;
            _connectingTexts[index].color = tone;
            _connectingIcons[index].sprite = TownRaidPreparationIcons.ForToneSprite(items[index].Tone);
            _connectingIcons[index].color = tone;
        }

        IReadOnlyList<TownRaidPreparationTeam> teams = presentation.Teams;
        int shown = 0;
        if (teams.Count > 0 && teams[0].ContainsLocal)
        {
            IReadOnlyList<TownRaidPreparationPresentation.Member> members = teams[0].Members;
            for (; shown < members.Count; shown++)
            {
                if (shown == _connectingCards.Count) _connectingCards.Add(Instantiate(_compactCardPrefab, _connectingCardContainer));
                _connectingCards[shown].gameObject.SetActive(true);
                _connectingCards[shown].PresentPortrait(members[shown]);
            }
        }

        for (int index = shown; index < _connectingCards.Count; index++)
        {
            _connectingCards[index].gameObject.SetActive(false);
        }
    }

    private static void SetBarFill(RectTransform fill, float fraction)
    {
        fill.anchorMin = Vector2.zero;
        fill.anchorMax = new Vector2(fraction, 1f);
        fill.offsetMin = Vector2.zero;
        fill.offsetMax = Vector2.zero;
    }

    /// <summary>Replaces only the footer status line (notices arrive without a new snapshot).</summary>
    public void PresentFooter(TownRaidPreparationFooterStatus status)
    {
        Initialize();
        if (!_valid) return;
        _statusText.text = status.Text ?? string.Empty;
        _statusText.color = TownRaidPreparationTextStyle.ToneColor(status.Tone);
        _statusIcon.sprite = TownRaidPreparationIcons.ForToneSprite(status.Tone);
        _statusIcon.color = TownRaidPreparationTextStyle.ToneColor(status.Tone);
    }

    public void HideTooltip()
    {
        _hoveredIcon = null;
        if (_tooltip != null) _tooltip.Hide();
    }

    private void PresentSegments(bool[] ready)
    {
        for (int index = 0; index < ready.Length; index++)
        {
            if (index == _segments.Count)
            {
                Image segment = Instantiate(_segmentTemplate, _segmentContainer);
                segment.name = "Segment";
                _segments.Add(segment);
            }

            _segments[index].gameObject.SetActive(true);
            _segments[index].color = TownRaidPreparationTextStyle.ToneColor(
                ready[index] ? TownRaidPreparationTone.Ready : TownRaidPreparationTone.Pending);
        }

        for (int index = ready.Length; index < _segments.Count; index++)
        {
            _segments[index].gameObject.SetActive(false);
        }
    }

    private void PresentTeams(in TownRaidPreparationPresentation presentation)
    {
        IReadOnlyList<TownRaidPreparationTeam> teams = presentation.Teams;
        int localTeamIndex = teams.Count > 0 && teams[0].ContainsLocal ? 0 : -1;

        _localTeamKindText.text = TownRaidPreparationPanelRules.LocalTeamKindLabel(presentation);
        _localTeamKindIcon.sprite = TownRaidPreparationIcons.ForTeamKind(
            localTeamIndex >= 0 ? teams[0].Kind : TownRaidPreparationTeamKind.Solo);
        int localCount = 0;
        if (localTeamIndex >= 0)
        {
            IReadOnlyList<TownRaidPreparationPresentation.Member> members = teams[0].Members;
            for (; localCount < members.Count; localCount++)
            {
                if (localCount == _localCards.Count)
                {
                    TownRaidPreparationMemberCardView card = Instantiate(_localCardPrefab, _localCardContainer);
                    card.EquipmentHoverStarted += OnEquipmentHoverStarted;
                    card.EquipmentHoverEnded += OnEquipmentHoverEnded;
                    _localCards.Add(card);
                }

                _localCards[localCount].gameObject.SetActive(true);
                _localCards[localCount].Present(members[localCount]);
            }
        }

        for (int index = localCount; index < _localCards.Count; index++)
        {
            _localCards[index].gameObject.SetActive(false);
        }

        _otherTeamsSummaryText.text = TownRaidPreparationPanelRules.OtherTeamsSummary(presentation);
        int box = 0;
        for (int index = 0; index < teams.Count; index++)
        {
            if (index == localTeamIndex) continue;
            if (box == _teamBoxes.Count)
            {
                TownRaidPreparationTeamBoxView created = Instantiate(_teamBoxPrefab, _otherTeamsContainer);
                created.EquipmentHoverStarted += OnEquipmentHoverStarted;
                created.EquipmentHoverEnded += OnEquipmentHoverEnded;
                _teamBoxes.Add(created);
            }

            _teamBoxes[box].gameObject.SetActive(true);
            _teamBoxes[box].Present(teams[index]);
            box++;
        }

        for (int index = box; index < _teamBoxes.Count; index++)
        {
            _teamBoxes[index].gameObject.SetActive(false);
        }
    }

    private void PresentChecklist(in TownRaidPreparationPresentation presentation)
    {
        TownRaidPreparationChecklistItem[] items = TownRaidPreparationChecklistRules.Build(presentation);
        for (int index = 0; index < _checklistTexts.Length; index++)
        {
            bool used = index < items.Length;
            _checklistTexts[index].gameObject.SetActive(used);
            _checklistIcons[index].gameObject.SetActive(used);
            if (!used) continue;

            Color tone = TownRaidPreparationTextStyle.ToneColor(items[index].Tone);
            _checklistTexts[index].text = items[index].Text;
            _checklistIcons[index].sprite = TownRaidPreparationIcons.ForToneSprite(items[index].Tone);
            _checklistIcons[index].color = tone;
        }

        _friendlyFireButton.gameObject.SetActive(TownRaidPreparationChecklistRules.ShowFriendlyFireChange(presentation));
    }

    private void OnEquipmentHoverStarted(TownRaidPreparationEquipmentHover hover)
    {
        if (hover == null || hover.Definition == null || _tooltip == null) return;
        _hoveredIcon = hover;
        // Prepared snapshots carry templates, not instances or confirmed attributes: the shared builder shows the
        // definition only and never substitutes the local character's values.
        _tooltip.Show(EquipmentTooltipPresentationBuilder.Build(hover.Definition), hover.Anchor);
    }

    private void OnEquipmentHoverEnded(TownRaidPreparationEquipmentHover hover)
    {
        if (_hoveredIcon == hover) HideTooltip();
    }

    private void OnDestroy()
    {
        for (int index = 0; index < _localCards.Count; index++)
        {
            if (_localCards[index] == null) continue;
            _localCards[index].EquipmentHoverStarted -= OnEquipmentHoverStarted;
            _localCards[index].EquipmentHoverEnded -= OnEquipmentHoverEnded;
        }

        for (int index = 0; index < _teamBoxes.Count; index++)
        {
            if (_teamBoxes[index] == null) continue;
            _teamBoxes[index].EquipmentHoverStarted -= OnEquipmentHoverStarted;
            _teamBoxes[index].EquipmentHoverEnded -= OnEquipmentHoverEnded;
        }
    }

    private static void SetButtonLabel(Button button, string text)
    {
        TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
        if (label != null) label.text = text;
    }
}
