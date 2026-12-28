using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Non-networked State-Authority component for passive enemy body-contact damage (20% attack damage,
/// 1s cooldown per player, zero knockback, blockable with shield, disabled during wind-up/return/fall).
/// Stepped deterministically from <see cref="EnemyCombatAIController.FixedUpdateNetwork"/> so it adds
/// zero Fusion networked words to enemy prefabs.
/// </summary>
[DisallowMultipleComponent]
public sealed class EnemyContactDamageController : MonoBehaviour
{
    [SerializeField]
    private bool _enabled = false;

    [SerializeField, Range(0f, 2f)]
    private float _contactDamageRatio = EnemyContactDamageRules.DefaultContactDamageRatio;

    [SerializeField, Min(0.05f)]
    private float _perPlayerCooldownSeconds = EnemyContactDamageRules.DefaultPerPlayerCooldownSeconds;

    [SerializeField, Min(0.1f)]
    private float _contactRadius = 0.5f;

    [SerializeField]
    private LayerMask _playerLayer;

    private Collider2D[] _overlapBuffer = new Collider2D[16];
    private readonly Dictionary<int, int> _lastHitTickByTargetId = new Dictionary<int, int>();
    private readonly HashSet<int> _processedTargetsThisTick = new HashSet<int>();
    private EntityElevationNetworkController _elevationController;

    public bool IsEnabled => _enabled;
    public float ContactDamageRatio => _contactDamageRatio;
    public float PerPlayerCooldownSeconds => _perPlayerCooldownSeconds;
    public float ContactRadius => _contactRadius;

    private void Awake()
    {
        _elevationController = GetComponent<EntityElevationNetworkController>();
        if (_playerLayer == 0)
        {
            _playerLayer = LayerMask.GetMask("Character");
        }
    }

    public void Configure(
        bool enabled,
        float contactDamageRatio = EnemyContactDamageRules.DefaultContactDamageRatio,
        float perPlayerCooldownSeconds = EnemyContactDamageRules.DefaultPerPlayerCooldownSeconds,
        float contactRadius = 0.5f)
    {
        _enabled = enabled;
        _contactDamageRatio = Mathf.Clamp(contactDamageRatio, 0f, 2f);
        _perPlayerCooldownSeconds = Mathf.Max(0.05f, perPlayerCooldownSeconds);
        _contactRadius = Mathf.Max(0.1f, contactRadius);
    }

    internal void ResetCooldowns()
    {
        _lastHitTickByTargetId.Clear();
    }

    internal void StepContactDamage(
        NetworkRunner runner,
        ICharacter character,
        EntityId attackerId,
        EnemyMovementAIController movementController,
        EntityRegistry registry,
        IDamageResolver damageResolver,
        bool isPreparingAttack,
        bool isStunned,
        float baseAttackDamage)
    {
        if (!_enabled || runner == null || character == null || registry == null || damageResolver == null || attackerId.Value == 0)
        {
            return;
        }

        if (_elevationController == null)
        {
            _elevationController = GetComponent<EntityElevationNetworkController>();
        }

        bool isReturningHome = movementController != null && movementController.IsReturningHome;
        bool isFallingOrLanding = _elevationController != null &&
            _elevationController.VerticalState != VerticalMovementState.Grounded;

        if (!EnemyContactDamageRules.CanTriggerContactDamage(
                character.IsAlive,
                isStunned,
                isPreparingAttack,
                isReturningHome,
                isFallingOrLanding))
        {
            return;
        }

        float contactDamage = EnemyContactDamageRules.ComputeContactDamage(baseAttackDamage, _contactDamageRatio);
        if (contactDamage <= 0f)
        {
            return;
        }

        int layerMask = _playerLayer.value != 0 ? _playerLayer.value : LayerMask.GetMask("Character");
        if (layerMask == 0)
        {
            layerMask = 1 << 7;
        }

        Vector2 origin = transform.position;
        int hitCount = Physics2DOverlapUtility.OverlapCircleAllNonAlloc(origin, _contactRadius, layerMask, ref _overlapBuffer);
        if (hitCount <= 0)
        {
            return;
        }

        int currentTick = runner.Tick.Raw;
        int cooldownTicks = Mathf.CeilToInt(_perPlayerCooldownSeconds * runner.TickRate);
        SpatialIdentity attackerIdentity = _elevationController != null
            ? _elevationController.SpatialIdentity
            : registry.ResolveSpatialIdentityOrDefault(attackerId, origin);
        ElevationConfig elevConfig = _elevationController != null ? _elevationController.Config : null;

        _processedTargetsThisTick.Clear();
        for (int i = 0; i < hitCount; i++)
        {
            Collider2D col = _overlapBuffer[i];
            if (col == null)
            {
                continue;
            }

            if (!registry.TryGetEntityId(col, out EntityId targetId) ||
                targetId == attackerId ||
                !_processedTargetsThisTick.Add(targetId.Value))
            {
                continue;
            }

            if (!registry.TryGetCharacter(targetId, out ICharacter targetChar) ||
                targetChar == null ||
                !(targetChar is PlayerCharacter) ||
                !targetChar.IsAlive ||
                !registry.TryGetDamageable(targetId, out IDamageable targetDamageable) ||
                !targetDamageable.CanReceiveDamage)
            {
                continue;
            }

            Vector2 hitPoint = col.ClosestPoint(origin);
            SpatialIdentity targetIdentity = registry.ResolveSpatialIdentityOrDefault(targetId, hitPoint);
            if (!ElevationCombatRules.CanMeleeHit(in attackerIdentity, in targetIdentity, elevConfig))
            {
                continue;
            }

            int lastHitTick = _lastHitTickByTargetId.TryGetValue(targetId.Value, out int recordedTick)
                ? recordedTick
                : -1;
            if (!EnemyContactDamageRules.IsPlayerCooldownReady(currentTick, lastHitTick, cooldownTicks))
            {
                continue;
            }

            Vector2 toTarget = (Vector2)col.transform.position - origin;
            Vector2 direction = toTarget.sqrMagnitude > 0.0001f ? toTarget.normalized : Vector2.down;

            var request = new DamageRequest(
                attackerId,
                targetId,
                contactDamage,
                DamageType.Physical,
                direction,
                hitPoint,
                currentTick,
                knockbackForce: 0f);

            DamageResult result = damageResolver.Resolve(in request);
            if (result.IsApplied || result.FailureReason == DamageFailureReason.None)
            {
                _lastHitTickByTargetId[targetId.Value] = currentTick;
            }
        }

        System.Array.Clear(_overlapBuffer, 0, hitCount);
    }
}
