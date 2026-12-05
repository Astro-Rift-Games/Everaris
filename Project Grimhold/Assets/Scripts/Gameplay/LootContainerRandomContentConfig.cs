using UnityEngine;

/// <summary>
/// Local prefab configuration that opts a loot container into authoritative random initialization.
/// It owns no runtime state and performs no roll itself.
/// </summary>
[DisallowMultipleComponent]
public sealed class LootContainerRandomContentConfig : MonoBehaviour
{
    [SerializeField]
    private LootContainerContentTable _table;

    [SerializeField]
    [Tooltip("Gem loot profile of this source (Doc 25 section 4). Null means the source never rolls a gem. It lives on the " +
        "source, not on the shared table, so a locked chest and a common chest can roll one table with different gem chances.")]
    private GemLootSourceProfile _gemProfile;

    public LootContainerContentTable Table => _table;
    public GemLootSourceProfile GemProfile => _gemProfile;
}
