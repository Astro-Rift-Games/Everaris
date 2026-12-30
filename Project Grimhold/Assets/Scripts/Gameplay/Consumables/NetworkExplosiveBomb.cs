using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Networked explosive device thrown via CON_EXPLOSIVE_BOMB (Doc 14 TASK-233).
/// Moves along a parabolic trajectory towards the target position, detonates 1.5 seconds after launch,
/// and deals 50 neutral base damage in a 2.5m radius.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(NetworkTransform))]
public sealed class NetworkExplosiveBomb : NetworkBehaviour
{
    [SerializeField, Min(0f)]
    private float _damage = 50f;

    [SerializeField, Min(0.1f)]
    private float _radius = 2.5f;

    [SerializeField, Min(0.1f)]
    private float _fuseSeconds = 1.5f;

    [SerializeField, Min(0.1f)]
    private float _flightDuration = 0.75f;

    [SerializeField, Min(0f)]
    private float _arcHeight = 1.2f;

    [SerializeField]
    private LayerMask _impactLayerMask;

    [SerializeField]
    private Transform _visualRoot;

    [SerializeField]
    private ParticleSystem _explosionParticles;

    [SerializeField]
    private AudioClip _explosionSound;

    [SerializeField, Min(0.1f)]
    [Tooltip("Seconds the bomb object stays alive after detonating so every peer observes the replicated detonation marker before it is despawned.")]
    private float _postDetonationSeconds = 1f;

    private bool _detonationPresented;

    private IDamageResolver _damageResolver;

    [Networked]
    private Vector2 StartPosition { get; set; }

    [Networked]
    private Vector2 TargetPosition { get; set; }

    [Networked]
    private TickTimer FuseTimer { get; set; }

    [Networked]
    private int OwnerEntityIdValue { get; set; }

    [Networked]
    private NetworkBool HasDetonated { get; set; }

    [Networked]
    private TickTimer DespawnTimer { get; set; }

    [Networked]
    public byte ElevationFloorIndex { get; private set; }

    [Networked]
    public sbyte ElevationBandValue { get; private set; }

    private ElevationConfig _elevationConfig;

    public ElevationBand EffectiveElevationBand => Object != null && Object.IsValid
        ? ElevationMath.ClampBand(ElevationBandValue)
        : ElevationBand.Base;

    public float Damage { get => _damage; set => _damage = value; }
    public float Radius { get => _radius; set => _radius = value; }
    public float FuseSeconds { get => _fuseSeconds; set => _fuseSeconds = value; }
    public bool IsDetonated => HasDetonated;

    /// <summary>Raised once per detonation on every peer when the replicated detonation marker is observed (position, radius).</summary>
    public event Action<Vector2, float> DetonationPresented;

    public void InitializeNetworkState(EntityId ownerId, Vector2 start, Vector2 target, IDamageResolver resolver = null,
        byte floorIndex = 0, ElevationBand elevationBand = ElevationBand.Base, ElevationConfig elevationConfig = null)
    {
        if (!HasStateAuthority) return;

        ElevationBand clampedBand = ElevationMath.ClampBand((int)elevationBand);
        ElevationFloorIndex = floorIndex;
        ElevationBandValue = (sbyte)clampedBand;
        _elevationConfig = elevationConfig;
        OwnerEntityIdValue = ownerId.Value;
        StartPosition = start;
        // A thrown bomb lands against the first wall or closed door on its cota instead of passing through it.
        TargetPosition = WorldOcclusion.ClampToFirstObstacle(start, target, floorIndex, clampedBand);
        FuseTimer = TickTimer.CreateFromSeconds(Runner, _fuseSeconds);
        HasDetonated = false;
        _damageResolver = resolver;
    }

    public void SetDamageResolver(IDamageResolver resolver)
    {
        _damageResolver = resolver;
    }

    public override void Spawned()
    {
        // A peer that receives the bomb already detonated (late join, resync) must not replay the explosion.
        _detonationPresented = HasDetonated;

        if (_damageResolver == null)
        {
            _damageResolver = GetComponent<IDamageResolver>() ?? GetComponentInChildren<IDamageResolver>();
        }

        if (_impactLayerMask.value == 0)
        {
            _impactLayerMask = (1 << 7) | (1 << 10) | (1 << 11); // Character, Enemies, Obstacles
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || !Runner.IsForward) return;

        if (HasDetonated)
        {
            if (DespawnTimer.ExpiredOrNotRunning(Runner))
            {
                Runner.Despawn(Object);
            }
            return;
        }

        if (FuseTimer.Expired(Runner))
        {
            Detonate();
            return;
        }

        // Parabolic trajectory towards TargetPosition
        float remaining = FuseTimer.RemainingTime(Runner) ?? 0f;
        float elapsed = Mathf.Max(0f, _fuseSeconds - remaining);
        float tau = Mathf.Clamp01(elapsed / _flightDuration);

        Vector2 currentPlanePos = Vector2.Lerp(StartPosition, TargetPosition, tau);
        transform.position = currentPlanePos;
    }

