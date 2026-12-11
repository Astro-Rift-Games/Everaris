/// <summary>
/// Where an enhancement overlay or aura draws relative to the sprite it decorates. The rig packs its sorting orders tightly
/// (neighbouring pieces differ by exactly one), so an overlay cannot take a higher order than its base without tying with, or
/// passing, the piece above it. It keeps the sorting layer and order of its base instead. Inside the player's sorting group a
/// tie between equal orders resolves by hierarchy order, so the overlay, authored as the child of its base, draws right after
/// it, and below every renderer of a higher order.
/// </summary>
public static class EquipmentEnhancementSortingRule
{
    /// <summary>The overlay draws in the same sorting order as its base, so it never reaches a renderer of a higher order.</summary>
    public static int ResolveOverlaySortingOrder(int baseSortingOrder) => baseSortingOrder;
}
