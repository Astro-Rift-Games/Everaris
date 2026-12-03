using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>Authored screen-local irreversible gem confirmation. It owns no inventory state.</summary>
[DisallowMultipleComponent]
public sealed class GemInstallConfirmationView : MonoBehaviour
{
    [SerializeField] private GameObject _root;
    [SerializeField] private TMP_Text _message;
    [SerializeField] private UnityEngine.UI.Button _confirmButton;
    [SerializeField] private UnityEngine.UI.Button _cancelButton;
    public event Action ConfirmRequested;
    public event Action CancelRequested;
    public bool IsOpen => _root != null && _root.activeSelf;
    private void Awake()
    {
        _confirmButton?.onClick.AddListener(OnConfirm);
        _cancelButton?.onClick.AddListener(OnCancel);
        _root?.SetActive(false);
    }
    private void OnDestroy()
    {
        _confirmButton?.onClick.RemoveListener(OnConfirm);
        _cancelButton?.onClick.RemoveListener(OnCancel);
    }
    private void OnConfirm() => ConfirmRequested?.Invoke();
    private void OnCancel() => CancelRequested?.Invoke();
    public void Present(TownGemInstallSession session) =>
        Show(session != null && session.IsConfirming, session != null && session.IsConfirming ? session.Confirmation : string.Empty);
    /// <summary>Raid socketing (TASK-344 T6b): the same modal for the open preview of a <see cref="RaidGemSocketSession"/>.</summary>
    public void PresentRaid(RaidGemSocketSession session) =>
        Show(session != null && session.IsConfirming, session != null && session.IsConfirming ? session.Confirmation : string.Empty);
    private void Show(bool visible, string text)
    {
        if (_root == null || _message == null || _confirmButton == null || _cancelButton == null) return;
        bool wasVisible = IsOpen;
        _message.text = visible ? text : string.Empty;
        _root.SetActive(visible);
        if (visible && !wasVisible && EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(_cancelButton.gameObject);
    }
}