    public override void Render()
    {
        if (HasDetonated)
        {
            // Presentation observes the replicated marker on every peer (State Authority included), once.
            if (!_detonationPresented)
            {
                _detonationPresented = true;
                PresentDetonation(TargetPosition, _radius);
            }

            if (_visualRoot != null)
            {
                _visualRoot.localPosition = Vector3.zero;
                _visualRoot.gameObject.SetActive(false);
            }
            return;
        }

        if (_visualRoot == null) return;

        float remaining = FuseTimer.RemainingTime(Runner) ?? 0f;
        float elapsed = Mathf.Max(0f, _fuseSeconds - remaining);
        float tau = Mathf.Clamp01(elapsed / _flightDuration);

        float arc = 4f * _arcHeight * tau * (1f - tau);
        _visualRoot.localPosition = new Vector3(0f, arc, 0f);
    }

    private void Detonate()
    {
        HasDetonated = true;
        transform.position = TargetPosition;
        if (_visualRoot != null) _visualRoot.localPosition = Vector3.zero;

        EntityRegistry registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        ElevationBand bombBand = EffectiveElevationBand;
        byte bombFloor = ElevationFloorIndex;

        // Doc 24 §3.1 & §9.1: Explosive detonation wears breakable floors (-6) and emits HeavyImpact noise (80).
        NetworkBreakableFloor.ApplyWearInAreaAuthoritative(
            bombFloor, bombBand, TargetPosition, _radius, BreakableFloorWearSource.GroundImpactAbility);
        if (registry != null && Runner != null)
        {
            float noiseIntensity = NoisePerceptionRules.ResolveDefaultIntensity(NoiseEventKind.HeavyImpact, _elevationConfig);
            registry.NoiseRegistry.EmitNoise(new NoiseEvent(
                bombFloor, bombBand, TargetPosition, noiseIntensity, NoiseEventKind.HeavyImpact, Runner.Tick));
        }

        Collider2D[] colliders = Physics2D.OverlapCircleAll(TargetPosition, _radius, _impactLayerMask);

        HashSet<EntityId> hitTargets = new();
        for (int i = 0; i < colliders.Length; i++)
        {
            Collider2D col = colliders[i];
            if (col == null) continue;
            // The blast does not reach through walls or closed doors on its cota.
            if (WorldOcclusion.IsBlocked(TargetPosition, col.ClosestPoint(TargetPosition), bombFloor, bombBand)) continue;

            EntityId targetId = default;
            if (registry != null)
            {
                registry.TryGetEntityId(col, out targetId);
            }

            if (targetId.Value == 0 && col.TryGetComponent(out IDamageable colDamageable))
            {
                targetId = colDamageable.Id;
            }

            if (targetId.Value == 0 || targetId.Value == OwnerEntityIdValue) continue;
            if (!hitTargets.Add(targetId)) continue;

            // Doc 24 §6: Ground AoE only affects entities on the bomb's floor and cota ground volume.
            if (registry != null)
            {
                SpatialIdentity targetSpatial = registry.ResolveSpatialIdentityOrDefault(targetId, col.transform.position);
                VerticalMovementState targetState = registry.TryGetElevationProvider(targetId, out IElevationProvider targetElev)
                    ? targetElev.VerticalState
                    : VerticalMovementState.Grounded;
                if (!ElevationCombatRules.CanGroundAoeHit(bombFloor, bombBand, in targetSpatial, targetState, _elevationConfig))
                {
                    continue;
                }
            }

            IDamageable damageable = null;
            if (registry != null)
            {
                registry.TryGetDamageable(targetId, out damageable);
            }
            if (damageable == null)
            {
                col.TryGetComponent(out damageable);
            }

            if (damageable != null && damageable.CanReceiveDamage)
            {
                Vector2 targetPos = col.transform.position;
                Vector2 dir = (targetPos - TargetPosition).normalized;
                DamageRequest request = new DamageRequest(
                    new EntityId(OwnerEntityIdValue),
                    targetId,
                    _damage,
                    DamageType.TrueDamage,
                    dir,
                    targetPos,
                    Runner.Tick
                );

                if (_damageResolver != null)
                {
                    _damageResolver.Resolve(in request);
                }
                else
                {
                    // Fail closed: bypassing the resolver would bypass friendly-fire policy.
                    Debug.LogError($"{nameof(NetworkExplosiveBomb)} requires an {nameof(IDamageResolver)} to apply damage.", this);
                }
            }
        }

        // The object lingers so every peer can observe HasDetonated; FixedUpdateNetwork despawns it afterwards.
        DespawnTimer = TickTimer.CreateFromSeconds(Runner, _postDetonationSeconds);
    }

