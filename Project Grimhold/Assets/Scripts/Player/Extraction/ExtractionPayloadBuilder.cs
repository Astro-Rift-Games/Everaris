using System.Collections.Generic;

/// <summary>
/// Builds the extraction stash items and prepared equipment from the wire arrays shared by the State
/// Authority publish and the Input Authority local commit, so both sides derive the same unit set
/// (ItemInstanceArchitecture sections 6.3 and 6.4, ExtractionArchitecture "Socketed units in the extraction commit").
///
/// No equipment ever stacks (TASK-344 S13): every equipment piece, plain ones included, is one staged unit with its own
/// catalog index and two-word <see cref="EquipmentUnitNetworkData"/> record, and the nine equipment slots carry one record
/// each. Only non-equipment travels as aggregates. The extraction is two reliable RPCs that Input Authority pairs on the
/// result sequence (<see cref="TryPair"/>) without assuming an arrival order; nothing is built from a lone or disagreeing half.
/// </summary>
internal static class ExtractionPayloadBuilder
{
    /// <summary>One slot per Equipment slot, the Necklace included (US-95); a peer with another count is a different build.</summary>
    internal const int SlotCount = EquipmentSlotRules.SlotCount;

    /// <summary>Two Fusion words per equipment slot, in <see cref="SlotOrder"/> order.</summary>
    internal const int SlotWordCount = SlotCount * 2;

    internal const int WordsPerUnit = 2;

    /// <summary>One backpack slot per staged unit, and the non-equipment types share the same thirty slots.</summary>
    internal const int MaxStagedUnits = PlayerLootReceiver.PhysicalSlotCount;

    /// <summary>Order of the prepared-equipment slot indices and slot records carried by the RPCs.</summary>
    internal static readonly EquipmentSlot[] SlotOrder =
    {
        EquipmentSlot.WeaponSetAMainHand, EquipmentSlot.WeaponSetBMainHand, EquipmentSlot.Helmet,
        EquipmentSlot.Armor, EquipmentSlot.Gloves, EquipmentSlot.Boots,
        EquipmentSlot.WeaponSetAOffHand, EquipmentSlot.WeaponSetBOffHand, EquipmentSlot.Necklace
    };

    /// <summary>The unit-staging half: every backpack equipment unit and the nine slot records.</summary>
    internal readonly struct StagedHalf
    {
        internal StagedHalf(int resultSequence, int[] unitIndices, int[] unitWords, int[] slotWords)
        {
            ResultSequence = resultSequence;
            UnitIndices = unitIndices;
            UnitWords = unitWords;
            SlotWords = slotWords;
        }

        internal int ResultSequence { get; }
        internal int[] UnitIndices { get; }
        internal int[] UnitWords { get; }
        internal int[] SlotWords { get; }
    }

    /// <summary>The commit half: the non-equipment aggregates, the slot catalog indices, and the count and digest of the stage.</summary>
    internal readonly struct CommitHalf
    {
        internal CommitHalf(
            int resultSequence, int[] aggregateIndices, int[] aggregateAmounts, int[] slotIndices, int stagedUnitCount, int stagedDigest)
        {
            ResultSequence = resultSequence;
            AggregateIndices = aggregateIndices;
            AggregateAmounts = aggregateAmounts;
            SlotIndices = slotIndices;
            StagedUnitCount = stagedUnitCount;
            StagedDigest = stagedDigest;
        }

        internal int ResultSequence { get; }
        internal int[] AggregateIndices { get; }
        internal int[] AggregateAmounts { get; }
        internal int[] SlotIndices { get; }
        internal int StagedUnitCount { get; }
        internal int StagedDigest { get; }
    }

    internal enum PairOutcome
    {
        /// <summary>One half has not arrived. Nothing is built and nothing fails: the retry re-dispatches both halves.</summary>
        Incomplete,

        /// <summary>The halves disagree or a unit cannot be represented. Nothing is built, nothing is committed.</summary>
        Rejected,

        /// <summary>Both halves agree and every unit decodes.</summary>
        Paired
    }

