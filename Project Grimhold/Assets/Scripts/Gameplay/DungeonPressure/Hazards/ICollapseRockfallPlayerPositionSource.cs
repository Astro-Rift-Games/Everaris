using System.Collections.Generic;

/// <summary>
/// Seam through which <see cref="CollapseHazardDirector"/> learns where living raiding players are when a Collapse wave
/// places rockfalls (TASK-338). Production uses <see cref="RaidAvatarCollapseRockfallPlayerSource"/>; PlayMode tests inject positions.
/// </summary>
public interface ICollapseRockfallPlayerPositionSource
{
    /// <summary>Appends the current candidate players to <paramref name="buffer"/> (the caller clears it first).</summary>
    void CollectPlayers(List<CollapseRockfallPlayer> buffer);
}
