using System;
using System.Collections.Generic;

/// <summary>
/// Persisted per-character progression record for a single NPC narrative chain.
/// Tracks claimed mission IDs so previously completed steps remain completed permanently
/// even if a later mission is abandoned or re-accepted.
/// </summary>
public sealed class NarrativeChainProgressState
{
    public string ChainId { get; set; } = string.Empty;
    public List<string> ClaimedMissionIds { get; } = new();

    public NarrativeChainProgressState()
    {
    }

    public NarrativeChainProgressState(string chainId, IEnumerable<string> claimedMissionIds = null)
    {
        ChainId = chainId?.Trim() ?? string.Empty;
        if (claimedMissionIds == null) return;

        foreach (string id in claimedMissionIds)
        {
            RecordClaim(new MissionId(id));
        }
    }

    public bool HasClaimed(MissionId missionId)
    {
        if (!missionId.IsValid) return false;
        for (int i = 0; i < ClaimedMissionIds.Count; i++)
        {
            if (string.Equals(ClaimedMissionIds[i], missionId.Value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public bool RecordClaim(MissionId missionId)
    {
        if (!missionId.IsValid || HasClaimed(missionId))
        {
            return false;
        }

        ClaimedMissionIds.Add(missionId.Value);
        return true;
    }

    public NarrativeChainProgressState Clone() =>
        new NarrativeChainProgressState(ChainId, ClaimedMissionIds);
}
