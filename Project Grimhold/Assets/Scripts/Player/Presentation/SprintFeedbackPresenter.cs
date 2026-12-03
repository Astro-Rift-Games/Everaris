using UnityEngine;

/// <summary>
/// Sprint start/stop feedback for every peer: a dust puff at the feet on sprint start, a short squash on start and a
/// smaller settle on stop, and a few degrees of lean toward the horizontal movement while sprinting.
/// </summary>
/// <remarks>
/// Presentation only (PlayerMovementArchitecture sections 5.4, 17 and 18). It reads the replicated sprint state through
/// <see cref="IPlayerPresentationState.IsSprinting"/> (the same read path as <see cref="PlayerAnimatorView"/>), compares
/// it with the value seen on the previous rendered frame in <c>LateUpdate</c> and so can neither fire on resimulated
/// ticks nor repeat. The first observation, and any frame where the object is not readable, is only a baseline. The
/// squash and lean write the visual child, never the network root, and sprint is already false while dead, downed,
/// stunned, airborne or climbing, so no extra state gate is needed.
///
/// The pose is written only while an effect is active, plus one write to the rest pose when it ends, so an idle
/// presenter never overrides other writers of the visual root (<c>EntityVerticalVisualPresenter</c> drives its scale
/// and position for falls and landings). It runs after those writers so its effect wins the rare frames that overlap.
/// </remarks>
[DefaultExecutionOrder(100)]
[DisallowMultipleComponent]
public sealed class SprintFeedbackPresenter : MonoBehaviour
{
    private const float LeanRestThreshold = 0.01f;

    [Header("Rig")]
    [Tooltip("Visual child (not the network root) that receives the squash and the lean.")]
    [SerializeField] private Transform _visualRoot;
    [Tooltip("Particle system at the feet. Emitted by script on sprint start; expected in world simulation space.")]
    [SerializeField] private ParticleSystem _dust;

    [Header("Dust (0 particles disables)")]
    [SerializeField, Min(0)] private int _dustBurstCount = 4;
    [Tooltip("Speed, against the movement direction, the puff drifts at (units/second).")]
    [SerializeField, Min(0f)] private float _dustBackwardSpeed = 0.6f;
    [Tooltip("Random sideways speed added to every particle (units/second).")]
    [SerializeField, Min(0f)] private float _dustSpread = 0.25f;
    [Tooltip("Sprint that drops and resumes inside this time does not puff again (seconds).")]
    [SerializeField, Min(0f)] private float _dustMinInterval = 0.35f;

    [Header("Squash (amount 0 disables)")]
    [Tooltip("Vertical compression on sprint start; the width grows by 3/4 of it.")]
    [SerializeField, Range(0f, 0.3f)] private float _startSquashAmount = 0.08f;
    [SerializeField, Min(0f)] private float _startSquashDuration = 0.12f;
    [Tooltip("Smaller squash when the sprint ends.")]
    [SerializeField, Range(0f, 0.3f)] private float _stopSettleAmount = 0.03f;
    [SerializeField, Min(0f)] private float _stopSettleDuration = 0.1f;

    [Header("Lean (0 degrees disables)")]
    [Tooltip("Roll toward the horizontal movement direction while sprinting.")]
    [SerializeField, Range(0f, 15f)] private float _leanDegrees = 3f;
    [SerializeField, Min(0f)] private float _leanSmoothTime = 0.08f;

    private IPlayerPresentationState _presentationState;
    private NetworkPlayerPresentationState _networkPresentationState;
    private SprintFeedbackEdgeDetector _edges;
    private ObservedMotion _motion;
    private bool _poseCaptured;
    private bool _scaleDirty;
    private bool _rotationDirty;
    private Vector3 _baseScale = Vector3.one;
    private Quaternion _baseRotation = Quaternion.identity;
    private float _clock;
    private float _lastDustAt = float.NegativeInfinity;
    private float _pulseAmount;
    private float _pulseDuration;
    private float _pulseElapsed;
    private float _lean;
    private float _leanVelocity;

    private void OnEnable() => InitializePresentation();

    private void OnDisable() => ReleasePresentation();

    private void LateUpdate() => Step(Time.deltaTime, transform.position);

    /// <summary>Binds externally owned preview state; the presenter never disposes the supplied state.</summary>
    internal void BindPresentationState(IPlayerPresentationState state)
    {
        if (state == null) throw new System.ArgumentNullException(nameof(state));
        _networkPresentationState?.Dispose();
        _networkPresentationState = null;
        _presentationState = state;
    }

