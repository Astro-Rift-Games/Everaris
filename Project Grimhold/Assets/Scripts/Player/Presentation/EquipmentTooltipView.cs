using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Owns one non-interactive tooltip authored inside an inventory screen prefab. A tooltip authored with a positive
/// <c>_maxWidth</c> is hierarchical: it splits the presentation into title, subtitle, divider, properties, requirements,
/// description and value footer (the section order of Game Design "UI - Auditoría Funcional de Interfaces MVP", section 5.5),
/// each its own text element, and sizes itself to them (width capped, lines wrapped, height summed from measured elements).
/// A tooltip authored without it keeps its serialized fixed size and one bold text block.
/// </summary>
[DisallowMultipleComponent]
public sealed class EquipmentTooltipView : MonoBehaviour
{
    private const float UnboundedWidth = 10000f;
    private const float SubtitleGap = 4f;
    private const float SectionGap = 8f;
    private const float PlacementSpacing = 8f;
    private const float MinFittedWidth = 200f;
    private const string RequirementsLabel = "Requisitos";
    private const string DefaultValueLabel = "Valor";

    /// <summary>Label of the value footer where it sits beside a Gold price (the merchant panels), so it is never read as one.</summary>
    public const string ObjectValueLabel = "Valor de objeto";

    /// <summary>The label of the value footer; "Valor" unless the host sets <see cref="ObjectValueLabel"/>.</summary>
    public string ValueLabel { get; set; } = DefaultValueLabel;

    [SerializeField] private RectTransform _tooltipRoot;
    [SerializeField] private RectTransform _canvasRoot;
    [SerializeField, Tooltip("Legacy single text block; in a hierarchical tooltip it is the properties section.")]
    private TMP_Text _contentText;
    [SerializeField, Min(0f), Tooltip("Widest the tooltip grows before its text wraps. Zero keeps the authored fixed size and one bold text block.")]
    private float _maxWidth;
    [SerializeField, Tooltip("Hierarchical tooltip: item name, alagard at twice the body size.")]
    private TMP_Text _titleText;
    [SerializeField] private TMP_Text _subtitleText;
    [SerializeField, Tooltip("Thin Charcoal rule between the title block and the sections.")]
    private Image _divider;
    [SerializeField] private TMP_Text _requirementsText;
    [SerializeField] private TMP_Text _descriptionText;
    [SerializeField, Tooltip("Value footer, in the gold of the Valor labels.")]
    private TMP_Text _footerText;
    [SerializeField, Tooltip("Text primary role (F0DEB0): the values of the properties and requirements. Labels, subtitle and description take the authored text colour, the secondary role (CDA160).")]
    private Color _primaryColor = new(0.941f, 0.871f, 0.690f, 1f);
    [SerializeField, Tooltip("Comparison lines that improve on the equipped piece.")]
    private Color _betterColor = new(0.522f, 0.761f, 0.451f, 1f);
    [SerializeField, Tooltip("Comparison lines that are worse than the equipped piece.")]
    private Color _worseColor = new(0.871f, 0.424f, 0.365f, 1f);
    [SerializeField, Tooltip("Space between the tooltip edge and its text, in units on the 4-unit grid.")]
    private Vector2 _padding = new(12f, 12f);
    [SerializeField, Tooltip("When true, cells on the right half of the canvas try the left side first and cells on the left half try the right side first (used by the right-docked Raid inventory).")]
    private bool _preferCenterSide;

    private readonly Vector3[] _anchorWorldCorners = new Vector3[4];
    private readonly StringBuilder _text = new(160);
    private bool _reportedIncompleteLayout;

    public bool IsOpen => _tooltipRoot != null && _tooltipRoot.gameObject.activeSelf;
    public RectTransform CurrentAnchor { get; private set; }
    public TMP_Text ContentText => _contentText;
    public TMP_Text TitleText => _titleText;
    public TMP_Text SubtitleText => _subtitleText;
    public TMP_Text PropertiesText => _contentText;
    public TMP_Text RequirementsText => _requirementsText;
    public TMP_Text DescriptionText => _descriptionText;
    public TMP_Text FooterText => _footerText;
    public Image Divider => _divider;

    private bool IsHierarchical => _maxWidth > 0f && HasHierarchicalElements();

    private void OnDisable() => Hide();

