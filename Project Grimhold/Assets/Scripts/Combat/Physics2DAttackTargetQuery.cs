using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Implementation of IAttackTargetQuery based on Physics2D and EntityRegistry.
/// </summary>
[DisallowMultipleComponent]
public sealed class Physics2DAttackTargetQuery : NetworkBehaviour, IAttackTargetQuery
{
    [Header("Performance Configuration")]
    [SerializeField]
    private int _colliderBufferSize = 64;

    private Collider2D[] _colliderBuffer;
    private EntityRegistry _registry;

    // Internal struct to perform deduplication and sorting without allocations
    private struct CandidateTarget
    {
        public EntityId Id;
        public IDamageable Damageable;
        public ProtectiveOrbCollider ProtectiveOrb;
        public Vector2 HitPoint;
        public float SqrDistance;
    }

    private readonly List<CandidateTarget> _candidates = new();
    private readonly List<AttackTarget> _results = new();
    private readonly Dictionary<EntityId, int> _entityIdToCandidateIndex = new();
    private readonly RaycastHit2D[] _occlusionHits = new RaycastHit2D[16];

    private void Awake()
    {
        _colliderBuffer = new Collider2D[Mathf.Max(1, _colliderBufferSize)];
    }

    public override void Spawned()
    {
        _registry = Runner.GetComponent<EntityRegistry>();
        if (_registry == null)
        {
            Debug.LogError($"{nameof(Physics2DAttackTargetQuery)}: EntityRegistry component was not found on the NetworkRunner GameObject.", this);
        }
    }

