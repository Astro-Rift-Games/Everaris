using TMPro;
using UnityEngine;

/// <summary>
/// Owns one non-interactive tooltip authored inside an inventory screen prefab. A tooltip authored with a positive
/// <c>_maxWidth</c> sizes itself to its text (width capped, lines wrapped, height fitted) inside the padding that its
/// stretched content rect leaves; a tooltip authored without it keeps its serialized fixed size.
/// </summary>
[DisallowMultipleComponent]
public sealed class EquipmentTooltipView : MonoBehaviour
{
    private const float UnboundedWidth = 10000f;

    [SerializeField] private RectTransform _tooltipRoot;
    [SerializeField] private RectTransform _canvasRoot;
    [SerializeField] private TMP_Text _contentText;
    [SerializeField, Min(0f), Tooltip("Widest the tooltip grows before its text wraps. Zero keeps the authored fixed size and title markup.")]
    private float _maxWidth;
    [SerializeField, Tooltip("Colour of the title line; the body keeps the text colour. Text primary role of UiDesignSystemArchitecture.md.")]
    private Color _titleColor = new(0.941f, 0.871f, 0.690f, 1f);

    private readonly Vector3[] _anchorWorldCorners = new Vector3[4];

    public bool IsOpen => _tooltipRoot != null && _tooltipRoot.gameObject.activeSelf;
    public RectTransform CurrentAnchor { get; private set; }
    public TMP_Text ContentText => _contentText;

    private void OnDisable() => Hide();

    public bool Show(in EquipmentTooltipPresentation presentation, RectTransform anchor)
    {
        if (!presentation.CanShow || anchor == null || _tooltipRoot == null ||
            _canvasRoot == null || _contentText == null)
        {
            Hide();
            return false;
        }

        _contentText.text = Format(presentation);
        _tooltipRoot.gameObject.SetActive(true);
        if (_maxWidth > 0f)
        {
            FitToContent();
        }

        Canvas.ForceUpdateCanvases();
        CurrentAnchor = anchor;
        PositionWithinCanvas(anchor);
        return true;
    }

    public void Hide()
    {
        CurrentAnchor = null;
        if (_tooltipRoot != null)
        {
            _tooltipRoot.gameObject.SetActive(false);
        }
    }

    private string Format(in EquipmentTooltipPresentation presentation)
    {
        // A fitted tooltip tells the title from the body by colour: pixel fonts have no faux-bold (UiDesignSystemArchitecture.md).
        string title = _maxWidth > 0f
            ? $"<color=#{ColorUtility.ToHtmlStringRGB(_titleColor)}>{presentation.Title}</color>"
            : $"<b>{presentation.Title}</b>";
        return string.IsNullOrEmpty(presentation.Body) ? title : $"{title}\n{presentation.Body}";
    }

    /// <summary>
    /// Sizes the root to the text: width is the longest line capped at <c>_maxWidth</c>, height is what the wrapped lines
    /// need, both inside the padding of the stretched content rect and rounded up to even whole units so the centred root
    /// stays on the pixel grid.
    /// </summary>
    private void FitToContent()
    {
        RectTransform content = _contentText.rectTransform;
        Vector2 padding = content.offsetMin - content.offsetMax;
        string text = _contentText.text;

        float naturalWidth = _contentText.GetPreferredValues(text, UnboundedWidth, 0f).x;
        float width = Mathf.Min(EvenCeil(naturalWidth + 1f + padding.x), Mathf.Floor(_maxWidth / 2f) * 2f);
        float textHeight = _contentText.GetPreferredValues(text, width - padding.x, 0f).y;
        float height = EvenCeil(textHeight + padding.y);

        _tooltipRoot.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        _tooltipRoot.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
    }

    private static float EvenCeil(float value) => Mathf.Ceil(value / 2f) * 2f;

