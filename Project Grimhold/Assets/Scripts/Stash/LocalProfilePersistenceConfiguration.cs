using UnityEngine;

/// <summary>
/// Runtime configuration required to initialize the local profile aggregate.
/// </summary>
[CreateAssetMenu(fileName = "LocalProfilePersistenceConfiguration", menuName = "Grimhold/Persistence/Local Profile Configuration")]
public sealed class LocalProfilePersistenceConfiguration : ScriptableObject
{
    [SerializeField] private LootDefinitionCatalog _lootCatalog;
    [SerializeField] private MissionDefinitionCatalog _missionCatalog;
    [SerializeField] private NarrativeChainCatalog _narrativeChainCatalog;
    [SerializeField] private MissionGuildConfiguration _missionGuildConfiguration;
    [SerializeField] private AbilityDefinitionCatalog _abilityCatalog;
    [SerializeField, Min(1)] private int _receiptCapacity = LocalProfileSnapshot.MaxAppliedExtractionReceipts;

    public LootDefinitionCatalog LootCatalog => _lootCatalog;
    public MissionDefinitionCatalog MissionCatalog => _missionCatalog;
    public NarrativeChainCatalog NarrativeChainCatalog => _narrativeChainCatalog;
    public MissionGuildConfiguration MissionGuildConfiguration => _missionGuildConfiguration;
    public AbilityDefinitionCatalog AbilityCatalog => _abilityCatalog;
    public int ReceiptCapacity => _receiptCapacity;

    [SerializeField, Min(1)] private int _stashCapacity = LocalProfileStore.DefaultStashCapacity;
    public int StashCapacity => _stashCapacity;

    private void OnValidate()
    {
        if (_stashCapacity <= 0)
            Debug.LogError("Stash capacity must be positive.", this);
    }

}
