using UnityEngine;

/// <summary>
/// Rounding strategy for fractional fall damage (Doc 24 §8).
/// Default is Ceiling (v0.1 reference; produces exact integer table values 8/12/20 and 30/45/75 for 100/150/250 HP).
/// </summary>
public enum FallDamageRoundingMode : byte
{
    Ceiling = 0,
    RoundNearest = 1,
    ExactFloat = 2
}

/// <summary>
/// Immutable shared configuration holding all balanceable parameters of Doc 24 §13.
/// Never mutate this asset at runtime.
/// </summary>
[CreateAssetMenu(fileName = "ElevationConfig", menuName = "Grimhold/Elevation/Elevation Config")]
public sealed class ElevationConfig : ScriptableObject
{
    [Header("Breakable Floor Distribution & Integrity (Doc 24 §3.1, §13)")]
    [SerializeField, Min(1)] private int _potentialRupturesPerMap = 12;
    [SerializeField, Min(0)] private int _activeRupturesPerMap = 6;
    [SerializeField, Min(1)] private int _breakableFloorInitialIntegrity = 6;
    [SerializeField, Min(0)] private int _stepWearCost = 1;
    [SerializeField, Min(0.1f)] private float _stepWearDistanceUnits = 1.0f;
    [SerializeField, Min(0)] private int _heavyAttackWearCost = 3;
    [SerializeField, Min(0)] private int _groundImpactAbilityWearCost = 6;
    [SerializeField, Min(0.05f)] private float _ruptureWarningDurationSeconds = 0.5f;

    [Header("Dynamic Local Occlusion (Doc 24 §4, §13)")]
    [SerializeField, Min(0f)] private float _sectorHideDurationSeconds = 0.15f;
    [SerializeField, Min(0f)] private float _sectorRestoreDurationSeconds = 0.25f;
    [SerializeField, Range(0f, 1f)] private float _sectorHiddenOpacity = 0f;
    [SerializeField, Range(0f, 1f)] private float _sectorVisibleOpacity = 1f;

    [Header("Vertical Traversal & Deployables (Doc 24 §3.2, §7, §13)")]
    [SerializeField, Min(0.1f)] private float _structuralStairSpeedMultiplier = 1.0f;
    [SerializeField, Min(0.1f)] private float _portableLadderInstallSeconds = 2.0f;
    [SerializeField, Min(0.1f)] private float _ropeInstallSeconds = 1.5f;
    [SerializeField, Range(0.05f, 2f)] private float _portableLadderAscentSpeedMultiplier = 0.65f;
    [SerializeField, Range(0.05f, 2f)] private float _portableLadderDescentSpeedMultiplier = 0.80f;
    [SerializeField, Range(0.05f, 2f)] private float _ropeAscentSpeedMultiplier = 0.40f;
    [SerializeField, Range(0.05f, 2f)] private float _ropeDescentSpeedMultiplier = 0.60f;
    [SerializeField, Range(0f, 2f)] private float _portableLadderKnockbackMultiplier = 0.50f;
    [SerializeField, Range(0f, 2f)] private float _ropeKnockbackMultiplier = 1.00f;
    [SerializeField, Min(0f)] private float _climbDetachKnockbackThreshold = 1.5f;
    [SerializeField, Min(0.1f)] private float _cotaVerticalWorldUnits = 3.5f;
    [SerializeField, Min(0.05f)] private float _fallDurationPerCotaSeconds = 0.65f;

    [Header("Fall Damage & Landing Recovery (Doc 24 §8, §13)")]
    [SerializeField, Range(0f, 1f)] private float _fallDamagePercentOneCota = 0.08f;
    [SerializeField, Range(0f, 1f)] private float _fallDamagePercentTwoCotas = 0.30f;
    [SerializeField] private FallDamageRoundingMode _fallDamageRounding = FallDamageRoundingMode.Ceiling;
    [SerializeField, Min(0f)] private float _landingDurationOneCotaSeconds = 0.25f;
    [SerializeField, Min(0f)] private float _landingDurationTwoCotasSeconds = 0.70f;
    [SerializeField, Range(0f, 1f)] private float _landingSpeedMultiplierOneCota = 0.60f;
    [SerializeField, Range(0f, 1f)] private float _landingSpeedMultiplierTwoCotas = 0.30f;
    [SerializeField, Range(0f, 1f)] private float _postLandingSlowMultiplierOneCota = 0.70f;
    [SerializeField, Range(0f, 1f)] private float _postLandingSlowMultiplierTwoCotas = 0.50f;
    [SerializeField, Min(0f)] private float _postLandingSlowDurationOneCotaSeconds = 0.75f;
    [SerializeField, Min(0f)] private float _postLandingSlowDurationTwoCotasSeconds = 1.50f;