    /// <summary>
    /// Pairs the two halves of one extraction. A missing half is <see cref="PairOutcome.Incomplete"/> (named in
    /// <paramref name="error"/>), a disagreement is <see cref="PairOutcome.Rejected"/>, and only a complete, consistent pair builds
    /// the items and the prepared equipment. Never builds a partial result.
    /// </summary>
    internal static PairOutcome TryPair(
        StagedHalf? stage,
        CommitHalf? commit,
        LootDefinitionCatalog catalog,
        out List<StashItem> items,
        out PreparedEquipmentLoadout prepared,
        out string error)
    {
        items = null;
        prepared = default;
        if (!stage.HasValue)
        {
            error = "The unit stage for this extraction has not arrived.";
            return PairOutcome.Incomplete;
        }

        if (!commit.HasValue)
        {
            error = "The commit half for this extraction has not arrived.";
            return PairOutcome.Incomplete;
        }

        StagedHalf staged = stage.Value;
        CommitHalf committed = commit.Value;
        if (catalog == null)
        {
            error = "The loot catalog is unavailable.";
            return PairOutcome.Rejected;
        }

        if (staged.ResultSequence != committed.ResultSequence)
        {
            error = $"The unit stage (result sequence {staged.ResultSequence}) and the commit (result sequence {committed.ResultSequence}) disagree on the result sequence.";
            return PairOutcome.Rejected;
        }

        if (!IsStageShapeValid(staged, out error)) return PairOutcome.Rejected;
        if (committed.SlotIndices == null || committed.SlotIndices.Length != SlotCount ||
            committed.AggregateIndices == null || committed.AggregateAmounts == null ||
            committed.AggregateIndices.Length != committed.AggregateAmounts.Length)
        {
            error = "The commit half is malformed.";
            return PairOutcome.Rejected;
        }

        if (committed.StagedUnitCount != staged.UnitIndices.Length)
        {
            error = $"The commit names {committed.StagedUnitCount} staged units but the stage holds {staged.UnitIndices.Length}: unit count mismatch.";
            return PairOutcome.Rejected;
        }

        if (committed.AggregateIndices.Length + staged.UnitIndices.Length > MaxStagedUnits)
        {
            error = $"Staged units and non-equipment types share {MaxStagedUnits} backpack slots.";
            return PairOutcome.Rejected;
        }

        if (committed.StagedDigest != ComputeDigest(
                staged.ResultSequence, staged.UnitIndices, staged.UnitWords, committed.SlotIndices, staged.SlotWords))
        {
            error = "The staged units do not match the digest of the commit.";
            return PairOutcome.Rejected;
        }

        if (!TryBuildItems(catalog, committed.AggregateIndices, committed.AggregateAmounts, staged.UnitIndices, staged.UnitWords,
                out items) ||
            !TryBuildPrepared(catalog, committed.SlotIndices, staged.SlotWords, out prepared))
        {
            items = null;
            prepared = default;
            error = "A staged unit or slot record does not decode for its template, or a slot record names an empty slot.";
            return PairOutcome.Rejected;
        }

        error = null;
        return PairOutcome.Paired;
    }

