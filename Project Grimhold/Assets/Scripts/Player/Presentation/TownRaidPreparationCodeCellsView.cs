using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The six-cell face of the Raid code input. The text field keeps owning the value (it is the one place the view reads
/// the code from) but renders nothing; this component keeps it digits-only and paints one cell per digit, marking the
/// cell that receives the next one while the field is focused. Authored by TownRaidPreparationPanelComposition.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownRaidPreparationCodeCellsView : MonoBehaviour
{
    [SerializeField] private TMP_InputField _input;
    [SerializeField] private Image[] _cells;
    [SerializeField] private TMP_Text[] _digits;
    [SerializeField] private Sprite _emptySprite;
    [SerializeField] private Sprite _filledSprite;
    [SerializeField] private Sprite _activeSprite;

    private bool _subscribed;
    private bool _focused;

    /// <summary>The code changed, by the player or programmatically (the view uses it to clear the validation message).</summary>
    public event Action Edited;

    private void Awake() => Subscribe();

    private void OnEnable()
    {
        Subscribe();
        Refresh();
    }

    private void OnDestroy()
    {
        if (!_subscribed || _input == null) return;
        _input.onValueChanged.RemoveListener(OnValueChanged);
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        if (_input == null || _cells == null || _digits == null || _cells.Length != RaidCode.Length ||
            _digits.Length != RaidCode.Length)
        {
            Debug.LogError("TownRaidPreparationCodeCellsView requires its input field and one cell and digit per code position.", this);
            return;
        }

        _subscribed = true;
        _input.onValueChanged.AddListener(OnValueChanged);
    }

    private void OnValueChanged(string value)
    {
        string digits = TownRaidPreparationCodeRules.Sanitize(value);
        if (digits != value) _input.SetTextWithoutNotify(digits);
        Refresh();
        Edited?.Invoke();
    }

    // The field reports focus only after its own late update, so the active cell follows it by polling.
    private void Update()
    {
        if (!_subscribed || _input.isFocused == _focused) return;
        Refresh();
    }

    /// <summary>Paints every cell from the field's current text and focus.</summary>
    public void Refresh()
    {
        if (!_subscribed) return;
        string code = _input.text;
        _focused = _input.isFocused;
        int active = TownRaidPreparationCodeRules.ActiveCell(code, _focused);
        for (int index = 0; index < _cells.Length; index++)
        {
            string digit = TownRaidPreparationCodeRules.CellText(code, index);
            _digits[index].text = digit;
            _cells[index].sprite = index == active ? _activeSprite : digit.Length > 0 ? _filledSprite : _emptySprite;
        }
    }
}
