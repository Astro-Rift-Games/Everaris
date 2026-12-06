using UnityEngine;

/// <summary>
/// Immutable authoring configuration of one gem loot source (Doc 25 section 4): the chance that a roll of the source yields a
/// gem and the family split of that gem. A loot source (a container, a breakable or an enemy prefab) references one profile; the
/// shared content table does not, so a locked chest and a common chest roll the same table with different gem chances.
/// Runtime results are never written back to this asset.
/// </summary>
[CreateAssetMenu(fileName = "GemLootProfile", menuName = "Grimhold/Loot/Gem Loot Source Profile")]
public sealed class GemLootSourceProfile : ScriptableObject
{
    [SerializeField, Range(0, GemLootProfileValues.BasisPointsDenominator)]
    [Tooltip("Chance in basis points that one roll of the source yields a gem (800 = 8%).")]
    private int _gemChanceBasisPoints;

    [SerializeField, Range(0, GemLootProfileValues.BasisPointsDenominator)]
    [Tooltip("Share of the gems that are conventional (nine types), in basis points.")]
    private int _conventionalBasisPoints = GemLootProfileValues.BasisPointsDenominator;

    [SerializeField, Range(0, GemLootProfileValues.BasisPointsDenominator)]
    [Tooltip("Share of the gems that are elemental (four types), in basis points.")]
    private int _elementalBasisPoints;

    [SerializeField, Range(0, GemLootProfileValues.BasisPointsDenominator)]
    [Tooltip("Share of the gems that are special (three types, always size Gem), in basis points.")]
    private int _specialBasisPoints;

    public GemLootProfileValues Values => new(
        _gemChanceBasisPoints, _conventionalBasisPoints, _elementalBasisPoints, _specialBasisPoints);

    public bool TryValidate(out string error) => Values.TryValidate(out error);
}
