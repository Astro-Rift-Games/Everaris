#if UNITY_EDITOR || DEVELOPMENT_BUILD
using ProjectGrimhold.Gameplay.Enemies.Specter;
using TMPro;
using UnityEngine;

/// <summary>
/// Drives a spawned Gun-Range showcase enemy through every available animation state,
/// directional facing, and enemy audio cue in a continuous loop without autonomous AI pursuit.
/// </summary>
[DisallowMultipleComponent]
public sealed class GunRangeEnemyChoreographer : MonoBehaviour
{
    private const float WalkHalfSpan = 1.15f;
    private const float WalkStepAudioInterval = 0.45f;

    private EnemyChoreographySchedule _schedule;
    private Vector2 _anchorPosition;
    private TMP_Text _label;

    private Animator _animator;
    private EnemyAudioPresenter _audioPresenter;
    private EnemyCharacter _enemyCharacter;
    private SpriteRenderer _spriteRenderer;
    private Color _baseSpriteColor = Color.white;
    private float _hitFlashRemaining;
    private SpecterAIController _specterAI;
    private bool _hasStateAuthority;

    private int _moveXHash;
    private int _moveYHash;
    private int _isMovingHash;
    private int _isAttackingHash;
    private int _onDefeatedHash;
    private bool _hasIsAttacking;
    private bool _hasOnDefeated;
    private bool _hasMoveX;
    private bool _hasMoveY;
    private bool _hasIsMoving;

    private float _walkAudioTimer;

    public void Initialize(
        EnemyChoreographyKind kind,
        Vector2 anchorPosition,
        TMP_FontAsset font,
        bool hasStateAuthority)
    {
        _schedule = new EnemyChoreographySchedule(kind);
        _anchorPosition = anchorPosition;
        _hasStateAuthority = hasStateAuthority;

        _enemyCharacter = GetComponent<EnemyCharacter>();
        _audioPresenter = GetComponentInChildren<EnemyAudioPresenter>(true);
        _spriteRenderer = GetComponentInChildren<SpriteRenderer>(true);
        if (_spriteRenderer != null)
        {
            _baseSpriteColor = _spriteRenderer.color;
        }
        _specterAI = GetComponent<SpecterAIController>();

        DisableAutonomousAI();

        if (kind != EnemyChoreographyKind.Specter)
        {
            _animator = GetComponentInChildren<Animator>(true);
            CacheAnimatorParameters();
        }
        else if (_specterAI != null && _hasStateAuthority)
        {
            _specterAI.SandboxChoreographyManaged = true;
        }

        _label = GunRangeWorldLabel.Create(
            transform,
            "ChoreographyLabel",
            new Vector3(0f, 1.75f, 0f),
            string.Empty,
            font,
            fontSize: 2.8f,
            color: new Color(0.85f, 0.96f, 1f, 1f),
            maxWidth: 7f);

        ApplyCurrentStep(isInitial: true, wasDefeated: false);
    }

    private void Update()
    {
        if (_schedule == null)
        {
            return;
        }

        EnemyChoreographyPose previousPose = _schedule.CurrentStep.Pose;
        bool transitioned = _schedule.Advance(Time.deltaTime);

        if (_schedule.Kind != EnemyChoreographyKind.Specter)
        {
            UpdateStandardMotionAndStepAudio(Time.deltaTime);
            UpdateHitFlash(Time.deltaTime);
        }

        if (transitioned)
        {
            bool wasDefeated = previousPose == EnemyChoreographyPose.Defeated;
            ApplyCurrentStep(isInitial: false, wasDefeated: wasDefeated);
        }
    }

    private void UpdateStandardMotionAndStepAudio(float dt)
    {
        EnemyChoreographyStep step = _schedule.CurrentStep;
        if (step.Pose != EnemyChoreographyPose.WalkEast && step.Pose != EnemyChoreographyPose.WalkWest)
        {
            return;
        }

        float t = Mathf.Clamp01(_schedule.ElapsedInStep / step.DurationSeconds);
        float offsetX = step.Pose == EnemyChoreographyPose.WalkEast
            ? Mathf.Lerp(-WalkHalfSpan, WalkHalfSpan, t)
            : Mathf.Lerp(WalkHalfSpan, -WalkHalfSpan, t);

        if (_hasStateAuthority)
        {
            transform.position = new Vector3(_anchorPosition.x + offsetX, _anchorPosition.y, transform.position.z);
            if (_enemyCharacter != null && _enemyCharacter.TryGetComponent(out Rigidbody2D rb))
            {
                rb.linearVelocity = Vector2.zero;
            }
        }

        _walkAudioTimer += dt;
        if (_walkAudioTimer >= WalkStepAudioInterval)
        {
            _walkAudioTimer -= WalkStepAudioInterval;
            _audioPresenter?.PlayAudio(AudioKeys.Step);
        }
    }

