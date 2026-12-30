using System;
using UnityEngine;

/// <summary>The part of a projectile sprite that stays outside the surface. Equal cuts can share one sprite.</summary>
public readonly struct StuckSpriteCut : IEquatable<StuckSpriteCut>
{
    private readonly Sprite _source;
    private readonly bool _alongX;
    private readonly bool _tipAtMax;
    private readonly int _keptPixels;

    private StuckSpriteCut(Sprite source, bool alongX, bool tipAtMax, int keptPixels)
    {
        _source = source;
        _alongX = alongX;
        _tipAtMax = tipAtMax;
        _keptPixels = keptPixels;
    }

    /// <summary>
    /// Keeps the trailing part of the source sprite (opposite the tip, as seen through the renderer's rotation and flips).
    /// False when the sprite cannot be cropped (missing or Tight-packed), so the caller falls back to the uncropped sprite.
    /// </summary>
    public static bool TryResolve(SpriteRenderer source, Vector2 flightDirection, float visibleFraction, float extraKeptWorldLength,
        out StuckSpriteCut cut)
    {
        cut = default;
        Sprite sprite = source.sprite;
        if (sprite == null || (sprite.packed && sprite.packingMode == SpritePackingMode.Tight)) return false;

        Rect rect = SourceRect(sprite);
        Vector2 local = source.transform.InverseTransformDirection(flightDirection);
        if (source.flipX) local.x = -local.x;
        if (source.flipY) local.y = -local.y;

        bool alongX = Mathf.Abs(local.x) >= Mathf.Abs(local.y);
        bool tipAtMax = (alongX ? local.x : local.y) >= 0f;
        float length = alongX ? rect.width : rect.height;
        Vector3 scale = source.transform.lossyScale;
        float axisScale = Mathf.Max(Mathf.Abs(alongX ? scale.x : scale.y), 1e-6f);
        float extraPixels = Mathf.Max(0f, extraKeptWorldLength) * sprite.pixelsPerUnit / axisScale;
        int kept = (int)Mathf.Clamp(Mathf.RoundToInt(length * Mathf.Clamp01(visibleFraction) + extraPixels), 1f, length);
        cut = new StuckSpriteCut(sprite, alongX, tipAtMax, kept);
        return true;
    }

    /// <summary>Creates the sprite, with its pivot on the cut edge. The caller owns it.</summary>
    public Sprite CreateSprite()
    {
        Rect rect = SourceRect(_source);
        Vector2 pivot = new Vector2(_source.pivot.x / rect.width, _source.pivot.y / rect.height);
        float cutPivot = _tipAtMax ? 1f : 0f;
        if (_alongX)
        {
            rect = new Rect(_tipAtMax ? rect.x : rect.xMax - _keptPixels, rect.y, _keptPixels, rect.height);
            pivot.x = cutPivot;
        }
        else
        {
            rect = new Rect(rect.x, _tipAtMax ? rect.y : rect.yMax - _keptPixels, rect.width, _keptPixels);
            pivot.y = cutPivot;
        }

        Sprite cropped = Sprite.Create(_source.texture, rect, pivot, _source.pixelsPerUnit, 0, SpriteMeshType.FullRect);
        cropped.name = _source.name + " (stuck)";
        return cropped;
    }

    public bool Equals(StuckSpriteCut other) => ReferenceEquals(_source, other._source) && _alongX == other._alongX &&
        _tipAtMax == other._tipAtMax && _keptPixels == other._keptPixels;

    public override bool Equals(object obj) => obj is StuckSpriteCut other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_source.GetHashCode(), _alongX, _tipAtMax, _keptPixels);

    private static Rect SourceRect(Sprite sprite) => sprite.packed ? sprite.textureRect : sprite.rect;
}
