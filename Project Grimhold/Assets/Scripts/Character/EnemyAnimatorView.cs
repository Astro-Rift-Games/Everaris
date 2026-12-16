using UnityEngine;

/// <summary>
/// Concrete animator view component for enemy entities, inheriting core animation logic from <see cref="CharacterAnimatorView"/>.
/// Synchronizes <c>IsAttacking</c> with actual <see cref="EnemyCombatAIController"/> anticipation and execution follow-through
/// so attack animations do not loop silently during combat cooldowns.
/// </summary>
[DisallowMultipleComponent]
public sealed class EnemyAnimatorView : CharacterAnimatorView
{
    [Header("Attack Animation Timing")]
    [SerializeField, Min(0f)]
    private float _attackFollowThroughSeconds = 0.25f;

    private EnemyMovementAIController _enemyMovement;
    private EnemyCombatAIController _enemyCombat;
    private EnemyCombatAIController _subscribedCombat;
    private int _isAttackingHash;
    private bool _supportsIsAttacking;
    private float _attackFollowThroughRemaining;

    protected override void Awake()
    {
        base.Awake();
        _isAttackingHash = Animator.StringToHash("IsAttacking");
        _supportsIsAttacking = HasBoolParameter(_isAttackingHash);
        CacheEnemyDependencies();
    }

    private void OnEnable()
    {
        _attackFollowThroughRemaining = 0f;
        CacheEnemyDependencies();
        SubscribeToCombat();
    }

    protected override void OnDisable()
    {
        UnsubscribeFromCombat();
        _attackFollowThroughRemaining = 0f;
        base.OnDisable();
    }

    private void CacheEnemyDependencies()
    {
        if (_enemyMovement == null)
        {
            _enemyMovement = GetComponentInParent<EnemyMovementAIController>();
        }

        if (_enemyCombat == null)
        {
            _enemyCombat = GetComponentInParent<EnemyCombatAIController>();
        }
    }

    protected override void Update()
    {
        base.Update();

        if (_attackFollowThroughRemaining > 0f)
        {
            _attackFollowThroughRemaining = Mathf.Max(0f, _attackFollowThroughRemaining - Time.deltaTime);
        }

        if (AnimatorInstance == null)
        {
            return;
        }

        if (_enemyMovement == null || _enemyCombat == null)
        {
            CacheEnemyDependencies();
        }

        SubscribeToCombat();

        if (_supportsIsAttacking)
        {
            bool hasValidCombat = _enemyCombat != null && _enemyCombat.Object != null && _enemyCombat.Object.IsValid;
            bool isPreparing = hasValidCombat && _enemyCombat.IsPreparingAttack;
            bool movementAttacking = _enemyMovement != null && _enemyMovement.Object != null && _enemyMovement.Object.IsValid && _enemyMovement.IsAttacking;
            bool isAttacking = ResolveAttackAnimationActive(
                hasValidCombat,
                isPreparing,
                _attackFollowThroughRemaining,
                movementAttacking);
            AnimatorInstance.SetBool(_isAttackingHash, isAttacking);
        }
    }

    internal static bool ResolveAttackAnimationActive(
        bool hasValidCombat,
        bool isPreparingAttack,
        float followThroughRemaining,
        bool movementIsAttacking)
    {
        if (hasValidCombat)
        {
            return isPreparingAttack || followThroughRemaining > 0f;
        }

        return movementIsAttacking;
    }

    private void SubscribeToCombat()
    {
        if (_enemyCombat == null || ReferenceEquals(_subscribedCombat, _enemyCombat))
        {
            return;
        }

        UnsubscribeFromCombat();
        _enemyCombat.AttackPerformed += OnAttackPerformed;
        _subscribedCombat = _enemyCombat;
    }

    private void UnsubscribeFromCombat()
    {
        if (_subscribedCombat != null)
        {
            _subscribedCombat.AttackPerformed -= OnAttackPerformed;
            _subscribedCombat = null;
        }
    }

    private void OnAttackPerformed(AttackPerformedEvent _)
    {
        _attackFollowThroughRemaining = _attackFollowThroughSeconds;
    }

    private bool HasBoolParameter(int parameterHash)
    {
        if (AnimatorInstance == null)
        {
            return false;
        }

        AnimatorControllerParameter[] parameters = AnimatorInstance.parameters;
        for (int index = 0; index < parameters.Length; index++)
        {
            AnimatorControllerParameter parameter = parameters[index];
            if (parameter.nameHash == parameterHash && parameter.type == AnimatorControllerParameterType.Bool)
            {
                return true;
            }
        }

        return false;
    }

#if UNITY_EDITOR
    protected override void OnValidate()
    {
        base.OnValidate();
        _attackFollowThroughSeconds = Mathf.Max(0f, _attackFollowThroughSeconds);
        CacheEnemyDependencies();
    }

    protected override void Reset()
    {
        base.Reset();
        CacheEnemyDependencies();
    }
#endif
}
