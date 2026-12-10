using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Authored view of the Dungeon socket Altar panel (TASK-349 S7, <c>Assets/Prefabs/UI/SocketAltarPanel.prefab</c>). It owns no state and no
/// rule: <see cref="Present"/> maps the <see cref="SocketAltarSession"/> to visuals and the buttons raise intentions that the presenter
/// forwards to the session. The ritual progress is a fill the presenter updates each frame from the Altar's replicated timer.
/// </summary>
[DisallowMultipleComponent]
public sealed class SocketAltarPanelView : MonoBehaviour
{
    [SerializeField] private GameObject _root;
    [SerializeField] private TMP_Text _title;
    [SerializeField] private TMP_Text _targetHeader;
    [SerializeField] private TMP_Text _paymentHeader;
    [SerializeField] private TMP_Text _targetEmpty;
    [SerializeField] private RectTransform _targetListRoot;
    [SerializeField] private RectTransform _sacrificeListRoot;
    [Tooltip("Inactive button with a TMP_Text child and a background Image: copied for every row of both lists.")]
    [SerializeField] private Button _rowTemplate;
    [SerializeField] private Button _materialsTab;
    [SerializeField] private Image _materialsTabImage;
    [SerializeField] private TMP_Text _materialsTabLabel;
    [SerializeField] private Button _sacrificeTab;
    [SerializeField] private Image _sacrificeTabImage;
    [SerializeField] private TMP_Text _sacrificeTabLabel;
    [SerializeField] private GameObject _materialsGroup;
    [SerializeField] private TMP_Text _fragmentsText;
    [SerializeField] private TMP_Text _attunementGemsText;
    [SerializeField] private GameObject _sacrificeGroup;
    [SerializeField] private TMP_Text _sacrificeHeader;
    [SerializeField] private TMP_Text _sacrificeEmpty;
    [SerializeField] private GameObject _warning;
    [SerializeField] private TMP_Text _warningText;
    [SerializeField] private TMP_Text _verdictText;
    [SerializeField] private TMP_Text _statusText;
    [SerializeField] private GameObject _progressRoot;
    [SerializeField] private Image _progressFill;
    [SerializeField] private TMP_Text _progressLabel;
    [SerializeField] private Button _confirmButton;
    [SerializeField] private TMP_Text _confirmLabel;
    [SerializeField] private Button _cancelRitualButton;
    [SerializeField] private TMP_Text _cancelRitualLabel;
    [SerializeField] private Button _closeButton;
    [SerializeField] private TMP_Text _closeLabel;

    private sealed class Row
    {
        public Button Button;
        public Image Background;
        public TMP_Text Label;
    }

    /// <summary>Tint over the sprite of the selected row or tab: a warm light that reads against the plain grey of the others.</summary>
    private static readonly Color SelectedBackground = new(1f, 0.84f, 0.52f, 1f);
    private static readonly Color PlainBackground = new(1f, 1f, 1f, 0.95f);

    private readonly List<Row> _targetRows = new();
    private readonly List<Row> _sacrificeRows = new();
    private readonly System.Text.StringBuilder _builder = new();

    /// <summary>The player picked the piece at this index of <see cref="SocketAltarSession.Targets"/>.</summary>
    public event Action<int> TargetSelected;
    public event Action<SocketAltarPaymentKind> PaymentSelected;
    /// <summary>The player picked the piece at this index of <see cref="SocketAltarSession.Sacrifices"/>.</summary>
    public event Action<int> SacrificeSelected;
    public event Action ConfirmRequested;
    public event Action CancelRitualRequested;
    public event Action CloseRequested;

    public bool IsOpen => _root != null && _root.activeSelf;

    private void Awake()
    {
        _confirmButton?.onClick.AddListener(OnConfirm);
        _cancelRitualButton?.onClick.AddListener(OnCancelRitual);
        _closeButton?.onClick.AddListener(OnClose);
        _materialsTab?.onClick.AddListener(OnMaterialsTab);
        _sacrificeTab?.onClick.AddListener(OnSacrificeTab);
        if (_rowTemplate != null) _rowTemplate.gameObject.SetActive(false);
        SetText(_title, SocketAltarText.Title);
        SetText(_targetHeader, SocketAltarText.TargetHeader);
        SetText(_paymentHeader, SocketAltarText.PaymentHeader);
        SetText(_materialsTabLabel, SocketAltarText.Payment(SocketAltarPaymentKind.Materials));
        SetText(_sacrificeTabLabel, SocketAltarText.Payment(SocketAltarPaymentKind.Sacrifice));
        SetText(_sacrificeHeader, SocketAltarText.SacrificeHeader);
        SetText(_warningText, SocketAltarText.SacrificeWarning);
        SetText(_confirmLabel, SocketAltarText.ConfirmLabel);
        SetText(_cancelRitualLabel, SocketAltarText.CancelRitualLabel);
        SetText(_closeLabel, SocketAltarText.CloseLabel);
        SetText(_targetEmpty, SocketAltarText.NoPieces);
        SetText(_sacrificeEmpty, SocketAltarText.NoSacrifices);
        _root?.SetActive(false);
    }