    /// <summary>Whether the arrays of one stage have the exact lengths the slot counts allow (the check Input Authority runs on arrival).</summary>
    internal static bool IsStageShapeValid(in StagedHalf stage, out string error)
    {
        error = null;
        if (stage.UnitIndices == null || stage.UnitWords == null || stage.SlotWords == null ||
            stage.UnitIndices.Length > MaxStagedUnits ||
            stage.UnitWords.Length != stage.UnitIndices.Length * WordsPerUnit ||
            stage.SlotWords.Length != SlotWordCount)
        {
            error = $"The unit stage is malformed: at most {MaxStagedUnits} units with {WordsPerUnit} words each and {SlotWordCount} slot words.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// A 32-bit FNV-1a hash of everything the stage carries plus the slot catalog indices of the commit, so a commit can only
    /// pair with the stage it was built from. It is an integrity check between two RPCs, not a security boundary.
    /// </summary>
    internal static int ComputeDigest(int resultSequence, int[] unitIndices, int[] unitWords, int[] slotIndices, int[] slotWords)
    {
        unchecked
        {
            uint hash = 2166136261;
            hash = Mix(hash, resultSequence);
            hash = MixAll(hash, unitIndices);
            hash = MixAll(hash, unitWords);
            hash = MixAll(hash, slotIndices);
            hash = MixAll(hash, slotWords);
            return (int)hash;
        }
    }

    private static uint MixAll(uint hash, int[] values)
    {
        // The length goes first so that moving a value across two adjacent arrays changes the digest.
        hash = Mix(hash, values?.Length ?? -1);
        if (values == null) return hash;
        for (int i = 0; i < values.Length; i++) hash = Mix(hash, values[i]);
        return hash;
    }

    private static uint Mix(uint hash, int value)
    {
        unchecked
        {
            uint bits = (uint)value;
            for (int shift = 0; shift < 32; shift += 8) hash = (hash ^ ((bits >> shift) & 0xFF)) * 16777619;
            return hash;
        }
    }

    /// <param name="aggregateIndices">Non-equipment items only: a catalog index of an equipment template is rejected.</param>
    /// <param name="unitIndices">One catalog index per staged equipment unit.</param>
    /// <param name="unitWords">Two record words per staged unit; the all-zero record is a plain unit.</param>
    internal static bool TryBuildItems(
        LootDefinitionCatalog catalog,
        int[] aggregateIndices,
        int[] aggregateAmounts,
        int[] unitIndices,
        int[] unitWords,
        out List<StashItem> items,
        string expeditionId = null,
        string origin = null,
        int[] aggregateDungeonAmounts = null,
        ProvenanceStack[][] aggregateProvenance = null)
    {
        items = new List<StashItem>();
        if (catalog == null || aggregateIndices == null || aggregateAmounts == null || unitIndices == null || unitWords == null ||
            aggregateIndices.Length != aggregateAmounts.Length || unitWords.Length != unitIndices.Length * WordsPerUnit ||
            (aggregateDungeonAmounts != null && aggregateDungeonAmounts.Length != aggregateIndices.Length) ||
            (aggregateProvenance != null && aggregateProvenance.Length != aggregateIndices.Length))
        {
            items = null;
            return false;
        }

        for (int unit = 0; unit < unitIndices.Length; unit++)
        {
            if (!catalog.TryGetByIndex(unitIndices[unit], out LootDefinition definition) || !EquipmentInstance.IsEquipment(definition) ||
                !TryResolveUnit(catalog, definition, EquipmentUnitNetworkData.FromWords(unitWords[unit * 2], unitWords[unit * 2 + 1]),
                    out EquipmentInstance instance))
            {
                items = null;
                return false;
            }

            // Equipment units are instances: they never carry provenance, locally or on the wire.
            items.Add(new StashItem(definition.LootId, 1, -1, instance));
        }

        for (int entry = 0; entry < aggregateIndices.Length; entry++)
        {
            if (!catalog.TryGetByIndex(aggregateIndices[entry], out LootDefinition definition) || definition == null ||
                aggregateAmounts[entry] <= 0 || EquipmentInstance.IsEquipment(definition))
            {
                items = null;
                return false;
            }

            if (definition.GemDefinition != null)
            {
                // A gem never carries provenance: the backend rejects it on the result item and issues the gem instance itself, so a
                // carried and a looted gem travel as one plain stack exactly as before provenance existed.
                items.Add(new StashItem(definition.LootId, aggregateAmounts[entry], -1));
            }
            else if (aggregateProvenance != null)
            {
                // The resolved split (Raid Dungeon, carried-in provenance, Town): every stack keeps its own expedition and the
                // stacks must add up to the aggregate exactly, so a unit is never created, lost or relabeled.
                ProvenanceStack[] stacks = aggregateProvenance[entry];
                long sum = 0;
                if (stacks != null)
                {
                    foreach (ProvenanceStack stack in stacks) sum += stack.Amount;
                }

                if (stacks == null || stacks.Length == 0 || sum != aggregateAmounts[entry])
                {
                    items = null;
                    return false;
                }

                foreach (ProvenanceStack stack in stacks)
                {
                    if (stack.Amount <= 0)
                    {
                        items = null;
                        return false;
                    }

                    bool dungeon = ItemProvenance.IsDungeon(stack.Origin);
                    string stackExpedition = dungeon
                        ? (string.IsNullOrEmpty(stack.ExpeditionId) ? expeditionId : stack.ExpeditionId)
                        : string.Empty;
                    items.Add(new StashItem(definition.LootId, stack.Amount, -1, null, stackExpedition,
                        dungeon ? ItemProvenance.DungeonToken : ItemProvenance.TownToken));
                }
            }
            else if (aggregateDungeonAmounts != null)
            {
                int dungeonAmount = aggregateDungeonAmounts[entry];
                int totalAmount = aggregateAmounts[entry];
                if (dungeonAmount < 0 || dungeonAmount > totalAmount)
                {
                    items = null;
                    return false;
                }

                if (dungeonAmount > 0)
                {
                    items.Add(new StashItem(definition.LootId, dungeonAmount, -1, null, expeditionId, ItemProvenance.DungeonToken));
                }

                int townAmount = totalAmount - dungeonAmount;
                if (townAmount > 0)
                {
                    items.Add(new StashItem(definition.LootId, townAmount, -1, null, string.Empty, ItemProvenance.TownToken));
                }
            }
            else if (ItemProvenance.IsDungeon(origin))
            {
                // An explicit caller-declared Dungeon origin is the only way to label a whole aggregate Dungeon.
                items.Add(new StashItem(definition.LootId, aggregateAmounts[entry], -1, null, expeditionId, ItemProvenance.DungeonToken));
            }
            else
            {
                // Fail closed: when the split could not be resolved nothing is labeled Dungeon.
                items.Add(new StashItem(definition.LootId, aggregateAmounts[entry], -1, null, string.Empty, ItemProvenance.TownToken));
            }
        }

        return true;
    }

    /// <param name="slotIndices">Catalog index or -1 per slot, in <see cref="SlotOrder"/> order.</param>
    /// <param name="slotWords">Two record words per slot, in <see cref="SlotOrder"/> order; non-zero only for an occupied slot.</param>
    internal static bool TryBuildPrepared(
        LootDefinitionCatalog catalog,
        int[] slotIndices,
        int[] slotWords,
        out PreparedEquipmentLoadout prepared)
    {
        prepared = default;
        if (catalog == null || slotIndices == null || slotIndices.Length != SlotCount ||
            slotWords == null || slotWords.Length != SlotWordCount)
        {
            return false;
        }

        var ids = new LootId[SlotCount];
        var instances = new EquipmentInstance[SlotCount];
        for (int slot = 0; slot < SlotCount; slot++)
        {
            var record = EquipmentUnitNetworkData.FromWords(slotWords[slot * 2], slotWords[slot * 2 + 1]);
            if (slotIndices[slot] < 0)
            {
                if (!record.IsEmpty)
                {
                    return false;
                }

                continue;
            }

            if (!catalog.TryGetByIndex(slotIndices[slot], out LootDefinition definition) || !EquipmentInstance.IsEquipment(definition) ||
                !TryResolveUnit(catalog, definition, record, out EquipmentInstance instance))
            {
                return false;
            }

            ids[slot] = definition.LootId;
            instances[slot] = instance;
        }

        // Prepared slots are listed in SlotOrder; the loadout constructor takes them in its own order, as before. The necklace is
        // the trailing optional pair.
        prepared = new PreparedEquipmentLoadout(
            ids[0], ids[1], ids[2], ids[3], ids[4], ids[5], ids[6], ids[7],
            instances[0], instances[1], instances[2], instances[3], instances[4], instances[5], instances[6], instances[7],
            necklace: ids[8], necklaceInstance: instances[8]);
        return true;
    }

    /// <summary>
    /// The unit a record describes, by kind (weapon scaling and sockets, shield sockets, armor level and sockets). A zero record
    /// is a plain unit and resolves to a null instance, exactly as a plain item was extracted before. Never clamps: a record that
    /// does not decode for its template fails.
    /// </summary>
    private static bool TryResolveUnit(
        LootDefinitionCatalog catalog,
        LootDefinition definition,
        in EquipmentUnitNetworkData record,
        out EquipmentInstance instance)
    {
        instance = null;
        if (record.IsEmpty) return true;
        if (definition.Category == LootCategory.Weapon)
        {
            if (definition.WeaponDefinition == null ||
                !record.TryResolveWeapon(definition.WeaponDefinition.NaturalScalingAttribute, catalog,
                    out WeaponInstanceModifiers modifiers, out _) ||
                modifiers.HasImbue && !GemImbuingRules.IsEligible(definition))
            {
                return false;
            }

            instance = new EquipmentInstance(null, modifiers);
            return true;
        }

        if (!GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind) ||
            !record.TryResolve(kind, catalog, out GemSocketSet sockets, out int armorLevel, out EquipmentImbue imbue, out _))
        {
            return false;
        }

        // Ineligible pieces (for example a training weapon) never carry an imbuing; the record alone cannot tell, the template can.
        if (imbue.IsPresent && !GemImbuingRules.IsEligible(definition)) return false;
        try
        {
            // The kind comes from the template: an imbued shield or necklace without sockets is written { imbue }, armor { upgradeLevel, imbue }.
            instance = new EquipmentInstance(null, null, armorLevel, sockets, imbue, sockets.Count > 0 ? null : kind);
            return true;
        }
        catch (System.ArgumentException)
        {
            // A record the decode accepted but the instance refuses (for example a level on a shield): rejected, never repaired.
            return false;
        }
    }

    /// <summary>
    /// Owner below the schema that can hold the piece. The two socket forms, any gem socket on a non-weapon piece and a weapon with
    /// more than <see cref="WeaponInstanceModifiers.MaxGemSocketCount"/> sockets, need an owner on schema 5 (ItemInstanceArchitecture
    /// 4.8); an elemental imbuing needs schema 6 (TASK-348). The old forms (a plain piece, a leveled piece without sockets as
    /// <c>{ upgradeLevel }</c>, a weapon with up to two sockets) are valid on schema 3 and 4. Input Authority applies this before
    /// its local commit, so an owner that cannot hold the piece is rejected explicitly instead of writing a save its own schema
    /// cannot read back.
    /// </summary>
    internal static bool TryRequireOwnerSchema(
        IReadOnlyList<StashItem> items, in PreparedEquipmentLoadout prepared, int inventorySchemaVersion, out string error)
    {
        error = null;
        if (inventorySchemaVersion >= ApplicationStashServiceBootstrapper.ImbueSchemaVersion) return true;
        if (items != null)
        {
            for (int index = 0; index < items.Count; index++)
            {
                if (NeedsNewerSchema(items[index].Instance, items[index].LootId, inventorySchemaVersion, out error)) return false;
            }
        }

        foreach (EquipmentSlot slot in SlotOrder)
        {
            if (NeedsNewerSchema(prepared.GetInstance(slot), prepared.Get(slot), inventorySchemaVersion, out error)) return false;
        }

        return true;
    }

    private static bool NeedsNewerSchema(EquipmentInstance instance, LootId lootId, int inventorySchemaVersion, out string error)
    {
        error = null;
        if (instance == null) return false;
        if (instance.HasImbue)
        {
            error = $"The extracted '{lootId.Value}' carries an elemental imbuing, which needs inventory schema " +
                $"{ApplicationStashServiceBootstrapper.ImbueSchemaVersion}; this profile is on an older schema.";
            return true;
        }

        return inventorySchemaVersion < ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion &&
            NeedsSocketSchema(instance, lootId, out error);
    }

    private static bool NeedsSocketSchema(EquipmentInstance instance, LootId lootId, out string error)
    {
        error = null;
        if (instance == null) return false;
        bool socketedNonWeapon = instance.GemSockets.Count > 0;
        bool extendedWeapon = instance.Modifiers.HasValue &&
            instance.Modifiers.Value.GemSocketCount > WeaponInstanceModifiers.MaxGemSocketCount;
        if (!socketedNonWeapon && !extendedWeapon) return false;
        error = $"The extracted '{lootId.Value}' carries {instance.GemSocketCount} gem sockets, which need inventory schema " +
            $"{ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion}; this profile is on an older schema.";
        return true;
    }
}
