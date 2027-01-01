using TMPro;
using UnityEngine;

/// <summary>Draws one <see cref="ControlReferenceEntry"/>. Key and joiner pieces are cloned from inactive templates.</summary>
[DisallowMultipleComponent]
public sealed class ControlReferenceRowView : MonoBehaviour
{
    [SerializeField] private RectTransform _tokensRoot;
    [SerializeField] private GameObject _keyTemplate;
    [SerializeField] private GameObject _joinerTemplate;
    [SerializeField] private TMP_Text _descriptionText;

    public RectTransform TokensRoot => _tokensRoot;
    public TMP_Text DescriptionText => _descriptionText;

    public void Present(ControlReferenceEntry entry)
    {
        _descriptionText.text = entry.Description;
        foreach (ControlReferenceToken token in entry.Tokens)
        {
            GameObject piece = Instantiate(token.IsKey ? _keyTemplate : _joinerTemplate, _tokensRoot, false);
            piece.GetComponentInChildren<TMP_Text>(true).text = token.Text;
            piece.SetActive(true);
        }
    }
}
