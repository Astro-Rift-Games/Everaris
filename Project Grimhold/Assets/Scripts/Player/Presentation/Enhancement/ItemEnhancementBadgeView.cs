using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// The enhancement effects of one item slot cell (presentation only), all drawn by the one UI effect shader with ONE shared
/// material and per-layer parameters in the vertex data:
/// <list type="bullet">
/// <item>the item layer over the icon (element recolor and patterns, outline, particles, grade shine and stars, gem twinkles),</item>
/// <item>a minimal aura behind the icon, four frame corner ornaments (tier, pulsing with the armor level),</item>
/// <item>hover or selected: a cream outline and the gem orbit (its upper half behind the icon, its lower half in front),</item>
/// <item>the one-shot socketing ceremony ring, tinted with the gem color.</item>
/// </list>
/// The cell shows it on every present and hides it whenever the cell stops showing that item. What to draw comes from
/// <see cref="ItemEnhancementBadgeRules"/> and <see cref="ItemEnhancementFxRules"/>, the shared
/// <see cref="EquipmentEnhancementProfile"/> (colors) and <see cref="ItemEnhancementBadgeStyle"/> (corners, tiers, material), never from
/// gameplay state.
/// </summary>
/// <remarks>
/// The slot art is 64 native pixels. Corners are placed and sized in whole multiples of the pixel scale (canvas pixels per native
/// pixel, see <see cref="ComputePixelScale"/>) inside the slot frame border; the effect layers are centered on the item sprite
/// and snapped to whole canvas pixels, sized in whole effect pixels (the item icon scale divided into the largest whole steps of
/// about two canvas pixels). Item sprites must be whole, unpacked textures: the shader samples them by effect pixel.
/// </remarks>
[DisallowMultipleComponent]
public sealed class ItemEnhancementBadgeView : UIBehaviour
{
    /// <summary>Seconds the socketing ring takes from its first to its last pixel.</summary>
    public const float ApplyDuration = 0.9f;

    // The slot frame sprites are 9-sliced with an 8 px border: ornaments live inside it.
    private const int FrameBorder = 8;
    private const int SlotNativePixels = 64;
    private const int MaxScale = 4;
    private const int ItemMarginPixels = 6;
    private const int OrbitMarginPixels = 22;
    private const int ApplyMarginPixels = 14;

    [SerializeField] private EquipmentEnhancementProfile _profile;
    [SerializeField] private ItemEnhancementBadgeStyle _style;
    [SerializeField] private Image _aura;
    [SerializeField] private Image _orbitBack;
    [SerializeField] private Image _orbitFront;
    [SerializeField] private Image _fx;
    [SerializeField] private Image _apply;
    // Top-left, top-right, bottom-left, bottom-right: the other three mirror the top-left sprite.
    [SerializeField] private Image[] _corners = new Image[4];

    private static readonly Vector2[] CornerAnchors = { new(0f, 1f), new(1f, 1f), new(0f, 0f), new(1f, 0f) };
    private static readonly Vector2[] CornerMirrors = { new(1f, 1f), new(-1f, 1f), new(1f, -1f), new(-1f, -1f) };

    // Sprites already reported as unusable for the item layers (entity ids): one report per sprite, never one per refresh or cell.
    private static readonly System.Collections.Generic.HashSet<UnityEngine.EntityId> ReportedIcons = new();

    private bool _loggedMissingReference;
    private bool _hasBadge;
    private bool _highlighted;
    private float _applyEnd;
    private float _seed = -1f;
    private ItemEnhancementBadge _badge;
    private EquipmentEnhancementState _state;
    private Image _icon;

    public EquipmentEnhancementProfile Profile => _profile;
    public ItemEnhancementBadgeStyle Style => _style;
    public Image AuraImage => _aura;
    public Image OrbitBackImage => _orbitBack;
    public Image OrbitFrontImage => _orbitFront;
    public Image FxImage => _fx;
    public Image ApplyImage => _apply;
    public bool IsShowing => gameObject.activeSelf;
    public bool IsHighlighted => _highlighted;

    /// <summary>The socketing ring is on screen: started and not yet faded.</summary>
    public bool IsApplyPlaying => _apply != null && _apply.gameObject.activeSelf && Time.time < _applyEnd;

    /// <summary>Canvas pixels per native slot pixel of the last layout.</summary>
    public int PixelScale { get; private set; } = 1;

    /// <summary>Canvas pixels of one effect pixel of the last layout.</summary>
    public float GridPx { get; private set; } = 1f;

    public Image GetCornerImage(int corner) => _corners != null && corner >= 0 && corner < _corners.Length ? _corners[corner] : null;

