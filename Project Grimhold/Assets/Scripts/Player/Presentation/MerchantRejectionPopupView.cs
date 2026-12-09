using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Authored popup of the Town merchant shell that tells the player a confirmed operation was rejected: a title (what failed), a
/// body (why and what to do) and one "Entendido" button. It owns no session state and changes nothing else when it closes. The
/// shell's inline feedback line stays as the persistent state. Closing it through Escape or Interact is routed by
/// <see cref="TownMerchantPresenter"/>, which asks <see cref="IsOpen"/> before closing the panel.
/// </summary>
[DisallowMultipleComponent]
public sealed class MerchantRejectionPopupView : MonoBehaviour
{
    public const string AcknowledgeLabelText = "Entendido";

    [SerializeField] private GameObject _root;
    [SerializeField] private TMP_Text _titleText;
    [SerializeField] private TMP_Text _bodyText;
    [SerializeField] private Button _acknowledgeButton;
    [SerializeField] private TMP_Text _acknowledgeLabel;

    // Explicit state: the serialized root may still be active before this view's Awake runs, so activeSelf cannot mean "presented".
    private bool _isOpen;

    public bool IsOpen => _isOpen;
    public string TitleText => _titleText != null ? _titleText.text : null;
    public string BodyText => _bodyText != null ? _bodyText.text : null;

    private void Awake()
    {
        if (_acknowledgeButton != null) _acknowledgeButton.onClick.AddListener(Hide);
        if (!_isOpen)
        {
            if (_root != null) _root.SetActive(false);
        }
    }

    private void OnDestroy()
    {
        if (_acknowledgeButton != null) _acknowledgeButton.onClick.RemoveListener(Hide);
    }

    /// <summary>Shows the popup, replacing the text of one that is already open, and focuses its only button.</summary>
    public void Present(string title, string body)
    {
        if (_root == null || _titleText == null || _bodyText == null || _acknowledgeButton == null || _acknowledgeLabel == null)
        {
            Debug.LogError($"{nameof(MerchantRejectionPopupView)} is missing serialized references.", this);
            return;
        }

        _titleText.text = title;
        _bodyText.text = body;
        _acknowledgeLabel.text = AcknowledgeLabelText;
        _root.SetActive(true);
        _isOpen = true;
        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(_acknowledgeButton.gameObject);
        }
    }

    public void Hide()
    {
        _isOpen = false;
        if (_root != null) _root.SetActive(false);
    }
}
