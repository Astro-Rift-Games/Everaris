using System;
using Newtonsoft.Json;

namespace Grimhold.Backend
{
    // ---------------------------------------------------------------------------
    // Inbound DTOs (responses from the backend)
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Full inventory snapshot returned by GET /character/me/inventory.
    /// Used at login to hydrate the local Unity state.
    /// </summary>
    [Serializable]
    public struct InventoryData
    {
        public int inventorySchemaVersion;
        public BuybackData              buyback;
        public long                     currency;
        public InventoryItemData[]      stash;
        public InventoryItemData[]      loadout;
        public PreparedEquipmentData    preparedEquipment;
        // The wire uses null for absent optional records; local consumers use default structs.
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public PendingReservationData   pendingReservation;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public ExtractionReceiptData    lastAppliedExtractionReceipt;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public ExtractionReceiptData    pendingAuthoritativeExtraction;
        public int                      revision;
    }

    [Serializable]
    public struct ExtractionReceiptData
    {
        public string raidId;
        public int resultSequence;
    }

    /// <summary>A single item slot (stash or loadout entry).</summary>
    [Serializable]
    public struct InventoryItemData
    {
        public int slot;
        public string lootId;
        public int    amount;
        public EquipmentInstanceData instance;
        /// <summary>Wire provenance of a stackable from inventory schema 7: <c>town</c> | <c>dungeon</c>. Null on equipment, gems and older schemas.</summary>
        public string origin;
        /// <summary>The expedition (backend raid id) a <c>dungeon</c> unit was acquired in; empty for <c>town</c>.</summary>
        public string expeditionId;
        /// <summary>Schema 8 ordered FIFO traceability lots for stackables.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public LootTraceabilityLotData[] lots;
        /// <summary>Schema 8 extraction-result installed gem traceabilities aligned with <c>instance.modifiers.gems</c>.</summary>
        [NonSerialized] public LootTraceabilityData[] gemTraceabilities;
    }

    /// <summary>The equipment assignment slots on the character loadout.</summary>
    [Serializable]
    [Newtonsoft.Json.JsonConverter(typeof(PreparedEquipmentJsonConverter))]
    public struct PreparedEquipmentData
    {
        public string weaponSlot1;
        public string weaponSlot2;
        public string helmet;
        public string armor;
        public string gloves;
        public string boots;
        public string offHand1;
        public string offHand2;
        public string necklace;

        [NonSerialized] public System.Collections.Generic.Dictionary<EquipmentSlot, EquipmentInstanceData> instances;

        public string Get(EquipmentSlot slot) => slot switch
        {
            EquipmentSlot.WeaponSetAMainHand => weaponSlot1, EquipmentSlot.WeaponSetBMainHand => weaponSlot2,
            EquipmentSlot.WeaponSetAOffHand => offHand1, EquipmentSlot.WeaponSetBOffHand => offHand2,
            EquipmentSlot.Helmet => helmet, EquipmentSlot.Armor => armor, EquipmentSlot.Gloves => gloves, EquipmentSlot.Boots => boots,
            EquipmentSlot.Necklace => necklace,
            _ => null
        };

        public void Set(EquipmentSlot slot, string lootId, EquipmentInstanceData instance = null, bool instanceFormat = false)
        {
            switch (slot)
            {
                case EquipmentSlot.WeaponSetAMainHand: weaponSlot1 = lootId; break;
                case EquipmentSlot.WeaponSetBMainHand: weaponSlot2 = lootId; break;
                case EquipmentSlot.WeaponSetAOffHand: offHand1 = lootId; break;
                case EquipmentSlot.WeaponSetBOffHand: offHand2 = lootId; break;
                case EquipmentSlot.Helmet: helmet = lootId; break;
                case EquipmentSlot.Armor: armor = lootId; break;
                case EquipmentSlot.Gloves: gloves = lootId; break;
                case EquipmentSlot.Boots: boots = lootId; break;
                case EquipmentSlot.Necklace: necklace = lootId; break;
            }
            if (instanceFormat)
            {
                instances ??= new System.Collections.Generic.Dictionary<EquipmentSlot, EquipmentInstanceData>();
                instances[slot] = instance;
            }
        }

