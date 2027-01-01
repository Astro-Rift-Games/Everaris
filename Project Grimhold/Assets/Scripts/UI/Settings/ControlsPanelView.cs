using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Read-only controls screen shared by the Raid menu and the Town Options tab. It builds its rows from
/// <see cref="ControlsReference"/> the first time it opens. It never pauses the game and never rebinds a key.
/// </summary>
[DisallowMultipleComponent]
public sealed class ControlsPanelView : MonoBehaviour
{
    [SerializeField] private InputActionAsset _inputActions;
    [SerializeField, Tooltip("One view per section, in the order of ControlsReference.")]
    private ControlReferenceSectionView[] _sections;
    [SerializeField, Tooltip("Inactive template cloned for every row.")]
    private ControlReferenceRowView _rowTemplate;
    [SerializeField] private Button _backButton;

    private bool _built;

    public bool IsOpen => UiPanelVisibility.IsVisible(gameObject);

    private void Awake() => _backButton.onClick.AddListener(Close);

    private void OnDestroy() => _backButton.onClick.RemoveListener(Close);

    public void Open()
    {
        BuildOnce();
        UiPanelVisibility.SetVisible(gameObject, true);
    }

    public void Close() => UiPanelVisibility.SetVisible(gameObject, false);

    private void BuildOnce()
    {
        if (_built) return;
        _built = true;
        IReadOnlyList<ControlReferenceSection> sections = ControlsReference.Build(_inputActions);
        for (int index = 0; index < sections.Count; index++)
        {
            _sections[index].Present(sections[index], _rowTemplate);
        }
    }
}
