using Fusion;
using UnityEngine;

/// <summary>
/// Compact replicated state for one authoritative Collapse rockfall slot (TASK-338).
/// Stored in <see cref="CollapseHazardDirector"/> as a small NetworkArray so every peer observes the same
/// warning/impact timing without per-rockfall NetworkObjects.
/// </summary>
public struct CollapseRockfallNetState : INetworkStruct
{
    public byte StageRaw;
    public byte SourceRaw;
    public int Sequence;
    public int StartTick;
    public int ImpactTick;
    public int EndTick;
    public Vector2 Position;

    public CollapseRockfallStage Stage
    {
        get => (CollapseRockfallStage)StageRaw;
        set => StageRaw = (byte)value;
    }

    public CollapseRockfallSource Source
    {
        get => (CollapseRockfallSource)SourceRaw;
        set => SourceRaw = (byte)value;
    }

    public bool IsActive => Stage != CollapseRockfallStage.Inactive;
}
