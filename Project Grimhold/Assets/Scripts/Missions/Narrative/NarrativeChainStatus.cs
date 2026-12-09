/// <summary>
/// Evaluated snapshot of an NPC narrative chain for UI presentation and flow control.
/// </summary>
public readonly struct NarrativeChainStatus
{
    public NarrativeChainDefinition Chain { get; }
    public NarrativeChainState State { get; }
    public int CurrentStepIndex { get; }
    public int TotalSteps { get; }
    public NarrativeChainStepDefinition CurrentStep { get; }
    public MissionDefinition CurrentMission => CurrentStep?.Mission;
    public MissionInstanceState ActiveInstance { get; }
    public DialogueSequence DialogueToPlay { get; }
    public bool IsRankSufficient { get; }
    public MissionRank RequiredRank { get; }

    public NarrativeChainStatus(
        NarrativeChainDefinition chain,
        NarrativeChainState state,
        int currentStepIndex,
        int totalSteps,
        NarrativeChainStepDefinition currentStep,
        MissionInstanceState activeInstance,
        DialogueSequence dialogueToPlay,
        bool isRankSufficient,
        MissionRank requiredRank)
    {
        Chain = chain;
        State = state;
        CurrentStepIndex = currentStepIndex;
        TotalSteps = totalSteps;
        CurrentStep = currentStep;
        ActiveInstance = activeInstance;
        DialogueToPlay = dialogueToPlay;
        IsRankSufficient = isRankSufficient;
        RequiredRank = requiredRank;
    }
}
