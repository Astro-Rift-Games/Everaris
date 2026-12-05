/// <summary>
/// What State Authority knows about the player who asks for, or holds, the Altar at one tick. The Altar gathers it from the avatar
/// and the pure rules decide from it. <see cref="IsAlive"/> is the character's own flag, which stays true while Downed, so
/// <see cref="IsDowned"/> is a separate input.
/// </summary>
public readonly struct SocketAltarActorSnapshot
{
    /// <summary>The player is still in the session and its avatar still exists.</summary>
    public readonly bool IsConnected;
    public readonly bool IsAlive;
    public readonly bool IsDowned;
    /// <summary>The Altar is among the interaction targets the avatar reaches, with the pipeline's own range and floor rules.</summary>
    public readonly bool IsInRange;
    /// <summary>The avatar received damage after the ritual started. Always false when asking for the Altar.</summary>
    public readonly bool WasDamagedSinceStart;

    public SocketAltarActorSnapshot(bool isConnected, bool isAlive, bool isDowned, bool isInRange, bool wasDamagedSinceStart)
    {
        IsConnected = isConnected;
        IsAlive = isAlive;
        IsDowned = isDowned;
        IsInRange = isInRange;
        WasDamagedSinceStart = wasDamagedSinceStart;
    }
}