    private void ApplyCurrentStep(bool isInitial, bool wasDefeated)
    {
        EnemyChoreographyStep step = _schedule.CurrentStep;
        string title = EnemyChoreographySchedule.GetDisplayTitle(_schedule.Kind);
        GunRangeWorldLabel.SetText(_label, $"{title}\n[{step.Label} | {_schedule.CurrentDirectionName}]");

        if (_schedule.Kind == EnemyChoreographyKind.Specter)
        {
            ApplySpecterStep(step);
            return;
        }

        ApplyStandardStep(step, isInitial, wasDefeated);
    }

    private void ApplySpecterStep(in EnemyChoreographyStep step)
    {
        if (!_hasStateAuthority)
        {
            return;
        }

        transform.position = new Vector3(_anchorPosition.x, _anchorPosition.y, transform.position.z);
        if (_specterAI != null)
        {
            _specterAI.SandboxSetChoreographyStateAuthoritative(
                step.SpecterState,
                _schedule.CurrentFacing,
                _anchorPosition + Vector2.down * 1.15f,
                step.DurationSeconds);
        }
    }

    private void ApplyStandardStep(in EnemyChoreographyStep step, bool isInitial, bool wasDefeated)
    {
        _walkAudioTimer = 0f;

        if (_hasStateAuthority &&
            step.Pose != EnemyChoreographyPose.WalkEast &&
            step.Pose != EnemyChoreographyPose.WalkWest)
        {
            transform.position = new Vector3(_anchorPosition.x, _anchorPosition.y, transform.position.z);
        }

        if (_animator != null)
        {
            if (wasDefeated || isInitial)
            {
                if (_hasOnDefeated)
                {
                    _animator.ResetTrigger(_onDefeatedHash);
                }

                _animator.Rebind();
                _animator.Update(0f);
            }

            Vector2 facing = step.Pose switch
            {
                EnemyChoreographyPose.WalkEast => Vector2.right,
                EnemyChoreographyPose.WalkWest => Vector2.left,
                _ => _schedule.CurrentFacing
            };

            if (_hasMoveX) _animator.SetFloat(_moveXHash, facing.x);
            if (_hasMoveY) _animator.SetFloat(_moveYHash, facing.y);
            if (_hasIsMoving) _animator.SetBool(_isMovingHash, step.Pose == EnemyChoreographyPose.WalkEast || step.Pose == EnemyChoreographyPose.WalkWest);
            if (_hasIsAttacking) _animator.SetBool(_isAttackingHash, step.Pose == EnemyChoreographyPose.Attack);

            if (step.Pose == EnemyChoreographyPose.Defeated && _hasOnDefeated)
            {
                _animator.SetTrigger(_onDefeatedHash);
            }
        }

        if (step.Pose == EnemyChoreographyPose.TakeDamage && _spriteRenderer != null)
        {
            _hitFlashRemaining = 0.2f;
            _spriteRenderer.color = Color.red;
        }

        if (!string.IsNullOrEmpty(step.AudioKey))
        {
            _audioPresenter?.PlayAudio(step.AudioKey);
        }
    }

    private void UpdateHitFlash(float dt)
    {
        if (_hitFlashRemaining <= 0f || _spriteRenderer == null)
        {
            return;
        }

        _hitFlashRemaining = Mathf.Max(0f, _hitFlashRemaining - dt);
        if (_hitFlashRemaining <= 0f)
        {
            _spriteRenderer.color = _baseSpriteColor;
        }
    }

    private void DisableAutonomousAI()
    {
        DisableBehaviour<EnemyFSM>();
        DisableBehaviour<EnemyMovementAIController>();
        DisableBehaviour<EnemyCombatAIController>();
        DisableBehaviour<EnemyAnimatorView>();
        DisableBehaviour<EnemyPathfindingNavigator>();

        if (TryGetComponent(out Rigidbody2D rb))
        {
            rb.linearVelocity = Vector2.zero;
            rb.angularVelocity = 0f;
        }
    }

    private void DisableBehaviour<T>() where T : Behaviour
    {
        foreach (T behaviour in GetComponentsInChildren<T>(true))
        {
            behaviour.enabled = false;
        }
    }

    private void CacheAnimatorParameters()
    {
        if (_animator == null)
        {
            return;
        }

        _moveXHash = Animator.StringToHash("MoveX");
        _moveYHash = Animator.StringToHash("MoveY");
        _isMovingHash = Animator.StringToHash("IsMoving");
        _isAttackingHash = Animator.StringToHash("IsAttacking");
        _onDefeatedHash = Animator.StringToHash("OnDefeated");

        _hasMoveX = false;
        _hasMoveY = false;
        _hasIsMoving = false;
        _hasIsAttacking = false;
        _hasOnDefeated = false;

        foreach (AnimatorControllerParameter param in _animator.parameters)
        {
            if (param.nameHash == _moveXHash) _hasMoveX = true;
            else if (param.nameHash == _moveYHash) _hasMoveY = true;
            else if (param.nameHash == _isMovingHash) _hasIsMoving = true;
            else if (param.nameHash == _isAttackingHash) _hasIsAttacking = true;
            else if (param.nameHash == _onDefeatedHash) _hasOnDefeated = true;
        }
    }
}
#endif