    /// <summary>
    /// The whole number of canvas pixels per native slot pixel for a cell of this size: the slot art is 64 native pixels, so the
    /// nearest whole multiple of cell / 64, 1..4.
    /// </summary>
    public static int ComputePixelScale(Vector2 cellSize)
    {
        if (cellSize.x <= 0f || cellSize.y <= 0f) return 1;
        return Mathf.Clamp(Mathf.RoundToInt(Mathf.Min(cellSize.x, cellSize.y) / SlotNativePixels), 1, MaxScale);
    }

    /// <summary>
    /// Canvas pixels of one effect pixel for an item icon drawn at a whole <paramref name="iconScale"/>: the largest whole divisor
    /// step that keeps the effect pixel at about two canvas pixels (so one icon texel is one or a few effect pixels).
    /// </summary>
    public static float ComputeEffectGrid(int iconScale)
    {
        iconScale = Mathf.Max(1, iconScale);
        for (int steps = Mathf.CeilToInt(iconScale / 2f); steps <= iconScale; steps++)
        {
            if (iconScale % steps == 0) return iconScale / (float)steps;
        }

        return 1f;
    }

    /// <summary>
    /// Whether <paramref name="state"/> draws anything with the profile and style of this view. Reads serialized references only, so
    /// the effects prefab asset answers it before any instance exists.
    /// </summary>
    public bool WouldShow(in EquipmentEnhancementState state) => !ItemEnhancementBadgeRules.Evaluate(in state, _profile, _style).IsNone;

    /// <summary>
    /// Puts a fresh instance of the effects prefab around <paramref name="icon"/> in <paramref name="cell"/>, in the draw order of the
    /// slot: the aura and the upper half of the orbit right behind the icon; the lower half of the orbit, the item layer, this frame
    /// root and the socketing ring in front of the other children of the cell, in that order. Every layer becomes a sibling of the
    /// icon, never its child (the icon keeps its own rect for the integer fit), and the existing children keep their relative order.
    /// This root must stay a direct child of the cell: the item geometry is measured against it.
    /// </summary>
    public void AttachTo(RectTransform cell, Image icon)
    {
        if (!HasRequiredReferences()) return;
        bool iconInCell = icon != null && icon.transform.parent == cell;
        if (!iconInCell)
            Debug.LogError($"{nameof(ItemEnhancementBadgeView)}: the icon of {cell.name} must be a direct child of the cell; the effect layers cannot be ordered around it.", cell);

        transform.SetParent(cell, false);
        transform.SetAsLastSibling();
        foreach (Image behind in new[] { _aura, _orbitBack })
        {
            behind.transform.SetParent(cell, false);
            behind.transform.SetSiblingIndex(iconInCell ? icon.transform.GetSiblingIndex() : 0);
        }

        foreach (Image front in new[] { _orbitFront, _fx })
        {
            front.transform.SetParent(cell, false);
            front.transform.SetSiblingIndex(transform.GetSiblingIndex());
        }

        _apply.transform.SetParent(cell, false);
        _apply.transform.SetAsLastSibling();
    }

    /// <summary>Draws the effects of <paramref name="state"/> around <paramref name="icon"/>; an item without any hides them.</summary>
    public void Show(in EquipmentEnhancementState state, Image icon)
    {
        if (!HasRequiredReferences())
        {
            Hide();
            return;
        }

        _state = state;
        _icon = icon;
        _badge = ItemEnhancementBadgeRules.Evaluate(in state, _profile, _style);
        if (_badge.IsNone)
        {
            ClearLayers(keepApply: true);
            _hasBadge = false;
            gameObject.SetActive(false);
            return;
        }

        _hasBadge = true;
        gameObject.SetActive(true);
        Refresh();
    }

    /// <summary>Hover or selected: the cream outline and the gem orbit. Leaving them removes both; nothing else changes.</summary>
    public void SetHighlighted(bool highlighted)
    {
        if (_highlighted == highlighted) return;
        _highlighted = highlighted;
        if (_hasBadge && HasRequiredReferences()) Refresh();
    }

