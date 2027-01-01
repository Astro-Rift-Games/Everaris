using TMPro;
using UnityEngine;

/// <summary>Draws one <see cref="ControlReferenceSection"/> by cloning the shared row template.</summary>
[DisallowMultipleComponent]
public sealed class ControlReferenceSectionView : MonoBehaviour
{
    [SerializeField] private TMP_Text _titleText;
    [SerializeField] private RectTransform _rowsRoot;

    public TMP_Text TitleText => _titleText;

    public void Present(ControlReferenceSection section, ControlReferenceRowView rowTemplate)
    {
        _titleText.text = section.Title;
        foreach (ControlReferenceEntry entry in section.Entries)
        {
            ControlReferenceRowView row = Instantiate(rowTemplate, _rowsRoot, false);
            row.gameObject.SetActive(true);
            row.Present(entry);
        }
    }
}