    [Header("Cross-Cota Combat Volumes (Doc 24 §6)")]
    [SerializeField, Min(0.05f)] private float _meleeMaxVerticalReachCotas = 0.45f;
    [SerializeField, Min(0.1f)] private float _entityVerticalBodyHeightCotas = 0.75f;
    [SerializeField, Min(0.05f)] private float _groundAoeVerticalHeightCotas = 0.40f;
    [SerializeField, Min(0.1f)] private float _contextualAimCursorRadius = 0.85f;

    [Header("Audio Attenuation by Acoustic Path (Doc 24 §5.1, §13 / TASK-360)")]
    [SerializeField, Range(0f, 1f)] private float _audioMultiplierSameCotaFree = 1.00f;
    [SerializeField, Range(0f, 1f)] private float _audioMultiplierOtherCotaOpen = 0.80f;
    [SerializeField, Range(0f, 1f)] private float _audioMultiplierOneBarrier = 0.50f;
    [SerializeField, Range(0f, 1f)] private float _audioMultiplierTwoBarriers = 0.25f;

    [Header("Gameplay Noise Intensities (Doc 24 §9.1, §13 / TASK-359)")]
    [SerializeField, Range(0f, 100f)] private float _noiseIntensityWalk = 20f;
    [SerializeField, Range(0f, 100f)] private float _noiseIntensitySprint = 40f;
    [SerializeField, Range(0f, 100f)] private float _noiseIntensityCombat = 60f;
    [SerializeField, Range(0f, 100f)] private float _noiseIntensityHeavyImpact = 80f;
    [SerializeField, Range(0f, 100f)] private float _noiseIntensityFloorRupture = 100f;
    [SerializeField, Min(0.05f)] private float _noiseUnitsPerIntensity = 0.16f;
    [SerializeField, Range(0f, 1f)] private float _noiseBarrierRetentionFactor = 0.65f;

    [Header("Optional Per-Band Physics2D Layer Overrides (0 = use WorldCollision + ElevationSurfaceCollider)")]
    [SerializeField] private LayerMask _lowerBandLayerOverride;
    [SerializeField] private LayerMask _baseBandLayerOverride;
    [SerializeField] private LayerMask _upperBandLayerOverride;

    public int PotentialRupturesPerMap => _potentialRupturesPerMap;
    public int ActiveRupturesPerMap => _activeRupturesPerMap;
    public int BreakableFloorInitialIntegrity => _breakableFloorInitialIntegrity;
    public int StepWearCost => _stepWearCost;
    public float StepWearDistanceUnits => _stepWearDistanceUnits;
    public int HeavyAttackWearCost => _heavyAttackWearCost;
    public int GroundImpactAbilityWearCost => _groundImpactAbilityWearCost;
    public float RuptureWarningDurationSeconds => _ruptureWarningDurationSeconds;

    public float SectorHideDurationSeconds => _sectorHideDurationSeconds;
    public float SectorRestoreDurationSeconds => _sectorRestoreDurationSeconds;
    public float SectorHiddenOpacity => _sectorHiddenOpacity;
    public float SectorVisibleOpacity => _sectorVisibleOpacity;

    public float StructuralStairSpeedMultiplier => _structuralStairSpeedMultiplier;
    public float PortableLadderInstallSeconds => _portableLadderInstallSeconds;
    public float RopeInstallSeconds => _ropeInstallSeconds;
    public float PortableLadderAscentSpeedMultiplier => _portableLadderAscentSpeedMultiplier;
    public float PortableLadderDescentSpeedMultiplier => _portableLadderDescentSpeedMultiplier;
    public float RopeAscentSpeedMultiplier => _ropeAscentSpeedMultiplier;
    public float RopeDescentSpeedMultiplier => _ropeDescentSpeedMultiplier;
    public float PortableLadderKnockbackMultiplier => _portableLadderKnockbackMultiplier;
    public float RopeKnockbackMultiplier => _ropeKnockbackMultiplier;
    public float ClimbDetachKnockbackThreshold => _climbDetachKnockbackThreshold;
    public float CotaVerticalWorldUnits => _cotaVerticalWorldUnits;
    public float FallDurationPerCotaSeconds => _fallDurationPerCotaSeconds;

