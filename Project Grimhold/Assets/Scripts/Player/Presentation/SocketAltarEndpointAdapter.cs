using System;
using Fusion;

/// <summary>
/// One <see cref="NetworkSocketAltar"/> as the local player's panel sees it (TASK-349 T4): the replicated flags and timer to read and the
/// two existing requests to send for the local avatar. The Altar honors a request only when the avatar's Input Authority is the sender.
/// </summary>
public sealed class SocketAltarEndpointAdapter : ISocketAltarEndpoint
{
    private readonly NetworkSocketAltar _altar;
    private readonly NetworkObject _avatar;

    public SocketAltarEndpointAdapter(NetworkSocketAltar altar, NetworkObject avatar, PlayerRef localPlayer)
    {
        _altar = altar != null ? altar : throw new ArgumentNullException(nameof(altar));
        _avatar = avatar != null ? avatar : throw new ArgumentNullException(nameof(avatar));
        LocalPlayer = localPlayer;
    }

    public NetworkSocketAltar Altar => _altar;

    public PlayerRef LocalPlayer { get; }

    public bool IsSpent => _altar.IsSpent;

    public bool IsReserved => _altar.IsReserved;

    public bool IsReservedByLocalPlayer => _altar.IsOccupiedBy(_avatar);

    public float RitualProgress => _altar.RitualProgress;

    public bool TryRequestRitual(in SocketAltarRitualRequest request) => _altar.TryRequestRitual(_avatar, request);

    public bool TryCancelRitual() => _altar.TryCancelRitual(_avatar);
}
