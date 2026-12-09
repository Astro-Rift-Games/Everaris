using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Defines a sequential narrative mission chain hosted by a Town NPC (US-100).
/// All content assets for test/placeholder chains are marked IsPlaceholder until GD-30 final text is authored.
/// </summary>
[CreateAssetMenu(fileName = "NewNarrativeChain", menuName = "Grimhold/Missions/Narrative Chain Definition")]
public sealed class NarrativeChainDefinition : ScriptableObject
{
    [SerializeField] private string _chainId;
    [SerializeField] private string _displayName;
    [SerializeField] private string _npcId;
    [SerializeField] private bool _isPlaceholder = true;
    [SerializeField] private List<NarrativeChainStepDefinition> _steps = new();
    [SerializeField] private DialogueSequence _completedDialogue;

    public string ChainId => _chainId;
    public NarrativeChainId Id => new NarrativeChainId(_chainId);
    public string DisplayName => _displayName;
    public string NpcId => _npcId;
    public bool IsPlaceholder => _isPlaceholder;
    public IReadOnlyList<NarrativeChainStepDefinition> Steps => _steps;
    public DialogueSequence CompletedDialogue => _completedDialogue;

    public void ConfigureForTest(
        string chainId,
        string displayName,
        string npcId,
        bool isPlaceholder,
        IEnumerable<NarrativeChainStepDefinition> steps,
        DialogueSequence completedDialogue = null)
    {
        _chainId = chainId;
        _displayName = displayName;
        _npcId = npcId;
        _isPlaceholder = isPlaceholder;
        _steps = steps != null ? new List<NarrativeChainStepDefinition>(steps) : new List<NarrativeChainStepDefinition>();
        _completedDialogue = completedDialogue;
    }

    public bool TryFindStepIndex(MissionId missionId, out int stepIndex)
    {
        stepIndex = -1;
        if (!missionId.IsValid || _steps == null)
        {
            return false;
        }

        for (int i = 0; i < _steps.Count; i++)
        {
            var step = _steps[i];
            if (step?.Mission != null && step.Mission.MissionId == missionId)
            {
                stepIndex = i;
                return true;
            }
        }

        return false;
    }

    public bool TryValidate(out string error)
    {
        if (string.IsNullOrWhiteSpace(_chainId))
        {
            error = "Narrative chain ID cannot be empty.";
            return false;
        }

        if (_steps == null || _steps.Count == 0)
        {
            error = $"Narrative chain '{_chainId}' must contain at least one step.";
            return false;
        }

        var seenMissions = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < _steps.Count; i++)
        {
            var step = _steps[i];
            if (step == null || step.Mission == null)
            {
                error = $"Narrative chain '{_chainId}' has a null mission at step {i}.";
                return false;
            }

            if (step.Mission.Type != MissionType.Unica)
            {
                error = $"Narrative chain '{_chainId}' step {i} ('{step.Mission.Id}') must use MissionType.Unica.";
                return false;
            }

            if (!step.Mission.TryValidate(out string missionError))
            {
                error = $"Narrative chain '{_chainId}' step {i}: {missionError}";
                return false;
            }

            if (!seenMissions.Add(step.Mission.Id))
            {
                error = $"Narrative chain '{_chainId}' contains duplicate mission '{step.Mission.Id}'.";
                return false;
            }
        }

        error = null;
        return true;
    }
}
