using UnityEngine;

/// <summary>
/// Updates character animation parameters based on any component implementing <see cref="IMovementState"/>.
///
/// This component belongs to the presentation layer. It reads values from the movement simulation
/// and updates the Unity Animator without participating in network simulation or predictions.
/// </summary>
[DisallowMultipleComponent]
public class CharacterAnimatorView : MonoBehaviour, IAnimatorController
{
    [SerializeField]
    private Animator _animator;

    protected Animator AnimatorInstance => _animator;
    protected virtual bool StopsLocomotionDuringTemporalFacing => true;

    /// <summary>Whether an attack facing currently overrides the movement facing.</summary>
    public bool HasTemporalFacing => _temporalFacingDirection.HasValue;

    /// <summary>
    /// Lets a view present a facing other than the movement facing while no attack facing is active, such as the
    /// aim of a free-aim weapon. The default keeps the movement facing.
    /// </summary>
    protected virtual bool TryGetPresentedFacing(Vector2 movementFacing, out Vector2 facing)
    {
        facing = default;
        return false;
    }

    [SerializeField]
    private MonoBehaviour _movementControllerSource;

    [Header("Facing Stability")]
    [Tooltip("Angular hysteresis margin in degrees around each of the 6 visual direction boundaries to prevent sprite flicker.")]
    [SerializeField, Range(0f, 20f)]
    private float _directionHysteresisDegrees = 8f;

    private IMovementState _movementState;
    private bool _hasBoundMovementState;
    private bool _hasVisualDirection;
    private CharacterVisualDirection _lastVisualDirection;

    private int _moveXHash;
    private int _moveYHash;
    private int _isMovingHash;
    private int _onDefeatedHash;
    private int _onAttackHash;
    private int _onKnockbackHash;
    private int _onKnockbackRightHandHash;
    private int _onKnockbackLeftHandHash;
    private RuntimeAnimatorController _knockbackCheckedController;
    private bool _controllerSupportsKnockback;

    private bool _hashesInitialized;
    private Vector2? _temporalFacingDirection;
    private bool _isDefeated;
    private Vector2 _safeFacing = Vector2.down;

    /// <summary>
    /// Gets the canonical six-direction facing currently presented by the Animator.
    /// </summary>
    public Vector2 VisualFacingDirection { get; private set; } = Vector2.down;

    protected virtual void Awake()
    {
        InitializeHashes();
        CacheDependencies();
    }

    /// <summary>Explicit movement binding for editor previews without a network simulation.</summary>
    /// <summary>Whether the bound movement state reports locomotion; false while nothing is bound.</summary>
    protected bool IsLocomotionMoving => _movementState != null && _movementState.IsMoving;

    internal void BindMovementState(IMovementState state)
    {
        _movementState = state ?? throw new System.ArgumentNullException(nameof(state));
        _hasBoundMovementState = true;
    }

    /// <summary>Initializes cached presentation dependencies when Unity lifecycle callbacks have not run.</summary>
    internal virtual void InitializePresentation()
    {
        InitializeHashes();
        CacheDependencies();
    }

    protected virtual void OnDisable()
    {
        _safeFacing = Vector2.down;
        VisualFacingDirection = Vector2.down;
        _temporalFacingDirection = null;
        _isDefeated = false;
        _hasVisualDirection = false;
    }

    protected virtual void Update() => BeginFrame();

    /// <summary>Runs the pre-Animator facing/locomotion step for an explicit preview frame.</summary>
    internal virtual void BeginFrame()
    {
        if (_movementState == null || _animator == null)
        {
            return;
        }

        if (!_hashesInitialized)
        {
            InitializeHashes();
        }

        Vector2 rawFacing;
        bool isMoving;

        if (_isDefeated)
        {
            rawFacing = _movementState.FacingDirection;
            isMoving = false;
        }
        else if (_temporalFacingDirection.HasValue)
        {
            rawFacing = _temporalFacingDirection.Value;
            isMoving = StopsLocomotionDuringTemporalFacing
                ? false
                : _movementState.IsMoving;
        }
        else
        {
            rawFacing = TryGetPresentedFacing(_movementState.FacingDirection, out Vector2 presentedFacing)
                ? presentedFacing
                : _movementState.FacingDirection;
            isMoving = _movementState.IsMoving;
        }

        ApplyFacingParameters(rawFacing, isMoving);
    }

    /// <summary>
    /// Sets the defeated visual state of the animator, halting locomotion animation.
    /// </summary>
    public void SetDefeated(bool defeated)
    {
        _isDefeated = defeated;
        if (defeated)
        {
            _temporalFacingDirection = null;
            if (_animator != null)
            {
                // A pending knockback must not pull the avatar out of the defeated pose.
                ResetKnockbackTriggers();
                _animator.SetTrigger(_onDefeatedHash);
            }
        }
    }

