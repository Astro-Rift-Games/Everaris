using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.CatacombsBat
{
    /// <summary>
    /// Shared immutable configuration for Catacombs Bat (GD-28 §§1–9, US-107).
    /// Exposes tuning knobs in the Inspector for Design balancing (including investigation duration).
    /// </summary>
    [CreateAssetMenu(fileName = "CatacombsBatConfig", menuName = "Grimhold/Enemies/Catacombs Bat Config")]
    public sealed class CatacombsBatConfig : ScriptableObject
    {
        [Header("Combat (GD-28 §§4, 9)")]
        [SerializeField, Min(0f)] private float _biteDamage = CatacombsBatProfileRules.BiteDamage;
        [SerializeField, Min(0.1f)] private float _biteTriggerRange = CatacombsBatProfileRules.BiteTriggerRange;
        [SerializeField, Min(0.1f)] private float _biteResolveReach = CatacombsBatProfileRules.BiteResolveReach;
        [SerializeField, Min(0.05f)] private float _biteCooldownSeconds = CatacombsBatProfileRules.BiteCooldownSeconds;
        [SerializeField, Min(0f)] private float _initialStaggerMinSeconds = CatacombsBatProfileRules.InitialStaggerMinSeconds;
        [SerializeField, Min(0f)] private float _initialStaggerMaxSeconds = CatacombsBatProfileRules.InitialStaggerMaxSeconds;

        [Header("AI & Investigation (GD-28 §§5, 6)")]
        [Tooltip("Seconds to investigate last known target position after losing line of sight before looking for another target or returning home.")]
        [SerializeField, Min(0f)] private float _investigationDurationSeconds = CatacombsBatProfileRules.DefaultInvestigationDurationSeconds;
        [SerializeField, Min(0.5f)] private float _homePatrolRadius = 3.2f;

        [Header("Erratic Swarm Flight (GD-28 §§2, 5, 7)")]
        [SerializeField, Min(0.25f)] private float _weaveFrequency = 2.6f;
        [SerializeField, Range(0f, 1.5f)] private float _weaveAmplitude = 0.55f;
        [SerializeField, Min(0.35f)] private float _minHarassRadius = 0.7f;
        [SerializeField, Min(0.5f)] private float _maxHarassRadius = 1.45f;
        [SerializeField, Min(0f)] private float _playerAvoidanceRadius = 0.55f;
        [SerializeField, Min(0f)] private float _playerAvoidanceStrength = 0.9f;
        [SerializeField, Min(0.1f)] private float _batSeparationRadius = 0.85f;
        [SerializeField, Min(0f)] private float _batSeparationStrength = 1.05f;

        [Header("Placeholder Visual")]
        [SerializeField, Range(0.2f, 2f)] private float _visualScale = CatacombsBatProfileRules.VisualScaleFactor;

        public float BiteDamage => _biteDamage;
        public float BiteTriggerRange => _biteTriggerRange;
        public float BiteResolveReach => _biteResolveReach;
        public float BiteCooldownSeconds => _biteCooldownSeconds;
        public float InitialStaggerMinSeconds => _initialStaggerMinSeconds;
        public float InitialStaggerMaxSeconds => Mathf.Max(_initialStaggerMinSeconds, _initialStaggerMaxSeconds);
        public float InvestigationDurationSeconds => _investigationDurationSeconds;
        public float HomePatrolRadius => _homePatrolRadius;
        public float WeaveFrequency => _weaveFrequency;
        public float WeaveAmplitude => _weaveAmplitude;
        public float MinHarassRadius => _minHarassRadius;
        public float MaxHarassRadius => Mathf.Max(_minHarassRadius + 0.1f, _maxHarassRadius);
        public float PlayerAvoidanceRadius => _playerAvoidanceRadius;
        public float PlayerAvoidanceStrength => _playerAvoidanceStrength;
        public float BatSeparationRadius => _batSeparationRadius;
        public float BatSeparationStrength => _batSeparationStrength;
        public float VisualScale => _visualScale;
    }
}
