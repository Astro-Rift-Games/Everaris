using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Mejoras tab of the Blacksmith and Arcanist (TASK-303). Renders <see cref="MerchantUpgradeViewModel"/> and
/// forwards clicks to <see cref="IMerchantUpgradeIntentions"/>; it holds no services, rules or prices.
/// Blocked operations stay selectable so their reason is visible; only Confirm is gated (Doc 23 §§9.4, 11).
/// Every state it draws (availability, changed values, affordability, feedback kind) comes from the view model.
/// </summary>
[DisallowMultipleComponent]
public sealed class MerchantUpgradePanel : MonoBehaviour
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
    [SerializeField] private TMP_Text[] _operationBadges = new TMP_Text[2];
    [SerializeField] private Image[] _operationHighlights = new Image[2];

    [Header("Preview")]
    [Tooltip("Before -> after block; changed values are highlighted.")]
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

    public const string EmptyMessage = "Selecciona un objeto equipado o del Inventario para ver sus mejoras.";
    private const string ColumnTag = "<pos=46%>";
    private const string OwnedTag = "<pos=70%>";

    private readonly List<MerchantUpgradeRowView> _rows = new List<MerchantUpgradeRowView>();
    private readonly StringBuilder _builder = new StringBuilder(256);
    private IMerchantUpgradeIntentions _intentions;
    private MerchantUpgradeViewModel _model = MerchantUpgradeViewModel.Empty;

    private void Awake()
    {
        if (_rowTemplate != null) _rowTemplate.gameObject.SetActive(false);
        // The tooltip footer sits beside Gold prices here: it is the ObjectValue, never a price.
        if (_tooltipView != null) _tooltipView.ValueLabel = EquipmentTooltipView.ObjectValueLabel;
        if (_confirmButton != null) _confirmButton.onClick.AddListener(OnConfirmClicked);
        if (_cancelButton != null) _cancelButton.onClick.AddListener(OnCancelClicked);
        for (int i = 0; i < _operationButtons.Length; i++)
        {
            int index = i;
            if (_operationButtons[i] != null) _operationButtons[i].onClick.AddListener(() => OnOperationClicked(index));
        }
    }

    private void OnDestroy()
    {
        Unbind();
        if (_confirmButton != null) _confirmButton.onClick.RemoveListener(OnConfirmClicked);
        if (_cancelButton != null) _cancelButton.onClick.RemoveListener(OnCancelClicked);
        foreach (Button button in _operationButtons) if (button != null) button.onClick.RemoveAllListeners();
    }

    public void Bind(IMerchantUpgradeIntentions intentions)
    {
        Unbind();
        _intentions = intentions;
        if (_intentions != null) _intentions.Changed += Present;
        Present(_intentions?.Current ?? MerchantUpgradeViewModel.Empty);
    }

    public void Unbind()
    {
        if (_intentions != null) _intentions.Changed -= Present;
        _intentions = null;
    }

    public void Present(MerchantUpgradeViewModel model)
    {
        _model = model ?? MerchantUpgradeViewModel.Empty;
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
            row.Button.onClick.AddListener(() => _intentions?.SelectTarget(index));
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
        bool hasSelection = _model.HasSelection;
        MerchantUpgradeDetailViewModel detail = _model.Detail;
        if (_selectionContent != null) _selectionContent.SetActive(hasSelection);
        SetText(_selectedTitleText, hasSelection ? detail.Name : string.Empty);
        SetText(_selectedSubtitleText, hasSelection ? detail.Subtitle : string.Empty);
        if (_equippedTag != null) _equippedTag.SetActive(hasSelection && detail.IsEquipped);

        for (int i = 0; i < _operationButtons.Length; i++)
        {
            Button button = _operationButtons[i];
            if (button == null) continue;
            bool visible = i < _model.Operations.Count;
            button.gameObject.SetActive(visible);
            if (!visible) continue;
            TownUpgradeOperationViewModel operation = _model.Operations[i];
            bool selected = operation.Operation == _model.SelectedOperation;
            TMP_Text label = i < _operationLabels.Length ? _operationLabels[i] : null;
            SetText(label, operation.Label);
            if (label != null) label.color = selected ? UpgradeUiPalette.Accent : operation.Enabled ? UpgradeUiPalette.Text : UpgradeUiPalette.Muted;
            TMP_Text badge = i < _operationBadges.Length ? _operationBadges[i] : null;
            SetText(badge, operation.StatusLabel);
            if (badge != null) badge.color = UpgradeUiPalette.Negative;
            Image highlight = i < _operationHighlights.Length ? _operationHighlights[i] : null;
            if (highlight != null) highlight.color = selected ? UpgradeUiPalette.SelectedHighlight : UpgradeUiPalette.NoHighlight;
            button.interactable = !_model.IsPending;
        }

        SetText(_previewText, hasSelection ? ChangesRichText(detail) : string.Empty);
        if (_costsSection != null) _costsSection.SetActive(hasSelection && detail.Costs.Count > 0);
        SetText(_costsText, hasSelection ? CostsRichText(detail) : string.Empty);
        if (_blockReasonBox != null) _blockReasonBox.SetActive(hasSelection && detail.HasBlockReason);
        SetText(_blockReasonText, detail.BlockReason);
    }

    private void RenderFeedback()
    {
        UpgradeFeedbackKind kind = _model.Feedback;
        string message = _model.Message;
        if (string.IsNullOrEmpty(message) && !_model.HasSelection)
        {
            kind = UpgradeFeedbackKind.Info;
            message = EmptyMessage;
        }
        SetText(_messageText, message);
        if (_messageText != null) _messageText.color = UpgradeUiPalette.ForFeedback(kind);
        if (_messageBackground != null) _messageBackground.color = UpgradeUiPalette.FeedbackPlate(kind);
    }

    private void RenderActions()
    {
        SetText(_confirmLabel, _model.Detail.ConfirmLabel);
        if (_confirmLabel != null) _confirmLabel.color = _model.CanConfirm ? UpgradeUiPalette.Text : UpgradeUiPalette.Muted;
        if (_confirmButton != null) _confirmButton.interactable = _model.CanConfirm;
        if (_cancelButton != null) _cancelButton.interactable = _model.HasSelection && !_model.IsPending;
    }

    private string ChangesRichText(MerchantUpgradeDetailViewModel detail)
    {
        _builder.Clear();
        foreach (UpgradeChangeLine line in detail.Changes)
        {
            if (_builder.Length > 0) _builder.Append('\n');
            _builder.Append(Colored(UpgradeUiPalette.Muted, line.Label)).Append(ColumnTag);
            if (!line.HasProjection) _builder.Append(line.Current);
            else if (line.Changed) _builder.Append(line.Current).Append(" → ").Append(Colored(UpgradeUiPalette.Accent, line.Projected));
            else _builder.Append(line.Current).Append(" → ").Append(line.Projected);
        }
        return _builder.ToString();
    }

    private string CostsRichText(MerchantUpgradeDetailViewModel detail)
    {
        _builder.Clear();
        foreach (UpgradeCostLine line in detail.Costs)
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

    private void OnOperationClicked(int index)
    {
        if (index < _model.Operations.Count) _intentions?.SelectOperation(_model.Operations[index].Operation);
    }

    private void OnConfirmClicked() => _ = _intentions?.ConfirmAsync();

    private void OnCancelClicked() => _intentions?.Cancel();

    private static void SetText(TMP_Text text, string value)
    {
        if (text != null) text.text = value ?? string.Empty;
    }
}
