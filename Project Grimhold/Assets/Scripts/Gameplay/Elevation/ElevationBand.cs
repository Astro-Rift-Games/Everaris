/// <summary>
/// Discrete local elevation band (cota) within a dungeon floor (Doc 24 §2).
/// Floors (PB, P1) are tracked separately via floor index; this enum identifies local Z elevation.
/// </summary>
public enum ElevationBand : sbyte
{
    /// <summary>Z-1: Fosa / Osario (lower exploration and alternate routes).</summary>
    Lower = -1,

    /// <summary>Z0: Base (primary transit and combat layer; default for untagged geometry).</summary>
    Base = 0,

    /// <summary>Z+1: Terraza / Galería (elevated observation and high routes).</summary>
    Upper = 1
}
