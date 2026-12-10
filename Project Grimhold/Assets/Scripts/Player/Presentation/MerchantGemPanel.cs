using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Gemas tab of the Arcanist (fusion, extraction) and the Blacksmith (gem removal) (TASK-347). Renders
/// <see cref="MerchantGemViewModel"/> and forwards clicks to <see cref="IMerchantGemIntentions"/>; it holds no services,
/// rules or prices. The primary button asks for the operation, then confirms it explicitly, or resends an unconfirmed one
/// (Doc 25 section 12). Every state it draws comes from the view model.
/// </summary>
[DisallowMultipleComponent]
public sealed class MerchantGemPanel : MonoBehaviour
{
    [Header("Targets")]
    [SerializeField] private Transform _rowContainer;
    [SerializeField] private MerchantUpgradeRowView _rowTemplate;
    [Tooltip("Shared inventory tooltip authored in this prefab; shows the item name and detail lines on slot hover.")]
    [SerializeField] private EquipmentTooltipView _tooltipView;

    [Header("Selection")]
    [SerializeField] private GameObject _selectionContent;
    [SerializeField] private TMP_Text _selectedTitleText;
    [SerializeField] private TMP_Text _selectedSubtitleText;
    [SerializeField] private GameObject _equippedTag;
    [SerializeField] private Button[] _operationButtons = new Button[2];
    [SerializeField] private TMP_Text[] _operationLabels = new TMP_Text[2];
    [SerializeField] private Image[] _operationHighlights = new Image[2];

    [Header("Preview")]
    [SerializeField] private TMP_Text _previewText;
    [Tooltip("One line per resource, colored by what the player can afford.")]
    [SerializeField] private GameObject _costsSection;
    [SerializeField] private TMP_Text _costsText;
    [SerializeField] private GameObject _blockReasonBox;
    [SerializeField] private TMP_Text _blockReasonText;

    [Header("Actions")]
    [SerializeField] private TMP_Text _messageText;
    [SerializeField] private Image _messageBackground;
    [SerializeField] private Button _confirmButton;
    [SerializeField] private TMP_Text _confirmLabel;
    [SerializeField] private Button _cancelButton;

    private const string ColumnTag = "<pos=46%>";
    private const string OwnedTag = "<pos=70%>";

    private readonly List<MerchantUpgradeRowView> _rows = new List<MerchantUpgradeRowView>();
    private readonly StringBuilder _builder = new StringBuilder(128);
    private IMerchantGemIntentions _intentions;
    private MerchantGemViewModel _model = MerchantGemViewModel.Empty;

    private void Awake()
    {
        if (_rowTemplate != null) _rowTemplate.gameObject.SetActive(false);
        // The tooltip footer sits beside Gold prices here: it is the ObjectValue, never a price.
        if (_tooltipView != null) _tooltipView.ValueLabel = EquipmentTooltipView.ObjectValueLabel;
        if (_confirmButton != null) _confirmButton.onClick.AddListener(OnPrimaryClicked);
        if (_cancelButton != null) _cancelButton.onClick.AddListener(OnCancelClicked);
        for (int i = 0; i < _operationButtons.Length; i++)
        {
            int index = i;
            if (_operationButtons[i] != null) _operationButtons[i].onClick.AddListener(() => OnModeClicked(index));
        }
    }

    private void OnDestroy()
    {
        Unbind();
        if (_confirmButton != null) _confirmButton.onClick.RemoveListener(OnPrimaryClicked);
        if (_cancelButton != null) _cancelButton.onClick.RemoveListener(OnCancelClicked);
        foreach (Button button in _operationButtons) if (button != null) button.onClick.RemoveAllListeners();
    }

    public void Bind(IMerchantGemIntentions intentions)
    {
        Unbind();
        _intentions = intentions;
        if (_intentions != null) _intentions.Changed += Present;
        Present(_intentions?.Current ?? MerchantGemViewModel.Empty);
    }

    public void Unbind()
    {
        if (_intentions != null) _intentions.Changed -= Present;
        _intentions = null;
    }

    public void Present(MerchantGemViewModel model)
    {
        _model = model ?? MerchantGemViewModel.Empty;
        RenderRows();
        RenderSelection();
        RenderFeedback();
        RenderActions();
    }

