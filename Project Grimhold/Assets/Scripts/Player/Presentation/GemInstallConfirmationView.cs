using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Authored screen-local gem socketing modal (Doc 25 section 12: preview and explicit confirmation of an irreversible change).
/// It owns no inventory state: a session produces a <see cref="GemInstallViewModel"/> and this view only maps it to visuals. The
/// modal stays open through the confirmed request and the outcome, and closes when the player dismisses the result.
/// </summary>
[DisallowMultipleComponent]
public sealed class GemInstallConfirmationView : MonoBehaviour
{
    [SerializeField] private GameObject _root;
    /// <summary>The feedback line: the outcome of the install, in the plate below the blocks.</summary>
    [SerializeField] private TMP_Text _message;
    [SerializeField] private Image _feedbackPlate;
    [SerializeField] private Button _confirmButton;
    [SerializeField] private Button _cancelButton;
    [SerializeField] private Button _closeButton;
    [SerializeField] private TMP_Text _confirmLabel;
    [SerializeField] private TMP_Text _closeLabel;
    [SerializeField] private GameObject _summary;
    [SerializeField] private TMP_Text _gemName;
    [SerializeField] private TMP_Text _gemCategory;
    [SerializeField] private TMP_Text _pieceName;
    [SerializeField] private TMP_Text _sockets;
    [SerializeField] private GameObject _warning;
    [SerializeField] private TMP_Text _warningText;
    [SerializeField] private Image _warningPlate;

    private GemInstallStage _stage;

    public event Action ConfirmRequested;
    public event Action CancelRequested;
    /// <summary>The player dismissed the outcome; distinct from cancel, which only exists before confirming.</summary>
    public event Action CloseRequested;
    public bool IsOpen => _root != null && _root.activeSelf;

    private void Awake()
    {
        _confirmButton?.onClick.AddListener(OnConfirm);
        _cancelButton?.onClick.AddListener(OnCancel);
        _closeButton?.onClick.AddListener(OnClose);
        _root?.SetActive(false);
    }

    private void OnDestroy()
    {
        _confirmButton?.onClick.RemoveListener(OnConfirm);
        _cancelButton?.onClick.RemoveListener(OnCancel);
        _closeButton?.onClick.RemoveListener(OnClose);
    }

    private void OnConfirm() => ConfirmRequested?.Invoke();
    private void OnCancel() => CancelRequested?.Invoke();
    private void OnClose() => CloseRequested?.Invoke();

    public void Present(TownGemInstallSession session) => Apply(session?.ViewModel);

    /// <summary>Raid socketing (TASK-344 T6b): the same modal for a <see cref="RaidGemSocketSession"/>.</summary>
    public void PresentRaid(RaidGemSocketSession session) => Apply(session?.ViewModel);

    /// <summary>Maps one view model to the modal; a null model hides it.</summary>
    public void Apply(GemInstallViewModel model)
    {
        if (_root == null || _message == null || _confirmButton == null || _cancelButton == null) return;
        model ??= GemInstallViewModel.Hidden;
        GemInstallStage previous = _stage;
        _stage = model.Stage;
        _root.SetActive(model.IsVisible);
        if (!model.IsVisible) return;

        PresentBlocks(model);
        PresentButtons(model);
        PresentFeedback(model);
        if (model.Stage != previous) FocusSafeButton(model);
    }

    private void PresentBlocks(GemInstallViewModel model)
    {
        _summary?.SetActive(model.HasPreview);
        _warning?.SetActive(model.ShowWarning);
        if (_warningText != null)
        {
            _warningText.text = model.WarningText;
            _warningText.color = UpgradeUiPalette.Warning;
        }
        if (_warningPlate != null) _warningPlate.color = UpgradeUiPalette.BlockReasonPlate;
        if (!model.HasPreview) return;

        GemInstallPreview preview = model.Preview;
        SetText(_gemName, preview.GemName);
        SetText(_gemCategory, preview.CategoryLabel);
        _gemCategory?.gameObject.SetActive(!string.IsNullOrEmpty(preview.CategoryLabel));
        SetText(_pieceName, preview.PieceName);
        SetText(_sockets, preview.SocketsRichText);
    }

    private void PresentButtons(GemInstallViewModel model)
    {
        _confirmButton.gameObject.SetActive(model.ShowConfirm);
        _cancelButton.gameObject.SetActive(model.ShowCancel);
        _confirmButton.interactable = model.ConfirmInteractable;
        _cancelButton.interactable = model.CancelInteractable;
        SetText(_confirmLabel, model.ConfirmText);
        if (_closeButton != null)
        {
            _closeButton.gameObject.SetActive(model.ShowClose);
            SetText(_closeLabel, model.CloseText);
        }
    }

    private void PresentFeedback(GemInstallViewModel model)
    {
        _feedbackPlate?.gameObject.SetActive(model.HasFeedback);
        if (_feedbackPlate != null) _feedbackPlate.color = UpgradeUiPalette.FeedbackPlate(model.FeedbackKind);
        _message.text = model.FeedbackMessage;
        _message.color = UpgradeUiPalette.ForFeedback(model.FeedbackKind);
    }

    /// <summary>The preview focuses Cancel (the safe answer to an irreversible change); the outcome focuses Close.</summary>
    private void FocusSafeButton(GemInstallViewModel model)
    {
        if (EventSystem.current == null) return;
        if (model.Stage == GemInstallStage.Preview) EventSystem.current.SetSelectedGameObject(_cancelButton.gameObject);
        else if (model.Stage == GemInstallStage.Result && _closeButton != null) EventSystem.current.SetSelectedGameObject(_closeButton.gameObject);
    }

    private static void SetText(TMP_Text target, string text)
    {
        if (target != null) target.text = text ?? string.Empty;
    }
}