    /// <summary>
    /// A tooltip authored with <c>_maxWidth</c> prefers the anchor's right side, then its left, then below and above it, so it
    /// never covers the cell it describes; only when no side fits does it fall back to the clamped left side. Any other tooltip
    /// keeps the legacy rule: right side, flipped to the left when it would leave the canvas, then clamped.
    /// </summary>
    private void PositionWithinCanvas(RectTransform anchor)
    {
        const float spacing = 8f;
        Bounds anchorBounds = CalculateAnchorBounds(anchor);
        Bounds tooltipBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(_canvasRoot, _tooltipRoot);
        Vector2 tooltipSize = tooltipBounds.size;
        Vector2 pivot = _tooltipRoot.pivot;
        Rect canvasBounds = _canvasRoot.rect;

        float rightX = anchorBounds.max.x + spacing + tooltipSize.x * pivot.x;
        float leftX = anchorBounds.min.x - spacing - tooltipSize.x * (1f - pivot.x);
        float sideY = anchorBounds.center.y + tooltipSize.y * (pivot.y - 0.5f);
        float centeredX = anchorBounds.center.x + tooltipSize.x * (pivot.x - 0.5f);
        float belowY = anchorBounds.min.y - spacing - tooltipSize.y * (1f - pivot.y);
        float aboveY = anchorBounds.max.y + spacing + tooltipSize.y * pivot.y;

        Vector2 localPivot;
        if (_maxWidth <= 0f)
        {
            // Legacy rule of hosts that did not opt in: right side unless its edge leaves the canvas, then left.
            localPivot = rightX + tooltipSize.x * (1f - pivot.x) > canvasBounds.xMax
                ? new Vector2(leftX, sideY)
                : new Vector2(rightX, sideY);
        }
        else if (FitsHorizontally(rightX)) localPivot = new Vector2(rightX, sideY);
        else if (FitsHorizontally(leftX)) localPivot = new Vector2(leftX, sideY);
        else if (FitsVertically(belowY)) localPivot = new Vector2(centeredX, belowY);
        else if (FitsVertically(aboveY)) localPivot = new Vector2(centeredX, aboveY);
        else localPivot = new Vector2(leftX, sideY);

        localPivot.x = Mathf.Clamp(
            localPivot.x,
            canvasBounds.xMin + tooltipSize.x * pivot.x,
            canvasBounds.xMax - tooltipSize.x * (1f - pivot.x));
        localPivot.y = Mathf.Clamp(
            localPivot.y,
            canvasBounds.yMin + tooltipSize.y * pivot.y,
            canvasBounds.yMax - tooltipSize.y * (1f - pivot.y));
        _tooltipRoot.position = _canvasRoot.TransformPoint(localPivot);

        bool FitsHorizontally(float x) =>
            x - tooltipSize.x * pivot.x >= canvasBounds.xMin && x + tooltipSize.x * (1f - pivot.x) <= canvasBounds.xMax;
        bool FitsVertically(float y) =>
            y - tooltipSize.y * pivot.y >= canvasBounds.yMin && y + tooltipSize.y * (1f - pivot.y) <= canvasBounds.yMax;

        Canvas.ForceUpdateCanvases();
        ClampRenderedBoundsToCanvas();
    }

    private void ClampRenderedBoundsToCanvas()
    {
        Bounds rendered = RectTransformUtility.CalculateRelativeRectTransformBounds(_canvasRoot, _tooltipRoot);
        Rect canvasBounds = _canvasRoot.rect;
        Vector2 correction = Vector2.zero;
        if (rendered.min.x < canvasBounds.xMin) correction.x = canvasBounds.xMin - rendered.min.x;
        else if (rendered.max.x > canvasBounds.xMax) correction.x = canvasBounds.xMax - rendered.max.x;
        if (rendered.min.y < canvasBounds.yMin) correction.y = canvasBounds.yMin - rendered.min.y;
        else if (rendered.max.y > canvasBounds.yMax) correction.y = canvasBounds.yMax - rendered.max.y;

        _tooltipRoot.position += _canvasRoot.TransformVector(correction);
    }

    private Bounds CalculateAnchorBounds(RectTransform anchor)
    {
        anchor.GetWorldCorners(_anchorWorldCorners);
        Vector3 first = _canvasRoot.InverseTransformPoint(_anchorWorldCorners[0]);
        var bounds = new Bounds(first, Vector3.zero);
        for (int index = 1; index < _anchorWorldCorners.Length; index++)
        {
            bounds.Encapsulate(_canvasRoot.InverseTransformPoint(_anchorWorldCorners[index]));
        }

        return bounds;
    }
}
