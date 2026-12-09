using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Registry of all NPC narrative mission chains configured in the project.
/// Provides O(1) lookup from chain ID or member mission ID.
/// </summary>
[CreateAssetMenu(fileName = "NarrativeChainCatalog", menuName = "Grimhold/Missions/Narrative Chain Catalog")]
public sealed class NarrativeChainCatalog : ScriptableObject
{
    [SerializeField] private List<NarrativeChainDefinition> _chains = new();

    [NonSerialized] private Dictionary<string, NarrativeChainDefinition> _chainsById;
    [NonSerialized] private Dictionary<string, (NarrativeChainDefinition Chain, int StepIndex)> _stepsByMissionId;
    [NonSerialized] private bool _isCacheDirty = true;

    public IReadOnlyList<NarrativeChainDefinition> Chains
    {
        get
        {
            EnsureCache();
            return _chains;
        }
    }

    private void OnEnable() => _isCacheDirty = true;
    private void OnValidate() => _isCacheDirty = true;

    public void ConfigureForTest(IEnumerable<NarrativeChainDefinition> chains)
    {
        _chains = chains != null ? new List<NarrativeChainDefinition>(chains) : new List<NarrativeChainDefinition>();
        _isCacheDirty = true;
    }

    public bool TryGetChain(string chainId, out NarrativeChainDefinition chain)
    {
        chain = null;
        if (string.IsNullOrWhiteSpace(chainId))
        {
            return false;
        }

        EnsureCache();
        return _chainsById.TryGetValue(chainId.Trim(), out chain);
    }

    public bool TryGetChainForMission(MissionId missionId, out NarrativeChainDefinition chain, out int stepIndex)
    {
        chain = null;
        stepIndex = -1;
        if (!missionId.IsValid)
        {
            return false;
        }

        EnsureCache();
        if (_stepsByMissionId.TryGetValue(missionId.Value, out var entry))
        {
            chain = entry.Chain;
            stepIndex = entry.StepIndex;
            return true;
        }

        return false;
    }

    public bool IsChainMission(MissionId missionId) => TryGetChainForMission(missionId, out _, out _);

    public bool TryValidate(out string error)
    {
        var seenChainIds = new HashSet<string>(StringComparer.Ordinal);
        var seenMissionIds = new HashSet<string>(StringComparer.Ordinal);

        if (_chains != null)
        {
            for (int i = 0; i < _chains.Count; i++)
            {
                var chain = _chains[i];
                if (chain == null)
                {
                    error = $"NarrativeChainCatalog contains a null chain at index {i}.";
                    return false;
                }

                if (!chain.TryValidate(out error))
                {
                    return false;
                }

                if (!seenChainIds.Add(chain.Id.Value))
                {
                    error = $"Duplicate narrative chain ID '{chain.Id.Value}'.";
                    return false;
                }

                for (int s = 0; s < chain.Steps.Count; s++)
                {
                    string missionId = chain.Steps[s].Mission.Id;
                    if (!seenMissionIds.Add(missionId))
                    {
                        error = $"Mission '{missionId}' is assigned to more than one narrative chain.";
                        return false;
                    }
                }
            }
        }

        error = null;
        return true;
    }

    private void EnsureCache()
    {
        if (!_isCacheDirty && _chainsById != null && _stepsByMissionId != null)
        {
            return;
        }

        _chainsById = new Dictionary<string, NarrativeChainDefinition>(StringComparer.Ordinal);
        _stepsByMissionId = new Dictionary<string, (NarrativeChainDefinition, int)>(StringComparer.Ordinal);

        if (_chains != null)
        {
            for (int i = 0; i < _chains.Count; i++)
            {
                var chain = _chains[i];
                if (chain == null || !chain.Id.IsValid || _chainsById.ContainsKey(chain.Id.Value))
                {
                    continue;
                }

                _chainsById.Add(chain.Id.Value, chain);
                if (chain.Steps == null) continue;

                for (int stepIndex = 0; stepIndex < chain.Steps.Count; stepIndex++)
                {
                    var step = chain.Steps[stepIndex];
                    if (step?.Mission != null && step.Mission.MissionId.IsValid &&
                        !_stepsByMissionId.ContainsKey(step.Mission.Id))
                    {
                        _stepsByMissionId.Add(step.Mission.Id, (chain, stepIndex));
                    }
                }
            }
        }

        _isCacheDirty = false;
    }
}