    private void RenderRows()
    {
        if (_rowContainer == null || _rowTemplate == null) return;
        IReadOnlyList<MerchantUpgradeRowViewModel> rows = _model.Rows;
        while (_rows.Count > rows.Count)
        {
            Destroy(_rows[_rows.Count - 1].gameObject);
            _rows.RemoveAt(_rows.Count - 1);
        }
        while (_rows.Count < rows.Count)
        {
            MerchantUpgradeRowView row = Instantiate(_rowTemplate, _rowContainer);
            int index = _rows.Count;
            row.Button.onClick.AddListener(() => _intentions?.SelectItem(index));
            row.TooltipRequested += ShowTooltip;
            row.TooltipDismissRequested += HideTooltip;
            row.gameObject.SetActive(true);
            _rows.Add(row);
        }
        for (int i = 0; i < rows.Count; i++)
        {
            _rows[i].Show(rows[i]);
            _rows[i].Button.interactable = !_model.IsPending;
        }
    }

    private void ShowTooltip(EquipmentTooltipPresentation presentation, RectTransform anchor)
    {
        if (_tooltipView != null) _tooltipView.Show(presentation, anchor);
    }

    private void HideTooltip(RectTransform anchor)
    {
        if (_tooltipView != null && _tooltipView.CurrentAnchor == anchor) _tooltipView.Hide();
    }

    private void RenderSelection()
    {
        if (_selectionContent != null) _selectionContent.SetActive(true);
        SetText(_selectedTitleText, _model.Title);
        SetText(_selectedSubtitleText, _model.Subtitle);
        if (_equippedTag != null) _equippedTag.SetActive(_model.SelectedIsEquipped);

        for (int i = 0; i < _operationButtons.Length; i++)
        {
            Button button = _operationButtons[i];
            if (button == null) continue;
            bool visible = i < _model.Modes.Count;
            button.gameObject.SetActive(visible);
            if (!visible) continue;
            MerchantGemViewModel.Mode mode = _model.Modes[i];
            TMP_Text label = i < _operationLabels.Length ? _operationLabels[i] : null;
            SetText(label, mode.Label);
            if (label != null) label.color = mode.IsSelected ? UpgradeUiPalette.Accent : UpgradeUiPalette.Text;
            Image highlight = i < _operationHighlights.Length ? _operationHighlights[i] : null;
            if (highlight != null) highlight.color = mode.IsSelected ? UpgradeUiPalette.SelectedHighlight : UpgradeUiPalette.NoHighlight;
            button.interactable = !_model.IsPending && !_model.IsConfirming;
        }

        SetText(_previewText, _model.PreviewText);
        if (_costsSection != null) _costsSection.SetActive(_model.Costs.Count > 0);
        SetText(_costsText, CostsRichText());
        if (_blockReasonBox != null) _blockReasonBox.SetActive(_model.HasBlockReason);
        SetText(_blockReasonText, _model.BlockReason);
    }

    private void RenderFeedback()
    {
        SetText(_messageText, _model.Message);
        if (_messageText != null) _messageText.color = UpgradeUiPalette.ForFeedback(_model.Feedback);
        if (_messageBackground != null) _messageBackground.color = UpgradeUiPalette.FeedbackPlate(_model.Feedback);
    }

    private void RenderActions()
    {
        SetText(_confirmLabel, _model.PrimaryLabel);
        if (_confirmLabel != null) _confirmLabel.color = _model.CanPrimary ? UpgradeUiPalette.Text : UpgradeUiPalette.Muted;
        if (_confirmButton != null) _confirmButton.interactable = _model.CanPrimary;
        if (_cancelButton != null) _cancelButton.interactable = _model.CanCancel;
    }

    private string CostsRichText()
    {
        _builder.Clear();
        foreach (UpgradeCostLine line in _model.Costs)
        {
            if (_builder.Length > 0) _builder.Append('\n');
            Color tone = UpgradeUiPalette.ForAffordability(line.Affordable);
            _builder.Append(Colored(tone, line.Label)).Append(ColumnTag).Append(Colored(tone, line.Required.ToString()))
                .Append(OwnedTag).Append(Colored(tone, $"tienes {line.Owned}"));
            if (line.Note.Length > 0) _builder.Append("\n<size=80%>").Append(Colored(UpgradeUiPalette.Muted, line.Note)).Append("</size>");
        }
        return _builder.ToString();
    }

    private static string Colored(Color color, string text) => $"<color=#{UpgradeUiPalette.RichHex(color)}>{text}</color>";

    private void OnModeClicked(int index)
    {
        if (index < _model.Modes.Count) _intentions?.SelectMode(_model.Modes[index].Operation);
    }

    private void OnPrimaryClicked() => _ = _intentions?.PrimaryAsync();

    private void OnCancelClicked() => _intentions?.Cancel();

    private static void SetText(TMP_Text text, string value)
    {
        if (text != null) text.text = value ?? string.Empty;
    }
}
