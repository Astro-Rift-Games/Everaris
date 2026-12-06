using System;

namespace Grimhold.Backend
{
    /// <summary>
    /// Body shared by the Arcanist gem extraction and the Blacksmith gem removal: both address one equipment piece by
    /// list, slot and exact instance. The caller owns the preview and the explicit confirmation, never a local mutation.
    /// </summary>
    [Serializable]
    public struct GemPieceOperationRequest
    {
        /// <summary><see cref="ShopTransactionId"/> wire format, generated once per preview.</summary>
        public string transactionId;
        public int expectedRevision;
        /// <summary>Stash or Inventory list of a stored piece; ignored when <see cref="equipped"/>.</summary>
        public InventoryList pieceList;
        /// <summary>Slot of a stored piece; ignored when <see cref="equipped"/>.</summary>
        public int pieceSlot;
        /// <summary>The piece is the equipped one at <see cref="equipmentSlot"/> (wire: pieceList "equipment", no pieceSlot).</summary>
        public bool equipped;
        public EquipmentSlot equipmentSlot;
        /// <summary>The exact backend-issued equipment instance expected at the slot.</summary>
        public string instanceId;
    }
}
