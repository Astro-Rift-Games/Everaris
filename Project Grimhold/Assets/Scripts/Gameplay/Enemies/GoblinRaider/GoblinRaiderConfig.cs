using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.GoblinRaider
{
    /// <summary>
    /// Configurable parameters for the Goblin Raider (GD-28 §§1–9, US-106).
    /// All defaults match the approved GD-28 §9 values.
    /// </summary>
    [CreateAssetMenu(fileName = "GoblinRaiderConfig", menuName = "Grimhold/Enemies/Goblin Raider Config")]
    public sealed class GoblinRaiderConfig : ScriptableObject
    {
        [Header("Combat (GD-28 §§4, 9)")]
        [SerializeField, Min(0f)] private float _daggerDamage = GoblinRaiderProfileRules.DaggerDamage;
        [SerializeField, Min(0f)] private float _daggerKnockback = GoblinRaiderProfileRules.DaggerKnockback;
        [SerializeField, Min(0.1f)] private float _attackStartRange = GoblinRaiderProfileRules.AttackStartRange;
        [SerializeField, Min(0.1f)] private float _attackReach = GoblinRaiderProfileRules.AttackReach;
        [SerializeField, Range(10f, 180f)] private float _attackArcDegrees = GoblinRaiderProfileRules.AttackArcDegrees;
        [SerializeField, Min(0.05f)] private float _anticipationSeconds = GoblinRaiderProfileRules.AnticipationSeconds;
        [SerializeField, Min(0f)] private float _recoverySeconds = GoblinRaiderProfileRules.RecoverySeconds;
        [SerializeField, Min(0.1f)] private float _attackCooldownSeconds = GoblinRaiderProfileRules.AttackCooldownSeconds;

        [Header("Dislodge (GD-28 §4, Doc 07 §6)")]
        [SerializeField, Range(0f, 1f)] private float _dislodgeChance = GoblinRaiderProfileRules.DislodgeChance;
        [SerializeField, Min(0f)] private float _dislodgeSharedCooldownSeconds = GoblinRaiderProfileRules.DislodgeSharedCooldownSeconds;
        [SerializeField, Range(1, 3)] private int _maxDislodgedSlots = GoblinRaiderProfileRules.MaxDislodgedSlots;
        [SerializeField, Min(0.25f)] private float _dislodgeMinDistance = GoblinRaiderProfileRules.DislodgeMinDistance;
        [SerializeField, Min(0.5f)] private float _dislodgeMaxDistance = GoblinRaiderProfileRules.DislodgeMaxDistance;

        [Header("Pickup Looting & Flee (GD-28 §§5, 9)")]
        [SerializeField, Min(0.5f)] private float _pickupDetectionRange = GoblinRaiderProfileRules.PickupDetectionRange;
        [SerializeField, Min(0.2f)] private float _pickupCollectRange = GoblinRaiderProfileRules.PickupCollectRange;
        [SerializeField, Min(0.05f)] private float _pickupCollectDurationSeconds = GoblinRaiderProfileRules.PickupCollectDurationSeconds;
        [SerializeField, Min(0.1f)] private float _approachSpeed = GoblinRaiderProfileRules.PursuitSpeed;
        [SerializeField, Min(0.1f)] private float _fleeSpeed = GoblinRaiderProfileRules.FleeSpeed;
        [SerializeField, Min(0.5f)] private float _maxFleeDurationSeconds = GoblinRaiderProfileRules.MaxFleeDurationSeconds;
        [SerializeField, Min(1f)] private float _safeFleeDistance = GoblinRaiderProfileRules.SafeFleeDistance;
        [SerializeField, Min(1f)] private float _combatLeashRadius = GoblinRaiderProfileRules.CombatLeashRadius;
        [SerializeField, Min(1f)] private float _escapeLeashRadius = GoblinRaiderProfileRules.EscapeLeashRadius;
        [SerializeField, Min(0.05f)] private float _pickupScanIntervalSeconds = 0.25f;

        [Header("Placeholder Visual")]
        [SerializeField, Range(0.3f, 1.5f)] private float _visualScale = GoblinRaiderProfileRules.VisualScaleFactor;

        public float DaggerDamage => _daggerDamage;
        public float DaggerKnockback => _daggerKnockback;
        public float AttackStartRange => _attackStartRange;
        public float AttackReach => _attackReach;
        public float AttackArcDegrees => _attackArcDegrees;
        public float AnticipationSeconds => _anticipationSeconds;
        public float RecoverySeconds => _recoverySeconds;
        public float AttackCooldownSeconds => _attackCooldownSeconds;

        public float DislodgeChance => _dislodgeChance;
        public float DislodgeSharedCooldownSeconds => _dislodgeSharedCooldownSeconds;
        public int MaxDislodgedSlots => _maxDislodgedSlots;
        public float DislodgeMinDistance => _dislodgeMinDistance;
        public float DislodgeMaxDistance => Mathf.Max(_dislodgeMinDistance, _dislodgeMaxDistance);

        public float PickupDetectionRange => _pickupDetectionRange;
        public float PickupCollectRange => _pickupCollectRange;
        public float PickupCollectDurationSeconds => _pickupCollectDurationSeconds;
        public float ApproachSpeed => _approachSpeed;
        public float FleeSpeed => _fleeSpeed;
        public float MaxFleeDurationSeconds => _maxFleeDurationSeconds;
        public float SafeFleeDistance => _safeFleeDistance;
        public float CombatLeashRadius => _combatLeashRadius;
        public float EscapeLeashRadius => Mathf.Max(_combatLeashRadius, _escapeLeashRadius);
        public float PickupScanIntervalSeconds => _pickupScanIntervalSeconds;
        public float VisualScale => _visualScale;
    }
}
