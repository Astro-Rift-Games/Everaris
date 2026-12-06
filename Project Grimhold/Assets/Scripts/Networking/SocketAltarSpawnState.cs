using Fusion;

/// <summary>
/// Runner-scoped record of the Altar roll of one scene-load generation. The roll is spent when it is made, whatever its result, so
/// a pass that runs again never rolls again; this covers "rolled and got nothing", which a per-point record cannot.
/// </summary>
public sealed class SocketAltarSpawnState
{
    public bool HasRolled { get; private set; }

    /// <summary>The Altar that this generation spawned, if any.</summary>
    public NetworkObject SpawnedAltar { get; private set; }

    /// <summary>Spends the roll. Returns false when it was already spent.</summary>
    public bool TryBeginRoll()
    {
        if (HasRolled)
        {
            return false;
        }

        HasRolled = true;
        return true;
    }

    public void RecordSpawn(NetworkObject altar)
    {
        SpawnedAltar = altar;
    }

    /// <summary>Resets the record for a new scene generation or shutdown.</summary>
    public void Clear()
    {
        HasRolled = false;
        SpawnedAltar = null;
    }
}
