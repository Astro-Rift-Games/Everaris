/// <summary>
/// Unified Wwise <c>DestructibleType</c> switch identifier for destructible world objects
/// (<c>Destructible_Damage</c>, <c>Destructible_Break</c>, <c>Destructible_Warning</c>).
/// Avoids runtime strings.
/// </summary>
public enum DestructibleAudioType
{
    None = 0,
    WoodCrate = 1,
    CeramicJar = 2,
    BreakableFloor = 3
}
