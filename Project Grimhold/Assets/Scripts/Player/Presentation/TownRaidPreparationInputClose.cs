/// <summary>Outcome of the input-driven close (Escape) for the Town Raid preparation panel.</summary>
public enum TownRaidPreparationInputClose
{
    /// <summary>The panel is not open: the press is not this panel's.</summary>
    NotHandled,

    /// <summary>The panel is open and closes.</summary>
    Close,

    /// <summary>The panel is locked by the launch: the press is consumed and nothing closes.</summary>
    Blocked
}
