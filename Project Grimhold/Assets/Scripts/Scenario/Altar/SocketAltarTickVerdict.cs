/// <summary>The decision of one authoritative tick of a reserved ritual: keep waiting, complete, or interrupt for a reason.</summary>
public readonly struct SocketAltarTickVerdict
{
    public readonly SocketAltarTickAction Action;
    /// <summary>The interruption reason; <see cref="SocketAltarOutcomeReason.None"/> unless <see cref="Action"/> is Interrupt.</summary>
    public readonly SocketAltarOutcomeReason Reason;

    private SocketAltarTickVerdict(SocketAltarTickAction action, SocketAltarOutcomeReason reason)
    {
        Action = action;
        Reason = reason;
    }

    public static SocketAltarTickVerdict Continue => new(SocketAltarTickAction.Continue, SocketAltarOutcomeReason.None);
    public static SocketAltarTickVerdict Complete => new(SocketAltarTickAction.Complete, SocketAltarOutcomeReason.None);
    public static SocketAltarTickVerdict Interrupt(SocketAltarOutcomeReason reason) => new(SocketAltarTickAction.Interrupt, reason);
}
