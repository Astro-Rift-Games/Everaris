using System;
using UnityEngine;

/// <summary>
/// Single sequential step in an NPC narrative chain: links a unique mission to state-specific dialogue sequences.
/// </summary>
[Serializable]
public sealed class NarrativeChainStepDefinition
{
    [Tooltip("Unique mission unlocked at this step of the narrative chain.")]
    [SerializeField] private MissionDefinition _mission;

    [Header("State Dialogues")]
    [Tooltip("Dialogue played when offering this mission (SinIniciar for step 0, SiguientePasoDisponible for later steps).")]
    [SerializeField] private DialogueSequence _offerDialogue;

    [Tooltip("Dialogue played while this step is active in progress (optional).")]
    [SerializeField] private DialogueSequence _inProgressDialogue;

    [Tooltip("Dialogue played when returning to the NPC with objectives completed and ready to claim (optional).")]
    [SerializeField] private DialogueSequence _readyToClaimDialogue;

    public MissionDefinition Mission => _mission;
    public DialogueSequence OfferDialogue => _offerDialogue;
    public DialogueSequence InProgressDialogue => _inProgressDialogue;
    public DialogueSequence ReadyToClaimDialogue => _readyToClaimDialogue;

    public NarrativeChainStepDefinition()
    {
    }

    public NarrativeChainStepDefinition(
        MissionDefinition mission,
        DialogueSequence offerDialogue,
        DialogueSequence inProgressDialogue = null,
        DialogueSequence readyToClaimDialogue = null)
    {
        _mission = mission;
        _offerDialogue = offerDialogue;
        _inProgressDialogue = inProgressDialogue;
        _readyToClaimDialogue = readyToClaimDialogue;
    }
}
