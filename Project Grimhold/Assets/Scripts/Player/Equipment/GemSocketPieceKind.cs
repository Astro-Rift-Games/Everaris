/// <summary>
/// Equipment pieces that can hold gem sockets (Doc 25 section 6). Values are stable and not serialized by name: new kinds are
/// appended, never renumbered. The Necklace (US-95) holds at most one socket, which only the Dungeon Altar unlocks.
/// </summary>
public enum GemSocketPieceKind
{
    Weapon = 0,
    Shield = 1,
    Chest = 2,
    Gloves = 3,
    Helmet = 4,
    Boots = 5,
    Necklace = 6
}
