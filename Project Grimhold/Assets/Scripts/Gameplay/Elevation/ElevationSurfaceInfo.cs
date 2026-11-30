/// <summary>
/// Immutable metadata describing which floor and elevation band a static collider belongs to.
/// Untagged WorldCollision colliders default to Floor 0, ElevationBand.Base (Z0).
/// </summary>
public readonly struct ElevationSurfaceInfo
{
    public byte FloorIndex { get; }
    public ElevationBand Band { get; }
    public bool SpansAllBands { get; }

    public ElevationSurfaceInfo(byte floorIndex, ElevationBand band, bool spansAllBands = false)
    {
        FloorIndex = floorIndex;
        Band = ElevationMath.ClampBand((int)band);
        SpansAllBands = spansAllBands;
    }

    public static ElevationSurfaceInfo DefaultBase => new ElevationSurfaceInfo(0, ElevationBand.Base, false);
}
