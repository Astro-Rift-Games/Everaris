using System;

namespace Grimhold.Backend
{
    /// <summary>
    /// Authoritative result of a gem fusion, extraction, removal or imbuing: the same lists and revision as an install, plus the
    /// outcome fields of the operation that ran. Fields of the other operations stay at their defaults: only a fusion or an
    /// imbuing reports <see cref="currency"/> and <see cref="goldSpent"/>, and only an operation on an equipped piece reports
    /// <see cref="preparedEquipment"/>.
    /// </summary>
    [Serializable]
    public struct GemOperationResult
    {
        /// <summary>The new gem created by a fusion (Origin is always town).</summary>
        [Serializable]
        public struct FusedGem
        {
            public string list;
            public int slot;
            public string lootId;
            public string instanceId;
            public string origin;
            /// <summary>Type token of the spontaneous secondary effect; null when the gem rolled none.</summary>
            public string secondaryEffect;
        }

        /// <summary>One gem recovered by an extraction, with the Inventory slot it landed in.</summary>
        [Serializable]
        public struct ExtractedGem
        {
            public int slot;
            public string lootId;
            public string instanceId;
        }

        public bool alreadySecured;
        public InventoryItemData[] stash;
        public InventoryItemData[] loadout;
        public int revision;
        /// <summary>Fusion and imbuing: the authoritative Gold balance after the charge.</summary>
        public long currency;
        /// <summary>Extraction or removal of an equipped piece only (the upgrade response shape); default otherwise.</summary>
        public PreparedEquipmentData preparedEquipment;
        /// <summary>Fusion only.</summary>
        public FusedGem fusedGem;
        /// <summary>Fusion and imbuing: the Gold charged (informational; the balance to apply is <see cref="currency"/>).</summary>
        public long goldSpent;
        /// <summary>Extraction only.</summary>
        public ExtractedGem[] extractedGems;
        /// <summary>Extraction only: the equipment instance the Arcanist destroyed.</summary>
        public string destroyedInstanceId;
        /// <summary>Removal only: how many installed gems the Blacksmith destroyed.</summary>
        public int destroyedGemCount;
        /// <summary>Imbuing only: the imbuing the piece now holds (<c>{ element, level }</c>).</summary>
        public EquipmentImbueData imbue;
        /// <summary>Imbuing only: the imbuing that was replaced and lost without refund; null when the piece had none.</summary>
        public EquipmentImbueData replacedImbue;
        /// <summary>Imbuing only: the instance id of the elemental gem the Blacksmith consumed.</summary>
        public string consumedGemInstanceId;

        /// <summary>The list snapshot every other inventory operation applies.</summary>
        public MoveItemResult ToMoveItemResult() => new MoveItemResult { stash = stash, loadout = loadout, revision = revision };
    }
}
