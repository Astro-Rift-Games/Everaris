/// <summary>
/// Represents the outcome of a stash operation.
/// </summary>
public enum StashOperationResult
{
    /// <summary>
    /// The operation completed successfully.
    /// </summary>
    Success,

    /// <summary>
    /// The stash already contains secured loot for this transaction, preventing duplicates.
    /// </summary>
    AlreadySecured,

    /// <summary>
    /// The transaction has already been applied, preventing duplicates.
    /// </summary>
    AlreadyApplied,

    /// <summary>
    /// The provided inventory snapshot was invalid or empty.
    /// </summary>
    InvalidInventory,

    /// <summary>
    /// The underlying persistence mechanism failed to save the loot.
    /// </summary>
    PersistenceFailed,

    /// <summary>The confirmed character attributes do not satisfy a weapon assignment.</summary>
    AttributeRequirementsNotMet,

    /// <summary>The hydration process failed during initialization or reconciliation.</summary>
    HydrationFailed,

    /// <summary>
    /// A raid reservation currently owns the Inventory and Equipment, so Stash, Loadout and
    /// Equipment cannot change until it is confirmed or rolled back.
    /// </summary>
    ReservationPending,

    /// <summary>The destination Inventory has no free slot for the item.</summary>
    InventoryFull,

    /// <summary>
    /// The reservation was confirmed for raid admission, so it can only be lost or consumed,
    /// never rolled back to the Inventory and Equipment.
    /// </summary>
    ReservationAdmitted,

    /// <summary>The weekly merchant rotation cycle has expired.</summary>
    RotationExpired,

    /// <summary>The player's weekly stock of an offer is exhausted (backend STOCK_EXHAUSTED on a gem purchase).</summary>
    StockExhausted,

    /// <summary>The inventory schema predates the item shape the trade needs (backend INVENTORY_MIGRATION_REQUIRED on a gem trade).</summary>
    InventoryMigrationRequired,

    /// <summary>The backend does not offer the item this week (ITEM_NOT_OFFERED on a gem purchase).</summary>
    ItemNotOffered,

    /// <summary>The mission is closed (claimed or abandoned) for the current rotation and cannot be accepted again until the next one.</summary>
    BlockedInCurrentRotation,

    /// <summary>The contract has a claim awaiting confirmation from the backend: it cannot be abandoned or reclaimed from scratch (FIX-104 N5).</summary>
    ClaimPending
}
