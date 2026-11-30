using UnityEngine;

/// <summary>
/// Acoustic path classification between a sound source and the local listener (Doc 24 §5.1, TASK-360).
/// </summary>
public enum ElevationAcousticPath : byte
{
    SameCotaFree = 0,
    OtherCotaOpenConnection = 1,
    OneSolidBarrier = 2,
    TwoSolidBarriers = 3
}

/// <summary>
/// Pure audio attenuation calculation rules by elevation delta and solid barriers (Doc 24 §5.1, §13, TASK-360).
/// Initial multipliers:
/// - Same cota, free: 100% (1.00)
/// - Other cota, open connection: 80% (0.80)
/// - 1 solid barrier: 50% (0.50)
/// - 2 solid barriers: 25% (0.25)
/// </summary>
public static class ElevationAudioAttenuationRules
{
    public const float DefaultSameCotaFree = 1.00f;
    public const float DefaultOtherCotaOpen = 0.80f;
    public const float DefaultOneBarrier = 0.50f;
    public const float DefaultTwoBarriers = 0.25f;

    public static ElevationAcousticPath ClassifyAcousticPath(
        byte listenerFloor,
        ElevationBand listenerBand,
        byte sourceFloor,
        ElevationBand sourceBand,
        bool hasOpenVerticalConnection,
        int additionalSolidWalls = 0)
    {
        if (listenerFloor != sourceFloor)
        {
            return ElevationAcousticPath.TwoSolidBarriers;
        }

        int bandDelta = ElevationMath.BandDelta(listenerBand, sourceBand);
        int extraWalls = Mathf.Max(0, additionalSolidWalls);

        if (bandDelta == 0)
        {
            if (extraWalls == 0) return ElevationAcousticPath.SameCotaFree;
            return extraWalls == 1 ? ElevationAcousticPath.OneSolidBarrier : ElevationAcousticPath.TwoSolidBarriers;
        }

        if (hasOpenVerticalConnection && extraWalls == 0)
        {
            return ElevationAcousticPath.OtherCotaOpenConnection;
        }

        int totalBarriers = bandDelta + extraWalls;
        return totalBarriers <= 1 ? ElevationAcousticPath.OneSolidBarrier : ElevationAcousticPath.TwoSolidBarriers;
    }

    public static float ResolveVolumeMultiplier(ElevationAcousticPath path, ElevationConfig config = null)
    {
        return path switch
        {
            ElevationAcousticPath.SameCotaFree => config != null ? config.AudioMultiplierSameCotaFree : DefaultSameCotaFree,
            ElevationAcousticPath.OtherCotaOpenConnection => config != null ? config.AudioMultiplierOtherCotaOpen : DefaultOtherCotaOpen,
            ElevationAcousticPath.OneSolidBarrier => config != null ? config.AudioMultiplierOneBarrier : DefaultOneBarrier,
            ElevationAcousticPath.TwoSolidBarriers => config != null ? config.AudioMultiplierTwoBarriers : DefaultTwoBarriers,
            _ => DefaultSameCotaFree
        };
    }

    public static float ComputeAttenuatedVolume(
        float baseVolume,
        byte listenerFloor,
        ElevationBand listenerBand,
        byte sourceFloor,
        ElevationBand sourceBand,
        bool hasOpenVerticalConnection,
        int additionalSolidWalls = 0,
        ElevationConfig config = null)
    {
        ElevationAcousticPath path = ClassifyAcousticPath(
            listenerFloor,
            listenerBand,
            sourceFloor,
            sourceBand,
            hasOpenVerticalConnection,
            additionalSolidWalls);
        return Mathf.Clamp01(baseVolume * ResolveVolumeMultiplier(path, config));
    }
}
