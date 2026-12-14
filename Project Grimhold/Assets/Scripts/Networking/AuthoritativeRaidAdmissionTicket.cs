using System;
using System.Collections.Generic;

/// <summary>
/// Authoritative raid admission ticket signed and verified by the backend.
/// Contains the true snapshot of inventory, equipment, level, XP, attributes and abilities.
/// Prevents clients from entering with fabricated or inflated attributes/items.
/// </summary>
public readonly struct AuthoritativeRaidAdmissionTicket : IEquatable<AuthoritativeRaidAdmissionTicket>
{
    public string RawTicket { get; }
    public ProfileId ProfileId { get; }
    public RaidCode RaidCode { get; }
    public string ReservationId { get; }
    public int Level { get; }
    public long Experience { get; }
    public CharacterAttributeState CharacterAttributes { get; }
    public PreparedAbilityLoadout PreparedAbilities { get; }
    public LootEntry[] ReservedItems { get; }
    public PreparedEquipmentLoadout PreparedEquipment { get; }
    public int LastAppliedProgressionResultSequence { get; }

    /// <summary>
    /// The provenance each carried stackable was admitted with (inventory schema 7). Signed with the rest of the snapshot; the Host keeps
    /// it so surviving carried units map back to their admitted provenance at extraction. Empty when the snapshot carries none.
    /// </summary>
    public AdmittedProvenanceEntry[] CarriedProvenance { get; }
    /// <summary>Schema 8 per-unit traceability carried into Raid, Host-side and never networked.</summary>
    public AdmittedTraceabilityEntry[] CarriedTraceability { get; }
    public long ExpiresAt { get; }

    /// <summary>
    /// Optional display-only <c>characterName</c> claim; empty when absent. Never an identity,
    /// key or authorization input and not part of ticket equality.
    /// </summary>
    public string CharacterName { get; }

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(RawTicket) &&
        ProfileId.IsValid &&
        RaidCode.IsValid &&
        !string.IsNullOrWhiteSpace(ReservationId);

    public bool IsExpired(long currentUnixSeconds) =>
        ExpiresAt > 0 && currentUnixSeconds > ExpiresAt;

    public AuthoritativeRaidAdmissionTicket(
        string rawTicket,
        ProfileId profileId,
        RaidCode raidCode,
        string reservationId,
        int level,
        long experience,
        CharacterAttributeState characterAttributes,
        PreparedAbilityLoadout preparedAbilities,
        LootEntry[] reservedItems,
        PreparedEquipmentLoadout preparedEquipment,
        int lastAppliedProgressionResultSequence,
        long expiresAt,
        string characterName = null,
        AdmittedProvenanceEntry[] carriedProvenance = null,
        AdmittedTraceabilityEntry[] carriedTraceability = null)
    {
        RawTicket = rawTicket ?? string.Empty;
        ProfileId = profileId;
        RaidCode = raidCode;
        ReservationId = reservationId ?? string.Empty;
        Level = level;
        Experience = experience;
        CharacterAttributes = characterAttributes;
        PreparedAbilities = preparedAbilities;
        ReservedItems = reservedItems ?? Array.Empty<LootEntry>();
        PreparedEquipment = preparedEquipment;
        LastAppliedProgressionResultSequence = lastAppliedProgressionResultSequence;
        ExpiresAt = expiresAt;
        CharacterName = characterName ?? string.Empty;
        CarriedProvenance = carriedProvenance ?? Array.Empty<AdmittedProvenanceEntry>();
        CarriedTraceability = carriedTraceability ?? Array.Empty<AdmittedTraceabilityEntry>();
    }

    public AuthoritativeRaidAdmissionTicket(
        string rawTicket,
        ProfileId profileId,
        RaidCode raidCode,
        string reservationId,
        int level,
        long experience,
        CharacterAttributeState characterAttributes,
        PreparedAbilityLoadout preparedAbilities,
        LootEntry[] reservedItems,
        int lastAppliedProgressionResultSequence,
        long expiresAt)
        : this(
            rawTicket,
            profileId,
            raidCode,
            reservationId,
            level,
            experience,
            characterAttributes,
            preparedAbilities,
            reservedItems,
            default,
            lastAppliedProgressionResultSequence,
            expiresAt)
    {
    }

    /// <summary>Copy of this ticket carrying <paramref name="characterName"/> as display data.</summary>
    public AuthoritativeRaidAdmissionTicket WithCharacterName(string characterName) =>
        new AuthoritativeRaidAdmissionTicket(RawTicket, ProfileId, RaidCode, ReservationId, Level, Experience,
            CharacterAttributes, PreparedAbilities, ReservedItems, PreparedEquipment,
            LastAppliedProgressionResultSequence, ExpiresAt, characterName, CarriedProvenance, CarriedTraceability);

    /// <summary>Copy of this ticket carrying the provenance recovered from its authenticated raw payload.</summary>
    public AuthoritativeRaidAdmissionTicket WithCarriedProvenance(AdmittedProvenanceEntry[] carriedProvenance) =>
        new AuthoritativeRaidAdmissionTicket(RawTicket, ProfileId, RaidCode, ReservationId, Level, Experience,
            CharacterAttributes, PreparedAbilities, ReservedItems, PreparedEquipment,
            LastAppliedProgressionResultSequence, ExpiresAt, CharacterName, carriedProvenance, CarriedTraceability);

    /// <summary>Copy of this ticket carrying the Schema 8 traceability recovered from its authenticated raw payload.</summary>
    public AuthoritativeRaidAdmissionTicket WithCarriedTraceability(AdmittedTraceabilityEntry[] carriedTraceability) =>
        new AuthoritativeRaidAdmissionTicket(RawTicket, ProfileId, RaidCode, ReservationId, Level, Experience,
            CharacterAttributes, PreparedAbilities, ReservedItems, PreparedEquipment,
            LastAppliedProgressionResultSequence, ExpiresAt, CharacterName, CarriedProvenance, carriedTraceability);

    public bool TryToRaidAdmissionData(out RaidAdmissionData data, PreparedAbilityLoadout fallbackAbilities = default,
        LootDefinitionCatalog catalog = null)
    {
        data = default;
        if (!IsValid)
        {
            return false;
        }

        List<LootEntry> entries;
        if (catalog == null) entries = new List<LootEntry>(ReservedItems ?? Array.Empty<LootEntry>());
        else
        {
            // Classify plain equipment against the owning catalog; the ID-free JSON intentionally
            // has no durable instance marker. Reuse the Town-to-Raid projection for ordering and folding.
            var physical = new StashItem[ReservedItems?.Length ?? 0];
            for (int index = 0; index < physical.Length; index++)
            {
                LootEntry entry = ReservedItems[index];
                if (!entry.IsValid || !catalog.TryGet(entry.LootId.Value, out var definition)) return false;
                EquipmentInstance instance = null;
                if (EquipmentInstance.IsEquipment(definition))
                {
                    // Equipment is never an amount (TASK-344 S13): a stack in a ticket is rejected. The first catalog-aware
                    // step binds the sockets and the armor level of the unit to its kind and maximum.
                    if (entry.Amount != 1 || !entry.TryToEquipmentInstance(definition, catalog, out instance, out _)) return false;
                }
                else if (entry.IsEquipmentUnit || entry.Modifiers.HasValue) return false;
                physical[index] = new StashItem(entry.LootId, entry.Amount, index, instance);
            }
            if (!ProfileInventoryRules.TryAggregate(physical, out entries)) return false;
        }

        if (!RaidAdmissionData.TryAppendPreparedEquipment(entries, PreparedEquipment, out int[] indices))
            return false;

        PreparedAbilityLoadout effectiveAbilities =
            (PreparedAbilities.Slot1.IsValid || PreparedAbilities.Slot2.IsValid)
                ? PreparedAbilities
                : fallbackAbilities;

        data = new RaidAdmissionData(
            RaidCode,
            ProfileId,
            ReservationId,
            entries,
            CharacterAttributes,
            indices,
            Level,
            Experience,
            LastAppliedProgressionResultSequence,
            PreparedEquipment.HasWeaponSetAMainHand
                ? WeaponSetSlot.SetA
                : PreparedEquipment.HasWeaponSetBMainHand
                    ? WeaponSetSlot.SetB
                    : PreparedEquipment.WeaponSetAOffHand.IsValid
                        ? WeaponSetSlot.SetA
                        : WeaponSetSlot.SetB,
            effectiveAbilities,
            CanonicalCarriedProvenance(catalog),
            CanonicalCarriedTraceability(catalog));
        return data.IsValid;
    }

    private AdmittedTraceabilityEntry[] CanonicalCarriedTraceability(LootDefinitionCatalog catalog)
    {
        if (catalog == null || CarriedTraceability.Length == 0) return CarriedTraceability;
        var canonical = new List<AdmittedTraceabilityEntry>(CarriedTraceability.Length);
        foreach (AdmittedTraceabilityEntry entry in CarriedTraceability)
        {
            LootId id = catalog.TryGet(entry.LootId.Value, out LootDefinition definition) ? definition.LootId : entry.LootId;
            canonical.Add(entry.WithLootId(id));
        }

        return canonical.ToArray();
    }

    /// <summary>The carried provenance under the catalog's canonical loot ids (the ticket may name a legacy alias).</summary>
    private AdmittedProvenanceEntry[] CanonicalCarriedProvenance(LootDefinitionCatalog catalog)
    {
        if (catalog == null || CarriedProvenance.Length == 0) return CarriedProvenance;
        var canonical = new List<AdmittedProvenanceEntry>(CarriedProvenance.Length);
        foreach (AdmittedProvenanceEntry entry in CarriedProvenance)
        {
            LootId id = catalog.TryGet(entry.LootId.Value, out LootDefinition definition) ? definition.LootId : entry.LootId;
            canonical.Add(new AdmittedProvenanceEntry(id, entry.Origin, entry.ExpeditionId, entry.Amount));
        }

        return canonical.ToArray();
    }

    public bool Equals(AuthoritativeRaidAdmissionTicket other) =>
        string.Equals(RawTicket, other.RawTicket, StringComparison.Ordinal) &&
        ProfileId.Equals(other.ProfileId) &&
        RaidCode.Equals(other.RaidCode) &&
        string.Equals(ReservationId, other.ReservationId, StringComparison.Ordinal);

    public override bool Equals(object obj) =>
        obj is AuthoritativeRaidAdmissionTicket other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(RawTicket, ProfileId, RaidCode, ReservationId);

    public static bool operator ==(AuthoritativeRaidAdmissionTicket left, AuthoritativeRaidAdmissionTicket right) => left.Equals(right);
    public static bool operator !=(AuthoritativeRaidAdmissionTicket left, AuthoritativeRaidAdmissionTicket right) => !left.Equals(right);

    public override string ToString() => $"[AuthoritativeRaidAdmissionTicket Profile={ProfileId.Value} RaidCode={RaidCode.Value} Res={ReservationId} Level={Level}]";
}
