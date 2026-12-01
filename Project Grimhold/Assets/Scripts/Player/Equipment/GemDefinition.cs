using UnityEngine;

/// <summary>
/// Stable configuration of one gem catalog definition (Doc 25 section 2): its type and size. The family and the
/// socketable rule are derived from the type by <see cref="GemCatalogRules"/>. Gems carry no stat effect yet
/// (TASK-343 S8); effects arrive with TASK-345/346.
/// </summary>
[CreateAssetMenu(fileName = "GemDefinition", menuName = "Grimhold/Equipment/Gem Definition")]
public sealed class GemDefinition : ScriptableObject
{
    [SerializeField, Tooltip("Gem type; the family (conventional, elemental or special) is derived from it.")]
    private GemType _type;

    [SerializeField, Tooltip("Gem size. Special gems only exist as Gem.")]
    private GemSize _size;

    public GemType Type => _type;
    public GemSize Size => _size;
    public GemFamily Family => GemCatalogRules.GetFamily(_type);

    /// <summary>True for conventional and special gems; elemental gems are consumed for imbuement instead.</summary>
    public bool IsSocketable => GemCatalogRules.IsSocketable(_type);

    public bool TryValidate(out string error)
    {
        if (GemCatalogRules.GetFamily(_type) == GemFamily.None)
        {
            error = $"Gem type must be a defined gem type, not '{_type}'.";
            return false;
        }

        if (!GemCatalogRules.IsValidCombination(_type, _size))
        {
            error = Family == GemFamily.Special
                ? $"Special gem '{_type}' only exists as size {GemSize.Gem}, not '{_size}'."
                : $"Gem '{_type}' must have a defined size, not '{_size}'.";
            return false;
        }

        error = null;
        return true;
    }
}
