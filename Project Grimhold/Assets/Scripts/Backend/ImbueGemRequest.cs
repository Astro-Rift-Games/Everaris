using System;

namespace Grimhold.Backend
{
    /// <summary>
    /// Town Blacksmith elemental imbuing (Doc 25 section 10): one consumed elemental gem applied to one equipment piece. The piece
    /// is addressed exactly like <see cref="GemPieceOperationRequest"/>; the gem names its list, slot, catalog id and exact unit.
    /// The caller owns the preview and the explicit confirmation and sends the same request, with the same transaction id, on a
    /// retry; it never applies a local preview.
    /// </summary>
    [Serializable]
    public struct ImbueGemRequest
    {
        /// <summary>The consumed gem: where it sits (Stash or Inventory) and which exact unit it is.</summary>
        [Serializable]
        public struct Gem
        {
            public InventoryList list;
            public int slot;
            public string lootId;
            public string instanceId;
        }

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
        /// <summary>The exact backend-issued equipment instance expected at the piece address.</summary>
        public string instanceId;
        public Gem gem;
    }
}