    /// <summary>
    /// Queries targets inside the melee attack circular area.
    /// Deduplicates by EntityId, sorts by distance to the origin, and limits to MaximumTargets.
    /// </summary>
    public IReadOnlyList<AttackTarget> FindTargets(in AttackTargetQuery query)
    {
        _results.Clear();

        if (_registry == null)
        {
            return _results;
        }

        Vector2 attackCenter = query.Origin + query.Direction * query.Range;

        // Filter configuration for OverlapCircle
        ContactFilter2D filter = new ContactFilter2D();
        filter.useLayerMask = true;
        filter.SetLayerMask(query.TargetLayerMask);
        filter.useTriggers = true; // Allow trigger colliders based on configuration

        int hitCount = Physics2DOverlapUtility.OverlapCircleAllNonAlloc(
            attackCenter,
            query.Radius,
            filter,
            ref _colliderBuffer
        );

        _candidates.Clear();
        _entityIdToCandidateIndex.Clear();

        SpatialIdentity attackerIdentity = _registry.ResolveSpatialIdentityOrDefault(query.AttackerId, query.Origin);
        ElevationConfig attackerConfig =
            _registry.TryGetElevationProvider(query.AttackerId, out IElevationProvider attackerElevProvider) &&
            attackerElevProvider is EntityElevationNetworkController attackerElevCtrl
                ? attackerElevCtrl.Config
                : null;

        for (int i = 0; i < hitCount; i++)
        {
            Collider2D col = _colliderBuffer[i];
            if (col == null)
            {
                continue;
            }

            // Local orb geometry has no registry mapping. Only an actual valid enemy overlap may
            // supply its owner as a candidate; ordinary body hits still follow the existing damage path.
            ProtectiveOrbCollider protectiveOrb = null;
            EntityId targetId;
            if (col.TryGetComponent(out ProtectiveOrbCollider orb))
            {
                if (!orb.CanInterceptEnemyImpact(query.AttackerId)) continue;
                protectiveOrb = orb;
                targetId = orb.OwnerId;
            }
            else if (!_registry.TryGetEntityId(col, out targetId) || !_registry.IsDamageCollider(targetId, col))
            {
                continue;
            }

            // Exclude the attacker
            if (targetId == query.AttackerId)
            {
                continue;
            }

            // Retrieve IDamageable to validate alive status and damage availability
            if (!_registry.TryGetDamageable(targetId, out IDamageable damageable))
            {
                continue;
            }

            // Exclude if cannot receive damage
            if (!damageable.CanReceiveDamage)
            {
                continue;
            }

            // Exclude dead characters
            if (damageable is ICharacter character && !character.IsAlive)
            {
                continue;
            }

            // Hit point: closest point to the attack origin on the collider
            Vector2 hitPoint = col.ClosestPoint(query.Origin);

            // Doc 24 §6: Melee hits only targets on the same floor and effective cota within vertical reach.
            SpatialIdentity targetIdentity = _registry.ResolveSpatialIdentityOrDefault(targetId, hitPoint);
            if (!ElevationCombatRules.CanMeleeHit(in attackerIdentity, in targetIdentity, attackerConfig))
            {
                continue;
            }

            // A wall or closed door on the attacker's cota between the attacker's body and the hit point hides the target.
            if (query.ObstacleLayerMask != 0 &&
                IsMeleeOccludedOnBand(query.OcclusionOrigin, hitPoint, query.ObstacleLayerMask, attackerIdentity.FloorIndex, attackerIdentity.EffectiveBand))
            {
                continue;
            }

            float sqrDistance = (hitPoint - query.Origin).sqrMagnitude;

            // Deduplicate before sorting: retain the closest hit per EntityId
            if (_entityIdToCandidateIndex.TryGetValue(targetId, out int existingIndex))
            {
                CandidateTarget previous = _candidates[existingIndex];
                if (sqrDistance < previous.SqrDistance ||
                    (sqrDistance == previous.SqrDistance && protectiveOrb != null && previous.ProtectiveOrb != null &&
                     protectiveOrb.SlotIndex < previous.ProtectiveOrb.SlotIndex))
                {
                    _candidates[existingIndex] = new CandidateTarget
                    {
                        Id = targetId,
                        Damageable = damageable,
                        ProtectiveOrb = protectiveOrb,
                        HitPoint = hitPoint,
                        SqrDistance = sqrDistance
                    };
                }
            }
            else
            {
                _entityIdToCandidateIndex[targetId] = _candidates.Count;
                _candidates.Add(new CandidateTarget
                {
                    Id = targetId,
                    Damageable = damageable,
                    ProtectiveOrb = protectiveOrb,
                    HitPoint = hitPoint,
                    SqrDistance = sqrDistance
                });
            }
        }

        // Clear the processed colliders buffer
        Array.Clear(_colliderBuffer, 0, hitCount);
        _entityIdToCandidateIndex.Clear();

        if (_candidates.Count == 0)
        {
            return _results;
        }

        // Sort by closest squared distance to origin. Stable tie-break using EntityId.
        // We only sort after processing and deduplicating all hits.
        _candidates.Sort(CompareCandidates);

        // Limit maximum selected target count after candidate deduplication and sorting
        int targetsToTake = Mathf.Min(_candidates.Count, query.MaximumTargets);
        for (int i = 0; i < targetsToTake; i++)
        {
            CandidateTarget candidate = _candidates[i];
            _results.Add(new AttackTarget(candidate.Id, candidate.HitPoint, candidate.ProtectiveOrb));
        }

        return _results;
    }

    private bool IsMeleeOccludedOnBand(Vector2 from, Vector2 to, int obstacleLayerMask, byte floorIndex, ElevationBand band)
    {
        if ((to - from).sqrMagnitude <= 0f) return false;
        var filter = new ContactFilter2D
        {
            useLayerMask = true,
            layerMask = obstacleLayerMask,
            useTriggers = false
        };
        int count = Physics2D.Linecast(from, to, filter, _occlusionHits);
        ElevationColliderRegistry registry = ElevationColliderRegistry.Active;
        for (int i = 0; i < count; i++)
        {
            Collider2D col = _occlusionHits[i].collider;
            if (col == null) continue;
            ElevationSurfaceInfo surface = registry.ResolveOrDefault(col);
            if (ElevationCollisionRules.ShouldCollideWithSurface(floorIndex, band, in surface))
            {
                return true;
            }
        }
        return false;
    }

    private static int CompareCandidates(CandidateTarget a, CandidateTarget b)
    {
        int distanceCompare = a.SqrDistance.CompareTo(b.SqrDistance);
        if (distanceCompare != 0)
        {
            return distanceCompare;
        }
        return a.Id.Value.CompareTo(b.Id.Value);
    }
}
