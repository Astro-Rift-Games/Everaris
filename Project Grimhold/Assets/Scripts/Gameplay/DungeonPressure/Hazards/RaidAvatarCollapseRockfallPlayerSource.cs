using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Production <see cref="ICollapseRockfallPlayerPositionSource"/>: resolves each connected raiding participant's current
/// avatar and reports it when alive and not extracted. Only queried at wave time (never per tick).
/// </summary>
public sealed class RaidAvatarCollapseRockfallPlayerSource : ICollapseRockfallPlayerPositionSource
{
    private readonly NetworkRunner _runner;

    public RaidAvatarCollapseRockfallPlayerSource(NetworkRunner runner)
    {
        _runner = runner;
    }

    public void CollectPlayers(List<CollapseRockfallPlayer> buffer)
    {
        if (_runner == null || buffer == null)
        {
            return;
        }

        foreach (PlayerRef playerRef in _runner.ActivePlayers)
        {
            NetworkObject playerObj = _runner.GetPlayerObject(playerRef);
            if (playerObj == null ||
                !playerObj.TryGetBehaviour(out NetworkRaidParticipant participant) ||
                participant.State == RaidParticipantState.Extracted ||
                !participant.TryResolveCurrentAvatar(out NetworkObject avatarObj) ||
                avatarObj == null ||
                !avatarObj.TryGetComponent(out PlayerCharacter character) ||
                !character.IsAlive)
            {
                continue;
            }

            Vector3 position = character.transform.position;
            buffer.Add(new CollapseRockfallPlayer(character.Id.Value, new Vector2(position.x, position.y)));
        }
    }
}
