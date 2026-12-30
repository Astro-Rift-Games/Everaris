using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;

/// <summary>
/// Local, presentation-only copy of a projectile sprite left embedded at its impact point.
/// It never touches simulation: it follows an optional body, mirrors that body's vision opacity,
/// holds, fades out and returns to <see cref="LocalEffectPool"/>. A destroyed body ends it immediately, and so does an anchor
/// collider that was disabled, deactivated or destroyed (for example a broken breakable object), or a
/// body whose <see cref="IStuckProjectileSurface"/> stops holding stuck projectiles.
/// The copy shows only the trailing part of the sprite, cut at the surface, so it reads as embedded.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(SpriteRenderer))]
public sealed class StuckProjectileVisual : MonoBehaviour
{
    // Floor for |flight . normal| so near-grazing hits do not blow the sinking depth up.
    private const float MinObliqueCosine = 0.35f;

    private SpriteRenderer _renderer;
    private Transform _target;
    private bool _hasTarget;
    private Vector3 _targetOffset;
    private EntityVisibilityPresenter _targetVisibility;
    private IStuckProjectileSurface _targetSurface;
    private Collider2D _anchor;
    private bool _hasAnchor;
    private Vector3 _anchorOffset;
    private Color _baseColor;
    private float _holdSeconds;
    private float _fadeSeconds;
    private float _elapsed;
    private Sprite _ownedSprite;
    private LocalEffectPool _pool;

    public bool IsExpired { get; private set; }

    /// <summary>
    /// Creates a world-rooted copy of <paramref name="source"/> whose cut edge sits at
    /// <paramref name="worldPosition"/>. The tip side along <paramref name="flightDirection"/> is cropped away,
    /// keeping <paramref name="visibleFraction"/> of the sprite length. A non-null <paramref name="target"/>
    /// is followed with a world-space offset. An optional <paramref name="anchor"/> collider ends the visual as soon
    /// as it is destroyed, disabled or deactivated, and, with no <paramref name="target"/>, is followed instead.
    /// <paramref name="extraKeptWorldLength"/> keeps that much more sprite length behind the cut edge, so a cut edge
    /// sunk deeper into the surface (oblique hit) leaves the same length visible outside.
    /// </summary>
    public static StuckProjectileVisual Create(SpriteRenderer source, Vector3 worldPosition, Vector2 flightDirection,
        float visibleFraction, Transform target, float holdSeconds, float fadeSeconds, int sortingLayerId,
        Collider2D anchor = null, float extraKeptWorldLength = 0f)
    {
        LocalEffectPool pool = LocalEffectPool.Active;
        Sprite cropped = null;
        if (StuckSpriteCut.TryResolve(source, flightDirection, visibleFraction, extraKeptWorldLength, out StuckSpriteCut cut))
            cropped = pool != null ? pool.GetCutSprite(in cut) : cut.CreateSprite();
        StuckProjectileVisual visual = pool != null ? pool.TakeStuckProjectile() : CreateInstance();
        Transform sourceTransform = source.transform;
        visual.transform.SetPositionAndRotation(worldPosition, sourceTransform.rotation);
        visual.transform.localScale = sourceTransform.lossyScale;

        SpriteRenderer copy = visual._renderer;
        copy.sprite = cropped != null ? cropped : source.sprite;
        copy.color = source.color;
        copy.flipX = source.flipX;
        copy.flipY = source.flipY;
        copy.sharedMaterial = source.sharedMaterial;
        copy.sortingLayerID = sortingLayerId;
        copy.sortingOrder = source.sortingOrder;

        visual._pool = pool;
        visual._ownedSprite = pool != null ? null : cropped;
        visual.Initialize(target, anchor, holdSeconds, fadeSeconds);
        return visual;
    }

    internal static StuckProjectileVisual CreateInstance()
    {
        var root = new GameObject("StuckProjectile");
        SpriteRenderer renderer = root.AddComponent<SpriteRenderer>();
        StuckProjectileVisual visual = root.AddComponent<StuckProjectileVisual>();
        visual._renderer = renderer;
        return visual;
    }

    /// <summary>Drops the references of the finished use while the pool keeps this visual.</summary>
    internal void Clear()
    {
        _renderer.sprite = null;
        _target = null;
        _targetVisibility = null;
        _targetSurface = null;
        _anchor = null;
    }

