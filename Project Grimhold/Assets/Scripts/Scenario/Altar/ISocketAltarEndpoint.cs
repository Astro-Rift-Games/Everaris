using Fusion;

/// <summary>
/// One Altar as the local player's panel sees it (TASK-349 T4): the replicated state to display and the two requests it can send.
/// Nothing here advances the simulation; the requests are the existing <c>NetworkSocketAltar</c> entry points that State Authority
/// validates.
/// </summary>
public interface ISocketAltarEndpoint
{
    /// <summary>The player of this peer: a rejection or an outcome is shown only when it concerns this player.</summary>
    PlayerRef LocalPlayer { get; }

    /// <summary>The Altar was used successfully; nobody can use it again this Raid.</summary>
    bool IsSpent { get; }

    /// <summary>Some player holds the reservation.</summary>
    bool IsReserved { get; }

    /// <summary>The reservation is held by the avatar of the local player.</summary>
    bool IsReservedByLocalPlayer { get; }

    /// <summary>Progress of the running ritual from 0 to 1, driven by the Altar's replicated timer.</summary>
    float RitualProgress { get; }

    /// <summary>Sends the ritual request. False when it never left this peer.</summary>
    bool TryRequestRitual(in SocketAltarRitualRequest request);

    /// <summary>Sends the cancel of the local player's ritual. False when it never left this peer.</summary>
    bool TryCancelRitual();
}
