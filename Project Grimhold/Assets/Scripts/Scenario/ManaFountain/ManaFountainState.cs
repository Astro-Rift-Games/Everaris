/// <summary>
/// Replicated operational state of a Dungeon Mana Fountain (Doc 21 §5.3-5.6, US-97).
/// </summary>
public enum ManaFountainState : byte
{
    Available = 0,
    InUse = 1,
    Recharging = 2
}
