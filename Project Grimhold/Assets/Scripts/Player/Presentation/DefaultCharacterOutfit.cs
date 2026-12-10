using UnityEngine;

/// <summary>
/// Visual-only default villager outfit shown on the modular body and legs when no equipped visual
/// config covers the Armor or Boots layers (unequipped, or before replicated equipment arrives).
/// It is not equipment: it has no loot definition, catalog entry, stats or replication.
/// </summary>
[CreateAssetMenu(fileName = "DefaultCharacterOutfit", menuName = "Grimhold/Presentation/DefaultCharacterOutfit")]
public sealed class DefaultCharacterOutfit : ScriptableObject
{
    [Header("Armor layer (over the base body)")]
    [SerializeField] private EquipmentVisualDefinition _bodyVisual = new EquipmentVisualDefinition();

    [Header("Boots layer (over the base legs)")]
    [SerializeField] private EquipmentVisualDefinition _legsVisual = new EquipmentVisualDefinition();

    /// <summary>Fallback shown on the armor layer when no armor visual is equipped.</summary>
    public EquipmentVisualDefinition BodyVisual => _bodyVisual;

    /// <summary>Fallback shown on the boots layer when no boots visual is equipped.</summary>
    public EquipmentVisualDefinition LegsVisual => _legsVisual;
}
