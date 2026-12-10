using System;
using UnityEngine.Serialization;

/// <summary>
/// Static configuration of one merchant offering. It only seeds the shared, replicated stock when
/// State Authority initializes the merchant; it is never runtime state.
/// </summary>
[Serializable]
public struct MerchantStockItem
{
    /// <summary>Marks an offering whose stock never runs out.</summary>
    public const int UnlimitedQuantity = -1;

    public LootDefinition Item;

    /// <summary>
    /// Units available when the merchant is initialized, shared by every player.
    /// <see cref="UnlimitedQuantity"/> means unlimited; any other value must be zero or positive.
    /// </summary>
    [FormerlySerializedAs("MaxQuantity")]
    public int InitialQuantity;

    /// <summary>
    /// True when the offering has a weekly stock per player that only the backend knows (TASK-365 S5: the General merchant's Rune
    /// Fragment and utilities). The shared stock is then seeded unlimited and the shop limits the offering by the backend's remaining
    /// stock of the player, never by the shared counter.
    /// </summary>
    public bool BackendWeeklyStock;

    public bool IsUnlimited => InitialQuantity == UnlimitedQuantity;
}
