/// <summary>Advisory buyback eligibility aligned with Doc 23 §8.3; the backend owns acceptance.</summary>
public sealed class EquipmentBuybackEligibilityPolicy : IBuybackEligibilityPolicy
{
    public bool IsEligible(LootDefinition definition)
    {
        return definition != null &&
               definition.Tradable &&
               definition.ObjectValue > 0 &&
               definition.SellValuePerUnit > 0 &&
               definition.Category is not (LootCategory.None or (LootCategory)11);
    }
}
