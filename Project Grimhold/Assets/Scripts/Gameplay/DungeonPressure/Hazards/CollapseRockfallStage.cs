/// <summary>
/// Authoritative lifecycle stage of a Collapse rockfall slot (TASK-338).
/// Inactive slots are free; Warning is the readable pre-impact telegraph; Impact is the harmless visual linger.
/// </summary>
public enum CollapseRockfallStage : byte
{
    Inactive = 0,
    Warning = 1,
    Impact = 2
}
