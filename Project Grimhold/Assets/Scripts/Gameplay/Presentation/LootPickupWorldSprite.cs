using UnityEngine;

/// <summary>
/// Chooses which sprite a ground loot pickup shows. Pure presentation rule: the pickup that is the local F candidate
/// shows the definition's Interactable variant when it has one; everything else keeps the base world sprite.
/// </summary>
public static class LootPickupWorldSprite
{
    public static Sprite Resolve(Sprite world, Sprite interactable, bool selected)
    {
        return selected && interactable != null ? interactable : world;
    }
}