    private void OnDestroy()
    {
        _confirmButton?.onClick.RemoveListener(OnConfirm);
        _cancelRitualButton?.onClick.RemoveListener(OnCancelRitual);
        _closeButton?.onClick.RemoveListener(OnClose);
        _materialsTab?.onClick.RemoveListener(OnMaterialsTab);
        _sacrificeTab?.onClick.RemoveListener(OnSacrificeTab);
    }

    public void Hide() => _root?.SetActive(false);

    /// <summary>The fill of the ritual progress indicator, from the Altar's replicated timer. Called every frame during the ritual.</summary>
    public void SetProgress(float progress)
    {
        if (_progressFill != null) _progressFill.fillAmount = Mathf.Clamp01(progress);
    }

    /// <summary>Maps the session to the panel. Called when the session changes, never every frame.</summary>
    public void Present(SocketAltarSession session)
    {
        if (_root == null) return;
        if (session == null || !session.IsOpen)
        {
            _root.SetActive(false);
            return;
        }

        _root.SetActive(true);
        bool selecting = session.Stage == SocketAltarStage.Selecting;
        bool inRitual = session.Stage == SocketAltarStage.Ritual;
        bool requesting = session.Stage == SocketAltarStage.Requesting;

        PresentTargets(session, selecting);
        PresentPayment(session, selecting);

        string altarStatus = session.AltarStatus;
        string status = altarStatus.Length > 0 ? altarStatus : session.Message;
        SetText(_statusText, status ?? string.Empty);
        if (_statusText != null) _statusText.color = UpgradeUiPalette.Warning;

        // During the ritual the progress label says it; the verdict line is only for the selection.
        SetText(_verdictText, inRitual || requesting ? string.Empty : session.Verdict);
        SetText(_progressLabel, inRitual ? SocketAltarText.RitualInProgress : SocketAltarText.RequestingRitual);
        if (_verdictText != null)
            _verdictText.color = session.CanConfirm ? UpgradeUiPalette.Positive
                : selecting && session.VerdictFailure != SocketAltarFailure.None ? UpgradeUiPalette.Negative
                : UpgradeUiPalette.Muted;

        _progressRoot?.SetActive(inRitual || requesting);
        if (!inRitual) SetProgress(0f);
        if (_confirmButton != null)
        {
            _confirmButton.gameObject.SetActive(!inRitual && !requesting);
            _confirmButton.interactable = session.CanConfirm;
        }

        _cancelRitualButton?.gameObject.SetActive(inRitual || requesting);
    }

    private void PresentTargets(SocketAltarSession session, bool selecting)
    {
        IReadOnlyList<SocketAltarTarget> targets = session.Targets;
        EnsureRows(_targetRows, _targetListRoot, targets.Count, OnTargetClicked);
        SetActive(_targetEmpty, targets.Count == 0);
        for (int index = 0; index < _targetRows.Count; index++)
        {
            Row row = _targetRows[index];
            row.Button.gameObject.SetActive(index < targets.Count);
            if (index >= targets.Count) continue;
            SocketAltarTarget target = targets[index];
            bool selected = index == session.SelectedTargetIndex;
            row.Button.interactable = selecting && target.IsSelectable;
            row.Background.color = selected ? SelectedBackground : PlainBackground;
            row.Label.text = TargetLabel(target);
            row.Label.color = target.IsSelectable ? UpgradeUiPalette.Text : UpgradeUiPalette.Muted;
        }
    }

