using UnityEngine;

/// <summary>One placement chosen by <see cref="CollapseRockfallRules.SelectRockfallPositions"/> (TASK-338).</summary>
public readonly struct CollapseRockfallSelection
{
    public readonly CollapseRockfallSource Source;
    public readonly Vector2 Position;

    public CollapseRockfallSelection(CollapseRockfallSource source, Vector2 position)
    {
        Source = source;
        Position = position;
    }
}
