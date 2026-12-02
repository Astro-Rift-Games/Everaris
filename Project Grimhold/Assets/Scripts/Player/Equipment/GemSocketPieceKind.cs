/// <summary>
/// Equipment pieces that can hold gem sockets (Doc 25 section 6). The Necklace/Collar of the document is not
/// listed because no such equipment exists in code yet. Values are stable and not serialized by name.
/// </summary>
public enum GemSocketPieceKind
{
    Weapon = 0,
    Shield = 1,
    Chest = 2,
    Gloves = 3,
    Helmet = 4,
    Boots = 5
}