    /// <summary>Plays the socketing ceremony ring around <paramref name="icon"/>, tinted with the color of the installed gem.</summary>
    public void PlayApply(GemType gem, Image icon)
    {
        if (!HasRequiredReferences() || icon == null || icon.sprite == null || !_profile.TryGetGemColor(gem, out Color color)) return;

        _icon = icon;
        if (!TryGetItemGeometry(out Vector2 center, out Vector2 drawn, out float grid)) return;
        // The shader clock: URP feeds _Time from Time.time, not from the time since the scene loaded.
        float start = Time.time;
        ItemEnhancementFxParams ring = ItemEnhancementFxRules.Apply(color, start, ApplyDuration, grid, ApplyMarginPixels * grid, Seed());
        PlaceLayer(_apply, center, drawn + Vector2.one * (2f * ApplyMarginPixels * grid), icon.sprite);
        _apply.gameObject.SetActive(true);
        ItemEnhancementGlow glow = GlowOf(_apply);
        glow.ApplyFx(ring, _style.GlowMaterial);
        _applyEnd = start + ApplyDuration;
        glow.ClearAfter(ApplyDuration);
    }

    public void Hide()
    {
        ClearLayers(keepApply: false);
        _hasBadge = false;
        _highlighted = false;
        gameObject.SetActive(false);
    }

    protected override void OnRectTransformDimensionsChange()
    {
        base.OnRectTransformDimensionsChange();
        if (_hasBadge && isActiveAndEnabled && HasRequiredReferences()) Refresh();
    }

    // ---- layout and parameters ---------------------------------------------------------------------------------------

    private void Refresh()
    {
        PixelScale = ComputePixelScale(((RectTransform)transform).rect.size);
        float seed = Seed();
        bool hasGeometry = TryGetItemGeometry(out Vector2 center, out Vector2 drawn, out float grid);
        GridPx = hasGeometry ? grid : PixelScale;
        Sprite itemSprite = hasGeometry ? _icon.sprite : null;

        // The faint element tint behind the item, inside the slot border (anchored by the prefab).
        if (hasGeometry && ItemEnhancementFxRules.TryAura(in _badge, GridPx, seed, out ItemEnhancementFxParams aura))
            ShowLayer(_aura, aura, itemSprite);
        else HideLayer(_aura);

        // The item layer over the icon: recolor, patterns, outline, particles, shine, stars, gem twinkles.
        if (hasGeometry && ItemEnhancementFxRules.TryItem(in _state, in _badge, _profile, GridPx, ItemMarginPixels * GridPx, seed, _highlighted, out ItemEnhancementFxParams item))
        {
            PlaceLayer(_fx, center, drawn + Vector2.one * (2f * ItemMarginPixels * GridPx), itemSprite);
            ShowLayer(_fx, item, itemSprite);
        }
        else HideLayer(_fx);

        // The gem orbit while hovered or selected: upper half behind the icon, lower half in front of it.
        RefreshOrbit(_orbitBack, ItemEnhancementFxMode.OrbitBack, hasGeometry, center, drawn, seed, itemSprite);
        RefreshOrbit(_orbitFront, ItemEnhancementFxMode.OrbitFront, hasGeometry, center, drawn, seed, itemSprite);

        RefreshCorners(seed);
    }

    private void RefreshOrbit(Image layer, ItemEnhancementFxMode mode, bool hasGeometry, Vector2 center, Vector2 drawn, float seed, Sprite itemSprite)
    {
        if (hasGeometry && _highlighted && ItemEnhancementFxRules.TryOrbit(mode, in _badge, GridPx, OrbitMarginPixels * GridPx, seed, out ItemEnhancementFxParams orbit))
        {
            PlaceLayer(layer, center, drawn + Vector2.one * (2f * OrbitMarginPixels * GridPx), itemSprite);
            ShowLayer(layer, orbit, itemSprite);
        }
        else HideLayer(layer);
    }

    private void RefreshCorners(float seed)
    {
        Sprite sprite = _style.GetFrameCornerSprite(_badge.Tier);
        bool visible = sprite != null && ItemEnhancementFxRules.TryCorner(in _badge, PixelScale, seed, out _);
        int k = PixelScale;
        // A whole number of pixel steps just inside the 8 px frame border.
        float inset = Mathf.Ceil(FrameBorder / (float)k) * k;
        for (int index = 0; index < _corners.Length; index++)
        {
            Image corner = _corners[index];
            if (!visible)
            {
                HideLayer(corner);
                continue;
            }

            ItemEnhancementFxRules.TryCorner(in _badge, k, seed, out ItemEnhancementFxParams fx);
            Vector2 anchor = CornerAnchors[index];
            RectTransform rect = corner.rectTransform;
            rect.anchorMin = anchor;
            rect.anchorMax = anchor;
            rect.pivot = new Vector2(0f, 1f);
            rect.sizeDelta = sprite.rect.size * k;
            rect.anchoredPosition = new Vector2((anchor.x > 0f ? -1f : 1f) * inset, (anchor.y > 0f ? -1f : 1f) * inset);
            rect.localScale = new Vector3(CornerMirrors[index].x, CornerMirrors[index].y, 1f);
            corner.color = _badge.FrameTint;
            ShowLayer(corner, fx, sprite);
        }
    }

