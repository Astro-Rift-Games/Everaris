using System;

namespace Grimhold.Backend
{
    [Serializable]
    public struct TownSessionTicketResponse
    {
        public string ticket;
        public string characterId;
        public string characterName;
        public string sessionName;
        public long expiresAt;
    }

    [Serializable]
    public struct VerifyTownTicketRequest
    {
        public string ticket;
    }

    [Serializable]
    public struct VerifyTownTicketResponse
    {
        public bool valid;
        public string characterId;
        public string characterName;
        public string sessionName;
        public long expiresAt;
        public string error;
    }

    [Serializable]
    public struct IssueRaidAdmissionTicketRequest
    {
        public string raidCode;
        public string reservationId;
    }

    [Serializable]
    public struct CharacterAttributeStateDto
    {
        public short vitality;
        public short resistance;
        public short strength;
        public short dexterity;
        public short intelligence;
        public short luck;
        public short availablePoints;
    }

    [Serializable]
    public struct PreparedAbilitiesDto
    {
        public string slot1;
        public string slot2;
    }

    [Serializable]
    public struct LootEntryDto
    {
        public string lootId;
        public int amount;
        public WeaponInstanceModifiersData modifiers;
        /// <summary>Schema 7 provenance of a carried stackable (<c>town</c> | <c>dungeon</c>); absent on equipment and older snapshots.</summary>
        public string origin;
        public string expeditionId;
        /// <summary>Schema 8 per-unit traceability lots of a carried stackable.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public LootTraceabilityLotData[] lots;
        /// <summary>Schema 8 traceability of a carried equipment or gem unit.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public LootTraceabilityData traceability;
        /// <summary>Schema 8 installed socket gem traceabilities aligned with <c>modifiers.gems</c>.</summary>
        [NonSerialized] public LootTraceabilityData[] gemTraceabilities;
    }

    [Serializable]
    [Newtonsoft.Json.JsonConverter(typeof(RaidPreparedEquipmentJsonConverter))]
    public struct PreparedEquipmentDto
    {
        public PreparedEquipmentData Definitions;
        // Presence distinguishes a v3 plain equipment unit from a legacy string slot.
        public System.Collections.Generic.Dictionary<EquipmentSlot, WeaponInstanceModifiersData> Units;
        [NonSerialized] public System.Collections.Generic.Dictionary<EquipmentSlot, LootTraceabilityData> Traceabilities;
        [NonSerialized] public System.Collections.Generic.Dictionary<EquipmentSlot, LootTraceabilityData[]> GemTraceabilities;
    }

    [Serializable]
    public struct AuthoritativeRaidAdmissionSnapshotDto
    {
        public int level;
        public long experience;
        public CharacterAttributeStateDto characterAttributes;
        public PreparedAbilitiesDto preparedAbilities;
        public LootEntryDto[] items;
        public PreparedEquipmentDto preparedEquipment;
        public int lastAppliedProgressionResultSequence;
    }

    [Serializable]
    public struct AuthoritativeRaidAdmissionTicketResponse
    {
        public string ticket;
        public string characterId;
        public string raidCode;
        public string reservationId;
        public AuthoritativeRaidAdmissionSnapshotDto snapshot;
        public long expiresAt;
    }

    [Serializable]
    public struct VerifyRaidAdmissionTicketRequest
    {
        public string ticket;
        public string raidCode;
    }

    [Serializable]
    public struct VerifyRaidAdmissionTicketResponse
    {
        public bool valid;
        public string characterId;
        public string raidCode;
        public string reservationId;
        public AuthoritativeRaidAdmissionSnapshotDto snapshot;
        public long expiresAt;
        public string error;
    }
}
