using UnityEngine;

/// <summary>A raiding player's identity and position as seen by rockfall placement (TASK-338).</summary>
public readonly struct CollapseRockfallPlayer
{
    public readonly int EntityIdValue;
    public readonly Vector2 Position;

    public CollapseRockfallPlayer(int entityIdValue, Vector2 position)
    {
        EntityIdValue = entityIdValue;
        Position = position;
    }
}
