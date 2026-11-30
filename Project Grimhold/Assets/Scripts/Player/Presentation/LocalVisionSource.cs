using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Local-only vision producer for a raid avatar: an unlimited-range facing cone plus a near
/// radius, both occluded by obstacle colliders. It renders nothing in game and owns no networked
/// state. <see cref="LocalPlayerVisibilityBinder"/> registers it as the viewer only for the local
/// current avatar; the local spectator registers the spectated avatar's source instead.
/// </summary>
[DisallowMultipleComponent]
public sealed class LocalVisionSource : MonoBehaviour, IVisionViewer
{
    private const int HitBufferSize = 8;

    private readonly struct CachedLight2DRadii
    {
        public readonly Light2D Light;
        public readonly float BaseInnerRadius;
        public readonly float BaseOuterRadius;

        public CachedLight2DRadii(Light2D light, float baseInnerRadius, float baseOuterRadius)
        {
            Light = light;
            BaseInnerRadius = baseInnerRadius;
            BaseOuterRadius = baseOuterRadius;
        }
    }

    [SerializeField] private VisibilitySettings _settings;
    [SerializeField] private PlayerMovementNetworkController _movement;
    [SerializeField] private PlayerInventoryPassiveEffectsController _passiveEffects;

    [Tooltip("Vision origin. Defaults to this transform when empty.")]
    [SerializeField] private Transform _origin;

    [Tooltip("Facing used while the avatar has no usable facing direction.")]
    [SerializeField] private Vector2 _fallbackFacing = Vector2.down;

    [Header("Debug Gizmos")]
    [Tooltip("Draws the near radius and the occluded cone in the Scene view.")]
    [SerializeField] private bool _drawGizmos = true;

    [Tooltip("Number of rays used to draw the cone and where obstacles cut it.")]
    [SerializeField, Range(4, 128)] private int _gizmoRayCount = 32;

    [Tooltip("Drawing length for cone rays that hit nothing. Visual only; vision itself has no range limit.")]
    [SerializeField, Min(1f)] private float _gizmoRayLength = 30f;

    private readonly RaycastHit2D[] _hitBuffer = new RaycastHit2D[HitBufferSize];
    private readonly VisionFacingSmoother _facingSmoother = new VisionFacingSmoother();
    private IElevationProvider _elevationProvider;
    private bool _elevationProviderChecked;
    private CachedLight2DRadii[] _cachedAvatarLights;
    private float _lastAppliedLightMultiplier = 1f;
    private bool _hasLoggedMissingDependencies;

    internal bool AllowUnspawnedForTesting { get; set; }

    /// <summary>Root of the avatar that owns this viewer; its own colliders and targets are never hidden.</summary>
    public Transform ViewerRoot => _movement != null ? _movement.transform : transform;

    private void Awake()
    {
        CachePassiveDependencies();
        CacheAvatarLights();
    }

    private void OnDisable()
    {
        ApplyAvatarLightMultiplier(1f);
        _facingSmoother.Reset();
    }

    /// <summary>
    /// Builds this frame's vision query. Fails while dependencies are missing or the avatar
    /// is not spawned, which the visibility system treats as "no viewer".
    /// </summary>
    public bool TryBuildQuery(out VisionQuery query)
    {
        query = default;
        if (!gameObject.activeInHierarchy || !HasValidDependencies() || (!IsSpawned() && !AllowUnspawnedForTesting))
        {
            return false;
        }

        float visionMultiplier = ResolveVisionRadiusMultiplier();
        ApplyAvatarLightMultiplier(visionMultiplier);

        if (!_elevationProviderChecked && _movement != null)
        {
            _elevationProvider = _movement.GetComponent<IElevationProvider>();
            _elevationProviderChecked = true;
        }

        byte viewerFloor = _elevationProvider != null ? _elevationProvider.FloorIndex : (byte)0;
        ElevationBand viewerBand = _elevationProvider != null ? _elevationProvider.EffectiveBand : ElevationBand.Base;
        float viewerHeight = _elevationProvider != null ? _elevationProvider.LogicalHeight : 0f;

        query = new VisionQuery(
            ResolveOrigin(),
            // Smoothed once per frame: entity visibility and the fog edge share this facing.
            _facingSmoother.Step(ResolveFacing(), _settings.FacingSharpness, Time.deltaTime, Time.frameCount),
            _settings.NearRadius * visionMultiplier,
            VisionConeRules.CosineOfHalfAngle(_settings.ConeAngleDegrees),
            _settings.ObstacleLayer,
            _hitBuffer,
            ViewerRoot,
            _settings.FadeTimings,
            visionMultiplier,
            _settings.ConeEdgeSoftDegrees,
            viewerFloor,
            viewerBand,
            viewerHeight);
        return true;
    }

    public float ResolveVisionRadiusMultiplier()
    {
        if (_passiveEffects == null)
        {
            CachePassiveDependencies();
        }

        if (_passiveEffects != null)
        {
            return _passiveEffects.VisionRadiusMultiplier;
        }

        return 1f;
    }

    internal void RefreshCachedAvatarLightsForTesting()
    {
        _lastAppliedLightMultiplier = 1f;
        CacheAvatarLights();
    }

    private void CachePassiveDependencies()
    {
        if (_passiveEffects != null)
        {
            return;
        }

        if (_movement != null)
        {
            _passiveEffects = _movement.GetComponent<PlayerInventoryPassiveEffectsController>();
        }

        if (_passiveEffects == null)
        {
            _passiveEffects = GetComponentInParent<PlayerInventoryPassiveEffectsController>();
        }
    }