    public float FallDamagePercentOneCota => _fallDamagePercentOneCota;
    public float FallDamagePercentTwoCotas => _fallDamagePercentTwoCotas;
    public FallDamageRoundingMode FallDamageRounding => _fallDamageRounding;
    public float LandingDurationOneCotaSeconds => _landingDurationOneCotaSeconds;
    public float LandingDurationTwoCotasSeconds => _landingDurationTwoCotasSeconds;
    public float LandingSpeedMultiplierOneCota => _landingSpeedMultiplierOneCota;
    public float LandingSpeedMultiplierTwoCotas => _landingSpeedMultiplierTwoCotas;
    public float PostLandingSlowMultiplierOneCota => _postLandingSlowMultiplierOneCota;
    public float PostLandingSlowMultiplierTwoCotas => _postLandingSlowMultiplierTwoCotas;
    public float PostLandingSlowDurationOneCotaSeconds => _postLandingSlowDurationOneCotaSeconds;
    public float PostLandingSlowDurationTwoCotasSeconds => _postLandingSlowDurationTwoCotasSeconds;

    public float MeleeMaxVerticalReachCotas => _meleeMaxVerticalReachCotas;
    public float EntityVerticalBodyHeightCotas => _entityVerticalBodyHeightCotas;
    public float GroundAoeVerticalHeightCotas => _groundAoeVerticalHeightCotas;
    public float ContextualAimCursorRadius => _contextualAimCursorRadius;

    public float AudioMultiplierSameCotaFree => _audioMultiplierSameCotaFree;
    public float AudioMultiplierOtherCotaOpen => _audioMultiplierOtherCotaOpen;
    public float AudioMultiplierOneBarrier => _audioMultiplierOneBarrier;
    public float AudioMultiplierTwoBarriers => _audioMultiplierTwoBarriers;

    public float NoiseIntensityWalk => _noiseIntensityWalk;
    public float NoiseIntensitySprint => _noiseIntensitySprint;
    public float NoiseIntensityCombat => _noiseIntensityCombat;
    public float NoiseIntensityHeavyImpact => _noiseIntensityHeavyImpact;
    public float NoiseIntensityFloorRupture => _noiseIntensityFloorRupture;
    public float NoiseUnitsPerIntensity => _noiseUnitsPerIntensity;
    public float NoiseBarrierRetentionFactor => _noiseBarrierRetentionFactor;

    public LayerMask ResolveLayerMask(ElevationBand band, LayerMask fallbackMask)
    {
        LayerMask overrideMask = band switch
        {
            ElevationBand.Lower => _lowerBandLayerOverride,
            ElevationBand.Upper => _upperBandLayerOverride,
            _ => _baseBandLayerOverride
        };
        return overrideMask.value != 0 ? overrideMask : fallbackMask;
    }

    public static ElevationConfig CreateRuntimeDefaults()
    {
        return CreateInstance<ElevationConfig>();
    }

    public bool TryValidate(out string error)
    {
        if (_breakableFloorInitialIntegrity < 1)
        {
            error = "BreakableFloorInitialIntegrity must be >= 1.";
            return false;
        }

        if (_activeRupturesPerMap > _potentialRupturesPerMap)
        {
            error = "ActiveRupturesPerMap cannot exceed PotentialRupturesPerMap.";
            return false;
        }

        if (_fallDamagePercentTwoCotas < _fallDamagePercentOneCota)
        {
            error = "FallDamagePercentTwoCotas must be >= FallDamagePercentOneCota.";
            return false;
        }

        if (_stepWearDistanceUnits <= 0f || _cotaVerticalWorldUnits <= 0f || _fallDurationPerCotaSeconds <= 0f)
        {
            error = "Positive traversal/step distance parameters are required.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
