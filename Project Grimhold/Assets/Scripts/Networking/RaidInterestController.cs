using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Area of Interest of a Raid runner (TASK-413). Only prefabs whose <c>ObjectInterest</c> is <c>AreaOfInterest</c> are affected.
///
/// The Host gives every remote player an area around its avatar. A participant that no longer raids can spectate any raiding one,
/// and the Host does not know which, so it gets an area around each of them.
///
/// On a Client an object that leaves the area keeps its last state, so it is switched off until it returns. Fusion applies the
/// new state before it reports the return, and the presenters take their baseline from it when they are enabled: what happened
/// far away makes no sound or effect.
/// </summary>
[DisallowMultipleComponent]
public sealed class RaidInterestController : NetworkRunnerCallbacksAdapter
{
    /// <summary>The camera shows 20 units to each side at 16:9 and 26 at 21:9. The rest covers movement during a round trip.</summary>
    public const float AreaRadius = 32f;

    /// <summary>Areas stay until they are cleared, and an avatar moves less than one unit in this time.</summary>
    public const int RefreshIntervalTicks = 8;

    private readonly HashSet<NetworkObject> _hidden = new();
    private readonly List<Vector2> _raidingAvatars = new(RaidSessionRules.MaxParticipants);

    /// <summary>Objects that this Client switched off because they are outside its area.</summary>
    public int HiddenCount => _hidden.Count;

    /// <summary>Called by <see cref="RaidInterestTicker"/> on the Host, once per simulation tick.</summary>
    internal void RefreshAreas(NetworkRunner runner)
    {
        if (runner.Tick.Raw % RefreshIntervalTicks != 0 || !runner.Config.Simulation.AreaOfInterestEnabled) return;

        _raidingAvatars.Clear();
        foreach (PlayerRef player in runner.ActivePlayers)
        {
            if (TryGetParticipant(runner, player, out NetworkRaidParticipant participant) &&
                participant.State == RaidParticipantState.Raiding && participant.TryResolveCurrentAvatar(out NetworkObject avatar))
                _raidingAvatars.Add(avatar.transform.position);
        }

        foreach (PlayerRef player in runner.ActivePlayers)
        {
            if (player == runner.LocalPlayer) continue;
            runner.ClearPlayerAreaOfInterest(player);
            if (!TryGetParticipant(runner, player, out NetworkRaidParticipant participant)) continue;

            if (participant.TryResolveCurrentAvatar(out NetworkObject avatar))
                runner.AddPlayerAreaOfInterest(player, avatar.transform.position, AreaRadius);
            if (participant.State == RaidParticipantState.Raiding) continue;
            foreach (Vector2 spectated in _raidingAvatars) runner.AddPlayerAreaOfInterest(player, spectated, AreaRadius);
        }
    }

    public override void OnObjectExitAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player)
    {
        // The Host is told about the areas of its Clients too, and it simulates every object.
        if (runner.IsServer || obj == null || !obj.gameObject.activeSelf) return;
        _hidden.Add(obj);
        obj.gameObject.SetActive(false);
    }

    public override void OnObjectEnterAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player)
    {
        if (runner.IsServer || obj == null || !_hidden.Remove(obj)) return;
        obj.gameObject.SetActive(true);
    }

    public override void OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason)
    {
        // The objects of the scene can outlive this runner when the Host migrates. The spawned ones are destroyed.
        foreach (NetworkObject obj in _hidden)
            if (obj != null && obj.NetworkTypeId.IsSceneObject) obj.gameObject.SetActive(true);
        _hidden.Clear();
    }

    private static bool TryGetParticipant(NetworkRunner runner, PlayerRef player, out NetworkRaidParticipant participant)
    {
        participant = null;
        NetworkObject playerObject = runner.GetPlayerObject(player);
        return playerObject != null && playerObject.TryGetBehaviour(out participant);
    }
}
