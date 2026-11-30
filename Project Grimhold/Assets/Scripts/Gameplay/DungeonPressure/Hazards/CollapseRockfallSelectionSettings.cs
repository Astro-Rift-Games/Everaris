/// <summary>Deterministic inputs and tunables for one wave's rockfall placement (TASK-338, L4).</summary>
public readonly struct CollapseRockfallSelectionSettings
{
    public readonly int PlacementSeed;
    public readonly int WaveSequence;
    public readonly int RequestedCount;
    public readonly float WallSourceWeight;
    public readonly float PlayerScatterRadius;
    public readonly float MinSpacing;

    public CollapseRockfallSelectionSettings(
        int placementSeed,
        int waveSequence,
        int requestedCount,
        float wallSourceWeight,
        float playerScatterRadius,
        float minSpacing)
    {
        PlacementSeed = placementSeed;
        WaveSequence = waveSequence;
        RequestedCount = requestedCount;
        WallSourceWeight = wallSourceWeight;
        PlayerScatterRadius = playerScatterRadius;
        MinSpacing = minSpacing;
    }
}
