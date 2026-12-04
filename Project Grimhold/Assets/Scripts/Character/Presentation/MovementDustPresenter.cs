using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;

/// <summary>
/// Local dust puffs for footsteps and landings. Presentation only: it never reads or writes simulation state beyond
/// observing the render position and, optionally, the replicated vertical state from <c>LateUpdate</c>, so it is
/// resimulation-safe and each peer renders its own dust. Footsteps use <see cref="FootstepCadenceRules"/> with the same
/// base interval and reference speed as the audio presenter so dust and step sounds stay in sync.
/// The ParticleSystem is a child at the character's feet: world simulation space, no looping, no play on awake,
/// emission disabled, sorted below characters. Emission is gated on the character's visibility companion (same rule as
/// <see cref="EnemyDeathVfxPresenter"/>: <c>AppliedAlpha &gt; 0</c>, missing companion means visible) so fog-hidden
/// characters never leak their footsteps; the dust renderer must also be registered in
/// <c>EntityVisibilityPresenter._renderers</c>. Particles are emitted with <see cref="ParticleSystem.Emit(ParticleSystem.EmitParams, int)"/>
/// (no per-frame allocations).
/// </summary>
[DisallowMultipleComponent]
public sealed class MovementDustPresenter : MonoBehaviour
{
    [SerializeField] private ParticleSystem _particles;

    [Tooltip("Optional. Enables airborne gating for footsteps and automatic landing puffs (Falling -> not Falling).")]
    [SerializeField] private EntityElevationNetworkController _elevationController;

    [Tooltip("Seconds between steps at the reference speed. Keep equal to the audio presenter's step interval.")]
    [SerializeField] private float _stepInterval = 0.35f;

    [Tooltip("Walk speed (units/second) at which the step interval applies. Keep equal to the audio presenter's.")]
    [SerializeField] private float _referenceSpeed = FootstepCadenceRules.DefaultReferenceSpeed;

    [Tooltip("Dust tint; the alpha comes from the rules.")]
    [SerializeField] private Color _dustColor = new Color(0.72f, 0.67f, 0.58f, 1f);

    [Tooltip("Emit the landing puff when the elevation controller leaves Falling. Disable if EntityVerticalVisualPresenter's own landing dust is kept.")]
    [SerializeField] private bool _observeLanding;

    private EntityVisibilityPresenter _visibility;
    private ObservedMotion _motion;
    private float _stepTimer;
    private VerticalMovementState _lastState = VerticalMovementState.Grounded;

    private void Awake()
    {
        if (_particles == null)
        {
            Debug.LogError($"{nameof(MovementDustPresenter)} requires a ParticleSystem reference.", this);
            enabled = false;
            return;
        }

        _visibility = GetComponentInParent<EntityVisibilityPresenter>();
    }

    private void OnEnable()
    {
        _motion.Reset();
        _stepTimer = 0f;
        _lastState = ObservedState;
    }

    private bool IsVisible => _visibility == null || _visibility.AppliedAlpha > 0f;

    private VerticalMovementState ObservedState =>
        _elevationController != null ? _elevationController.VerticalState : VerticalMovementState.Grounded;

    private void LateUpdate()
    {
        VerticalMovementState state = ObservedState;

        if (_observeLanding && _elevationController != null
            && _lastState == VerticalMovementState.Falling && state != VerticalMovementState.Falling
            && _elevationController.Object != null && _elevationController.Object.IsValid)
        {
            // LandingFallDistance is [Networked]: only read it while the network object is valid.
            NotifyLanding(_elevationController.LandingFallDistance);
        }

        _lastState = state;

        Vector3 position = transform.position;
        _motion.Observe(new Vector2(position.x, position.y), Time.deltaTime);
        float speed = _motion.HasRecentMotion ? _motion.Speed : 0f;

        if (!FootstepCadenceRules.TryResolveInterval(
                _stepInterval, _referenceSpeed, speed, FootstepCadenceRules.DefaultMinInterval, out float interval))
        {
            _stepTimer = 0f;
            return;
        }

        bool airborne = state != VerticalMovementState.Grounded;
        if (airborne)
        {
            _stepTimer = 0f;
            return;
        }

        if (MovementDustRules.AdvanceStepTimer(ref _stepTimer, Time.deltaTime, interval))
        {
            NotifyFootstep(speed);
        }
    }

    /// <summary>Emits a footstep puff for the observed planar speed. No-op when standing still or airborne.</summary>
    public void NotifyFootstep(float observedSpeed)
    {
        bool airborne = ObservedState != VerticalMovementState.Grounded;
        if (MovementDustRules.TryResolveFootstep(observedSpeed, _referenceSpeed, airborne, IsVisible, out DustPuff puff))
        {
            Emit(puff);
        }
    }

    /// <summary>Emits a landing puff for a fall distance in cotas. No-op for zero, negative or non-finite distances.</summary>
    public void NotifyLanding(float fallHeight)
    {
        if (MovementDustRules.TryResolveLanding(fallHeight, IsVisible, out DustPuff puff))
        {
            Emit(puff);
        }
    }

    private void Emit(DustPuff puff)
    {
        if (_particles == null)
        {
            return;
        }

        var parameters = new ParticleSystem.EmitParams
        {
            startSize = puff.Size,
            startColor = new Color(_dustColor.r, _dustColor.g, _dustColor.b, puff.Alpha),
            applyShapeToPosition = true
        };
        _particles.Emit(parameters, puff.Count);
    }
}