    public bool Show(in EquipmentTooltipPresentation presentation, RectTransform anchor)
    {
        if (!presentation.CanShow || anchor == null || _tooltipRoot == null ||
            _canvasRoot == null || _contentText == null)
        {
            Hide();
            return false;
        }

        if (_maxWidth > 0f && !HasHierarchicalElements() && !_reportedIncompleteLayout)
        {
            _reportedIncompleteLayout = true;
            Debug.LogError($"{name}: a tooltip with a max width needs its title, subtitle, divider, requirements, description and footer; showing the legacy block.", this);
        }

        _tooltipRoot.gameObject.SetActive(true);
        if (IsHierarchical)
        {
            PresentSections(presentation);
        }
        else
        {
            _contentText.text = string.IsNullOrEmpty(presentation.Body)
                ? $"<b>{presentation.Title}</b>"
                : $"<b>{presentation.Title}</b>\n{presentation.Body}";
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

    private bool HasHierarchicalElements() =>
        _titleText != null && _subtitleText != null && _divider != null &&
        _requirementsText != null && _descriptionText != null && _footerText != null;

    /// <summary>
    /// Shows the structured fields of the presentation. A presentation without them (a flat-only producer) shows its flat
    /// text as the single properties block under the title.
    /// </summary>
    private void PresentSections(in EquipmentTooltipPresentation presentation)
    {
        EquipmentTooltipDetails details = presentation.Details;
        SetText(_titleText, presentation.Title);
        if (details == null)
        {
            SetText(_subtitleText, string.Empty);
            SetText(_contentText, presentation.Body);
            SetText(_requirementsText, string.Empty);
            SetText(_descriptionText, string.Empty);
            SetText(_footerText, string.Empty);
        }
        else
        {
            SetText(_subtitleText, details.Subtitle);
            SetText(_contentText, FormatProperties(details.Properties, presentation.Comparison));
            SetText(_requirementsText, FormatRequirements(details.Requirements));
            SetText(_descriptionText, details.Description);
            SetText(_footerText, details.Value.Length > 0 ? $"{ValueLabel}: {details.Value}" : string.Empty);
        }

        _divider.gameObject.SetActive(
            _contentText.gameObject.activeSelf || _requirementsText.gameObject.activeSelf ||
            _descriptionText.gameObject.activeSelf || _footerText.gameObject.activeSelf);
        FitToContent(_maxWidth);
    }

    private static void SetText(TMP_Text target, string text)
    {
        target.text = text;
        target.gameObject.SetActive(!string.IsNullOrEmpty(text));
    }

    /// <summary>Labels keep the element's secondary colour; values take the primary colour.</summary>
    private string FormatProperties(IReadOnlyList<EquipmentTooltipProperty> properties, EquipmentTooltipComparison comparison)
    {
        _text.Clear();
        for (int index = 0; index < properties.Count; index++)
        {
            if (index > 0) _text.Append('\n');
            EquipmentTooltipProperty property = properties[index];
            if (property.IsNote)
            {
                _text.Append(property.Value);
                continue;
            }

            _text.Append(property.Label).Append(": ");
            AppendPrimary(property.Value);
        }

        if (comparison != null) AppendComparison(comparison);
        return _text.ToString();
    }

    private void AppendComparison(EquipmentTooltipComparison comparison)
    {
        if (_text.Length > 0) _text.Append("\n\n");
        _text.Append(comparison.Heading);
        for (int index = 0; index < comparison.Lines.Count; index++)
        {
            EquipmentTooltipComparisonLine line = comparison.Lines[index];
            _text.Append('\n');
            if (line.Label.Length > 0) _text.Append(line.Label).Append(": ");
            AppendColored(line.Value, line.Trend switch
            {
                EquipmentStatTrend.Better => _betterColor,
                EquipmentStatTrend.Worse => _worseColor,
                _ => _primaryColor
            });
        }
    }

    private string FormatRequirements(string requirements)
    {
        if (requirements.Length == 0)
        {
            return string.Empty;
        }

        _text.Clear().Append(RequirementsLabel).Append('\n');
        AppendPrimary(requirements);
        return _text.ToString();
    }

    private void AppendPrimary(string value) => AppendColored(value, _primaryColor);

    private void AppendColored(string value, Color color) =>
        _text.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(color)).Append('>').Append(value).Append("</color>");

    /// <summary>
    /// Stacks the visible elements top to bottom from the measured height of each at the final inner width. The width is the
    /// widest element capped at <c>_maxWidth</c>; sizes round up to even whole units so the centred root stays on the pixel grid.
    /// </summary>
    private void FitToContent(float widthCap)
    {
        float natural = Mathf.Max(
            NaturalWidth(_titleText), NaturalWidth(_subtitleText), NaturalWidth(_contentText),
            NaturalWidth(_requirementsText), NaturalWidth(_descriptionText), NaturalWidth(_footerText));

        float width = Mathf.Min(EvenCeil(natural + 1f + _padding.x * 2f), Mathf.Floor(widthCap / 2f) * 2f);
        float inner = width - _padding.x * 2f;
        float y = _padding.y;
        bool first = true;
        Place(_titleText, inner, ref y, ref first, 0f);
        Place(_subtitleText, inner, ref y, ref first, SubtitleGap);
        if (_divider.gameObject.activeSelf)
        {
            float height = _divider.sprite != null ? _divider.sprite.rect.height : 2f;
            PlaceElement(_divider.rectTransform, height, inner, ref y, ref first, SectionGap);
        }

        Place(_contentText, inner, ref y, ref first, SectionGap);
        Place(_requirementsText, inner, ref y, ref first, SectionGap);
        Place(_descriptionText, inner, ref y, ref first, SectionGap);
        Place(_footerText, inner, ref y, ref first, SectionGap);

        _tooltipRoot.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        _tooltipRoot.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, EvenCeil(y + _padding.y));
    }

