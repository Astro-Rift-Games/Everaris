/// <summary>What the Altar does with a reserved ritual on one authoritative tick.</summary>
public enum SocketAltarTickAction : byte
{
    Continue = 0,
    Complete = 1,
    Interrupt = 2
}
