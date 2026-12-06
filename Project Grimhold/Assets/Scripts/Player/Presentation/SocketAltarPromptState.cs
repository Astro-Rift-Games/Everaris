/// <summary>The three states of the socket Altar the interaction prompt tells apart (TASK-349 S7).</summary>
public enum SocketAltarPromptState : byte
{
    /// <summary>Free and unused: the player can open the panel.</summary>
    Available = 0,
    /// <summary>A player holds the reservation (a ritual is running).</summary>
    Reserved = 1,
    /// <summary>The Altar was used successfully this Raid.</summary>
    Spent = 2
}