    private static float NaturalWidth(TMP_Text element) =>
        element.gameObject.activeSelf ? element.GetPreferredValues(element.text, UnboundedWidth, 0f).x : 0f;

    private void Place(TMP_Text element, float inner, ref float y, ref bool first, float gap)
    {
        if (!element.gameObject.activeSelf) return;
        float height = Mathf.Ceil(element.GetPreferredValues(element.text, inner, 0f).y);
        PlaceElement(element.rectTransform, height, inner, ref y, ref first, gap);
    }

    private void PlaceElement(RectTransform rect, float height, float inner, ref float y, ref bool first, float gap)
    {
        if (!first) y += gap;
        first = false;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.sizeDelta = new Vector2(-_padding.x * 2f, height);
        rect.anchoredPosition = new Vector2(0f, -y);
        y += height;
    }

    private static float EvenCeil(float value) => Mathf.Ceil(value / 2f) * 2f;

    private enum Side { Right, Left, Below, Above }

    /// <summary>
    /// A tooltip authored without <c>_maxWidth</c> keeps the legacy rule: right side, flipped to the left when it would leave
    /// the canvas, then clamped. A tooltip authored with it never covers the cell it describes:
    /// 1. at its full width it takes the first side that holds it: right, left, below, above;
    /// 2. otherwise it re-fits to the free width beside the cell (the side with most room first, never narrower than
    ///    <see cref="MinFittedWidth"/>), wrapping narrower and growing taller, when that height fits the canvas;
    /// 3. only if even that fits nowhere, it sits on the side with the most free area, still not covering the cell, and
    ///    clamps to the canvas across that side only, so it may leave the canvas along the side it sits on.
    /// </summary>
    private void PositionWithinCanvas(RectTransform anchor)
    {
        Bounds anchorBounds = CalculateAnchorBounds(anchor);
        Rect canvasBounds = _canvasRoot.rect;
        if (_maxWidth <= 0f)
        {
            PositionLegacy(anchorBounds, canvasBounds);
            return;
        }

        // 1. Full width.
        bool preferLeft = _preferCenterSide && anchorBounds.center.x >= canvasBounds.center.x;
        Side[] fullOrder = preferLeft
            ? new[] { Side.Left, Side.Right, Side.Below, Side.Above }
            : new[] { Side.Right, Side.Left, Side.Below, Side.Above };
        foreach (Side side in fullOrder)
        {
            if (Fits(side, anchorBounds, canvasBounds))
            {
                PlaceOn(side, anchorBounds, canvasBounds);
                return;
            }
        }

        // 2. Narrower beside the cell.
        float rightFree = canvasBounds.xMax - (anchorBounds.max.x + PlacementSpacing);
        float leftFree = anchorBounds.min.x - PlacementSpacing - canvasBounds.xMin;
        Side first = rightFree >= leftFree ? Side.Right : Side.Left;
        Side second = first == Side.Right ? Side.Left : Side.Right;
        foreach (Side side in new[] { first, second })
        {
            float free = side == Side.Right ? rightFree : leftFree;
            if (free < MinFittedWidth)
            {
                continue;
            }

            FitToContent(Mathf.Min(_maxWidth, free));
            if (Fits(side, anchorBounds, canvasBounds))
            {
                PlaceOn(side, anchorBounds, canvasBounds);
                return;
            }
        }

        // 3. Nowhere fits: stay off the cell, on the side with the most free area.
        float belowFree = anchorBounds.min.y - PlacementSpacing - canvasBounds.yMin;
        float aboveFree = canvasBounds.yMax - (anchorBounds.max.y + PlacementSpacing);
        float sideArea = Mathf.Max(rightFree, leftFree) * canvasBounds.height;
        float verticalArea = Mathf.Max(belowFree, aboveFree) * canvasBounds.width;
        if (sideArea >= verticalArea)
        {
            Side side = rightFree >= leftFree ? Side.Right : Side.Left;
            FitToContent(Mathf.Min(_maxWidth, Mathf.Max(MinFittedWidth, Mathf.Max(rightFree, leftFree))));
            PlaceOn(side, anchorBounds, canvasBounds);
        }
        else
        {
            Side side = belowFree >= aboveFree ? Side.Below : Side.Above;
            FitToContent(Mathf.Min(_maxWidth, canvasBounds.width));
            PlaceOn(side, anchorBounds, canvasBounds);
        }
    }

