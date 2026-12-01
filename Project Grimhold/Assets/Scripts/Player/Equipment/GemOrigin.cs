/// <summary>
/// Where a gem instance came from (Doc 25 section 3). Provisional: the map id is deferred to the Origin contract of
/// Docs 07/05, so the wire only knows <c>"town"</c> and <c>"dungeon"</c>.
/// </summary>
public enum GemOrigin
{
    None = 0,
    Town = 1,
    Dungeon = 2
}