    private void CacheAvatarLights()
    {
        Transform root = ViewerRoot;
        if (root == null)
        {
            return;
        }

        Light2D[] lights = root.GetComponentsInChildren<Light2D>(true);
        if (lights == null || lights.Length == 0)
        {
            return;
        }

        _cachedAvatarLights = new CachedLight2DRadii[lights.Length];
        for (int i = 0; i < lights.Length; i++)
        {
            Light2D light = lights[i];
            if (light == null)
            {
                continue;
            }

            _cachedAvatarLights[i] = new CachedLight2DRadii(
                light,
                light.pointLightInnerRadius,
                light.pointLightOuterRadius);
        }
    }

    private void ApplyAvatarLightMultiplier(float multiplier)
    {
        if (_cachedAvatarLights == null || Mathf.Approximately(_lastAppliedLightMultiplier, multiplier))
        {
            return;
        }

        _lastAppliedLightMultiplier = multiplier;
        for (int i = 0; i < _cachedAvatarLights.Length; i++)
        {
            CachedLight2DRadii entry = _cachedAvatarLights[i];
            if (entry.Light == null)
            {
                continue;
            }

            entry.Light.pointLightInnerRadius = entry.BaseInnerRadius * multiplier;
            entry.Light.pointLightOuterRadius = entry.BaseOuterRadius * multiplier;
        }
    }

    private bool IsSpawned()
    {
        return _movement != null && _movement.Object != null && _movement.Object.IsValid;
    }

    private Vector2 ResolveOrigin()
    {
        Transform origin = _origin != null ? _origin : transform;
        return origin.position;
    }

    private Vector2 ResolveFacing()
    {
        Vector2 facing = IsSpawned() ? _movement.FacingDirection : _fallbackFacing;
        return VisionConeRules.ResolveFacing(facing, _fallbackFacing);
    }

    private bool HasValidDependencies()
    {
        if (_settings != null && _movement != null)
        {
            return true;
        }

        if (!_hasLoggedMissingDependencies)
        {
            _hasLoggedMissingDependencies = true;
            Debug.LogError(
                $"{nameof(LocalVisionSource)} requires {nameof(VisibilitySettings)} and {nameof(PlayerMovementNetworkController)} references.",
                this);
        }

        return false;
    }

#if UNITY_EDITOR
    private static readonly Color NearRadiusColor = new Color(1f, 0.85f, 0.2f, 0.9f);
    private static readonly Color ConeEdgeColor = new Color(0.2f, 1f, 0.4f, 1f);
    private static readonly Color ConeRayColor = new Color(0.2f, 1f, 0.4f, 0.35f);
    private static readonly Color BlockedColor = new Color(1f, 0.25f, 0.2f, 1f);
    private const float BlockedMarkerSize = 0.12f;
    private const int NearRadiusSegments = 48;

    private void OnValidate()
    {
        if (_movement == null)
        {
            _movement = GetComponentInParent<PlayerMovementNetworkController>();
        }

        CachePassiveDependencies();
    }

    private void OnDrawGizmos()
    {
        if (!_drawGizmos || _settings == null)
        {
            return;
        }

        Vector2 origin = ResolveOrigin();
        Vector2 facing = ResolveFacing();
        DrawNearRadius(origin, _settings.NearRadius * ResolveVisionRadiusMultiplier());
        DrawCone(origin, facing);
    }

    private static void DrawNearRadius(Vector2 origin, float radius)
    {
        if (radius <= 0f)
        {
            return;
        }

        Gizmos.color = NearRadiusColor;
        Vector3 previous = origin + Vector2.right * radius;
        for (int i = 1; i <= NearRadiusSegments; i++)
        {
            float angle = i * Mathf.PI * 2f / NearRadiusSegments;
            Vector3 next = origin + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
            Gizmos.DrawLine(previous, next);
            previous = next;
        }
    }

    private void DrawCone(Vector2 origin, Vector2 facing)
    {
        float coneAngle = Mathf.Clamp(_settings.ConeAngleDegrees, 0f, 360f);
        float halfAngle = coneAngle * 0.5f;
        float facingAngle = Mathf.Atan2(facing.y, facing.x) * Mathf.Rad2Deg;
        int rayCount = Mathf.Max(2, _gizmoRayCount);

        for (int i = 0; i <= rayCount; i++)
        {
            float angle = (facingAngle - halfAngle + coneAngle * i / rayCount) * Mathf.Deg2Rad;
            Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            bool isEdge = i == 0 || i == rayCount;
            DrawConeRay(origin, direction, isEdge);
        }
    }

    private void DrawConeRay(Vector2 origin, Vector2 direction, bool isEdge)
    {
        RaycastHit2D hit = Physics2D.Raycast(origin, direction, _gizmoRayLength, _settings.ObstacleLayer);
        bool blocked = hit.collider != null && !hit.collider.transform.IsChildOf(ViewerRoot);
        Vector2 end = blocked ? hit.point : origin + direction * _gizmoRayLength;

        Gizmos.color = isEdge ? ConeEdgeColor : ConeRayColor;
        Gizmos.DrawLine(origin, end);

        if (blocked)
        {
            Gizmos.color = BlockedColor;
            Gizmos.DrawWireCube(end, Vector3.one * BlockedMarkerSize);
        }
    }
#endif
}
