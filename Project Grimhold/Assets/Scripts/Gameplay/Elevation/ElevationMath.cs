using UnityEngine;

/// <summary>
/// Pure elevation clamping, band conversion and comparison utilities (Doc 24 §2).
/// </summary>
public static class ElevationMath
{
    public const int MinBandValue = (int)ElevationBand.Lower;
    public const int MaxBandValue = (int)ElevationBand.Upper;
    public const int MaxBandSpan = MaxBandValue - MinBandValue;

    public const float MinLogicalHeight = -1f;
    public const float MaxLogicalHeight = 1f;

    public static ElevationBand ClampBand(int value)
    {
        if (value <= MinBandValue) return ElevationBand.Lower;
        if (value >= MaxBandValue) return ElevationBand.Upper;
        return (ElevationBand)value;
    }

    public static float ClampLogicalHeight(float height)
    {
        if (float.IsNaN(height) || float.IsInfinity(height))
        {
            return 0f;
        }

        return Mathf.Clamp(height, MinLogicalHeight, MaxLogicalHeight);
    }

    /// <summary>
    /// Converts a continuous logical height into the effective discrete cota used for
    /// same-cota melee, interaction and collision rules (Doc 24 §2).
    /// </summary>
    public static ElevationBand ToEffectiveBand(float logicalHeight)
    {
        float clamped = ClampLogicalHeight(logicalHeight);
        return ClampBand(Mathf.RoundToInt(clamped));
    }

    public static int BandDelta(ElevationBand from, ElevationBand to)
    {
        return Mathf.Abs((int)to - (int)from);
    }

    public static float VerticalDistance(float fromHeight, float toHeight)
    {
        return Mathf.Clamp(Mathf.Abs(ClampLogicalHeight(fromHeight) - ClampLogicalHeight(toHeight)), 0f, MaxBandSpan);
    }

    public static bool AreSameCota(byte floorA, ElevationBand bandA, byte floorB, ElevationBand bandB)
    {
        return floorA == floorB && bandA == bandB;
    }

    public static bool IsValidDropSpan(ElevationBand upper, ElevationBand lower)
    {
        int drop = (int)upper - (int)lower;
        return drop >= 1 && drop <= MaxBandSpan;
    }
}