    private static readonly Dictionary<float, ParticleSystem> s_fireTemplates = new();
    private static Material s_fireMaterial;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        s_fireTemplates.Clear();
        s_fireMaterial = null;
    }

    private void PresentDetonation(Vector2 position, float radius)
    {
        PlayFireParticles(position, radius);

        if (_explosionSound != null && AudioManager.Instance != null)
        {
            AudioManager.Instance.PlaySfxAtElevation(_explosionSound, position, ElevationFloorIndex, EffectiveElevationBand, 1f, 1f, spatial: SfxSpatialMode.World3D);
        }

        DetonationPresented?.Invoke(position, radius);
    }

    private void PlayFireParticles(Vector2 position, float radius)
    {
        ParticleSystem prefab = _explosionParticles != null ? _explosionParticles : GetFireTemplate(radius);
        ParticleEffectPlayer.Play(prefab, position, oneShot: true);
    }

    /// <summary>Procedural explosion, used like a prefab. It is rebuilt when the scene that holds it is gone.</summary>
    private static ParticleSystem GetFireTemplate(float radius)
    {
        if (s_fireTemplates.TryGetValue(radius, out ParticleSystem template) && template != null) return template;
        return s_fireTemplates[radius] = CreateFireTemplate(radius);
    }

    private static ParticleSystem CreateFireTemplate(float radius)
    {
        GameObject go = new GameObject("VFX_ExplosiveBomb_Fire");
        go.SetActive(false);

        ParticleSystem ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 0.5f;
        main.loop = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.6f, 1.1f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(1.5f, Mathf.Max(2f, radius * 2.2f));
        main.startSize = new ParticleSystem.MinMaxCurve(0.35f, 0.7f);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.playOnAwake = false;

        var emission = ps.emission;
        emission.enabled = true;
        emission.rateOverTime = 0f;
        emission.SetBursts(new ParticleSystem.Burst[] { new(0f, 40, 55) });

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Circle;
        shape.radius = Mathf.Max(0.2f, radius * 0.35f);

        var colOverLifetime = ps.colorOverLifetime;
        colOverLifetime.enabled = true;
        Gradient grad = new Gradient();
        grad.SetKeys(
            new GradientColorKey[]
            {
                new(new Color(1f, 0.95f, 0.25f), 0f),
                new(new Color(1f, 0.45f, 0.05f), 0.35f),
                new(new Color(0.85f, 0.15f, 0.02f), 0.7f),
                new(new Color(0.2f, 0.15f, 0.15f), 1.0f)
            },
            new GradientAlphaKey[]
            {
                new(1.0f, 0f),
                new(0.9f, 0.4f),
                new(0.4f, 0.75f),
                new(0f, 1.0f)
            }
        );
        colOverLifetime.color = new ParticleSystem.MinMaxGradient(grad);

        var sizeOverLifetime = ps.sizeOverLifetime;
        sizeOverLifetime.enabled = true;
        AnimationCurve sizeCurve = new AnimationCurve();
        sizeCurve.AddKey(0f, 0.4f);
        sizeCurve.AddKey(0.25f, 1.0f);
        sizeCurve.AddKey(1f, 0f);
        sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);

        ParticleSystemRenderer renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.sortingLayerName = "VFX";
        renderer.sortingOrder = 10;
        if (s_fireMaterial == null) s_fireMaterial = Resources.Load<Material>("Materials/Default-Particle");
        if (s_fireMaterial == null)
        {
            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Particles/Standard Unlit");
            if (shader != null) s_fireMaterial = new Material(shader);
        }
        if (s_fireMaterial != null) renderer.sharedMaterial = s_fireMaterial;
        return ps;
    }

    public void Configure(float damage, float radius, float fuseSeconds)
    {
        _damage = damage;
        _radius = radius;
        _fuseSeconds = fuseSeconds;
    }

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, _radius);
    }
#endif
}