    private void PresentPayment(SocketAltarSession session, bool selecting)
    {
        bool materials = session.Payment == SocketAltarPaymentKind.Materials;
        if (_materialsTabImage != null) _materialsTabImage.color = materials ? SelectedBackground : PlainBackground;
        if (_sacrificeTabImage != null) _sacrificeTabImage.color = !materials ? SelectedBackground : PlainBackground;
        if (_materialsTab != null) _materialsTab.interactable = selecting;
        if (_sacrificeTab != null) _sacrificeTab.interactable = selecting;
        _materialsGroup?.SetActive(materials);
        _sacrificeGroup?.SetActive(!materials);

        if (materials)
        {
            SocketAltarMaterials owned = session.Materials;
            bool isShort = session.HasTarget && session.VerdictFailure == SocketAltarFailure.InsufficientMaterials;
            SetText(_fragmentsText, SocketAltarText.MaterialLine(SocketAltarText.FragmentsLabel, owned.FragmentsOwned, owned.FragmentsRequired));
            SetText(_attunementGemsText,
                SocketAltarText.MaterialLine(SocketAltarText.AttunementGemsLabel, owned.AttunementGemsOwned, owned.AttunementGemsRequired));
            Color tint = !session.HasTarget ? UpgradeUiPalette.Muted : isShort ? UpgradeUiPalette.Negative : UpgradeUiPalette.Positive;
            if (_fragmentsText != null) _fragmentsText.color = tint;
            if (_attunementGemsText != null) _attunementGemsText.color = tint;
            return;
        }

        IReadOnlyList<SocketAltarSacrificeOption> options = session.Sacrifices;
        EnsureRows(_sacrificeRows, _sacrificeListRoot, options.Count, OnSacrificeClicked);
        SetActive(_sacrificeEmpty, options.Count == 0);
        for (int index = 0; index < _sacrificeRows.Count; index++)
        {
            Row row = _sacrificeRows[index];
            row.Button.gameObject.SetActive(index < options.Count);
            if (index >= options.Count) continue;
            SocketAltarSacrificeOption option = options[index];
            row.Button.interactable = selecting && option.IsSelectable;
            row.Background.color = index == session.SelectedSacrificeIndex ? SelectedBackground : PlainBackground;
            row.Label.text = SacrificeLabel(option);
            row.Label.color = option.IsSelectable ? UpgradeUiPalette.Text : UpgradeUiPalette.Muted;
        }

        _warning?.SetActive(session.ShowsSacrificeWarning);
    }

    private string TargetLabel(in SocketAltarTarget target)
    {
        _builder.Clear();
        _builder.Append(target.Name).Append("  <size=70%>").Append(target.IsEquipped ? SocketAltarText.EquippedLabel : SocketAltarText.BackpackLabel)
            .Append("  |  ").Append(SocketAltarText.SocketsLine(target.SocketCount, target.MaximumSockets)).Append("</size>\n<size=70%>");
        if (target.IsSelectable) _builder.Append(SocketAltarText.CostLine(target.NextCost));
        else _builder.Append("<color=#").Append(UpgradeUiPalette.RichHex(UpgradeUiPalette.Warning)).Append('>').Append(target.UnavailableReason).Append("</color>");
        return _builder.Append("</size>").ToString();
    }

    private string SacrificeLabel(in SocketAltarSacrificeOption option)
    {
        _builder.Clear();
        _builder.Append(option.Name).Append("\n<size=70%>").Append(SocketAltarText.ValueLine(option.Value, option.MinimumValue));
        if (!option.IsSelectable)
            _builder.Append("  |  <color=#").Append(UpgradeUiPalette.RichHex(UpgradeUiPalette.Warning)).Append('>').Append(option.UnavailableReason).Append("</color>");
        return _builder.Append("</size>").ToString();
    }

    /// <summary>Grows a pool of rows to <paramref name="count"/>; rows are never destroyed, only hidden, so a rebuild allocates nothing.</summary>
    private void EnsureRows(List<Row> rows, RectTransform parent, int count, Action<int> clicked)
    {
        if (_rowTemplate == null || parent == null) return;
        while (rows.Count < count)
        {
            int index = rows.Count;
            Button button = Instantiate(_rowTemplate, parent, false);
            button.gameObject.name = $"Row{index}";
            button.onClick.AddListener(() => clicked(index));
            rows.Add(new Row
            {
                Button = button,
                Background = button.targetGraphic as Image ?? button.GetComponent<Image>(),
                Label = button.GetComponentInChildren<TMP_Text>(true)
            });
        }
    }

    private void OnTargetClicked(int index) => TargetSelected?.Invoke(index);
    private void OnSacrificeClicked(int index) => SacrificeSelected?.Invoke(index);
    private void OnMaterialsTab() => PaymentSelected?.Invoke(SocketAltarPaymentKind.Materials);
    private void OnSacrificeTab() => PaymentSelected?.Invoke(SocketAltarPaymentKind.Sacrifice);
    private void OnConfirm() => ConfirmRequested?.Invoke();
    private void OnCancelRitual() => CancelRitualRequested?.Invoke();
    private void OnClose() => CloseRequested?.Invoke();

    private static void SetText(TMP_Text text, string value)
    {
        if (text != null && !string.Equals(text.text, value, StringComparison.Ordinal)) text.text = value;
    }

    private static void SetActive(TMP_Text text, bool active)
    {
        if (text != null && text.gameObject.activeSelf != active) text.gameObject.SetActive(active);
    }
}
