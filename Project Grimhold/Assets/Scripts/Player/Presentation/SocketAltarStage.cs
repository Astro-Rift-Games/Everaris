/// <summary>Where the local Altar panel is in its flow (TASK-349 S7).</summary>
public enum SocketAltarStage : byte
{
    /// <summary>No panel.</summary>
    Closed = 0,
    /// <summary>The player chooses the piece and the payment. Nothing is reserved.</summary>
    Selecting = 1,
    /// <summary>The ritual request was sent and State Authority has not yet shown the reservation.</summary>
    Requesting = 2,
    /// <summary>The local player holds the reservation and the 5 s ritual runs.</summary>
    Ritual = 3
}
