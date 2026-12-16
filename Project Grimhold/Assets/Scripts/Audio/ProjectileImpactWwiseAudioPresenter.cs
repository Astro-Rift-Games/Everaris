using UnityEngine;

/// <summary>
/// Presentation-layer Wwise presenter for ranged/magic/thrown projectile impacts
/// (<see cref="WwiseIdHash.AttackHitProjectileEventId"/> + <c>Material</c> switch group).
/// Observes <see cref="NetworkProjectile.ImpactResolved"/> and posts on the projectile's
/// own <see cref="AkGameObj"/> at the contact point (Wwise lets one-shots finish after unregister).
/// Suppresses <c>Attack_Hit_Projectile</c> on destructibles (Option B: <c>Destructible_*</c>),
/// enemies (<c>Enemy_*</c>), and active shield blocks (<c>ShieldAttackBlocked</c>).
/// </summary>
[DisallowMultipleComponent]
public sealed class ProjectileImpactWwiseAudioPresenter : MonoBehaviour
{
    [SerializeField] private NetworkProjectile _projectile;

    [Header("Wwise Event (Optional Override)")]
    [Tooltip("Optional Wwise Picker reference for Attack_Hit_Projectile. Falls back to precomputed numeric ID when unassigned.")]
    [SerializeField] private AK.Wwise.Event _impactEvent;

    private IWwiseProjectileImpactAudioSink _sinkOverride;

    private IWwiseProjectileImpactAudioSink ActiveSink => _sinkOverride ?? WwiseProjectileImpactAudioSink.Instance;

    internal void SetSinkOverride(IWwiseProjectileImpactAudioSink sink) => _sinkOverride = sink;

    private void Awake()
    {
        if (_projectile == null)
        {
            _projectile = GetComponent<NetworkProjectile>();
        }
    }

    private void OnEnable()
    {
        if (_projectile != null)
        {
            _projectile.ImpactResolved += OnImpactResolved;
        }
    }

    private void OnDisable()
    {
        if (_projectile != null)
        {
            _projectile.ImpactResolved -= OnImpactResolved;
        }
    }

    internal void OnImpactResolved(Vector2 position, bool isGeometryImpact)
    {
        Vector2 contactPoint = position;
        int impactMask = 0;
        bool wasIntercepted = false;
        Transform target = null;

        if (_projectile != null)
        {
            if (_projectile.TryGetImpactSurfacePoint(out Vector2 surfacePoint))
            {
                contactPoint = surfacePoint;
            }

            impactMask = _projectile.ImpactLayerMask;
            wasIntercepted = _projectile.WasImpactIntercepted;
            if (!wasIntercepted && !isGeometryImpact)
            {
                _projectile.TryGetImpactTarget(out target, out _);
            }
        }

        DispatchImpact(contactPoint, isGeometryImpact, wasIntercepted, target, impactMask);
    }

    internal void DispatchImpact(
        Vector2 contactPoint,
        bool isGeometryImpact,
        bool wasIntercepted,
        Transform target,
        int impactMask = 0)
    {
        AudioSurface surface;

        if (wasIntercepted)
        {
            surface = AudioSurface.Shield;
        }
        else if (!isGeometryImpact && target != null)
        {
            if (AudioMaterialResolver.ShouldSuppressWeaponImpactAudio(target) ||
                AudioMaterialResolver.IsBlockingWithShield(target, transform.right))
            {
                return;
            }

            surface = AudioMaterialResolver.ResolveTargetSurface(target, transform.right, AudioSurface.Cloth);
        }
        else if (isGeometryImpact)
        {
            surface = AudioMaterialResolver.ResolveGeometrySurface(contactPoint, impactMask, AudioSurface.Wall);
        }
        else
        {
            surface = AudioSurface.Cloth;
        }

        uint eventId = _impactEvent != null && _impactEvent.IsValid()
            ? _impactEvent.Id
            : WwiseIdHash.AttackHitProjectileEventId;
        uint materialSwitchId = WwiseIdHash.GetMaterialSwitchId(surface);

        ActiveSink?.PostProjectileImpact(
            eventId,
            WwiseIdHash.MaterialSwitchGroupId,
            materialSwitchId,
            gameObject,
            new Vector3(contactPoint.x, contactPoint.y, transform.position.z));
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (_projectile == null)
        {
            _projectile = GetComponent<NetworkProjectile>();
        }
    }
#endif
}
