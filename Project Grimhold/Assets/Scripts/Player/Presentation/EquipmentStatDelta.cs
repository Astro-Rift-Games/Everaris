public readonly struct EquipmentStatDelta
{
    public EquipmentStatId Id { get; }
    public EquipmentStatTrend Trend { get; }

    /// <summary>Candidate minus equipped; meaningful only with <see cref="HasDelta"/>.</summary>
    public float Delta { get; }
    public bool HasDelta => Trend != EquipmentStatTrend.NotComparable;

    public EquipmentStatDelta(EquipmentStatId id, EquipmentStatTrend trend, float delta)
    {
        Id = id;
        Trend = trend;
        Delta = delta;
    }
}