    /// <summary>
    /// Plays the knockback reaction on the body and both hand layers. The facing is kept, since the push direction
    /// does not change where the character looks. Ignored while defeated or when the controller has no knockback
    /// support, as enemy controllers may not.
    /// </summary>
    public void TriggerKnockback()
    {
        if (_animator == null || _isDefeated)
        {
            return;
        }

        if (!_hashesInitialized)
        {
            InitializeHashes();
        }

        if (!ControllerSupportsKnockback())
        {
            return;
        }

        // One trigger per layer: a trigger consumed by one layer's transition is not seen by the others.
        _animator.SetTrigger(_onKnockbackHash);
        _animator.SetTrigger(_onKnockbackRightHandHash);
        _animator.SetTrigger(_onKnockbackLeftHandHash);
    }

    protected void ResetKnockbackTriggers()
    {
        if (!_hashesInitialized)
        {
            InitializeHashes();
        }

        if (!ControllerSupportsKnockback())
        {
            return;
        }

        _animator.ResetTrigger(_onKnockbackHash);
        _animator.ResetTrigger(_onKnockbackRightHandHash);
        _animator.ResetTrigger(_onKnockbackLeftHandHash);
    }

    private bool ControllerSupportsKnockback()
    {
        RuntimeAnimatorController controller = _animator.runtimeAnimatorController;
        if (controller == null)
        {
            return false;
        }

        if (controller != _knockbackCheckedController)
        {
            _knockbackCheckedController = controller;
            _controllerSupportsKnockback = false;
            foreach (AnimatorControllerParameter parameter in _animator.parameters)
            {
                if (parameter.type == AnimatorControllerParameterType.Trigger &&
                    parameter.nameHash == _onKnockbackHash)
                {
                    _controllerSupportsKnockback = true;
                    break;
                }
            }
        }

        return _controllerSupportsKnockback;
    }

    /// <summary>
    /// Applies a temporal facing direction that overrides locomotion facing direction.
    /// </summary>
    public void ApplyTemporalFacingDirection(Vector2 direction)
    {
        if (_isDefeated)
        {
            return;
        }
        if (direction.sqrMagnitude < 0.0001f)
        {
            return;
        }
        _temporalFacingDirection = direction.normalized;
        bool isMoving = !StopsLocomotionDuringTemporalFacing &&
            _movementState != null &&
            _movementState.IsMoving;
        ApplyFacingParameters(_temporalFacingDirection.Value, isMoving);
    }

    /// <summary>
    /// Clears any temporal facing direction, returning the animator to standard locomotion state.
    /// </summary>
    public void ClearTemporalFacingDirection()
    {
        _temporalFacingDirection = null;
    }

    /// <summary>
    /// Fires the OnAttack trigger on the Animator to start a controller-driven attack animation.
    /// </summary>
    public void TriggerAttack()
    {
        if (_animator != null)
        {
            _animator.SetTrigger(_onAttackHash);
        }
    }

    private void ApplyFacingParameters(Vector2 rawFacing, bool isMoving)
    {
        if (_animator == null)
        {
            return;
        }

        if (!_hashesInitialized)
        {
            InitializeHashes();
        }

        _safeFacing = CharacterVisualDirectionResolver.SanitizeFacing(rawFacing, _safeFacing);
        CharacterVisualDirection visualDirection = _hasVisualDirection && !_temporalFacingDirection.HasValue
            ? CharacterVisualDirectionResolver.ResolveWithHysteresis(_safeFacing, _lastVisualDirection, _directionHysteresisDegrees)
            : CharacterVisualDirectionResolver.Resolve(_safeFacing);
        _lastVisualDirection = visualDirection;
        _hasVisualDirection = true;
        Vector2 canonicalFacing = CharacterVisualDirectionResolver.GetCanonicalVector(visualDirection);
        VisualFacingDirection = canonicalFacing;

        _animator.SetFloat(_moveXHash, canonicalFacing.x);
        _animator.SetFloat(_moveYHash, canonicalFacing.y);
        _animator.SetBool(_isMovingHash, isMoving);
    }

    private void InitializeHashes()
    {
        _moveXHash = Animator.StringToHash("MoveX");
        _moveYHash = Animator.StringToHash("MoveY");
        _isMovingHash = Animator.StringToHash("IsMoving");
        _onDefeatedHash = Animator.StringToHash("OnDefeated");
        _onAttackHash = Animator.StringToHash("OnAttack");
        _onKnockbackHash = Animator.StringToHash("OnKnockback");
        _onKnockbackRightHandHash = Animator.StringToHash("OnKnockbackRightHand");
        _onKnockbackLeftHandHash = Animator.StringToHash("OnKnockbackLeftHand");
        _hashesInitialized = true;
    }

    protected virtual void CacheDependencies()
    {
        if (_animator == null)
        {
            _animator = GetComponentInChildren<Animator>();
        }

        if (_hasBoundMovementState) return;

        if (_movementControllerSource != null)
        {
            _movementState = _movementControllerSource as IMovementState;
        }

        if (_movementState == null)
        {
            _movementState = GetComponentInParent<IMovementState>();
        }
    }

#if UNITY_EDITOR
    protected virtual void OnValidate()
    {
        CacheDependencies();
    }

    protected virtual void Reset()
    {
        CacheDependencies();
    }
#endif
}