        /// <summary>
        /// The prepared slot ids only, no instances: one value per slot of <see cref="EquipmentSlotRules.AllSlots"/>, <paramref name="emptyValue"/>
        /// (null or the empty string, as the caller's wire format wants) for an empty one. The one place that maps a loadout to the id
        /// fields, so a new slot cannot be left out of a hand-built body.
        /// </summary>
        public static PreparedEquipmentData FromLoadoutIds(in PreparedEquipmentLoadout loadout, string emptyValue)
        {
            var data = new PreparedEquipmentData();
            foreach (var slot in EquipmentSlotRules.AllSlots)
            {
                LootId id = loadout.Get(slot);
                data.Set(slot, id.IsValid ? id.Value : emptyValue);
            }
            return data;
        }

        public static PreparedEquipmentData FromLoadout(PreparedEquipmentLoadout loadout)
        {
            var data = new PreparedEquipmentData();
            foreach (var slot in EquipmentSlotRules.AllSlots)
                data.Set(slot, loadout.Get(slot).Value, EquipmentInstanceData.FromInstance(loadout.GetInstance(slot)), true);
            return data;
        }

        /// <param name="legacySockets">Keeps legacy placeholder socket ids as stored (caches and v3 documents that predate TASK-343)
        /// instead of validating installed gems against the catalog; the caller marks the snapshot as requiring hydration.</param>
        /// <param name="pieceSockets">Backend inventory schema 5: gem sockets on every prepared piece.</param>
        /// <param name="imbue">Backend inventory schema 6: an elemental imbuing on a prepared weapon, shield or armor piece.</param>
        public bool TryToLoadout(LootDefinitionCatalog catalog, bool requireIdentity, out PreparedEquipmentLoadout loadout, out string error,
            bool requireGemIdentity = false, bool legacySockets = false, bool pieceSockets = false, bool imbue = false,
            bool traceability = false)
        {
            loadout = default;
            error = null;
            foreach (var slot in EquipmentSlotRules.AllSlots)
            {
                string id = Get(slot);
                if (string.IsNullOrEmpty(id)) continue;
                if (catalog == null || !catalog.TryGet(id, out var definition)) { error = "Unknown prepared equipment."; return false; }
                EquipmentInstance instance = null;
                EquipmentInstanceData data = null;
                instances?.TryGetValue(slot, out data);
                if (data != null && !data.TryToInstance(definition, requireIdentity, out instance, out error, legacySockets ? null : catalog, requireGemIdentity, pieceSockets, imbue, traceability)) return false;
                if (requireIdentity && instance == null) { error = "Prepared equipment requires an instance."; return false; }
                loadout = loadout.With(slot, new LootId(id), instance);
            }
            return PreparedEquipmentLoadout.TryValidate(loadout, catalog, false, out error);
        }
    }

    /// <summary>
    /// Raid reservation snapshot persisted on the backend.
    /// Null/empty when no reservation is active.
    /// </summary>
    [Serializable]
    public struct PendingReservationData
    {
        public string                reservationId;
        /// <summary>Backend raid the reservation is bound to; empty until a raid ticket binds it.</summary>
        public string                raidId;
        public string                admittedAt;
        public InventoryItemData[]   items;
        public PreparedEquipmentData preparedEquipment;
    }

    // ---------------------------------------------------------------------------
    // Outbound DTOs (requests to the backend)
    // ---------------------------------------------------------------------------

    [Serializable]
    public struct TrainingWeaponResult
    {
        public PreparedEquipmentData preparedEquipment;
        public InventoryItemData[] stash;
        public InventoryItemData[] loadout;
        public int revision;
    }

    /// <summary>Training grants contain intentions only; instance IDs are issued by the backend.</summary>
    [Serializable]
    public struct TrainingWeaponRequest
    {
        public string weaponId;
        public string destinationSlot;
        public int expectedRevision;
    }

    /// <summary>Body for move-to-loadout and move-to-stash operations.</summary>
    [Serializable]
    public struct MoveItemRequest
    {
        public int sourceSlot;
        public string lootId;
        public int    amount;
        public int    expectedRevision;
    }

    /// <summary>
    /// Body for PUT /character/me/inventory/prepared-equipment.
    /// All slots are optional; omit or leave empty to unassign.
    /// </summary>
    [Serializable]
    public struct UpdatePreparedEquipmentRequest
    {
        [NonSerialized] public PreparedEquipmentData? instanceEquipment;
        public string weaponSlot1;
        public string weaponSlot2;
        public string helmet;
        public string armor;
        public string gloves;
        public string boots;
        public string offHand1;
        public string offHand2;
        public string necklace;
        public int    expectedRevision;