    /// <summary>
    /// Extra distance along the flight the cut edge must sink so both of its ends reach a surface hit at an angle.
    /// The edge is perpendicular to the flight, so its end sits off the surface by
    /// <c>(width / 2) * |perpendicular . normal|</c>; dividing by <c>|flight . normal|</c> (floored so grazing
    /// hits stay bounded) gives the depth, clamped to <paramref name="edgeWidth"/>. Head-on hits need none.
    /// </summary>
    public static float ComputeObliqueDepth(Vector2 flightDirection, Vector2 surfaceNormal, float edgeWidth)
    {
        if (edgeWidth <= 0f || flightDirection.sqrMagnitude < 1e-6f || surfaceNormal.sqrMagnitude < 1e-6f) return 0f;
        Vector2 flight = flightDirection.normalized;
        Vector2 normal = surfaceNormal.normalized;
        float across = Mathf.Abs(flight.x * normal.y - flight.y * normal.x);
        float along = Mathf.Abs(Vector2.Dot(flight, normal));
        return Mathf.Clamp(edgeWidth * 0.5f * across / Mathf.Max(along, MinObliqueCosine), 0f, edgeWidth);
    }

    /// <summary>False only when <paramref name="body"/> exposes a surface that currently refuses stuck projectiles.</summary>
    public static bool BodyHoldsStuckProjectiles(Transform body)
    {
        IStuckProjectileSurface surface = body.GetComponentInChildren<IStuckProjectileSurface>();
        return surface == null || surface.HoldsStuckProjectiles;
    }

    /// <summary>Destroys the cropped sprite this visual created; the source sprite is never touched.</summary>
    public void ReleaseOwnedSprite()
    {
        if (_ownedSprite == null) return;
        if (Application.isPlaying) Destroy(_ownedSprite);
        else DestroyImmediate(_ownedSprite);
        _ownedSprite = null;
    }

    /// <summary>Opacity multiplier for <paramref name="elapsed"/> seconds: 1 while holding, then linear to 0.</summary>
    public static float EvaluateFade(float elapsed, float holdSeconds, float fadeSeconds)
    {
        if (elapsed <= holdSeconds) return 1f;
        if (fadeSeconds <= 0f) return 0f;
        return Mathf.Clamp01(1f - (elapsed - holdSeconds) / fadeSeconds);
    }

    /// <summary>Advances the visual; returns true once it has expired and must be released.</summary>
    public bool Tick(float deltaTime)
    {
        if (IsExpired) return true;

        if (_hasTarget && _target == null)
            return Expire();
        if (_hasAnchor && (_anchor == null || !_anchor.enabled || !_anchor.gameObject.activeInHierarchy))
            return Expire();
        if (_targetSurface != null && !_targetSurface.HoldsStuckProjectiles)
            return Expire();

        _elapsed += Mathf.Max(0f, deltaTime);
        if (_elapsed >= _holdSeconds + _fadeSeconds)
            return Expire();

        if (_hasTarget) transform.position = _target.position + _targetOffset;
        else if (_hasAnchor) transform.position = _anchor.transform.position + _anchorOffset;

        float visibility = _targetVisibility != null ? _targetVisibility.AppliedAlpha : 1f;
        _renderer.forceRenderingOff = visibility <= 0f;
        Color color = _baseColor;
        color.a *= EvaluateFade(_elapsed, _holdSeconds, _fadeSeconds) * visibility;
        _renderer.color = color;
        return false;
    }

    private void Initialize(Transform target, Collider2D anchor, float holdSeconds, float fadeSeconds)
    {
        IsExpired = false;
        _elapsed = 0f;
        _renderer.forceRenderingOff = false;
        _baseColor = _renderer.color;
        _targetVisibility = null;
        _targetSurface = null;
        _holdSeconds = Mathf.Max(0f, holdSeconds);
        _fadeSeconds = Mathf.Max(0f, fadeSeconds);
        _target = target;
        _hasTarget = target != null;
        _anchor = anchor;
        _hasAnchor = anchor != null;
        if (_hasAnchor) _anchorOffset = transform.position - anchor.transform.position;
        if (!_hasTarget) return;

        _targetOffset = transform.position - target.position;
        _targetVisibility = target.GetComponentInChildren<EntityVisibilityPresenter>();
        _targetSurface = target.GetComponentInChildren<IStuckProjectileSurface>();
    }

    private bool Expire()
    {
        IsExpired = true;
        Color color = _baseColor;
        color.a = 0f;
        _renderer.color = color;
        return true;
    }

    private void OnDestroy()
    {
        ReleaseOwnedSprite();
    }

    private void LateUpdate()
    {
        if (!Tick(Time.deltaTime)) return;
        if (_pool != null) _pool.Park(this);
        else Destroy(gameObject);
    }
}