    private Vector2 CurrentSize() =>
        RectTransformUtility.CalculateRelativeRectTransformBounds(_canvasRoot, _tooltipRoot).size;

    /// <summary>The pivot position that puts the tooltip against <paramref name="side"/> of the cell, centred across it.</summary>
    private Vector2 PivotOn(Side side, Bounds anchorBounds, Vector2 size)
    {
        Vector2 pivot = _tooltipRoot.pivot;
        switch (side)
        {
            case Side.Right:
                return new Vector2(anchorBounds.max.x + PlacementSpacing + size.x * pivot.x, anchorBounds.center.y + size.y * (pivot.y - 0.5f));
            case Side.Left:
                return new Vector2(anchorBounds.min.x - PlacementSpacing - size.x * (1f - pivot.x), anchorBounds.center.y + size.y * (pivot.y - 0.5f));
            case Side.Below:
                return new Vector2(anchorBounds.center.x + size.x * (pivot.x - 0.5f), anchorBounds.min.y - PlacementSpacing - size.y * (1f - pivot.y));
            default:
                return new Vector2(anchorBounds.center.x + size.x * (pivot.x - 0.5f), anchorBounds.max.y + PlacementSpacing + size.y * pivot.y);
        }
    }

    /// <summary>True when the tooltip at its current size sits against <paramref name="side"/> inside the canvas.</summary>
    private bool Fits(Side side, Bounds anchorBounds, Rect canvasBounds)
    {
        Vector2 size = CurrentSize();
        Vector2 pivot = _tooltipRoot.pivot;
        Vector2 at = PivotOn(side, anchorBounds, size);
        bool horizontal = side == Side.Right || side == Side.Left;
        if (horizontal)
        {
            return size.y <= canvasBounds.height &&
                at.x - size.x * pivot.x >= canvasBounds.xMin && at.x + size.x * (1f - pivot.x) <= canvasBounds.xMax;
        }

        return size.x <= canvasBounds.width &&
            at.y - size.y * pivot.y >= canvasBounds.yMin && at.y + size.y * (1f - pivot.y) <= canvasBounds.yMax;
    }

    /// <summary>Places the tooltip against <paramref name="side"/>, clamped to the canvas across that side only.</summary>
    private void PlaceOn(Side side, Bounds anchorBounds, Rect canvasBounds)
    {
        Vector2 size = CurrentSize();
        Vector2 pivot = _tooltipRoot.pivot;
        Vector2 at = PivotOn(side, anchorBounds, size);
        if (side == Side.Right || side == Side.Left)
        {
            at.y = Mathf.Clamp(at.y, canvasBounds.yMin + size.y * pivot.y, canvasBounds.yMax - size.y * (1f - pivot.y));
        }
        else
        {
            at.x = Mathf.Clamp(at.x, canvasBounds.xMin + size.x * pivot.x, canvasBounds.xMax - size.x * (1f - pivot.x));
        }

        _tooltipRoot.position = _canvasRoot.TransformPoint(at);
    }

    private void PositionLegacy(Bounds anchorBounds, Rect canvasBounds)
    {
        Vector2 tooltipSize = CurrentSize();
        Vector2 pivot = _tooltipRoot.pivot;

        Vector2 localPivot = new(
            anchorBounds.max.x + PlacementSpacing + tooltipSize.x * pivot.x,
            anchorBounds.center.y + tooltipSize.y * (pivot.y - 0.5f));
        if (localPivot.x + tooltipSize.x * (1f - pivot.x) > canvasBounds.xMax)
        {
            localPivot.x = anchorBounds.min.x - PlacementSpacing - tooltipSize.x * (1f - pivot.x);
        }

        localPivot.x = Mathf.Clamp(
            localPivot.x,
            canvasBounds.xMin + tooltipSize.x * pivot.x,
            canvasBounds.xMax - tooltipSize.x * (1f - pivot.x));
        localPivot.y = Mathf.Clamp(
            localPivot.y,
            canvasBounds.yMin + tooltipSize.y * pivot.y,
            canvasBounds.yMax - tooltipSize.y * (1f - pivot.y));
        _tooltipRoot.position = _canvasRoot.TransformPoint(localPivot);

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