    private void ShowLayer(Image layer, in ItemEnhancementFxParams fx, Sprite sprite)
    {
        if (!layer.gameObject.activeSelf) layer.gameObject.SetActive(true);
        if (!ReferenceEquals(layer.sprite, sprite)) layer.sprite = sprite;
        GlowOf(layer).ApplyFx(in fx, _style.GlowMaterial);
    }

    private void HideLayer(Image layer)
    {
        ItemEnhancementGlow glow = GlowOf(layer);
        if (glow != null) glow.Clear();
        if (layer.gameObject.activeSelf) layer.gameObject.SetActive(false);
    }

    private void ClearLayers(bool keepApply)
    {
        HideLayer(_aura);
        HideLayer(_orbitBack);
        HideLayer(_orbitFront);
        HideLayer(_fx);
        foreach (Image corner in _corners) HideLayer(corner);
        if (!keepApply || !IsApplyPlaying) HideLayer(_apply);
    }

    /// <summary>
    /// Where the item sprite is drawn: its center in cell space (as an offset from the cell center, on whole pixels), its drawn size
    /// (native size times the integer fit of <c>RaidInventorySlotView.FitIconToBox</c>) and the effect pixel size.
    /// </summary>
    private bool TryGetItemGeometry(out Vector2 center, out Vector2 drawn, out float grid)
    {
        center = default;
        drawn = default;
        grid = 1f;
        if (_icon == null || _icon.sprite == null || !_icon.enabled) return false;
        Sprite sprite = _icon.sprite;
        // A sliced or atlased icon would be sampled at the wrong texels: no item-layer effects, the cell keeps its plain icon.
        if (!ItemEnhancementFxRules.IsWholeUnpackedSprite(sprite, out string problem))
        {
            ReportUnusableIcon(sprite, problem);
            return false;
        }

        RectTransform icon = _icon.rectTransform;
        Vector2 box = icon.rect.size;
        int factor = box.x > 0f && box.y > 0f
            ? Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(box.x / sprite.rect.width, box.y / sprite.rect.height)))
            : 1;
        drawn = sprite.rect.size * factor;
        grid = ComputeEffectGrid(factor);
        var cell = (RectTransform)transform.parent;
        Vector3 local = cell.InverseTransformPoint(icon.TransformPoint(icon.rect.center));
        center = new Vector2(Mathf.Round(local.x - cell.rect.center.x), Mathf.Round(local.y - cell.rect.center.y));
        return true;
    }

    // An item icon the effects cannot draw over is an asset authoring error: report it once per sprite, with the sprite as context.
    private static void ReportUnusableIcon(Sprite sprite, string problem)
    {
        if (!ReportedIcons.Add(sprite.GetEntityId())) return;
        Debug.LogError($"{nameof(ItemEnhancementBadgeView)}: item icon '{sprite.name}' is {problem}; the item effects need a whole, " +
            "unpacked texture, so its cells show the plain icon.", sprite);
    }

    // Centers a layer on the item: anchored to the cell middle, whole-pixel offset, size in whole effect pixels.
    private static void PlaceLayer(Image layer, Vector2 center, Vector2 size, Sprite sprite)
    {
        RectTransform rect = layer.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        rect.anchoredPosition = center;
        rect.localScale = Vector3.one;
        if (!ReferenceEquals(layer.sprite, sprite)) layer.sprite = sprite;
    }

    private float Seed()
    {
        if (_seed < 0f) _seed = Mathf.Abs(GetHashCode() * 0.61803398f) % 1f;
        return _seed;
    }

    private static ItemEnhancementGlow GlowOf(Image layer) => layer.GetComponent<ItemEnhancementGlow>();

    // A badge missing a reference is a prefab authoring error: report it once and show nothing instead of failing every refresh.
    private bool HasRequiredReferences()
    {
        bool valid = _profile != null && _style != null && _style.GlowMaterial != null && _aura != null && _orbitBack != null &&
            _orbitFront != null && _fx != null && _apply != null && _corners != null && _corners.Length == 4;
        for (int index = 0; valid && index < _corners.Length; index++) valid = _corners[index] != null;
        if (!valid && !_loggedMissingReference)
        {
            _loggedMissingReference = true;
            Debug.LogError($"{nameof(ItemEnhancementBadgeView)} on '{name}' has an unassigned reference; its slot shows no enhancement.", this);
        }

        return valid;
    }
}
