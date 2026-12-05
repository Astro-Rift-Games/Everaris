namespace Spawning
{
    public enum SpawnGroupType
    {
        Players,
        Enemies,
        Loot,
        NPCs,
        Bosses,
        Misc,
        Breakables,
        Reinforcements,
        // Appended at the end: scenes serialize the integer value, so existing groups must never be renumbered.
        SocketAltar
    }
}
