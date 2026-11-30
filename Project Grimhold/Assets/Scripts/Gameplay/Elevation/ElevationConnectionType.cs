/// <summary>
/// Vertical connection category between elevation bands (Doc 24 §3).
/// </summary>
public enum ElevationConnectionType : byte
{
    None = 0,
    StructuralStair = 1,
    FloorOpening = 2,
    PortableLadder = 3,
    Rope = 4
}
