using UnityEngine;

/// <summary>
/// Settings section for toggling between Fullscreen and Windowed display modes.
/// </summary>
[DisallowMultipleComponent]
public sealed class DisplayModeOptionsView : MonoBehaviour
{
    [SerializeField] private UnityEngine.UI.Button _fullScreenButton;
    [SerializeField] private UnityEngine.UI.Button _windowedButton;
    [SerializeField] private Color _selectedColor = new Color(0.72f, 0.55f, 0.3f, 1f);
    [SerializeField] private Color _unselectedColor = new Color(0.15f, 0.13f, 0.12f, 1f);

    private IDisplayModeBackend _backend;

    private IDisplayModeBackend Backend => _backend ?? UnityDisplayModeBackend.Instance;

    private void Awake()
    {
        _fullScreenButton?.onClick.AddListener(SelectFullScreen);
        _windowedButton?.onClick.AddListener(SelectWindowed);
    }

    private void OnEnable()
    {
        Refresh();
    }

    private void OnDestroy()
    {
        _fullScreenButton?.onClick.RemoveListener(SelectFullScreen);
        _windowedButton?.onClick.RemoveListener(SelectWindowed);
    }

    public void BindBackend(IDisplayModeBackend backend)
    {
        _backend = backend;
    }

    private void SelectFullScreen()
    {
        DisplayModePreferences.Set(DisplayMode.FullScreen, Backend);
        Refresh();
    }

    private void SelectWindowed()
    {
        DisplayModePreferences.Set(DisplayMode.Windowed, Backend);
        Refresh();
    }

    private void Refresh()
    {
        DisplayMode current = DisplayModePreferences.GetCurrent(Backend);
        ApplyButtonState(_fullScreenButton, current == DisplayMode.FullScreen);
        ApplyButtonState(_windowedButton, current == DisplayMode.Windowed);
    }

    private void ApplyButtonState(UnityEngine.UI.Button button, bool isSelected)
    {
        if (button == null)
        {
            return;
        }

        button.interactable = !isSelected;
        if (button.targetGraphic != null)
        {
            button.targetGraphic.color = isSelected ? _selectedColor : _unselectedColor;
        }
    }
}
