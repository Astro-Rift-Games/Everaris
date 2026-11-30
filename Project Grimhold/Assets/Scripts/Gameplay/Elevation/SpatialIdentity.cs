using System;
using UnityEngine;

/// <summary>
/// Canonical spatial identity of an entity, surface or event (Doc 24 §2):
/// dungeon floor (PB/P1), XY position, discrete cota and continuous logical height.
/// </summary>
public readonly struct SpatialIdentity : IEquatable<SpatialIdentity>
{
    public byte FloorIndex { get; }
    public Vector2 Position { get; }
    public ElevationBand Band { get; }
    public float LogicalHeight { get; }

    public ElevationBand EffectiveBand => ElevationMath.ToEffectiveBand(LogicalHeight);

    public SpatialIdentity(byte floorIndex, Vector2 position, ElevationBand band, float logicalHeight)
    {
        FloorIndex = floorIndex;
        Position = position;
        Band = ElevationMath.ClampBand((int)band);
        LogicalHeight = ElevationMath.ClampLogicalHeight(logicalHeight);
    }

    public SpatialIdentity(byte floorIndex, Vector2 position, ElevationBand band)
        : this(floorIndex, position, band, (float)ElevationMath.ClampBand((int)band))
    {
    }

    public static SpatialIdentity DefaultBase(Vector2 position)
        => new SpatialIdentity(0, position, ElevationBand.Base, 0f);

    public bool SameFloorAndEffectiveBand(in SpatialIdentity other)
        => FloorIndex == other.FloorIndex && EffectiveBand == other.EffectiveBand;

    public bool Equals(SpatialIdentity other)
    {
        return FloorIndex == other.FloorIndex &&
               Position.Equals(other.Position) &&
               Band == other.Band &&
               Mathf.Approximately(LogicalHeight, other.LogicalHeight);
    }

    public override bool Equals(object obj) => obj is SpatialIdentity other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(FloorIndex, Position, (int)Band, LogicalHeight);
}
