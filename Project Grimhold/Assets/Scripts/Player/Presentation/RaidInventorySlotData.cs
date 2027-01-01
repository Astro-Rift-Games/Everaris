using UnityEngine;

/// <summary>
/// Immutable visual data for one raid-inventory slot.
/// It is a disposable presentation value and never owns gameplay state.
/// </summary>
public readonly struct RaidInventorySlotData
{
    public bool IsOccupied { get; }
    public LootId LootId { get; }
    public Sprite Icon { get; }
    public string DisplayName { get; }
    public int Amount { get; }
    // True only for a resolved definition that cannot stack (StackMax 1); an unresolved one keeps showing its count.
    private readonly bool _isUnstackable;
    /// <summary>
    /// Whether the cell draws the "× N" count. A single unit of an item that cannot stack has no count to show; a stackable
    /// item shows it also for one unit, and a count above one is never hidden.
    /// </summary>
    public bool ShowsAmount => IsOccupied && (!_isUnstackable || Amount > 1);
    public bool UsesFallback { get; }
    public EquipmentTooltipPresentation Tooltip { get; }
    /// <summary>Town equipment instance, or an ID-less Raid weapon unit carrying its modifiers.</summary>
    public EquipmentInstance Instance { get; }
    // Nullable backing keeps default(struct) unaddressed without offsetting opaque revision tokens.
    private readonly int? _sourceInventorySlotIndex;
    private readonly int? _expectedInventoryRevision;
    public int SourceInventorySlotIndex => _sourceInventorySlotIndex ?? -1;
    public int ExpectedInventoryRevision => _expectedInventoryRevision ?? -1;
    public RaidLootOrigin? Origin { get; }
    public bool HasInventorySlotAddress => SourceInventorySlotIndex != -1 || ExpectedInventoryRevision != -1;
    // Container equipment unit address, guarded by the unit's observed two-word record.
    private readonly int? _sourceUnitIndex;
    public int SourceUnitIndex => _sourceUnitIndex ?? -1;
    public EquipmentUnitNetworkData SourceUnitRecord { get; }
    public bool HasSourceUnitAddress => SourceUnitIndex != -1;

    /// <summary>
    /// What the cell shows about the item instance (sockets, imbuing, weapon grade, armor level), decoded once when the cell is
    /// built. Presentation only: <see cref="EquipmentEnhancementState.None"/> for plain items, non-equipment, empty cells and
    /// records that cannot be decoded.
    /// </summary>
    public EquipmentEnhancementState Enhancement { get; }

    /// <summary>Catalog classification of the unit, or None when its definition is unresolved.</summary>
    public LootCategory Category { get; }
    public WeaponHandedness WeaponHandedness { get; }
    public bool HasWeaponDefinition { get; }

    private RaidInventorySlotData(
        bool isOccupied,
        LootId lootId,
        Sprite icon,
        string displayName,
        int amount,
        bool usesFallback,
        EquipmentTooltipPresentation tooltip,
        LootCategory category,
        WeaponHandedness weaponHandedness,
        bool hasWeaponDefinition,
        int sourceInventorySlotIndex = -1,
        int expectedInventoryRevision = -1,
        RaidLootOrigin? origin = null,
        EquipmentInstance instance = null,
        int sourceUnitIndex = -1,
        EquipmentUnitNetworkData sourceUnitRecord = default,
        EquipmentEnhancementState enhancement = default,
        bool isUnstackable = false)
    {
        _sourceUnitIndex = sourceUnitIndex;
        SourceUnitRecord = sourceUnitRecord;
        Enhancement = enhancement;
        _isUnstackable = isUnstackable;
        IsOccupied = isOccupied;
        LootId = lootId;
        Icon = icon;
        DisplayName = displayName;
        Amount = amount;
        UsesFallback = usesFallback;
        Tooltip = tooltip;
        Instance = instance;
        Category = category;
        WeaponHandedness = weaponHandedness;
        HasWeaponDefinition = hasWeaponDefinition;
        _sourceInventorySlotIndex = sourceInventorySlotIndex;
        _expectedInventoryRevision = expectedInventoryRevision;
        Origin = origin;
    }

    public static RaidInventorySlotData Empty => default;

    /// <summary>Copies visual text without changing identity, quantity or definition metadata.</summary>
    public RaidInventorySlotData WithDisplayName(string displayName) => new(
        IsOccupied, LootId, Icon, displayName, Amount, UsesFallback, Tooltip,
        Category, WeaponHandedness, HasWeaponDefinition,
        SourceInventorySlotIndex, ExpectedInventoryRevision, Origin, Instance, SourceUnitIndex, SourceUnitRecord, Enhancement,
        _isUnstackable);

    /// <summary>
    /// The piece equipped in a Raid slot, decoded from the replicated unit <paramref name="record"/> of that slot. Its tooltip is
    /// therefore the one the same unit shows in the Inventory.
    /// </summary>
    public static RaidInventorySlotData CreateEquipped(LootEntry entry, LootDefinition definition, EquipmentUnitNetworkData record,
        CharacterAttributeState? attributes, LootDefinitionCatalog catalog, GemEffectTable gemEffects)
    {
        RaidInventorySlotData data = Create(entry, definition, null, ResolveRaidInstance(definition, record, catalog),
            attributes, catalog, gemEffects);
        EquipmentEnhancementState enhancement = DecodeEnhancement(in record, definition, catalog);
        return new RaidInventorySlotData(data.IsOccupied, data.LootId, data.Icon, data.DisplayName, data.Amount, data.UsesFallback,
            WithStats(data, definition, attributes, in enhancement), data.Category, data.WeaponHandedness, data.HasWeaponDefinition,
            instance: data.Instance, enhancement: enhancement, isUnstackable: data._isUnstackable);
    }

    private static EquipmentTooltipPresentation WithStats(in RaidInventorySlotData data, LootDefinition definition,
        CharacterAttributeState? attributes, in EquipmentEnhancementState enhancement) =>
        data.Tooltip.WithStats(EquipmentStatSheetFactory.Create(definition, data.Instance?.Modifiers, attributes,
            enhancement.ArmorUpgradeLevel, enhancement.SocketCount));

    public static RaidInventorySlotData EmptyInventorySlot(int index, int revision) =>
        LootTransferRequest.IsValidInventorySlotAddress(index, revision)
            ? new RaidInventorySlotData(false, default, null, null, 0, false, default,
                LootCategory.None, WeaponHandedness.OneHanded, false, index, revision)
            : Empty;

    public static RaidInventorySlotData CreateInventorySlot(
        LootEntry entry, LootDefinition definition, Sprite placeholder,
        int index, int revision, RaidLootOrigin origin,
        EquipmentUnitNetworkData modifiers = default,
        CharacterAttributeState? attributes = null, LootDefinitionCatalog catalog = null,
        GemEffectTable gemEffects = null)
    {
        if (!entry.IsValid || !origin.IsValid || !LootTransferRequest.IsValidInventorySlotAddress(index, revision))
            return Empty;
        RaidInventorySlotData data = Create(entry, definition, placeholder,
            ResolveRaidInstance(definition, modifiers, catalog), attributes, catalog, gemEffects);
        EquipmentEnhancementState enhancement = DecodeEnhancement(in modifiers, definition, catalog);
        return new RaidInventorySlotData(data.IsOccupied, data.LootId, data.Icon, data.DisplayName,
            data.Amount, data.UsesFallback, WithStats(data, definition, attributes, in enhancement), data.Category, data.WeaponHandedness,
            data.HasWeaponDefinition, index, revision, origin, data.Instance,
            sourceUnitRecord: modifiers, enhancement: enhancement,
            isUnstackable: data._isUnstackable);
    }

    /// <summary>
    /// One container equipment unit cell (ItemInstanceArchitecture section 6.4), addressed by its unit position and its
    /// observed two-word record. Every equipment piece of a container has its own cell, plain ones included; a modified
    /// weapon shows its own instance tooltip.
    /// </summary>
    public static RaidInventorySlotData CreateContainerUnit(
        LootDefinition definition, Sprite placeholder, int unitIndex, EquipmentUnitNetworkData record,
        CharacterAttributeState? attributes, LootDefinitionCatalog catalog)
    {
        if (definition == null || !LootTransferRequest.IsValidSourceUnitAddress(unitIndex)) return Empty;
        RaidInventorySlotData data = Create(new LootEntry(definition.LootId, 1), definition, placeholder,
            ResolveRaidInstance(definition, record, catalog), attributes, catalog);
        EquipmentEnhancementState enhancement = DecodeEnhancement(in record, definition, catalog);
        return new RaidInventorySlotData(data.IsOccupied, data.LootId, data.Icon, data.DisplayName,
            data.Amount, data.UsesFallback, WithStats(data, definition, attributes, in enhancement), data.Category, data.WeaponHandedness,
            data.HasWeaponDefinition, instance: data.Instance, sourceUnitIndex: unitIndex,
            sourceUnitRecord: record, enhancement: enhancement,
            isUnstackable: data._isUnstackable);
    }

    /// <summary>
    /// The state of the piece a unit record describes. An undecodable record, a record without a catalog or a record of a
    /// definition that cannot carry one shows nothing: the cell must keep rendering and this runs on every refresh, so it never logs.
    /// </summary>
    private static EquipmentEnhancementState DecodeEnhancement(
        in EquipmentUnitNetworkData record, LootDefinition definition, LootDefinitionCatalog catalog)
    {
        if (record.IsEmpty || catalog == null) return EquipmentEnhancementState.None;
        return EquipmentEnhancementState.TryFrom(in record, definition, catalog, out EquipmentEnhancementState state, out _)
            ? state
            : EquipmentEnhancementState.None;
    }

    /// <summary>
    /// Plain units keep the definition tooltip; a modified weapon decodes an ID-less instance. A shield or armor record
    /// (sockets, level) is carried by the cell's unit but its tooltip waits for the socketing action (TASK-344 T6b).
    /// </summary>
    private static EquipmentInstance ResolveRaidInstance(LootDefinition definition,
        EquipmentUnitNetworkData modifiers, LootDefinitionCatalog catalog)
    {
        if (modifiers.IsEmpty || definition?.WeaponDefinition == null || catalog == null ||
            !modifiers.TryResolveWeapon(definition.WeaponDefinition.NaturalScalingAttribute, catalog,
                out WeaponInstanceModifiers decoded, out _))
            return null;
        return new EquipmentInstance(null, decoded);
    }

    public static RaidInventorySlotData Create(
        LootEntry entry,
        LootDefinition definition,
        Sprite placeholder,
        EquipmentInstance instance = null,
        CharacterAttributeState? attributes = null,
        LootDefinitionCatalog catalog = null,
        GemEffectTable gemEffects = null,
        GemInstance gem = default)
    {
        if (!entry.IsValid)
        {
            return Empty;
        }

        bool definitionMissing = definition == null;
        string displayName = definitionMissing
            ? entry.LootId.Value
            : definition.DisplayName;
        Sprite icon = definitionMissing || definition.Icon == null
            ? placeholder
            : definition.Icon;

        // Gem types need the catalog; without it the dots would lie, so nothing is shown.
        EquipmentEnhancementState enhancement = catalog == null
            ? EquipmentEnhancementState.None
            : EquipmentEnhancementState.From(instance, catalog);
        EquipmentStatSheet stats = EquipmentStatSheetFactory.Create(definition, instance?.Modifiers, attributes,
            enhancement.ArmorUpgradeLevel, enhancement.SocketCount);
        return new RaidInventorySlotData(
            true,
            entry.LootId,
            icon,
            displayName,
            entry.Amount,
            definitionMissing || definition.Icon == null,
            // A loose gem has no equipment instance: its own identity (Town only) carries the secondary effect of a Perfecta.
            (instance == null
                ? EquipmentTooltipPresentationBuilder.Build(definition, gem, gemEffects)
                : EquipmentTooltipPresentationBuilder.Build(definition, instance, attributes, catalog, gemEffects)).WithStats(stats),
            definitionMissing ? LootCategory.None : definition.Category,
            definition?.WeaponDefinition?.Handedness ?? WeaponHandedness.OneHanded,
            definition?.WeaponDefinition != null,
            instance: instance,
            enhancement: enhancement,
            isUnstackable: !definitionMissing && definition.StackMax <= 1);
    }
}