        /// <summary>The string-format body of the prepared equipment PUT: every slot id of <paramref name="ids"/> in its own field.</summary>
        public static UpdatePreparedEquipmentRequest From(in PreparedEquipmentData ids, int expectedRevision) => new()
        {
            weaponSlot1 = ids.weaponSlot1, weaponSlot2 = ids.weaponSlot2, helmet = ids.helmet, armor = ids.armor, gloves = ids.gloves,
            boots = ids.boots, offHand1 = ids.offHand1, offHand2 = ids.offHand2, necklace = ids.necklace, expectedRevision = expectedRevision
        };
    }

    /// <summary>Body for POST /character/me/inventory/reservation.</summary>
    [Serializable]
    public struct SaveReservationRequest
    {
        public string reservationId;
    }

    /// <summary>Body for POST /character/me/inventory/reservation/refund (FIX-95).</summary>
    [Serializable]
    public struct RefundReservationRequest
    {
        public string reservationId;
    }

    /// <summary>Body for POST /character/me/inventory/reservation/raid-started (FIX-95).</summary>
    [Serializable]
    public struct RaidStartedRequest
    {
        public string raidId;
    }

    // ---------------------------------------------------------------------------
    // Shop operations
    // ---------------------------------------------------------------------------

    /// <summary>One atomic normal trade; prices are resolved by the backend.</summary>
    [Serializable]
    public struct ShopTradeRequest
    {
        public string transactionId;
        public int expectedRevision;
        public ShopTradePurchaseLine[] purchases;
        public ShopTradeSaleLine[] sales;
        public ShopTradeBuybackLine[] buybacks;
        public string weekId;
        public string merchantId;
    }

    [Serializable]
    public struct ShopTradeBuybackLine
    {
        public string entryId;
        public int amount;
    }

    [Serializable]
    public struct ShopTradePurchaseLine
    {
        public string lootId;
        public int amount;
    }

    [Serializable]
    public struct ShopTradeSaleLine
    {
        public string lootId;
        public int amount;
        public int sourceSlot;
    }

    [Serializable]
    public struct ShopSellRequest
    {
        public int sourceSlot;
        public string transactionId;
        public string lootId;
        public int    amount;
        public int    expectedRevision;
    }

    [Serializable]
    public struct ShopBuyRequest
    {
        public string transactionId;
        public string lootId;
        public int    amount;
        public int    expectedRevision;
    }

    [Serializable]
    public struct BuybackEntryData
    {
        public string entryId;
        public string lootId;
        public int amount;
        public long unitPrice;
        /// <summary>Provenance of the sold stackable (schema 7); a buy-back restores it.</summary>
        public string origin;
        public string expeditionId;
        /// <summary>Schema 8 traceability lots of a sold stackable.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public LootTraceabilityLotData[] lots;
        /// <summary>Schema 8 traceability of a sold equipment/gem instance.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public EquipmentInstanceData instance;
    }

    [Serializable]
    public struct BuybackData
    {
        public BuybackEntryData[] entries;
    }

    [Serializable]
    public struct ShopBuybackRequest
    {
        public string transactionId;
        public string entryId;
        public int amount;
        public int expectedRevision;
    }

    /// <summary>One gem offer of the backend shop state (TASK-350). <c>remainingStock</c> is per player and resets with the week.</summary>
    [Serializable]
    public struct ShopOfferData
    {
        public string lootId;
        public string merchant;
        public int objectValue;
        public int buyPrice;
        public int sellPrice;
        /// <summary>A number, or the string "unlimited" (read as -1) for the General merchant's consumables.</summary>
        [JsonConverter(typeof(StockQuantityJsonConverter))] public int stock;
        [JsonConverter(typeof(StockQuantityJsonConverter))] public int remainingStock;
    }

    /// <summary>The offers of a shop state the client reads; other lists (weapons, special weapon) are not consumed here.</summary>
    [Serializable]
    public struct ShopOffersData
    {
        public ShopOfferData[] permanentGems;
        public ShopOfferData[] rotatingGems;

        /// <summary>The General merchant's permanent offers (TASK-365 S5); <c>stock</c> may be the string "unlimited".</summary>
        public ShopOfferData[] permanent;

        /// <summary>The General merchant's weekly rotating offers (utilities); same stock shape as <see cref="permanent"/>.</summary>
        public ShopOfferData[] rotating;

        /// <summary>
        /// The Arcanist's weekly necklace offer (US-95 T5, Doc 23 section 5.4.1): <c>stock</c> 1 per player, <c>remainingStock</c> 1 before buying and 0
        /// after. Absent (null) on the other merchants and on an older backend.
        /// </summary>
        public ShopOfferData[] necklaces;
    }

