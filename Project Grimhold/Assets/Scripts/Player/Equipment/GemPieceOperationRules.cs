using System;

/// <summary>
/// Pure rules for the two Town operations that act on the gems installed in an equipment piece (Doc 25 section 11,
/// TASK-347): the free Arcanist extraction (recovers every gem into the Inventory and destroys the piece) and the free
/// Blacksmith gem removal (destroys every gem and keeps the piece). Both are previewed and confirmed by the player; these
/// rules only decide eligibility, the backend re-validates everything before committing.
/// </summary>
public static class GemPieceOperationRules
{
    public enum Reason
    {
        None = 0,
        /// <summary>The piece holds no installed gem, so the operation would only destroy or touch the piece for nothing.</summary>
        NoGemsInstalled = 1,
        /// <summary>The Inventory cannot receive every recovered gem (extraction only; no partial recovery exists).</summary>
        InventoryFull = 2,
        /// <summary>The Blacksmith does not handle magic weapons.</summary>
        WrongMerchant = 3
    }

    /// <summary>Arcanist extraction preview: how many gems come back and whether the Inventory can hold all of them.</summary>
    public readonly struct ExtractionPreview
    {
        public bool CanExtract { get; }
        public Reason Rejection { get; }
        /// <summary>Installed gems that would be recovered.</summary>
        public int GemCount { get; }
        /// <summary>Inventory slots free after the operation, including the slot of a destroyed piece that sat in the Inventory.</summary>
        public int AvailableSlots { get; }

        internal ExtractionPreview(Reason rejection, int gemCount, int availableSlots)
        {
            CanExtract = rejection == Reason.None;
            Rejection = rejection;
            GemCount = gemCount;
            AvailableSlots = availableSlots;
        }
    }

    /// <summary>Blacksmith gem removal preview: how many gems would be destroyed.</summary>
    public readonly struct RemovalPreview
    {
        public bool CanRemove { get; }
        public Reason Rejection { get; }
        public int GemCount { get; }

        internal RemovalPreview(Reason rejection, int gemCount)
        {
            CanRemove = rejection == Reason.None;
            Rejection = rejection;
            GemCount = gemCount;
        }
    }

    /// <summary>Where the piece sits; only a piece in the Inventory frees an Inventory slot when it is destroyed.</summary>
    public enum PieceLocation
    {
        Stash = 0,
        Inventory = 1,
        Equipped = 2
    }

    /// <summary>
    /// Arcanist extraction. The piece is destroyed, so it frees its Inventory slot only when it sat in the Inventory
    /// (loadout list); a piece in the Stash or equipped frees none. Every gem must fit or the whole operation is rejected.
    /// </summary>
    /// <param name="installedGemCount">Installed (non-empty) sockets of the piece.</param>
    /// <param name="loadoutOccupiedSlots">Inventory (loadout list) entries currently held, including the piece when it is there.
    /// An equipped piece is not an Inventory entry.</param>
    public static ExtractionPreview PreviewExtraction(int installedGemCount, int loadoutOccupiedSlots, PieceLocation location)
    {
        int gems = Math.Max(0, installedGemCount);
        int free = Math.Max(0, LocalProfileSnapshot.MaxLoadoutSlots - Math.Max(0, loadoutOccupiedSlots));
        int available = free + (location == PieceLocation.Inventory ? 1 : 0);
        if (gems == 0) return new ExtractionPreview(Reason.NoGemsInstalled, 0, available);
        return new ExtractionPreview(gems > available ? Reason.InventoryFull : Reason.None, gems, available);
    }

    /// <summary>
    /// Blacksmith removal. Magic weapons belong to the Arcanist (<see cref="GemSocketRules.TryResolveUnlockMerchant"/>);
    /// every other piece, including pieces without an NPC socket unlock such as helmets, is handled by the Blacksmith.
    /// The merchant is checked before the installed gems.
    /// </summary>
    public static RemovalPreview PreviewRemoval(GemSocketPieceKind kind, bool isMagicWeapon, int installedGemCount)
    {
        int gems = Math.Max(0, installedGemCount);
        if (GemSocketRules.TryResolveUnlockMerchant(kind, isMagicWeapon, out TownMerchantType merchant) &&
            merchant == TownMerchantType.Arcanist)
            return new RemovalPreview(Reason.WrongMerchant, gems);
        return new RemovalPreview(gems == 0 ? Reason.NoGemsInstalled : Reason.None, gems);
    }
}
