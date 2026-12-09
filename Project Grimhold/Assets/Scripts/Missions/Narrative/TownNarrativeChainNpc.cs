using UnityEngine;

/// <summary>
/// Attachable to any Town NPC (pure narrative NPC or an existing service NPC such as Merchant/Trainer)
/// to host a <see cref="NarrativeChainDefinition"/> (US-100).
/// Implements <see cref="IDialogueTrigger"/> so existing Town service presenters automatically defer
/// opening their panels until the player chooses between the service or the narrative dialogue.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownNarrativeChainNpc : MonoBehaviour, IDialogueTrigger
{
    [Header("Narrative Chain")]
    [SerializeField] private NarrativeChainDefinition _chainDefinition;
    [SerializeField] private string _npcDisplayName = "NPC";

    [Header("Choice Labels (when attached to a Service NPC)")]
    [SerializeField] private string _serviceOptionLabel = "Abrir servicio";
    [SerializeField] private string _missionOptionLabel = "Hablar (Misión)";

    [Header("Fallback Dialogues (when chain is unassigned)")]
    [SerializeField] private DialogueSequence _fallbackPrimarySequence;
    [SerializeField] private DialogueSequence _fallbackSecondarySequence;

    public NarrativeChainDefinition ChainDefinition => _chainDefinition;
    public string NpcDisplayName => string.IsNullOrWhiteSpace(_npcDisplayName) ? gameObject.name : _npcDisplayName;
    public string ServiceOptionLabel => ResolveDefaultServiceLabel();
    public string MissionOptionLabel => string.IsNullOrWhiteSpace(_missionOptionLabel) ? "Hablar (Misión)" : _missionOptionLabel;

    public DialogueSequence PrimarySequence => _fallbackPrimarySequence;
    public DialogueSequence SecondarySequence => _fallbackSecondarySequence;
    public DialogueSequence LockedSequence => null;

    public void ConfigureForTest(
        NarrativeChainDefinition chainDefinition,
        string npcDisplayName = null,
        string serviceOptionLabel = null,
        string missionOptionLabel = null)
    {
        _chainDefinition = chainDefinition;
        if (!string.IsNullOrWhiteSpace(npcDisplayName)) _npcDisplayName = npcDisplayName;
        if (!string.IsNullOrWhiteSpace(serviceOptionLabel)) _serviceOptionLabel = serviceOptionLabel;
        if (!string.IsNullOrWhiteSpace(missionOptionLabel)) _missionOptionLabel = missionOptionLabel;
    }

    public bool HasServicePanel()
    {
        return GetComponentInParent<TownMerchantNpcInteractable>() != null ||
               GetComponentInChildren<TownMerchantNpcInteractable>(true) != null ||
               GetComponentInParent<TownTrainerNpcInteractable>() != null ||
               GetComponentInChildren<TownTrainerNpcInteractable>(true) != null ||
               GetComponentInParent<TownAbilityVendorNpcInteractable>() != null ||
               GetComponentInChildren<TownAbilityVendorNpcInteractable>(true) != null ||
               GetComponentInParent<TownRespecNpcInteractable>() != null ||
               GetComponentInChildren<TownRespecNpcInteractable>(true) != null ||
               GetComponentInParent<TownStashNpcInteractable>() != null ||
               GetComponentInChildren<TownStashNpcInteractable>(true) != null ||
               GetComponentInParent<TownMissionNpcInteractable>() != null ||
               GetComponentInChildren<TownMissionNpcInteractable>(true) != null ||
               GetComponentInParent<TownRaidNpcInteractable>() != null ||
               GetComponentInChildren<TownRaidNpcInteractable>(true) != null;
    }

    private string ResolveDefaultServiceLabel()
    {
        if (!string.IsNullOrWhiteSpace(_serviceOptionLabel) &&
            !string.Equals(_serviceOptionLabel, "Abrir servicio", System.StringComparison.Ordinal))
        {
            return _serviceOptionLabel;
        }

        if (GetComponentInParent<TownMerchantNpcInteractable>() != null || GetComponentInChildren<TownMerchantNpcInteractable>(true) != null)
            return "Comerciar";
        if (GetComponentInParent<TownTrainerNpcInteractable>() != null || GetComponentInChildren<TownTrainerNpcInteractable>(true) != null)
            return "Entrenar";
        if (GetComponentInParent<TownAbilityVendorNpcInteractable>() != null || GetComponentInChildren<TownAbilityVendorNpcInteractable>(true) != null)
            return "Habilidades";
        if (GetComponentInParent<TownRespecNpcInteractable>() != null || GetComponentInChildren<TownRespecNpcInteractable>(true) != null)
            return "Reasignar atributos";
        if (GetComponentInParent<TownStashNpcInteractable>() != null || GetComponentInChildren<TownStashNpcInteractable>(true) != null)
            return "Abrir Alijo";
        if (GetComponentInParent<TownMissionNpcInteractable>() != null || GetComponentInChildren<TownMissionNpcInteractable>(true) != null)
            return "Tablón de contratos";
        if (GetComponentInParent<TownRaidNpcInteractable>() != null || GetComponentInChildren<TownRaidNpcInteractable>(true) != null)
            return "Preparar incursión";

        return string.IsNullOrWhiteSpace(_serviceOptionLabel) ? "Abrir servicio" : _serviceOptionLabel;
    }
}
