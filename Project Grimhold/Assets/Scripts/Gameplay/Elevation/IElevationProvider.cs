/// <summary>
/// Read-only elevation identity contract implemented by networked characters and world objects.
/// </summary>
public interface IElevationProvider
{
    byte FloorIndex { get; }
    ElevationBand CurrentBand { get; }
    float LogicalHeight { get; }
    ElevationBand EffectiveBand { get; }
    VerticalMovementState VerticalState { get; }
    SpatialIdentity SpatialIdentity { get; }
    bool IsAerialFlying { get; }
}