    /// <summary>Response of GET /character/me/inventory/shop/state?merchant=... (additive: absent lists parse as null).</summary>
    [Serializable]
    public struct ShopStateData
    {
        public string merchant;
        public string weekId;
        public long nextRotationTimestamp;
        public long currency;
        public int revision;
        public ShopOffersData offers;
    }

    [Serializable]
    public struct ShopTransactionResult
    {
        public BuybackData buyback;
        public bool alreadySecured;
        public long                  currency;
        public InventoryItemData[]   stash;
        public InventoryItemData[]   loadout;
        public PreparedEquipmentData preparedEquipment;
        public int                   revision;
    }

    // ---------------------------------------------------------------------------
    // Move operation result (stash + loadout after mutation)
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Response shape returned by move-to-loadout and move-to-stash endpoints.
    /// Contains the updated stash and loadout arrays after the move.
    /// </summary>
    [Serializable]
    public struct MoveItemResult
    {
        public InventoryItemData[] stash;
        public InventoryItemData[] loadout;
        public int                 revision;
    }

    /// <summary>Response shape returned by the update-prepared-equipment endpoint.</summary>
    [Serializable]
    public struct UpdatePreparedEquipmentResult
    {
        public PreparedEquipmentData preparedEquipment;
        public int                   revision;
    }

    /// <summary>Response shape returned by the save-reservation endpoint.</summary>
    [Serializable]
    public struct SaveReservationResult
    {
        public PendingReservationData pendingReservation;
        public int                    revision;
    }

    [Serializable]
    public struct ClearPendingReservationResult
    {
        public int revision;
    }

    /// <summary>
    /// Response of the pre-start refund (FIX-95). <c>refunded</c> is true only when this call actually
    /// restored the reservation; a no-op (nothing active) answers false, and a response without the
    /// field reads as false so ownership is never invented.
    /// </summary>
    [Serializable]
    public struct RefundReservationResult
    {
        public int  revision;
        public bool refunded;
    }

    /// <summary>Response of raid-started: how many admitted reservations the backend marked.</summary>
    [Serializable]
    public struct RaidStartedResult
    {
        public string raidId;
        public int    marked;
    }

    // ---------------------------------------------------------------------------
    // Extraction loot commit
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Body for POST /character/me/inventory/extraction.
    /// Sent after a successful raid extraction to persist loot to the backend loadout.
    /// Idempotent: replaying the same (raidId, resultSequence) returns alreadySecured = true.
    /// </summary>
    [Serializable]
    public struct CommitExtractionRequest
    {
        public string              raidId;
        public int                 resultSequence;
        public InventoryItemData[] items;
    }

    /// <summary>Response shape returned by the commit-extraction endpoint.</summary>
    [Serializable]
    public struct CommitExtractionResult
    {
        /// <summary>The updated loadout after the extraction was applied.</summary>
        public InventoryItemData[] loadout;
        /// <summary>
        /// True if the (raidId, resultSequence) pair was already recorded on the backend.
        /// The caller should treat this as success — no retry needed.
        /// </summary>
        public bool alreadySecured;
        public int  revision;
    }

    [Serializable]
    public struct ExtractionProgressionData
    {
        public long consolidatedExperience;
        public int resultingLevel;
    }

    [Serializable]
    public struct CommitExtractionUnifiedRequest
    {
        public string              raidId;
        public int                 resultSequence;
        public InventoryItemData[] items;
        public PreparedEquipmentData preparedEquipment;
        public ExtractionProgressionData progression;
    }

    [Serializable]
    public struct CommitExtractionUnifiedResult
    {
        public bool                  alreadySecured;
        public InventoryItemData[]   loadout;
        public int                   level;
        public long                  experience;
        public CharacterAttributesData characterAttributes;
        public int                   revision;
    }

    [Serializable]
    public struct CommitDefeatUnifiedRequest
    {
        public string raidId;
        public int    resultSequence;
    }

    [Serializable]
    public struct CommitDefeatUnifiedResult
    {
        public bool                    alreadySecured;
        public int                     level;
        public long                    experience;
        public CharacterAttributesData characterAttributes;
        public int                     revision;
    }

    [Serializable]
    public struct PublishExtractionResultRequest
    {
        public string raidId;
        public string resultId;
        public int resultSequence;
        public string targetCharacterId;
        public InventoryItemData[] items;
        public PreparedEquipmentData preparedEquipment;
        public long experienceGranted;
        public string issuedAt;
        public string hostSignature;
    }

    [Serializable]
    public struct PublishExtractionResultResponse
    {
        public string status;
    }
}
