using UnityEngine;

/// <summary>
/// Provisional read-only local presentation for vertical states and logical height
/// until final ART-51 modular animations are produced (TASK-353).
/// Renders smooth downward drop motion + subtle landing squash, landing dust/stone impact particles,
/// and camera shake on landing for the local player. Never mutates authoritative simulation state.
/// </summary>
[DisallowMultipleComponent]
public sealed class EntityVerticalVisualPresenter : MonoBehaviour
{
    private const float FlatHeightEpsilon = 0.001f;

    [SerializeField] private EntityElevationNetworkController _elevationController;
    [SerializeField] private Transform _visualRoot;
    [SerializeField] private float _visualHeightOffsetPerCota = 0.25f;
    [SerializeField] private float _fallDropVisualHeightPerCota = 0.65f;

    private Vector3 _baseLocalPosition;
    private Vector3 _baseLocalScale = Vector3.one;
    private bool _capturedBase;
    private bool _poseDirty;
    private VerticalMovementState _lastObservedState = VerticalMovementState.Grounded;
    private float _landingSquashTimer;
    private float _climbBobPhase;
    private ParticleSystem _landingParticles;
    private static Material _sharedParticleMaterial;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        _sharedParticleMaterial = null;
    }

    public VerticalMovementState ObservedState =>
        _elevationController != null ? _elevationController.VerticalState : VerticalMovementState.Grounded;

    public float ObservedLogicalHeight =>
        _elevationController != null ? _elevationController.LogicalHeight : 0f;

    private void Awake()
    {
        if (_elevationController == null)
        {
            _elevationController = GetComponent<EntityElevationNetworkController>();
        }

        if (_visualRoot == null)
        {
            _visualRoot = transform.Find("VisualRoot") ?? transform.Find("Body") ?? transform.Find("Visual");
        }

        CaptureBase();
    }

    private void OnEnable()
    {
        // A fall that ended while the object was disabled must not play its landing now.
        _lastObservedState = _elevationController != null && _elevationController.StateBufferIsValid
            ? _elevationController.VerticalState
            : VerticalMovementState.Grounded;
        _landingSquashTimer = 0f;
    }

    private void LateUpdate()
    {
        if (_elevationController == null)
        {
            return;
        }

        if (_visualRoot == null)
        {
            _visualRoot = transform.Find("VisualRoot") ?? transform.Find("Body") ?? transform.Find("Visual");
            if (_visualRoot == null) return;
        }

        CaptureBase();

        VerticalMovementState state = _elevationController.VerticalState;

        // Detect authoritative transition Falling -> Landing / Grounded for impact juice.
        if (_lastObservedState == VerticalMovementState.Falling && state != VerticalMovementState.Falling)
        {
            TriggerLandingFeedback();
        }
        _lastObservedState = state;

        if (_landingSquashTimer > 0f)
        {
            _landingSquashTimer = Mathf.Max(0f, _landingSquashTimer - Time.deltaTime);
        }

        float logicalHeight = _elevationController.LogicalHeight;
        bool isAtFlatRest = state == VerticalMovementState.Grounded &&
                            Mathf.Abs(logicalHeight) <= FlatHeightEpsilon &&
                            _landingSquashTimer <= 0f;
        if (isAtFlatRest)
        {
            if (_poseDirty)
            {
                _visualRoot.localPosition = _baseLocalPosition;
                _visualRoot.localScale = _baseLocalScale;
                _poseDirty = false;
                _climbBobPhase = 0f;
            }
            return;
        }

        _poseDirty = true;
        float heightOffset;
        Vector3 targetScale = _baseLocalScale;

        if (state == VerticalMovementState.Falling)
        {
            float targetBandHeight = (float)_elevationController.FallTargetBand;
            float remainingDropCotas = Mathf.Max(0f, logicalHeight - targetBandHeight);
            float baseLandingOffset = targetBandHeight * _visualHeightOffsetPerCota;
            // Smoothly descend from elevated start down to landing offset (no upward pop, no snap on landing).
            heightOffset = baseLandingOffset + remainingDropCotas * (_visualHeightOffsetPerCota + _fallDropVisualHeightPerCota);
            float scaleFactor = Mathf.Lerp(0.88f, 1.06f, Mathf.Clamp01(remainingDropCotas));
            targetScale = new Vector3(_baseLocalScale.x * scaleFactor, _baseLocalScale.y * scaleFactor, _baseLocalScale.z);
            _visualRoot.localScale = Vector3.Lerp(_visualRoot.localScale, targetScale, Mathf.Clamp01(Time.deltaTime * 14f));
            _visualRoot.localPosition = _baseLocalPosition + new Vector3(0f, heightOffset, 0f);
        }
        else if (state == VerticalMovementState.Climbing)
        {
            sbyte climbDir = _elevationController.ClimbDirection;
            float climbBobY = 0f;
            float climbSwayX = 0f;
            if (climbDir != 0)
            {
                _climbBobPhase += Time.deltaTime * 11f;
                climbBobY = Mathf.Sin(_climbBobPhase) * 0.03f;
                climbSwayX = Mathf.Cos(_climbBobPhase) * 0.02f;
            }
            heightOffset = logicalHeight * _visualHeightOffsetPerCota + climbBobY;
            _visualRoot.localScale = Vector3.Lerp(
                _visualRoot.localScale,
                _baseLocalScale,
                Mathf.Clamp01(Time.deltaTime * 14f));
            _visualRoot.localPosition = _baseLocalPosition + new Vector3(climbSwayX, heightOffset, 0f);
        }
        else
        {
            heightOffset = logicalHeight * _visualHeightOffsetPerCota;
            if (_landingSquashTimer > 0f)
            {
                float t = _landingSquashTimer / 0.18f;
                float sx = Mathf.Lerp(1.0f, 1.16f, t);
                float sy = Mathf.Lerp(1.0f, 0.82f, t);
                targetScale = new Vector3(_baseLocalScale.x * sx, _baseLocalScale.y * sy, _baseLocalScale.z);
                _visualRoot.localScale = targetScale;
            }
            else
            {
                _visualRoot.localScale = Vector3.Lerp(
                    _visualRoot.localScale,
                    _baseLocalScale,
                    Mathf.Clamp01(Time.deltaTime * 14f));
            }
            _visualRoot.localPosition = _baseLocalPosition + new Vector3(0f, heightOffset, 0f);
        }
    }

    private void TriggerLandingFeedback()
    {
        _landingSquashTimer = 0.18f;

        float fallCotas = Mathf.Max(1f, _elevationController.LandingFallDistance);
        EmitLandingParticles(fallCotas);

        if (_elevationController.HasInputAuthority &&
            CameraShakeController.Instance != null)
        {
            float intensity = fallCotas >= 1.5f ? 0.55f : 0.30f;
            float duration = fallCotas >= 1.5f ? 0.30f : 0.20f;
            CameraShakeController.Instance.RequestShake(intensity, duration);
        }
    }

    private void EmitLandingParticles(float fallCotas)
    {
        if (_landingParticles == null)
        {
            var go = new GameObject("FallLandingImpactParticles");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(0f, -0.15f, 0f);

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.duration = 0.5f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.28f, 0.50f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.4f, 3.6f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.22f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.84f, 0.78f, 0.68f, 0.92f),
                new Color(0.54f, 0.50f, 0.44f, 0.85f));
            main.gravityModifier = 0.45f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 48;

            var emission = ps.emission;
            emission.enabled = false;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 0.30f;

            var sizeOverLifetime = ps.sizeOverLifetime;
            sizeOverLifetime.enabled = true;
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.1f));

            var colorOverLifetime = ps.colorOverLifetime;
            colorOverLifetime.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(0.75f, 0.72f, 0.66f), 1f) },
                new[] { new GradientAlphaKey(0.95f, 0f), new GradientAlphaKey(0f, 1f) });
            colorOverLifetime.color = grad;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                renderer.sortingLayerName = "VFX";
                renderer.sortingOrder = 5;
                renderer.sharedMaterial = GetOrCreateParticleMaterial();
            }

            _landingParticles = ps;
        }

        int burstCount = fallCotas >= 1.5f ? 28 : 18;
        _landingParticles.Emit(burstCount);
    }

    private static Material GetOrCreateParticleMaterial()
    {
        if (_sharedParticleMaterial != null) return _sharedParticleMaterial;
        Shader shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default")
            ?? Shader.Find("Sprites/Default");
        _sharedParticleMaterial = shader != null ? new Material(shader) : null;
        return _sharedParticleMaterial;
    }

    private void CaptureBase()
    {
        if (!_capturedBase && _visualRoot != null)
        {
            _baseLocalPosition = _visualRoot.localPosition;
            _baseLocalScale = _visualRoot.localScale;
            _capturedBase = true;
        }
    }
}
