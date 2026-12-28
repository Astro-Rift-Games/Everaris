using UnityEngine;

namespace ProjectGrimhold.Gameplay.Enemies.BoneGolem
{
    /// <summary>
    /// Configurable gameplay and balance parameters for the Bone Golem's Seismic Slam (GD-28 §§4, 9, RI-10).
    /// </summary>
    [CreateAssetMenu(
        fileName = "BoneGolemSeismicSlamConfig",
        menuName = "Grimhold/Enemies/Bone Golem Seismic Slam Config")]
    public sealed class BoneGolemSeismicSlamConfig : ScriptableObject
    {
        [Header("Trigger & Geometry (§4, §9)")]
        [SerializeField, Min(0.1f)] private float _attackTriggerRange = 4.0f;
        [SerializeField, Min(0f)] private float _centerForwardOffset = 1.5f;

        [Header("Timing (§4, §5, §9)")]
        [SerializeField, Min(0.05f)] private float _anticipationSeconds = 1.5f;
        [SerializeField, Min(0f)] private float _recoverySeconds = 1.5f;
        [SerializeField, Min(0.1f)] private float _cooldownFromImpactSeconds = 4.0f;

        [Header("Direct Impact Zone (§4, §9)")]
        [SerializeField, Min(0.1f)] private float _directImpactRadius = 2.5f;
        [SerializeField, Min(0f)] private float _directImpactDamage = 30f;
        [SerializeField, Min(0f)] private float _directImpactKnockback = 10f;

        [Header("Shockwave Zone (§4, §9)")]
        [SerializeField, Min(0.1f)] private float _waveStartRadius = 2.5f;
        [SerializeField, Min(0.1f)] private float _waveEndRadius = 4.5f;
        [SerializeField, Min(0.05f)] private float _waveDurationSeconds = 0.5f;
        [SerializeField, Min(0f)] private float _waveDamage = 10f;
        [SerializeField, Min(0f)] private float _waveKnockback = 5f;
        [SerializeField, Min(0.05f)] private float _waveInnerSweepMargin = 0.35f;

        [Header("Fragile Floor Deterioration (§4, §7, §9)")]
        [SerializeField, Min(0.1f)] private float _floorDeteriorationRadius = 5.0f;
        [SerializeField, Min(1)] private int _floorIntegrityDamage = 3;

        public float AttackTriggerRange => _attackTriggerRange;
        public float CenterForwardOffset => _centerForwardOffset;
        public float AnticipationSeconds => _anticipationSeconds;
        public float RecoverySeconds => _recoverySeconds;
        public float CooldownFromImpactSeconds => _cooldownFromImpactSeconds;
        public float DirectImpactRadius => _directImpactRadius;
        public float DirectImpactDamage => _directImpactDamage;
        public float DirectImpactKnockback => _directImpactKnockback;
        public float WaveStartRadius => _waveStartRadius;
        public float WaveEndRadius => _waveEndRadius;
        public float WaveDurationSeconds => _waveDurationSeconds;
        public float WaveDamage => _waveDamage;
        public float WaveKnockback => _waveKnockback;
        public float WaveInnerSweepMargin => _waveInnerSweepMargin;
        public float FloorDeteriorationRadius => _floorDeteriorationRadius;
        public int FloorIntegrityDamage => _floorIntegrityDamage;

        public float WaveSpeedUnitsPerSecond =>
            _waveDurationSeconds > 0f
                ? Mathf.Max(0f, _waveEndRadius - _waveStartRadius) / _waveDurationSeconds
                : 0f;
    }
}