    /// <summary>Validates the rig and takes the rest pose; callable without Unity callbacks for previews and tests.</summary>
    internal void InitializePresentation()
    {
        if (_visualRoot == null || _visualRoot == transform || !_visualRoot.IsChildOf(transform) || _dust == null)
        {
            Debug.LogError(
                "SprintFeedbackPresenter requires a visual child of this object (never the network root) and a dust ParticleSystem.",
                this);
            enabled = false;
            return;
        }

        if (_presentationState == null)
        {
            // Only the movement controller is read; the other sources of the presentation state stay unbound.
            _networkPresentationState = new NetworkPlayerPresentationState(
                null, null, GetComponentInParent<PlayerMovementNetworkController>(), null, null, null, null);
            _presentationState = _networkPresentationState;
        }

        _baseScale = _visualRoot.localScale;
        _baseRotation = _visualRoot.localRotation;
        _poseCaptured = true;
        ResetObservation();
    }

    /// <summary>Restores the rest pose and releases the state; callable without Unity callbacks for previews and tests.</summary>
    internal void ReleasePresentation()
    {
        // Only a pose this presenter captured and still owns is restored; a failed initialization owns nothing.
        if (_poseCaptured && _visualRoot != null)
        {
            if (_scaleDirty) _visualRoot.localScale = _baseScale;
            if (_rotationDirty) _visualRoot.localRotation = _baseRotation;
        }
        _poseCaptured = false;

        if (_networkPresentationState != null)
        {
            _networkPresentationState.Dispose();
            _networkPresentationState = null;
            _presentationState = null;
        }

        ResetObservation();
    }

    private void ResetObservation()
    {
        _scaleDirty = false;
        _rotationDirty = false;
        _edges.Reset();
        _motion.Reset();
        _clock = 0f;
        _lastDustAt = float.NegativeInfinity;
        _pulseAmount = 0f;
        _pulseDuration = 0f;
        _pulseElapsed = 0f;
        _lean = 0f;
        _leanVelocity = 0f;
    }

    /// <summary>One rendered frame: observe the sprint state, start effects on its edges and apply the visual pose.</summary>
    internal void Step(float deltaTime, Vector2 position)
    {
        if (_presentationState == null || _visualRoot == null)
        {
            return;
        }

        _clock += deltaTime;
        _motion.Observe(position, deltaTime);

        bool readable = _presentationState.IsAimReadable;
        bool sprinting = readable && _presentationState.IsSprinting;
        if (!readable)
        {
            _edges.Reset();
        }
        else
        {
            switch (_edges.Observe(sprinting))
            {
                case SprintFeedbackEdge.Started:
                    StartPulse(_startSquashAmount, _startSquashDuration);
                    EmitDust();
                    break;
                case SprintFeedbackEdge.Stopped:
                    StartPulse(_stopSettleAmount, _stopSettleDuration);
                    break;
            }
        }

        ApplyPose(sprinting, deltaTime);
    }

    private void StartPulse(float amount, float duration)
    {
        _pulseAmount = amount;
        _pulseDuration = duration;
        _pulseElapsed = 0f;
    }

    private void EmitDust()
    {
        if (_dustBurstCount <= 0 || !SprintFeedbackRules.CanEmitDust(_clock, _lastDustAt, _dustMinInterval))
        {
            return;
        }

        _lastDustAt = _clock;
        if (!_dust.isPlaying)
        {
            // Emit(EmitParams, count) only spawns while the system runs; a finished non-looping system has stopped.
            _dust.Play();
        }

        Vector2 backward = _motion.HasRecentMotion ? -_motion.Direction * _dustBackwardSpeed : Vector2.zero;
        var emit = new ParticleSystem.EmitParams();
        for (int i = 0; i < _dustBurstCount; i++)
        {
            emit.velocity = backward + Random.insideUnitCircle * _dustSpread;
            _dust.Emit(emit, 1);
        }
    }

    private void ApplyPose(bool sprinting, float deltaTime)
    {
        float weight = SprintFeedbackRules.PulseWeight(_pulseElapsed, _pulseDuration);
        Vector2 squash = SprintFeedbackRules.SquashScale(_pulseAmount, weight);
        _pulseElapsed += deltaTime;
        if (squash != Vector2.one)
        {
            _visualRoot.localScale = Vector3.Scale(_baseScale, new Vector3(squash.x, squash.y, 1f));
            _scaleDirty = true;
        }
        else if (_scaleDirty)
        {
            _visualRoot.localScale = _baseScale;
            _scaleDirty = false;
        }

        bool leaning = sprinting && _motion.HasRecentMotion;
        float target = SprintFeedbackRules.LeanTarget(leaning, _motion.Direction.x, _leanDegrees);
        _lean = SprintFeedbackRules.SmoothLean(_lean, target, ref _leanVelocity, _leanSmoothTime, deltaTime);
        if (target == 0f && Mathf.Abs(_lean) < LeanRestThreshold)
        {
            _lean = 0f;
            _leanVelocity = 0f;
        }

        if (_lean != 0f)
        {
            _visualRoot.localRotation = _baseRotation * Quaternion.Euler(0f, 0f, _lean);
            _rotationDirty = true;
        }
        else if (_rotationDirty)
        {
            _visualRoot.localRotation = _baseRotation;
            _rotationDirty = false;
        }
    }
}
