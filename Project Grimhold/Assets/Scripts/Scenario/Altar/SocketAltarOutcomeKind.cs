/// <summary>How a socket Altar ritual attempt ended, as presentation observes it (TASK-349 T2).</summary>
public enum SocketAltarOutcomeKind : byte
{
    None = 0,
    /// <summary>The five seconds elapsed, the cost was consumed and the piece gained one socket. The Altar is spent.</summary>
    Completed = 1,
    /// <summary>A reserved ritual ended without cost (see the reason). The reservation is released and the Altar is not spent.</summary>
    Interrupted = 2,
    /// <summary>A request never started a ritual (see the reason). Only the requesting player hears it.</summary>
    Rejected = 3
}
