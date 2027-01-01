using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Owns the eight authoritative Raid Equipment slots â€” two Weapon Sets plus Helmet, Armor,
/// Gloves and Boots â€” and derives combat from the active Set's replicated hands.
/// Armor slots hold Equipment state only and never reach the combat strategies.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-9)]
public sealed class PlayerWeaponEquipmentNetworkController : NetworkBehaviour, IEquipmentVisualSource, IEquippedUnitSource
{
    private enum EquipmentRequestKind : byte
    {
        Equip = 1,
        Unequip = 2,
        ContainerEquip = 3
    }

    private enum WeaponEligibilityFailure : byte
    {
        None = 0,
        InvalidDefinition = 1,
        AttributesUnavailable = 2,
        RequirementsNotMet = 3
    }

    [SerializeField] private LootDefinitionCatalog _lootCatalog;
    [SerializeField] private PlayerLootReceiver _lootReceiver;
    [SerializeField] private MonoBehaviour _characterSource;
    [SerializeField] private PlayerCombatNetworkController _combatController;
    [SerializeField] private MeleeAttack _meleeAttack;
    [SerializeField] private RangedAttack _rangedAttack;
    [SerializeField] private FusionProjectileSpawner _projectileSpawner;
    [SerializeField] private RaidAvatarParticipantLink _participantLink;

    [Tooltip("Shared Doc 25 section 8 gem effect values and caps. Required: the Raid maxima and the gem effect totals read it.")]
    [SerializeField] private GemEffectConfig _gemEffectConfig;

    [Networked] private int WeaponSetAMainHandCatalogIndexPlusOne { get; set; }
    [Networked] private int WeaponSetBMainHandCatalogIndexPlusOne { get; set; }
    [Networked] private int WeaponSetAOffHandCatalogIndexPlusOne { get; set; }
    [Networked] private int WeaponSetBOffHandCatalogIndexPlusOne { get; set; }
    [Networked] private int HelmetCatalogIndexPlusOne { get; set; }
    [Networked] private int ArmorCatalogIndexPlusOne { get; set; }
    [Networked] private int GlovesCatalogIndexPlusOne { get; set; }
    [Networked] private int BootsCatalogIndexPlusOne { get; set; }
    // The Necklace (US-95): the ninth, independent slot. State Authority writes it, Input Authority only expresses intent, proxies read.
    [Networked] private int NecklaceCatalogIndexPlusOne { get; set; }
    // One two-word unit record per Equipment slot (ItemInstanceArchitecture section 6.4): the four hands plus Helmet, Armor,
    // Gloves, Boots and the Necklace. SetCatalogIndexPlusOne clears the record; the operation that equips a unit writes its record
    // right after. CopyStateFrom restores them on Host Migration, and Spawned() never rebuilds them.
    [Networked] private EquipmentUnitNetworkData WeaponSetAMainHandModifiers { get; set; }
    [Networked] private EquipmentUnitNetworkData WeaponSetBMainHandModifiers { get; set; }
    [Networked] private EquipmentUnitNetworkData WeaponSetAOffHandModifiers { get; set; }
    [Networked] private EquipmentUnitNetworkData WeaponSetBOffHandModifiers { get; set; }
    [Networked] private EquipmentUnitNetworkData HelmetModifiers { get; set; }
    [Networked] private EquipmentUnitNetworkData ArmorModifiers { get; set; }
    [Networked] private EquipmentUnitNetworkData GlovesModifiers { get; set; }
    [Networked] private EquipmentUnitNetworkData BootsModifiers { get; set; }
    [Networked] private EquipmentUnitNetworkData NecklaceModifiers { get; set; }
    [Networked] private int ActiveWeaponSetSlotValue { get; set; }
    [Networked] private NetworkButtons PreviousButtons { get; set; }
    [Networked] public int EquipmentRevision { get; private set; }
    /// <summary>The catalog this controller encodes its unit records with; read-only view for presentation that decodes them.</summary>
    public LootDefinitionCatalog LootCatalog => _lootCatalog;

    private ICharacter _character;
    private PlayerRaidLootOriginState _raidOriginState;
    private NetworkMatchController _matchController;
    private PlayerAbilityRuntimeNetworkController _abilityRuntime;
    private bool _hasPendingAuthorityRequest;
    private EquipmentRequestKind _pendingRequestKind;
    private int _pendingCatalogIndex;
    private EquipmentSlot _pendingSlot;
    private int _pendingRequestSequence;
    private NetworkId _pendingContainerId;
    private int _pendingSourceInventorySlotIndex = -1;
    private int _pendingExpectedInventoryRevision = -1;
    private int _nextRequestSequence;
    private int _appliedSlot1 = int.MinValue;
    private int _appliedSlot2 = int.MinValue;
    private int _appliedOffHandA = int.MinValue;
    private int _appliedOffHandB = int.MinValue;
    private int _appliedActiveSlot = int.MinValue;
    private readonly EquipmentUnitNetworkData[] _appliedModifiers = new EquipmentUnitNetworkData[4];
    private int _appliedAttributeRevision = int.MinValue;
    private bool _initializedBeforeSpawn;
    private bool _reportedUnavailableWeaponAttributes;
    private WeaponDefinition _preparedWeapon;
    private EquipmentUnitNetworkData _preparedModifiers;
    private MonoBehaviour _preparedSource;
    private int _preparedAttributeRevision = int.MinValue;
    // The Rapidez bonus the prepared executor was resolved with: gems change with the active set without touching the weapon unit.
    private float _preparedAttackSpeedBonus;
    private readonly Queue<EquipmentOperationResult> _pendingPresentationResults = new();

    // Derived, never replicated: every peer rebuilds the totals from the replicated unit records (EquipmentRevision and the
    // active Weapon Set key the cache). Null when the configuration is invalid.
    private EquippedGemEffectProjection _gemEffects;
    private bool _gemEffectsResolved;
    private bool _reportedInvalidGemEffects;

    // Same rule for the elemental resistance of the imbued shield and armor pieces (TASK-348): derived from the replicated
    // unit records, cached by equipment revision and active Weapon Set, never replicated.
    private EquippedElementalResistanceProjection _elementalResistances;
    private bool _reportedInvalidElementalResistance;

    /// <summary>Every Equipment slot in a stable presentation order, owned by the slot rules.</summary>
    public static EquipmentSlot[] AllSlots => EquipmentSlotRules.AllSlots;

    /// <summary>
    /// Replicated state may only be read once Fusion has spawned the object. Presentation
    /// components run their own lifecycle callbacks while the prefab is still being instantiated,
    /// so every read-only query reports "no equipment" instead of throwing before that point.
    /// </summary>
    private bool IsEquipmentReadable => Object != null && Object.IsValid;

    public bool HasEquippedWeapon => HasAnyWeapon;
    public bool HasAnyWeapon => IsEquipmentReadable &&
        (HasValidWeaponInSet(WeaponSetSlot.SetA) || HasValidWeaponInSet(WeaponSetSlot.SetB));

    /// <summary>True while any of the nine Equipment slots still owns a unit.</summary>
    public bool HasAnyEquipment
    {
        get
        {
            if (!IsEquipmentReadable)
            {
                return false;
            }

            for (int index = 0; index < AllSlots.Length; index++)
            {
                if (GetCatalogIndexPlusOne(AllSlots[index]) > 0)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public WeaponSetSlot ActiveWeaponSetSlot =>
        IsEquipmentReadable && ActiveWeaponSetSlotValue >= (int)WeaponSetSlot.None &&
        ActiveWeaponSetSlotValue <= (int)WeaponSetSlot.SetB
            ? (WeaponSetSlot)ActiveWeaponSetSlotValue
            : WeaponSetSlot.None;
    public int ObservedEquipmentRevision => IsEquipmentReadable ? EquipmentRevision : 0;
    public bool IsOffHandBlocked(WeaponSetSlot set)
    {
        EquipmentSlot mainHand = EquipmentSlotRules.GetMainHandSlot(set);
        return mainHand != EquipmentSlot.None &&
            TryGetSlotDefinition(mainHand, out LootDefinition definition) &&
            definition?.WeaponDefinition?.Handedness == WeaponHandedness.TwoHanded;
    }
    public bool HasRequestInFlight { get; private set; }

    public event Action<EquipmentOperationResult> EquipRequestResolved;

    private void Awake() => CacheDependencies();

    public override void Spawned()
    {
        CacheDependencies();
        InitializeGemEffects();
        if (!ValidateEquipmentDependencies() || !ValidateWeaponDependencies())
        {
            return;
        }

        _matchController = Runner.GetComponent<NetworkMatchController>();
        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this) && !_initializedBeforeSpawn)
        {
            for (int index = 0; index < AllSlots.Length; index++)
            {
                SetCatalogIndexPlusOne(AllSlots[index], 0);
            }

            ActiveWeaponSetSlotValue = (int)WeaponSetSlot.None;
            _combatController.TryClearActiveAttack();
        }

        if (HasStateAuthority)
        {
            ApplyReplicatedActiveWeapon();
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority)
        {
            return;
        }

        if (HasReplicatedWeaponStateChanged())
        {
            ApplyReplicatedActiveWeapon();
        }

        ProcessWeaponSelectionInput();
        if (!_hasPendingAuthorityRequest)
        {
            return;
        }

        EquipmentRequestKind requestKind = _pendingRequestKind;
        int catalogIndex = _pendingCatalogIndex;
        EquipmentSlot slot = _pendingSlot;
        int requestSequence = _pendingRequestSequence;
        NetworkId containerId = _pendingContainerId;
        int sourceInventorySlotIndex = _pendingSourceInventorySlotIndex;
        int expectedInventoryRevision = _pendingExpectedInventoryRevision;
        _hasPendingAuthorityRequest = false;

        EquipmentOperationResult result = EquipmentOperationResult.InvalidRequest;
        if (HostMigrationLootGate.IsSuspended(Runner)) result = EquipmentOperationResult.PlayerUnavailable;
        else if (requestKind == EquipmentRequestKind.Equip)
        {
            result = sourceInventorySlotIndex == -1 && expectedInventoryRevision == -1
                ? TryEquipAuthority(catalogIndex, slot)
                : TryEquipAuthorityCore(catalogIndex, slot, sourceInventorySlotIndex, expectedInventoryRevision);
        }
        else if (requestKind == EquipmentRequestKind.Unequip) result = TryUnequipAuthority(slot);
        else if (requestKind == EquipmentRequestKind.ContainerEquip) result = TryContainerEquipAuthority(containerId, catalogIndex, slot);
        RPC_ConfirmRequest(requestSequence, (int)result);
    }

    public override void Render()
    {
        while (_pendingPresentationResults.Count > 0)
        {
            // Dequeue first: `?.` skips argument evaluation when nothing is subscribed.
            EquipmentOperationResult result = _pendingPresentationResults.Dequeue();
            EquipRequestResolved?.Invoke(result);
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        _pendingPresentationResults.Clear();
        HasRequestInFlight = false;
        _hasPendingAuthorityRequest = false;
        _reportedUnavailableWeaponAttributes = false;
    }

    /// <summary>
    /// Reports whether the destination slot this loot would target is currently free.
    /// Mirrors the authoritative slot resolution so the UI does not offer impossible intentions.
    /// </summary>
    public bool CanEquip(LootId lootId, EquipmentSlot slot)
    {
        return TryResolveTargetSlot(lootId, slot, out int catalogIndex, out LootDefinition definition) &&
            (definition.Category != LootCategory.Weapon ||
                TryResolveEligibleWeapon(catalogIndex, out _, out _, out _) ==
                WeaponEligibilityFailure.None);
    }

    public bool TryRequestEquip(LootId lootId, EquipmentSlot slot) =>
        TryRequestEquipCore(lootId, slot, -1, -1);

    public bool TryRequestEquip(LootId lootId, EquipmentSlot slot,
        int sourceInventorySlotIndex, int expectedInventoryRevision) =>
        LootTransferRequest.IsValidInventorySlotAddress(sourceInventorySlotIndex, expectedInventoryRevision) &&
        TryRequestEquipCore(lootId, slot, sourceInventorySlotIndex, expectedInventoryRevision);

    private bool TryRequestEquipCore(LootId lootId, EquipmentSlot slot,
        int sourceInventorySlotIndex, int expectedInventoryRevision)
    {
        if (!IsEquipmentReadable || !HasInputAuthority || HasRequestInFlight)
        {
            return false;
        }

        if (!TryResolveTargetSlot(lootId, slot, out int catalogIndex, out LootDefinition definition) ||
            definition.Category == LootCategory.Weapon &&
            TryResolveEligibleWeapon(catalogIndex, out _, out _, out _) !=
            WeaponEligibilityFailure.None)
        {
            return false;
        }

        return TrySendRequest(EquipmentRequestKind.Equip, catalogIndex, slot,
            sourceInventorySlotIndex, expectedInventoryRevision);
    }

    public bool TryRequestContainerEquip(EntityId containerId, LootId lootId, EquipmentSlot slot)
    {
        if (!IsEquipmentReadable || !HasInputAuthority || HasRequestInFlight) return false;

        if (!TryResolveTargetSlot(lootId, slot, out int catalogIndex, out LootDefinition definition) ||
            definition.Category == LootCategory.Weapon && TryResolveEligibleWeapon(catalogIndex, out _, out _, out _) != WeaponEligibilityFailure.None)
            return false;

        int requestSequence = ++_nextRequestSequence;
        NetworkId netId = new NetworkId { Raw = unchecked((uint)containerId.Value) };
        RpcInvokeInfo invokeInfo = RPC_RequestContainerEquipment(netId, catalogIndex, (int)slot, requestSequence);
        if (!WasAccepted(invokeInfo, HasStateAuthority)) return false;
        HasRequestInFlight = true;
        return true;
    }

    public bool TryRequestUnequip(EquipmentSlot slot)
    {
        if (!IsEquipmentReadable || !HasInputAuthority || HasRequestInFlight ||
            !EquipmentSlotRules.IsEquipmentSlot(slot) || !IsSlotOccupied(slot))
        {
            return false;
        }

        return TrySendRequest(EquipmentRequestKind.Unequip, -1, slot);
    }

    public bool TryRequestUnequip(WeaponSetSlot slot) =>
        TryRequestUnequip(EquipmentSlotRules.GetMainHandSlot(slot));

    public bool IsSlotOccupied(EquipmentSlot slot) => GetCatalogIndexPlusOne(slot) > 0;

    public bool IsSlotOccupied(WeaponSetSlot slot) =>
        IsSlotOccupied(EquipmentSlotRules.GetMainHandSlot(slot));

    public bool TryGetSlotLoot(EquipmentSlot slot, out LootEntry entry)
    {
        entry = default;
        if (!TryGetSlotDefinition(slot, out LootDefinition definition))
        {
            return false;
        }

        entry = new LootEntry(definition.LootId, 1);
        return true;
    }

    public bool TryGetSlotLoot(WeaponSetSlot slot, out LootEntry entry) =>
        TryGetSlotLoot(EquipmentSlotRules.GetMainHandSlot(slot), out entry);

    /// <summary>
    /// The combined effect of the conventional gems socketed in the equipped pieces that are active now (Doc 25 section 8):
    /// armor always, weapon and shield only for the active Weapon Set. Derived from the replicated unit records and cached by
    /// equipment revision and active set, so it is cheap to read every tick and identical on every peer. No equipment, or a
    /// controller that is not spawned yet, is <see cref="GemEffectTotals.None"/>. False, and an error logged once, when the
    /// gem effect configuration is missing or invalid or a record cannot be decoded; callers must not substitute a default.
    /// </summary>
    public bool TryGetGemEffects(out GemEffectTotals totals)
    {
        totals = GemEffectTotals.None;
        if (!IsEquipmentReadable)
        {
            return true;
        }

        // Other avatar components derive their statistics during their own Spawned, which can run before this one: resolve the
        // configuration on first use too, so the order of Spawned callbacks never decides whether the statistics resolve.
        if (!_gemEffectsResolved)
        {
            InitializeGemEffects();
        }

        if (_gemEffects == null)
        {
            return false;
        }

        if (_gemEffects.TryGet(this, _lootCatalog, EquipmentRevision, ActiveWeaponSetSlot, out totals, out string error))
        {
            _reportedInvalidGemEffects = false;
            return true;
        }

        if (!_reportedInvalidGemEffects)
        {
            Debug.LogError($"{nameof(PlayerWeaponEquipmentNetworkController)} could not project the gem effects. {error}", this);
            _reportedInvalidGemEffects = true;
        }

        return false;
    }

    /// <summary>
    /// The elemental resistance to <paramref name="element"/> of the imbued pieces that are active now (Doc 25 section 10): armor
    /// pieces always, a shield only for the active Weapon Set, combined multiplicatively and capped at 75%. Derived from the
    /// replicated unit records and cached by equipment revision and active set, so it is cheap to read on every hit and identical on
    /// every peer. No equipment, or a controller that is not spawned yet, is no resistance. False, and an error logged once, when a
    /// record cannot be read; the caller then applies no resistance layer rather than a default one, as it does for the gem protection.
    /// </summary>
    public bool TryGetElementalResistance(ImbueElement element, out float resistance)
    {
        resistance = 0f;
        if (!IsEquipmentReadable)
        {
            return true;
        }

        _elementalResistances ??= new EquippedElementalResistanceProjection();
        if (_elementalResistances.TryGet(this, EquipmentRevision, ActiveWeaponSetSlot,
                out ElementalResistanceSet resistances, out string error))
        {
            _reportedInvalidElementalResistance = false;
            resistance = resistances.Get(element);
            return true;
        }

        if (!_reportedInvalidElementalResistance)
        {
            Debug.LogError($"{nameof(PlayerWeaponEquipmentNetworkController)} could not project the elemental resistance. {error}", this);
            _reportedInvalidElementalResistance = true;
        }

        return false;
    }

    private void InitializeGemEffects()
    {
        _gemEffects = null;
        _gemEffectsResolved = true;
        _reportedInvalidGemEffects = false;
        if (!GemEffectConfig.TryResolveTable(_gemEffectConfig, out GemEffectTable table, out string error))
        {
            Debug.LogError($"{nameof(PlayerWeaponEquipmentNetworkController)} cannot apply gem effects. {error}", this);
            return;
        }

        _gemEffects = new EquippedGemEffectProjection(table);
    }

    /// <summary>Reads the two-word unit record of any of the nine Equipment slots (zero when empty or plain).</summary>
    public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record)
    {
        record = GetSlotModifiers(slot);
        return EquipmentSlotRules.IsEquipmentSlot(slot);
    }

    /// <summary>
    /// One-word view of <see cref="TryGetSlotRecord"/> for owners that still carry the weapon word (admission matcher,
    /// extraction until T6a-4 and T6a-5). False, with an empty word, when the record cannot be represented there: it never
    /// truncates and never reads a shield or armor record as weapon modifiers.
    /// </summary>
    public bool TryGetSlotModifiers(EquipmentSlot slot, out WeaponInstanceModifiersNetworkData modifiers)
    {
        modifiers = default;
        if (!TryGetSlotRecord(slot, out EquipmentUnitNetworkData record)) return false;
        if (record.IsEmpty) return true;
        return TryGetSlotDefinition(slot, out LootDefinition definition) &&
            GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind) &&
            WeaponInstanceModifiersNetworkData.TryFromUnit(record, kind, out modifiers, out _);
    }

    public bool TryGetSlotRaidOrigin(EquipmentSlot slot, out RaidLootOrigin origin)
    {
        origin = default;
        return IsSlotOccupied(slot) && _raidOriginState != null &&
            _raidOriginState.TryGetEquipmentOrigin(slot, out origin);
    }

    public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition)
    {
        definition = null;
        int catalogIndex = GetCatalogIndexPlusOne(slot) - 1;
        return catalogIndex >= 0 && _lootCatalog != null &&
            _lootCatalog.TryGetByIndex(catalogIndex, out definition) && definition != null;
    }

    public bool TryGetSlotDefinition(WeaponSetSlot slot, out LootDefinition definition) =>
        TryGetSlotDefinition(EquipmentSlotRules.GetMainHandSlot(slot), out definition);

    /// <summary>
    /// State Authority only (the Dungeon socket Altar, TASK-349 T2): rewrites the two-word unit record of one occupied Equipment
    /// slot, leaving its item, its Raid origin and every other slot untouched, and bumps <see cref="EquipmentRevision"/> so every
    /// derived total and the active weapon rebuild from the new record. It is a compare-and-set: the slot must still hold
    /// <paramref name="expectedCatalogIndex"/> with <paramref name="expectedRecord"/>, and <paramref name="newRecord"/> must be valid
    /// for that template, otherwise nothing changes. With <paramref name="commit"/> false it only reports whether the rewrite would
    /// be accepted, so a caller that also writes elsewhere can resolve every fallible step first and then commit both.
    /// </summary>
    internal bool TryRewriteSlotRecord(EquipmentSlot slot, int expectedCatalogIndex, in EquipmentUnitNetworkData expectedRecord,
        in EquipmentUnitNetworkData newRecord, bool commit = true)
    {
        if (!HasStateAuthority || !IsEquipmentReadable || _lootCatalog == null || expectedCatalogIndex < 0 ||
            !EquipmentSlotRules.IsEquipmentSlot(slot) || GetCatalogIndexPlusOne(slot) - 1 != expectedCatalogIndex ||
            !GetSlotModifiers(slot).Equals(expectedRecord) || !TryGetSlotDefinition(slot, out LootDefinition definition) ||
            !newRecord.TryValidateFor(definition, _lootCatalog, out _))
        {
            return false;
        }

        if (!commit) return true;
        // SetSlotModifiers alone: SetCatalogIndexPlusOne would clear the record it is meant to keep.
        SetSlotModifiers(slot, newRecord);
        EquipmentRevision++;
        return true;
    }

    /// <summary>Compatibility query whose result is always the active weapon.</summary>
    public bool TryGetEquippedLoot(out LootEntry entry) => TryGetSlotLoot(ActiveWeaponSetSlot, out entry);

    /// <summary>Returns the active Main Hand's deterministic catalog identity, or zero when empty.</summary>
    public int GetActiveWeaponCatalogIndexPlusOne() =>
        GetCatalogIndexPlusOne(EquipmentSlotRules.GetMainHandSlot(ActiveWeaponSetSlot));

    /// <summary>Resolves a confirmed attack's catalog identity independently of current Equipment.</summary>
    public bool TryGetWeaponByCatalogIndexPlusOne(int indexPlusOne, out LootDefinition definition)
    {
        definition = null;
        return indexPlusOne > 0 && _lootCatalog != null &&
            _lootCatalog.TryGetByIndex(indexPlusOne - 1, out definition) &&
            definition != null && definition.WeaponDefinition != null;
    }

    /// <summary>Resolves only the active weapon for combat and presentation consumers.</summary>
    public bool TryGetEquippedDefinition(out LootDefinition definition) =>
        TryGetSlotDefinition(ActiveWeaponSetSlot, out definition);

    /// <summary>Resolves a shield in either hand of the active set.</summary>
    public bool TryGetActiveShieldDefinition(out ShieldDefinition shieldDefinition) =>
        TryGetActiveShieldDefinition(false, out shieldDefinition) ||
        TryGetActiveShieldDefinition(true, out shieldDefinition);

    public bool TryGetActiveShieldDefinition(bool offHand, out ShieldDefinition shieldDefinition)
    {
        shieldDefinition = null;
        EquipmentSlot slot = GetActiveHandSlot(offHand);
        if (!TryGetSlotDefinition(slot, out LootDefinition definition) ||
            definition.Category != LootCategory.Shield || !EquipmentSlotRules.IsCompatible(definition, slot) ||
            IsOffHandBlocked(ActiveWeaponSetSlot)) return false;
        shieldDefinition = definition.ShieldDefinition;
        return true;
    }

    public EquipmentSlot GetActiveHandSlot(bool offHand) => offHand
        ? EquipmentSlotRules.GetOffHandSlot(ActiveWeaponSetSlot)
        : EquipmentSlotRules.GetMainHandSlot(ActiveWeaponSetSlot);

    public int GetWeaponCatalogIndexPlusOne(EquipmentSlot slot) =>
        TryGetSlotDefinition(slot, out LootDefinition definition) && definition.Category == LootCategory.Weapon
            ? GetCatalogIndexPlusOne(slot) : 0;

    public bool HasValidWeaponInSet(WeaponSetSlot set) => TryGetEligibleSetWeapon(set, out _);

    private bool TryGetEligibleSetWeapon(WeaponSetSlot set, out EquipmentSlot slot, bool preserveUnresolvedAttributes = false)
    {
        slot = EquipmentSlotRules.GetMainHandSlot(set);
        WeaponEligibilityFailure main = TryResolveEligibleWeapon(GetCatalogIndexPlusOne(slot) - 1, out _, out _, out _);
        if (main == WeaponEligibilityFailure.None || (preserveUnresolvedAttributes && main == WeaponEligibilityFailure.AttributesUnavailable)) return true;
        slot = EquipmentSlotRules.GetOffHandSlot(set);
        WeaponEligibilityFailure off = TryResolveEligibleWeapon(GetCatalogIndexPlusOne(slot) - 1, out _, out _, out _);
        return !IsOffHandBlocked(set) && (off == WeaponEligibilityFailure.None ||
            (preserveUnresolvedAttributes && off == WeaponEligibilityFailure.AttributesUnavailable));
    }

    /// <summary>Configures an existing executor for one active hand, never mutating replicated selection or timers.</summary>
    public bool TryPrepareAttack(EquipmentSlot slot, out IAttack attack, out WeaponDefinition weapon)
    {
        attack = null;
        weapon = null;
        if (!HasStateAuthority || EquipmentSlotRules.GetWeaponSet(slot) != ActiveWeaponSetSlot ||
            !EquipmentSlotRules.IsHandSlot(slot) ||
            (EquipmentSlotRules.IsOffHandSlot(slot) && IsOffHandBlocked(ActiveWeaponSetSlot)) ||
            TryResolveEligibleWeapon(GetCatalogIndexPlusOne(slot) - 1, out LootDefinition loot,
                out AttackConfig config, out CharacterAttributeState attributes) != WeaponEligibilityFailure.None) return false;
        // An invalid gem configuration was already reported once; the attack is refused rather than run with a default interval.
        if (!TryGetGemEffects(out GemEffectTotals gemEffects)) return false;
        int revision = _participantLink != null && _participantLink.TryGetCharacterAttributeRevision(out int value)
            ? value : int.MinValue;
        MonoBehaviour source = _preparedSource;
        EquipmentUnitNetworkData modifiers = GetSlotModifiers(slot);
        if (_preparedWeapon != loot.WeaponDefinition || !_preparedModifiers.Equals(modifiers) ||
            _preparedAttributeRevision != revision || _preparedAttackSpeedBonus != gemEffects.AttackSpeedBonus || source == null)
            if (!TryConfigureStrategy(loot.WeaponDefinition, modifiers, config, attributes, out source)) return false;
        attack = source as IAttack;
        weapon = loot.WeaponDefinition;
        return attack != null;
    }

    /// <summary>
    /// Initializes all Equipment slots from compact references into an already initialized admission inventory.
    /// Validation completes before either Inventory or Equipment is mutated.
    /// </summary>
    public bool TryInitializePreparedEquipment(
        IReadOnlyList<LootEntry> reservedLoadout,
        IReadOnlyList<int> entryIndicesPlusOne,
        WeaponSetSlot activeWeaponSet,
        out string error)
    {
        error = null;
        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        CacheDependencies();
        if (!HasStateAuthority || reservedLoadout == null || _lootReceiver == null || _lootCatalog == null)
        {
            error = "Prepared equipment initialization requires State Authority and loadout dependencies.";
            return false;
        }

        if (_participantLink == null ||
            !_participantLink.TryGetCharacterAttributeState(out CharacterAttributeState attributes))
        {
            error = "Prepared equipment initialization requires admitted character attributes.";
            return false;
        }

        if (entryIndicesPlusOne == null || entryIndicesPlusOne.Count != slots.Length)
        {
            error = "Prepared equipment references are missing.";
            return false;
        }

        var catalogIndices = new int[slots.Length];
        var slotModifiers = new EquipmentUnitNetworkData[slots.Length];
        for (int index = 0; index < slots.Length; index++)
        {
            if (!TryResolveAdmissionSlot(
                    reservedLoadout,
                    entryIndicesPlusOne[index],
                    slots[index],
                    attributes,
                    out catalogIndices[index],
                    out error))
            {
                return false;
            }

            int entryIndex = entryIndicesPlusOne[index] - 1;
            if (entryIndex >= 0 && entryIndex < reservedLoadout.Count &&
                !TryEncodeEntryModifiers(reservedLoadout[entryIndex], out slotModifiers[index]))
            {
                error = "Prepared weapon modifiers are invalid for their weapon.";
                return false;
            }
        }

        int slot1Catalog = catalogIndices[0];
        int slot2Catalog = catalogIndices[1];
        if (slot1Catalog == 0 && slot2Catalog == 0 && catalogIndices[6] == 0 && catalogIndices[7] == 0)
        {
            error = "Raid admission requires at least one prepared weapon.";
            return false;
        }

        int setAOffIndex = Array.IndexOf(slots, EquipmentSlot.WeaponSetAOffHand);
        int setBOffIndex = Array.IndexOf(slots, EquipmentSlot.WeaponSetBOffHand);
        if (IsTwoHandedCatalogIndex(slot1Catalog) && catalogIndices[setAOffIndex] > 0 ||
            IsTwoHandedCatalogIndex(slot2Catalog) && catalogIndices[setBOffIndex] > 0)
        {
            error = "A two-handed prepared weapon cannot coexist with an Off Hand item in its Set.";
            return false;
        }

        bool setAHasEligibleWeapon =
            TryResolveEligibleWeapon(slot1Catalog - 1, attributes, out _, out _) == WeaponEligibilityFailure.None ||
            TryResolveEligibleWeapon(catalogIndices[6] - 1, attributes, out _, out _) == WeaponEligibilityFailure.None;

        bool setBHasEligibleWeapon =
            TryResolveEligibleWeapon(slot2Catalog - 1, attributes, out _, out _) == WeaponEligibilityFailure.None ||
            TryResolveEligibleWeapon(catalogIndices[7] - 1, attributes, out _, out _) == WeaponEligibilityFailure.None;

        if (activeWeaponSet == WeaponSetSlot.SetA && !setAHasEligibleWeapon && setBHasEligibleWeapon)
        {
            activeWeaponSet = WeaponSetSlot.SetB;
        }
        else if (activeWeaponSet == WeaponSetSlot.SetB && !setBHasEligibleWeapon && setAHasEligibleWeapon)
        {
            activeWeaponSet = WeaponSetSlot.SetA;
        }

        if (activeWeaponSet != WeaponSetSlot.SetA && activeWeaponSet != WeaponSetSlot.SetB ||
            activeWeaponSet == WeaponSetSlot.SetA && !setAHasEligibleWeapon ||
            activeWeaponSet == WeaponSetSlot.SetB && !setBHasEligibleWeapon)
        {
            error = "The active Weapon Set must reference a valid weapon.";
            return false;
        }

        if (!RaidLoadoutRules.TryValidatePreparedEquipmentReferences(
                reservedLoadout,
                entryIndicesPlusOne,
                requireWeapon: true,
                out error))
        {
            return false;
        }

        for (int index = 0; index < catalogIndices.Length; index++)
        {
            if (!TryValidateInventoryUnit(catalogIndices[index], slotModifiers[index], out _, out error))
            {
                return false;
            }
        }

        int activeIndex = activeWeaponSet == WeaponSetSlot.SetA ? 0 : 1;
        int activeCatalog = catalogIndices[activeIndex];
        int activeOffIndex = activeWeaponSet == WeaponSetSlot.SetA ? 6 : 7;
        if (TryResolveEligibleWeapon(activeCatalog - 1, attributes, out _, out _) != WeaponEligibilityFailure.None)
        {
            activeIndex = activeOffIndex;
            activeCatalog = catalogIndices[activeOffIndex];
        }
        if (TryResolveEligibleWeapon(
                activeCatalog - 1,
                attributes,
                out LootDefinition activeDefinition,
                out AttackConfig activeConfig) !=
                WeaponEligibilityFailure.None ||
            !TryConfigureStrategy(
                activeDefinition.WeaponDefinition,
                slotModifiers[activeIndex],
                activeConfig,
                attributes,
                out _))
        {
            error = "The prepared active weapon cannot configure a combat strategy.";
            return false;
        }

        for (int index = 0; index < catalogIndices.Length; index++)
        {
            if (!TryCommitInventoryExtraction(
                    catalogIndices[index], slotModifiers[index], out RaidLootOriginTransfer originTransfer, out error))
            {
                throw new InvalidOperationException(error ?? "Validated prepared equipment could not be committed.");
            }

            if (catalogIndices[index] != 0 &&
                !_raidOriginState.TrySetEquipmentOrigin(slots[index], originTransfer.Buckets[0].Origin))
            {
                throw new InvalidOperationException("Validated prepared Equipment provenance could not be committed.");
            }
        }

        for (int index = 0; index < slots.Length; index++)
        {
            SetCatalogIndexPlusOne(slots[index], catalogIndices[index]);
            SetSlotModifiers(slots[index], slotModifiers[index]);
        }

        ActiveWeaponSetSlotValue = (int)activeWeaponSet;
        EquipmentRevision++;
        _initializedBeforeSpawn = true;
        return true;
    }

    private bool IsTwoHandedCatalogIndex(int catalogIndexPlusOne)
    {
        return catalogIndexPlusOne > 0 &&
            _lootCatalog.TryGetByIndex(catalogIndexPlusOne - 1, out LootDefinition definition) &&
            definition?.WeaponDefinition?.Handedness == WeaponHandedness.TwoHanded;
    }

    /// <summary>
    /// Verifies every Equipment slot against the expected expedition ownership snapshot.
    /// Parameters are named per slot so callers cannot mismatch positional entries.
    /// </summary>
    public bool TryMatchesExactEquipment(
        LootEntry? expectedWeaponSetAMainHand,
        LootEntry? expectedWeaponSetBMainHand,
        LootEntry? expectedHelmet,
        LootEntry? expectedArmor,
        LootEntry? expectedGloves,
        LootEntry? expectedBoots,
        LootEntry? expectedWeaponSetAOffHand,
        LootEntry? expectedWeaponSetBOffHand,
        LootEntry? expectedNecklace,
        out string error)
    {
        error = null;
        if (MatchesSlot(EquipmentSlot.WeaponSetAMainHand, expectedWeaponSetAMainHand) &&
            MatchesSlot(EquipmentSlot.WeaponSetBMainHand, expectedWeaponSetBMainHand) &&
            MatchesSlot(EquipmentSlot.Helmet, expectedHelmet) &&
            MatchesSlot(EquipmentSlot.Armor, expectedArmor) &&
            MatchesSlot(EquipmentSlot.Gloves, expectedGloves) &&
            MatchesSlot(EquipmentSlot.Boots, expectedBoots) &&
            MatchesSlot(EquipmentSlot.WeaponSetAOffHand, expectedWeaponSetAOffHand) &&
            MatchesSlot(EquipmentSlot.WeaponSetBOffHand, expectedWeaponSetBOffHand) &&
            MatchesSlot(EquipmentSlot.Necklace, expectedNecklace))
        {
            return true;
        }

        error = "Equipment no longer matches the expected snapshot.";
        return false;
    }

    public bool TryClearExactEquipment(
        LootEntry? expectedWeaponSetAMainHand,
        LootEntry? expectedWeaponSetBMainHand,
        LootEntry? expectedHelmet,
        LootEntry? expectedArmor,
        LootEntry? expectedGloves,
        LootEntry? expectedBoots,
        LootEntry? expectedWeaponSetAOffHand,
        LootEntry? expectedWeaponSetBOffHand,
        LootEntry? expectedNecklace,
        out string error)
    {
        if (!HasStateAuthority)
        {
            error = "Equipment can only be cleared by State Authority.";
            return false;
        }

        if (!TryMatchesExactEquipment(
                expectedWeaponSetAMainHand, expectedWeaponSetBMainHand, expectedHelmet,
                expectedArmor, expectedGloves, expectedBoots,
                expectedWeaponSetAOffHand, expectedWeaponSetBOffHand, expectedNecklace, out error))
        {
            return false;
        }

        for (int index = 0; index < AllSlots.Length; index++)
        {
            SetCatalogIndexPlusOne(AllSlots[index], 0);
        }

        ActiveWeaponSetSlotValue = (int)WeaponSetSlot.None;
        EquipmentRevision++;
        ApplyReplicatedActiveWeapon();
        return true;
    }

    public bool TryMatchesExactEquipmentOrigins(
        RaidLootOrigin? expectedWeaponSetAMainHand,
        RaidLootOrigin? expectedWeaponSetBMainHand,
        RaidLootOrigin? expectedHelmet,
        RaidLootOrigin? expectedArmor,
        RaidLootOrigin? expectedGloves,
        RaidLootOrigin? expectedBoots,
        RaidLootOrigin? expectedWeaponSetAOffHand,
        RaidLootOrigin? expectedWeaponSetBOffHand,
        RaidLootOrigin? expectedNecklace,
        out string error)
    {
        error = null;
        if (MatchesSlotOrigin(EquipmentSlot.WeaponSetAMainHand, expectedWeaponSetAMainHand) &&
            MatchesSlotOrigin(EquipmentSlot.WeaponSetBMainHand, expectedWeaponSetBMainHand) &&
            MatchesSlotOrigin(EquipmentSlot.Helmet, expectedHelmet) &&
            MatchesSlotOrigin(EquipmentSlot.Armor, expectedArmor) &&
            MatchesSlotOrigin(EquipmentSlot.Gloves, expectedGloves) &&
            MatchesSlotOrigin(EquipmentSlot.Boots, expectedBoots) &&
            MatchesSlotOrigin(EquipmentSlot.WeaponSetAOffHand, expectedWeaponSetAOffHand) &&
            MatchesSlotOrigin(EquipmentSlot.WeaponSetBOffHand, expectedWeaponSetBOffHand) &&
            MatchesSlotOrigin(EquipmentSlot.Necklace, expectedNecklace))
        {
            return true;
        }

        error = "Equipment provenance no longer matches the expected snapshot.";
        return false;
    }

    public bool TryClearExactEquipmentOrigins(
        RaidLootOrigin? expectedWeaponSetAMainHand,
        RaidLootOrigin? expectedWeaponSetBMainHand,
        RaidLootOrigin? expectedHelmet,
        RaidLootOrigin? expectedArmor,
        RaidLootOrigin? expectedGloves,
        RaidLootOrigin? expectedBoots,
        RaidLootOrigin? expectedWeaponSetAOffHand,
        RaidLootOrigin? expectedWeaponSetBOffHand,
        RaidLootOrigin? expectedNecklace,
        out string error)
    {
        error = null;
        if (!HasStateAuthority)
        {
            error = "Equipment provenance can only be cleared by State Authority.";
            return false;
        }

        if (!TryMatchesExactEquipmentOrigins(
                expectedWeaponSetAMainHand, expectedWeaponSetBMainHand, expectedHelmet,
                expectedArmor, expectedGloves, expectedBoots,
                expectedWeaponSetAOffHand, expectedWeaponSetBOffHand, expectedNecklace, out error))
        {
            return false;
        }

        RaidLootOrigin?[] expected =
        {
            expectedWeaponSetAMainHand, expectedWeaponSetBMainHand, expectedHelmet,
            expectedArmor, expectedGloves, expectedBoots,
            expectedWeaponSetAOffHand, expectedWeaponSetBOffHand, expectedNecklace
        };
        for (int index = 0; index < AllSlots.Length; index++)
        {
            if (expected[index].HasValue &&
                !_raidOriginState.TryClearEquipmentOrigin(AllSlots[index], expected[index].Value))
            {
                throw new InvalidOperationException("Validated Equipment provenance could not be cleared.");
            }
        }

        return true;
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, InvokeLocal = true, HostMode = RpcHostMode.SourceIsHostPlayer)]
    private RpcInvokeInfo RPC_RequestContainerEquipment(NetworkId containerId, int catalogIndex, int slotValue, int requestSequence, RpcInfo info = default)
    {
        if (!HasStateAuthority || info.Source != Object.InputAuthority) return default;
        if (_hasPendingAuthorityRequest || !IsValidRequestKind((int)EquipmentRequestKind.ContainerEquip))
        {
            RPC_ConfirmRequest(requestSequence, (int)EquipmentOperationResult.InvalidRequest);
            return default;
        }

        _pendingRequestKind = EquipmentRequestKind.ContainerEquip;
        _pendingCatalogIndex = catalogIndex;
        _pendingSlot = EquipmentSlotRules.IsValidSlotValue(slotValue) ? (EquipmentSlot)slotValue : EquipmentSlot.None;
        _pendingRequestSequence = requestSequence;
        _pendingContainerId = containerId;
        _pendingSourceInventorySlotIndex = -1;
        _pendingExpectedInventoryRevision = -1;
        _hasPendingAuthorityRequest = true;
        return default;
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, InvokeLocal = true,
        HostMode = RpcHostMode.SourceIsHostPlayer)]
    private RpcInvokeInfo RPC_RequestEquipment(
        int requestKind,
        int catalogIndex,
        int slotValue,
        int requestSequence,
        int sourceInventorySlotIndex,
        int expectedInventoryRevision,
        RpcInfo info = default)
    {
        if (!HasStateAuthority || info.Source != Object.InputAuthority)
        {
            return default;
        }

        bool addressed = sourceInventorySlotIndex != -1 || expectedInventoryRevision != -1;
        if (_hasPendingAuthorityRequest || !IsValidRequestKind(requestKind) ||
            !LootTransferRequest.IsValidInventorySource(sourceInventorySlotIndex, expectedInventoryRevision) ||
            (addressed && requestKind != (int)EquipmentRequestKind.Equip))
        {
            RPC_ConfirmRequest(requestSequence, (int)EquipmentOperationResult.InvalidRequest);
            return default;
        }

        _pendingRequestKind = (EquipmentRequestKind)requestKind;
        _pendingCatalogIndex = catalogIndex;
        _pendingSlot = EquipmentSlotRules.IsValidSlotValue(slotValue)
            ? (EquipmentSlot)slotValue
            : EquipmentSlot.None;
        _pendingRequestSequence = requestSequence;
        _pendingContainerId = default;
        _pendingSourceInventorySlotIndex = sourceInventorySlotIndex;
        _pendingExpectedInventoryRevision = expectedInventoryRevision;
        _hasPendingAuthorityRequest = true;
        return default;
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_ConfirmRequest(int requestSequence, int resultValue)
    {
        if (requestSequence != _nextRequestSequence)
        {
            return;
        }

        HasRequestInFlight = false;
        _pendingPresentationResults.Enqueue((EquipmentOperationResult)resultValue);
    }

    private bool TrySendRequest(EquipmentRequestKind kind, int catalogIndex, EquipmentSlot slot,
        int sourceInventorySlotIndex = -1, int expectedInventoryRevision = -1)
    {
        int requestSequence = ++_nextRequestSequence;
        RpcInvokeInfo invokeInfo = RPC_RequestEquipment(
            (int)kind,
            catalogIndex,
            (int)slot,
            requestSequence,
            sourceInventorySlotIndex,
            expectedInventoryRevision);
        if (!WasAccepted(invokeInfo, HasStateAuthority))
        {
            return false;
        }

        HasRequestInFlight = true;
        return true;
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>
    /// Sandbox-only: places a catalog item straight into <paramref name="slot"/> (or clears it with a
    /// negative index), bypassing Inventory ownership and provenance. State Authority only. Slot
    /// compatibility, weapon eligibility and the two-handed/Off Hand rule still apply. Sandbox-equipped
    /// items carry no Raid origin, so a regular unequip of them is not supported.
    /// </summary>
    public bool SandboxSetEquipment(int catalogIndex, EquipmentSlot slot, out string error)
    {
        error = null;
        if (!HasStateAuthority || !IsEquipmentReadable || !EquipmentSlotRules.IsEquipmentSlot(slot) ||
            !ValidateEquipmentDependencies() || !CanMutateEquipment())
        {
            error = "Sandbox equipment requires State Authority, a living player and an in-progress match.";
            return false;
        }

        if (_abilityRuntime != null && _abilityRuntime.HasActiveExecution)
        {
            error = "Equipment cannot change during an active ability execution.";
            return false;
        }

        LootDefinition definition = null;
        bool equip = catalogIndex >= 0;
        if (equip && (!_lootCatalog.TryGetByIndex(catalogIndex, out definition) || definition == null ||
                      !EquipmentSlotRules.IsCompatible(definition, slot)))
        {
            error = "The catalog item cannot occupy that slot.";
            return false;
        }

        bool twoHanded = equip && definition.Category == LootCategory.Weapon &&
            definition.WeaponDefinition.Handedness == WeaponHandedness.TwoHanded;
        EquipmentSlot offHand = EquipmentSlotRules.GetOffHandSlot(slot);
        if (equip && EquipmentSlotRules.IsOffHandSlot(slot) &&
            !SandboxLoadoutRules.TryValidateWeaponSetPair(
                IsOffHandBlocked(EquipmentSlotRules.GetWeaponSet(slot)), true, out error))
        {
            return false;
        }

        bool becomesActive = false;
        AttackConfig attackConfig = null;
        CharacterAttributeState attributes = default;
        if (equip && definition.Category == LootCategory.Weapon)
        {
            if (!ValidateWeaponDependencies() ||
                TryResolveEligibleWeapon(catalogIndex, out _, out attackConfig, out attributes) !=
                WeaponEligibilityFailure.None)
            {
                error = "The weapon is invalid or its attribute requirements are not met.";
                return false;
            }

            becomesActive = EquipmentSlotRules.IsHandSlot(slot) &&
                (ActiveWeaponSetSlot == WeaponSetSlot.None ||
                 ActiveWeaponSetSlot == EquipmentSlotRules.GetWeaponSet(slot));
            if (becomesActive && !TryConfigureStrategy(definition.WeaponDefinition, default, attackConfig, attributes, out _))
            {
                error = "The weapon cannot configure a combat strategy.";
                return false;
            }
        }

        PlayerReviveGate.InterruptIfReviving(_character);
        SandboxClearSlot(slot);
        if (twoHanded)
        {
            SandboxClearSlot(offHand);
        }

        bool activeMainChanged = EquipmentSlotRules.IsHandSlot(slot) &&
            ActiveWeaponSetSlot == EquipmentSlotRules.GetWeaponSet(slot);
        if (equip)
        {
            SetCatalogIndexPlusOne(slot, catalogIndex + 1);
        }

        EquipmentRevision++;
        if (becomesActive)
        {
            ActiveWeaponSetSlotValue = (int)EquipmentSlotRules.GetWeaponSet(slot);
            ApplyReplicatedActiveWeapon();
        }
        else if (!equip && activeMainChanged)
        {
            WeaponSetSlot other = EquipmentSlotRules.GetWeaponSet(slot) == WeaponSetSlot.SetA
                ? WeaponSetSlot.SetB
                : WeaponSetSlot.SetA;
            ActiveWeaponSetSlotValue = HasValidWeaponInSet(EquipmentSlotRules.GetWeaponSet(slot))
                ? (int)EquipmentSlotRules.GetWeaponSet(slot)
                : HasValidWeaponInSet(other) ? (int)other : (int)WeaponSetSlot.None;
            ApplyReplicatedActiveWeapon();
        }
        else
        {
            CaptureAppliedState();
        }

        return true;
    }

    private void SandboxClearSlot(EquipmentSlot slot)
    {
        if (slot == EquipmentSlot.None || !IsSlotOccupied(slot))
        {
            return;
        }

        if (TryGetSlotRaidOrigin(slot, out RaidLootOrigin origin))
        {
            _raidOriginState.TryClearEquipmentOrigin(slot, origin);
        }

        SetCatalogIndexPlusOne(slot, 0);
    }
#endif

    private EquipmentOperationResult TryEquipAuthority(int catalogIndex, EquipmentSlot targetSlot) =>
        TryEquipAuthorityCore(catalogIndex, targetSlot, -1, -1);

    private EquipmentOperationResult TryEquipAuthorityCore(int catalogIndex, EquipmentSlot targetSlot,
        int sourceInventorySlotIndex, int expectedInventoryRevision)
    {
        if (!ValidateEquipmentDependencies()) return EquipmentOperationResult.DependenciesUnavailable;
        if (!CanMutateEquipment()) return EquipmentOperationResult.PlayerUnavailable;
        bool addressed = sourceInventorySlotIndex != -1 || expectedInventoryRevision != -1;
        if (!LootTransferRequest.IsValidInventorySource(sourceInventorySlotIndex, expectedInventoryRevision) ||
            (addressed && expectedInventoryRevision != _lootReceiver.Revision))
            return EquipmentOperationResult.InvalidRequest;
        PlayerReviveGate.InterruptIfReviving(_character);

        if (!_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) || definition == null ||
            !EquipmentSlotRules.IsCompatible(definition, targetSlot))
        {
            return EquipmentOperationResult.InvalidEquipment;
        }

        LootTransferRequest extraction = new LootTransferRequest(_lootReceiver.Id, _lootReceiver.Id,
            definition.LootId, 1, Runner != null ? Runner.Tick : 0,
            sourceInventorySlotIndex, expectedInventoryRevision);
        if (addressed && _lootReceiver.ValidateExtraction(extraction) != LootTransferFailureReason.None)
            return EquipmentOperationResult.InvalidRequest;

        if (!EquipmentSlotRules.IsHandSlot(targetSlot) && IsSlotOccupied(targetSlot))
        {
            return EquipmentOperationResult.SlotOccupied;
        }

        if (!TryResolveTargetSlot(definition.LootId, targetSlot, out int resolvedIndex, out _) ||
            resolvedIndex != catalogIndex)
        {
            return EquipmentOperationResult.IncompatibleHandConfiguration;
        }

        // Only weapons reach combat strategies. Non-weapon equipment never depends on them,
        // so those dependencies are validated exclusively on this branch.
        bool becomesActive = false;
        if (definition.Category == LootCategory.Weapon)
        {
            if (!ValidateWeaponDependencies()) return EquipmentOperationResult.DependenciesUnavailable;
            WeaponEligibilityFailure eligibility = TryResolveEligibleWeapon(
                catalogIndex,
                out _,
                out AttackConfig attackConfig,
                out CharacterAttributeState attributes);
            if (eligibility == WeaponEligibilityFailure.AttributesUnavailable)
            {
                return EquipmentOperationResult.DependenciesUnavailable;
            }

            if (eligibility == WeaponEligibilityFailure.RequirementsNotMet)
            {
                return EquipmentOperationResult.AttributeRequirementsNotMet;
            }

            if (eligibility != WeaponEligibilityFailure.None)
            {
                return EquipmentOperationResult.InvalidEquipment;
            }

            becomesActive = EquipmentSlotRules.IsHandSlot(targetSlot) &&
                (ActiveWeaponSetSlot == WeaponSetSlot.None ||
                 ActiveWeaponSetSlot == EquipmentSlotRules.GetWeaponSet(targetSlot));
            if (becomesActive && _abilityRuntime != null && _abilityRuntime.HasActiveExecution)
                return EquipmentOperationResult.PlayerUnavailable;
            // Read-only preview of the unit that will move; its own ownership check follows below.
            EquipmentUnitNetworkData incoming =
                _lootReceiver.TryResolveInventoryUnitTransfer(extraction, out _, out EquipmentUnitNetworkData preview)
                    ? preview : default;
            if (becomesActive && !TryConfigureStrategy(
                    definition.WeaponDefinition,
                    incoming,
                    attackConfig,
                    attributes,
                    out _))
            {
                return EquipmentOperationResult.InvalidEquipment;
            }
        }

        // The unit keeps its two-word record end to end: the transfer carries only the origin.
        if (_lootReceiver.ValidateExtraction(extraction) != LootTransferFailureReason.None ||
            !_lootReceiver.TryResolveInventoryUnitTransfer(extraction, out RaidLootOriginTransfer originTransfer,
                out EquipmentUnitNetworkData unit) ||
            !unit.TryValidateFor(definition, _lootCatalog, out _))
        {
            return EquipmentOperationResult.ItemNotOwned;
        }

        EquipmentSlot secondDisplacedSlot = EquipmentSlot.None;
        if (definition.Category == LootCategory.Weapon &&
            definition.WeaponDefinition.Handedness == WeaponHandedness.TwoHanded)
        {
            secondDisplacedSlot = EquipmentSlotRules.GetOffHandSlot(targetSlot);
        }

        var displacedSlots = new[] { targetSlot, secondDisplacedSlot };
        var displacedEntries = new LootEntry?[2];
        var displacedOrigins = new RaidLootOrigin[2];
        var displacedTransfers = new RaidLootOriginTransfer[2];
        var displacedUnits = new EquipmentUnitNetworkData[2];
        for (int index = 0; index < displacedSlots.Length; index++)
        {
            EquipmentSlot displacedSlot = displacedSlots[index];
            if (displacedSlot == EquipmentSlot.None || !TryGetSlotLoot(displacedSlot, out LootEntry displaced))
            {
                continue;
            }

            if (!TryGetSlotRaidOrigin(displacedSlot, out displacedOrigins[index]) ||
                !TryCreateSlotTransfer(displacedSlot, displacedOrigins[index], out displacedTransfers[index]) ||
                !TryGetSlotUnit(displacedSlot, out displaced))
            {
                return EquipmentOperationResult.DependenciesUnavailable;
            }

            displacedEntries[index] = displaced;
            displacedUnits[index] = GetSlotModifiers(displacedSlot);
        }

        // Plan outgoing removal and every displaced origin together, without touching
        // replicated state. Separate receive validation here would miss the freed space.
        if (!_lootReceiver.CanApplyInventoryExchange(
                extraction, originTransfer, unit, displacedEntries, displacedOrigins, displacedUnits))
        {
            return EquipmentOperationResult.InventoryFull;
        }

        _lootReceiver.CommitRaidLootExtraction(extraction, originTransfer, unit);
        for (int index = 0; index < displacedEntries.Length; index++)
        {
            if (!displacedEntries[index].HasValue) continue;
            LootTransferRequest receive = CreateInventoryTransfer(displacedEntries[index].Value.LootId);
            _lootReceiver.CommitRaidLootReceive(receive, displacedTransfers[index], displacedUnits[index]);
            if (!_raidOriginState.TryClearEquipmentOrigin(displacedSlots[index], displacedOrigins[index]))
            {
                throw new InvalidOperationException("Validated displaced Equipment provenance could not be cleared.");
            }
            SetCatalogIndexPlusOne(displacedSlots[index], 0);
        }
        if (!_raidOriginState.TrySetEquipmentOrigin(targetSlot, originTransfer.Buckets[0].Origin))
        {
            throw new InvalidOperationException("Validated Equipment provenance could not be committed.");
        }
        SetCatalogIndexPlusOne(targetSlot, catalogIndex + 1);
        SetSlotModifiers(targetSlot, unit);
        SyncEquipFromBackpackLedger(catalogIndex, targetSlot, unit, displacedSlots, displacedEntries, displacedUnits);
        EquipmentRevision++;
        if (becomesActive)
        {
            ActiveWeaponSetSlotValue = (int)EquipmentSlotRules.GetWeaponSet(targetSlot);
            ApplyReplicatedActiveWeapon();
        }
        else
        {
            CaptureAppliedState();
        }

        return EquipmentOperationResult.Succeeded;
    }

    private EquipmentOperationResult TryContainerEquipAuthority(NetworkId containerId, int catalogIndex, EquipmentSlot targetSlot)
    {
        if (!ValidateEquipmentDependencies()) return EquipmentOperationResult.DependenciesUnavailable;
        if (!CanMutateEquipment()) return EquipmentOperationResult.PlayerUnavailable;
        PlayerReviveGate.InterruptIfReviving(_character);
        if (!Runner.TryFindObject(containerId, out NetworkObject networkObject) || networkObject == null) return EquipmentOperationResult.InvalidRequest;
        NetworkLootContainer container = networkObject.GetComponent<NetworkLootContainer>();
        if (container == null || !container.HasStateAuthority) return EquipmentOperationResult.InvalidRequest;

        if (!_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) || definition == null || !EquipmentSlotRules.IsCompatible(definition, targetSlot)) return EquipmentOperationResult.InvalidEquipment;
        if (!TryResolveTargetSlot(definition.LootId, targetSlot, out int resolvedIndex, out _) || resolvedIndex != catalogIndex) return EquipmentOperationResult.IncompatibleHandConfiguration;

        LootTransferRequest extraction = new LootTransferRequest(container.Id, _lootReceiver.Id, definition.LootId, 1, Runner != null ? Runner.Tick : 0);
        bool becomesActive = false;
        if (definition.Category == LootCategory.Weapon)
        {
            if (!ValidateWeaponDependencies()) return EquipmentOperationResult.DependenciesUnavailable;
            WeaponEligibilityFailure eligibility = TryResolveEligibleWeapon(catalogIndex, out _, out AttackConfig attackConfig, out CharacterAttributeState attributes);
            if (eligibility == WeaponEligibilityFailure.AttributesUnavailable) return EquipmentOperationResult.DependenciesUnavailable;
            if (eligibility == WeaponEligibilityFailure.RequirementsNotMet) return EquipmentOperationResult.AttributeRequirementsNotMet;
            if (eligibility != WeaponEligibilityFailure.None) return EquipmentOperationResult.InvalidEquipment;
            becomesActive = EquipmentSlotRules.IsHandSlot(targetSlot) && (ActiveWeaponSetSlot == WeaponSetSlot.None || ActiveWeaponSetSlot == EquipmentSlotRules.GetWeaponSet(targetSlot));
            if (becomesActive && _abilityRuntime != null && _abilityRuntime.HasActiveExecution)
                return EquipmentOperationResult.PlayerUnavailable;
            // Read-only preview of the container unit; its own ownership check follows below.
            EquipmentUnitNetworkData incoming =
                container.TryResolveRaidLootOriginTransfer(extraction, out RaidLootOriginTransfer preview) &&
                TryReadCarriedUnit(preview, out EquipmentUnitNetworkData previewUnit) ? previewUnit : default;
            if (becomesActive && !TryConfigureStrategy(definition.WeaponDefinition, incoming, attackConfig, attributes, out _)) return EquipmentOperationResult.InvalidEquipment;
        }

        // The container hands over the exact two-word record (T6a-3); it must decode for the template, so a weapon with
        // three or four sockets and a socketed or leveled shield or armor piece reach the slot whole, never truncated.
        if (container.ValidateExtraction(extraction) != LootTransferFailureReason.None ||
            !container.TryResolveRaidLootOriginTransfer(extraction, out RaidLootOriginTransfer originTransfer) ||
            !TryReadCarriedUnit(originTransfer, out EquipmentUnitNetworkData unit) ||
            !unit.TryValidateFor(definition, _lootCatalog, out _)) return EquipmentOperationResult.ItemNotOwned;

        EquipmentSlot secondDisplacedSlot = EquipmentSlot.None;
        if (definition.Category == LootCategory.Weapon && definition.WeaponDefinition.Handedness == WeaponHandedness.TwoHanded) secondDisplacedSlot = EquipmentSlotRules.GetOffHandSlot(targetSlot);
        var displacedSlots = new[] { targetSlot, secondDisplacedSlot };
        var displacedEntries = new LootEntry?[2];
        var displacedOrigins = new RaidLootOrigin[2];
        var displacedTransfers = new RaidLootOriginTransfer[2];
        var displacedUnits = new EquipmentUnitNetworkData[2];
        for (int index = 0; index < displacedSlots.Length; index++)
        {
            EquipmentSlot displacedSlot = displacedSlots[index];
            if (displacedSlot == EquipmentSlot.None || !TryGetSlotLoot(displacedSlot, out LootEntry displaced)) continue;
            if (!TryGetSlotRaidOrigin(displacedSlot, out displacedOrigins[index]) ||
                !TryCreateSlotTransfer(displacedSlot, displacedOrigins[index], out displacedTransfers[index]) ||
                !TryGetSlotUnit(displacedSlot, out displaced)) return EquipmentOperationResult.DependenciesUnavailable;
            displacedEntries[index] = displaced;
            displacedUnits[index] = GetSlotModifiers(displacedSlot);
        }
        // A container-owned incoming item frees no Inventory slot. Only the displaced
        // equipment is received by Inventory, with its original exact origins.
        if (!_lootReceiver.CanApplyInventoryExchange(displacedEntries, displacedOrigins, displacedUnits))
            return EquipmentOperationResult.InventoryFull;

        container.CommitRaidLootExtraction(extraction, originTransfer);
        for (int index = 0; index < displacedEntries.Length; index++)
        {
            if (!displacedEntries[index].HasValue) continue;
            LootTransferRequest receive = CreateInventoryTransfer(displacedEntries[index].Value.LootId);
            _lootReceiver.CommitRaidLootReceive(receive, displacedTransfers[index], displacedUnits[index]);
            if (!_raidOriginState.TryClearEquipmentOrigin(displacedSlots[index], displacedOrigins[index])) throw new InvalidOperationException("Validated displaced Equipment provenance could not be cleared.");
            SetCatalogIndexPlusOne(displacedSlots[index], 0);
        }
        if (!_raidOriginState.TrySetEquipmentOrigin(targetSlot, originTransfer.Buckets[0].Origin)) throw new InvalidOperationException("Validated Equipment provenance could not be committed.");
        SetCatalogIndexPlusOne(targetSlot, catalogIndex + 1);
        SetSlotModifiers(targetSlot, unit);
        SyncEquipFromContainerLedger(container.Id, catalogIndex, targetSlot, unit, displacedSlots, displacedEntries, displacedUnits);
        EquipmentRevision++;
        if (becomesActive)
        {
            ActiveWeaponSetSlotValue = (int)EquipmentSlotRules.GetWeaponSet(targetSlot);
            ApplyReplicatedActiveWeapon();
        }
        else if (EquipmentSlotRules.IsHandSlot(targetSlot)) ApplyReplicatedActiveWeapon();
        else CaptureAppliedState();

        return EquipmentOperationResult.Succeeded;
    }

    private EquipmentOperationResult TryUnequipAuthority(EquipmentSlot slot)
    {
        if (!ValidateEquipmentDependencies()) return EquipmentOperationResult.DependenciesUnavailable;
        if (!CanMutateEquipment()) return EquipmentOperationResult.PlayerUnavailable;
        if (EquipmentSlotRules.IsMainHandSlot(slot) && ActiveWeaponSetSlot == EquipmentSlotRules.GetWeaponSet(slot) &&
            _abilityRuntime != null && _abilityRuntime.HasActiveExecution)
            return EquipmentOperationResult.PlayerUnavailable;
        PlayerReviveGate.InterruptIfReviving(_character);
        if (!EquipmentSlotRules.IsEquipmentSlot(slot)) return EquipmentOperationResult.InvalidRequest;
        if (!TryGetSlotLoot(slot, out LootEntry equipped)) return EquipmentOperationResult.EmptySlot;

        LootTransferRequest receive = CreateInventoryTransfer(equipped.LootId);
        EquipmentUnitNetworkData unit = GetSlotModifiers(slot);
        if (!TryGetSlotRaidOrigin(slot, out RaidLootOrigin origin) ||
            !TryCreateSlotTransfer(slot, origin, out RaidLootOriginTransfer originTransfer) ||
            _lootReceiver.ValidateReceive(receive) != LootTransferFailureReason.None ||
            _lootReceiver.ValidateRaidLootOriginReceive(receive, originTransfer, unit) != LootTransferFailureReason.None)
        {
            return EquipmentOperationResult.InventoryFull;
        }

        _lootReceiver.CommitRaidLootReceive(receive, originTransfer, unit);
        if (!_raidOriginState.TryClearEquipmentOrigin(slot, origin))
        {
            throw new InvalidOperationException("Validated Equipment provenance could not be cleared.");
        }
        SetCatalogIndexPlusOne(slot, 0);
        if (Runner != null && RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
            ledger.RecordUnequipToBackpack(_lootReceiver.Id, slot);
        EquipmentRevision++;
        if (EquipmentSlotRules.IsHandSlot(slot) &&
            ActiveWeaponSetSlot == EquipmentSlotRules.GetWeaponSet(slot))
        {
            WeaponSetSlot other = EquipmentSlotRules.GetWeaponSet(slot) == WeaponSetSlot.SetA
                ? WeaponSetSlot.SetB
                : WeaponSetSlot.SetA;
            ActiveWeaponSetSlotValue = HasValidWeaponInSet(EquipmentSlotRules.GetWeaponSet(slot))
                ? (int)EquipmentSlotRules.GetWeaponSet(slot)
                : HasValidWeaponInSet(other) ? (int)other : (int)WeaponSetSlot.None;
            ApplyReplicatedActiveWeapon();
        }
        else
        {
            CaptureAppliedState();
        }

        return EquipmentOperationResult.Succeeded;
    }

    private void SyncEquipFromBackpackLedger(
        int catalogIndex,
        EquipmentSlot targetSlot,
        in EquipmentUnitNetworkData unit,
        EquipmentSlot[] displacedSlots,
        LootEntry?[] displacedEntries,
        EquipmentUnitNetworkData[] displacedUnits)
    {
        if (Runner == null || _lootReceiver == null ||
            !RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
        {
            return;
        }

        ResolveDisplacedSlotMeta(displacedSlots, displacedEntries, 0, out EquipmentSlot d0Slot, out int d0Cat);
        ResolveDisplacedSlotMeta(displacedSlots, displacedEntries, 1, out EquipmentSlot d1Slot, out int d1Cat);
        ledger.RecordEquipFromBackpack(
            _lootReceiver.Id, catalogIndex, targetSlot, unit,
            d0Slot, d0Cat, displacedUnits[0],
            d1Slot, d1Cat, displacedUnits[1]);
    }

    private void SyncEquipFromContainerLedger(
        EntityId containerId,
        int catalogIndex,
        EquipmentSlot targetSlot,
        in EquipmentUnitNetworkData unit,
        EquipmentSlot[] displacedSlots,
        LootEntry?[] displacedEntries,
        EquipmentUnitNetworkData[] displacedUnits)
    {
        if (Runner == null || _lootReceiver == null ||
            !RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
        {
            return;
        }

        ResolveDisplacedSlotMeta(displacedSlots, displacedEntries, 0, out EquipmentSlot d0Slot, out int d0Cat);
        ResolveDisplacedSlotMeta(displacedSlots, displacedEntries, 1, out EquipmentSlot d1Slot, out int d1Cat);
        ledger.RecordEquipFromContainer(
            _lootReceiver.Id, containerId, catalogIndex, targetSlot, unit,
            d0Slot, d0Cat, displacedUnits[0],
            d1Slot, d1Cat, displacedUnits[1]);
    }

    private void ResolveDisplacedSlotMeta(
        EquipmentSlot[] displacedSlots,
        LootEntry?[] displacedEntries,
        int index,
        out EquipmentSlot slot,
        out int catalogIndex)
    {
        slot = EquipmentSlot.None;
        catalogIndex = -1;
        if (displacedEntries == null || index >= displacedEntries.Length || !displacedEntries[index].HasValue) return;
        slot = displacedSlots[index];
        if (_lootCatalog != null && _lootCatalog.TryGetIndex(displacedEntries[index].Value.LootId, out int resolved))
            catalogIndex = resolved;
    }

    private bool TryResolveTargetSlot(
        LootId lootId,
        EquipmentSlot targetSlot,
        out int catalogIndex,
        out LootDefinition definition)
    {
        definition = null;
        catalogIndex = -1;
        if (!IsEquipmentReadable || _lootCatalog == null ||
            !_lootCatalog.TryGetIndex(lootId, out catalogIndex) ||
            !_lootCatalog.TryGetByIndex(catalogIndex, out definition) || definition == null ||
            !EquipmentSlotRules.IsCompatible(definition, targetSlot))
        {
            return false;
        }

        if (!EquipmentSlotRules.IsHandSlot(targetSlot))
        {
            return !IsSlotOccupied(targetSlot);
        }

        if (!EquipmentSlotRules.IsOffHandSlot(targetSlot)) return true;
        EquipmentSlot mainHand = EquipmentSlotRules.GetMainHandSlot(targetSlot);
        return !TryGetSlotDefinition(mainHand, out LootDefinition mainDefinition) ||
            mainDefinition.WeaponDefinition == null ||
            mainDefinition.WeaponDefinition.Handedness != WeaponHandedness.TwoHanded;
    }

    private void ProcessWeaponSelectionInput()
    {
        if (!GetInput(out PlayerNetworkInput input))
        {
            return;
        }

        NetworkButtons current = input.Buttons;
        bool slot1Pressed = current.WasPressed(PreviousButtons, PlayerInputButton.WeaponSetA);
        bool slot2Pressed = current.WasPressed(PreviousButtons, PlayerInputButton.WeaponSetB);
        PreviousButtons = current;

        if (slot1Pressed == slot2Pressed || !CanMutateEquipment() ||
            (_abilityRuntime != null && _abilityRuntime.HasActiveExecution) ||
            (_combatController != null && _combatController.IsExecutingWeaponAttack))
        {
            return;
        }

        PlayerReviveGate.InterruptIfReviving(_character);

        WeaponSetSlot requested = slot1Pressed ? WeaponSetSlot.SetA : WeaponSetSlot.SetB;
        if (requested == ActiveWeaponSetSlot || !HasValidWeaponInSet(requested))
        {
            return;
        }

        ActiveWeaponSetSlotValue = (int)requested;
        EquipmentRevision++;
        ApplyReplicatedActiveWeapon();
    }

    private void ApplyReplicatedActiveWeapon()
    {
        CaptureAppliedState();
        WeaponSetSlot activeSlot = ActiveWeaponSetSlot;
        if (!TryGetEligibleSetWeapon(activeSlot, out EquipmentSlot activeHand, true))
        {
            if (HasStateAuthority)
            {
                ActiveWeaponSetSlotValue = (int)WeaponSetSlot.None;
                _appliedActiveSlot = ActiveWeaponSetSlotValue;
                _combatController.TryClearActiveAttack();
            }
            return;
        }

        int catalogIndex = GetCatalogIndexPlusOne(activeHand) - 1;
        WeaponEligibilityFailure eligibility = TryResolveEligibleWeapon(
            catalogIndex,
            out LootDefinition definition,
            out AttackConfig attackConfig,
            out CharacterAttributeState attributes);
        if (eligibility == WeaponEligibilityFailure.AttributesUnavailable)
        {
            if (!_reportedUnavailableWeaponAttributes)
            {
                Debug.LogError(
                    $"{nameof(PlayerWeaponEquipmentNetworkController)} cannot rebuild the active weapon until the admitted participant attributes are available.",
                    this);
                _reportedUnavailableWeaponAttributes = true;
            }

            // Participant remapping can resolve after the avatar during Host Migration. Preserve
            // the replicated selection and retry instead of turning a temporary dependency gap
            // into an authoritative Equipment mutation.
            _appliedActiveSlot = int.MinValue;
            if (HasStateAuthority)
            {
                _combatController.TryClearActiveAttack();
            }
            return;
        }

        _reportedUnavailableWeaponAttributes = false;
        if (eligibility != WeaponEligibilityFailure.None ||
            !TryConfigureStrategy(
                definition.WeaponDefinition,
                GetSlotModifiers(activeHand),
                attackConfig,
                attributes,
                out MonoBehaviour attackSource))
        {
            Debug.LogError($"{nameof(PlayerWeaponEquipmentNetworkController)} could not rebuild active weapon index {catalogIndex}.", this);
            if (HasStateAuthority)
            {
                ActiveWeaponSetSlotValue = (int)WeaponSetSlot.None;
                _appliedActiveSlot = ActiveWeaponSetSlotValue;
                EquipmentRevision++;
                _combatController.TryClearActiveAttack();
            }
            return;
        }

        if (HasStateAuthority && !_combatController.TrySetActiveAttack(attackSource))
        {
            Debug.LogError($"{nameof(PlayerWeaponEquipmentNetworkController)} could not bind the active weapon strategy.", this);
        }
    }

    /// <summary>
    /// Resolves one admission reference into a catalog index, rechecking that the referenced unit
    /// may occupy <paramref name="slot"/>. Weapon slots additionally require a usable weapon.
    /// </summary>
    private bool TryResolveAdmissionSlot(
        IReadOnlyList<LootEntry> reservedLoadout,
        int entryIndexPlusOne,
        EquipmentSlot slot,
        in CharacterAttributeState attributes,
        out int catalogIndexPlusOne,
        out string error)
    {
        catalogIndexPlusOne = 0;
        error = null;
        if (entryIndexPlusOne == 0) return true;
        int entryIndex = entryIndexPlusOne - 1;
        if (entryIndex < 0 || entryIndex >= reservedLoadout.Count)
        {
            error = "Prepared equipment reference is outside the reserved loadout.";
            return false;
        }

        LootEntry entry = reservedLoadout[entryIndex];
        if (!_lootCatalog.TryGetIndex(entry.LootId, out int catalogIndex) ||
            !_lootCatalog.TryGetByIndex(catalogIndex, out LootDefinition definition) ||
            !EquipmentSlotRules.IsCompatible(definition, slot))
        {
            error = $"Prepared '{entry.LootId.Value}' cannot occupy {slot}.";
            return false;
        }

        if (definition.Category == LootCategory.Weapon)
        {
            WeaponEligibilityFailure failure = TryResolveEligibleWeapon(
                catalogIndex, attributes, out _, out _);
            if (failure != WeaponEligibilityFailure.None)
            {
                error = failure == WeaponEligibilityFailure.RequirementsNotMet
                    ? $"Prepared weapon '{entry.LootId.Value}' does not meet attribute requirements."
                    : $"Prepared weapon '{entry.LootId.Value}' is invalid.";
                return false;
            }
        }

        catalogIndexPlusOne = catalogIndex + 1;
        return true;
    }

    private bool TryValidateInventoryUnit(
        int catalogIndexPlusOne,
        EquipmentUnitNetworkData modifiers,
        out RaidLootOriginTransfer originTransfer,
        out string error)
    {
        originTransfer = RaidLootOriginTransfer.Empty;
        error = null;
        if (catalogIndexPlusOne == 0) return true;
        if (!_lootCatalog.TryGetByIndex(catalogIndexPlusOne - 1, out LootDefinition definition))
        {
            error = "Prepared weapon catalog index is invalid.";
            return false;
        }

        LootTransferRequest request = CreateInventoryTransfer(definition.LootId);
        if (_lootReceiver.ValidateExtraction(request) == LootTransferFailureReason.None &&
            TryResolveUnitTransfer(request, catalogIndexPlusOne - 1, modifiers, out originTransfer))
        {
            return true;
        }

        error = $"Reserved loadout does not own prepared weapon '{definition.LootId.Value}'.";
        return false;
    }

    private bool TryCommitInventoryExtraction(
        int catalogIndexPlusOne,
        EquipmentUnitNetworkData modifiers,
        out RaidLootOriginTransfer originTransfer,
        out string error)
    {
        originTransfer = RaidLootOriginTransfer.Empty;
        error = null;
        if (catalogIndexPlusOne == 0) return true;
        _lootCatalog.TryGetByIndex(catalogIndexPlusOne - 1, out LootDefinition definition);
        LootTransferRequest request = CreateInventoryTransfer(definition.LootId);
        if (_lootReceiver.ValidateExtraction(request) != LootTransferFailureReason.None ||
            !TryResolveUnitTransfer(request, catalogIndexPlusOne - 1, modifiers, out originTransfer))
        {
            error = "Prepared Equipment ownership changed during initialization.";
            return false;
        }

        _lootReceiver.CommitRaidLootExtraction(request, originTransfer, modifiers);
        return true;
    }

    /// <summary>
    /// Resolves the exact admitted unit: the canonical origin, retargeted to the unit that carries
    /// <paramref name="unit"/> so an identical template with another record is never taken. The transfer holds only the
    /// origin; the record is passed to the receiver separately.
    /// </summary>
    private bool TryResolveUnitTransfer(in LootTransferRequest request, int catalogIndex,
        EquipmentUnitNetworkData unit, out RaidLootOriginTransfer transfer)
    {
        if (!_lootReceiver.TryResolveInventoryUnitTransfer(request, out transfer, out EquipmentUnitNetworkData resolved)) return false;
        if (resolved.Equals(unit)) return true;
        return _lootReceiver.TryFindInventoryUnit(catalogIndex, unit, out RaidLootOrigin origin) &&
            RaidLootOriginTransfer.TryCreate(origin, 1, out transfer);
    }

    private bool TryEncodeEntryModifiers(in LootEntry entry, out EquipmentUnitNetworkData data)
    {
        data = default;
        // An imbued piece without sockets or level is not a plain unit (TASK-348): it must reach the bind below.
        if (!entry.CarriesUnitData) return true;
        // Binds the sockets, level and imbuing of the unit to the kind and maximum of its template (TASK-344 T6a-4, TASK-348).
        return _lootCatalog.TryGet(entry.LootId.Value, out LootDefinition definition) &&
            entry.TryToUnitRecord(definition, _lootCatalog, out data, out _);
    }

    /// <summary>
    /// The equipped unit as a detached entry for exchange planning: a weapon with modifiers decodes them, every other unit is
    /// a plain entry because a shield or armor record travels beside the entry (the entry has no room for it).
    /// </summary>
    private bool TryGetSlotUnit(EquipmentSlot slot, out LootEntry entry)
    {
        entry = default;
        if (!TryGetSlotDefinition(slot, out LootDefinition definition)) return false;
        EquipmentUnitNetworkData modifiers = GetSlotModifiers(slot);
        if (modifiers.IsEmpty || definition.Category != LootCategory.Weapon)
        {
            entry = new LootEntry(definition.LootId, 1);
            return true;
        }
        if (definition.WeaponDefinition == null ||
            !modifiers.TryResolveWeapon(definition.WeaponDefinition.NaturalScalingAttribute, _lootCatalog,
                out WeaponInstanceModifiers decoded, out _)) return false;
        entry = new LootEntry(definition.LootId, 1, decoded, isEquipmentUnit: true);
        return true;
    }

    /// <summary>The origin of an equipped unit as a transfer; its record is read from the slot, never from the transfer.</summary>
    private static bool TryCreateSlotTransfer(EquipmentSlot slot, RaidLootOrigin origin, out RaidLootOriginTransfer transfer) =>
        RaidLootOriginTransfer.TryCreate(origin, 1, out transfer);

    /// <summary>
    /// The unit a container hands over: the exact record on the transfer. Whether it decodes for the destination template is
    /// checked by the caller (<see cref="EquipmentUnitNetworkData.TryValidateFor"/>), so a record is never stored under another kind.
    /// </summary>
    private static bool TryReadCarriedUnit(RaidLootOriginTransfer transfer, out EquipmentUnitNetworkData unit)
    {
        unit = transfer != null ? transfer.Record : default;
        return transfer != null;
    }

    private LootTransferRequest CreateInventoryTransfer(LootId lootId) => new(
        _lootReceiver.Id,
        _lootReceiver.Id,
        lootId,
        1,
        Runner != null ? Runner.Tick : 0);

    private bool TryResolveValidWeapon(int catalogIndex, out LootDefinition definition, out AttackConfig attackConfig)
    {
        definition = null;
        attackConfig = null;
        if (_lootCatalog == null || !_lootCatalog.TryGetByIndex(catalogIndex, out definition) ||
            definition.Category != LootCategory.Weapon || definition.WeaponDefinition == null ||
            !definition.WeaponDefinition.TryValidate(out _))
        {
            return false;
        }

        attackConfig = definition.WeaponDefinition.PrimaryAttack;
        return true;
    }

    private WeaponEligibilityFailure TryResolveEligibleWeapon(
        int catalogIndex,
        out LootDefinition definition,
        out AttackConfig attackConfig,
        out CharacterAttributeState attributes)
    {
        attributes = default;
        if (!TryResolveValidWeapon(catalogIndex, out definition, out attackConfig))
        {
            return WeaponEligibilityFailure.InvalidDefinition;
        }

        if (_participantLink == null || !_participantLink.TryGetCharacterAttributeState(out attributes))
        {
            return WeaponEligibilityFailure.AttributesUnavailable;
        }

        return definition.WeaponDefinition.AreAttributeRequirementsSatisfiedBy(attributes)
            ? WeaponEligibilityFailure.None
            : WeaponEligibilityFailure.RequirementsNotMet;
    }

    private WeaponEligibilityFailure TryResolveEligibleWeapon(
        int catalogIndex,
        in CharacterAttributeState attributes,
        out LootDefinition definition,
        out AttackConfig attackConfig)
    {
        if (!TryResolveValidWeapon(catalogIndex, out definition, out attackConfig))
        {
            return WeaponEligibilityFailure.InvalidDefinition;
        }

        return definition.WeaponDefinition.AreAttributeRequirementsSatisfiedBy(attributes)
            ? WeaponEligibilityFailure.None
            : WeaponEligibilityFailure.RequirementsNotMet;
    }

    private bool TryConfigureStrategy(
        WeaponDefinition weaponDefinition,
        EquipmentUnitNetworkData modifiers,
        AttackConfig attackConfig,
        in CharacterAttributeState attributes,
        out MonoBehaviour attackSource)
    {
        attackSource = null;
        if (!TryGetGemEffects(out GemEffectTotals gemEffects) ||
            !TryResolveWeaponHitDamage(weaponDefinition, modifiers, _lootCatalog, attributes, out float effectiveDamage,
                out EquipmentImbue imbue))
        {
            return false;
        }

        // The imbuing of the resolved record rides in the parameters (TASK-348): an accepted swing or shot copies it with its damage.
        AttackExecutionParameters parameters = CreateExecutionParameters(
            weaponDefinition, effectiveDamage, gemEffects.AttackSpeedBonus, imbue);
        if (!parameters.TryValidate(out _))
        {
            return false;
        }

        if (attackConfig is MeleeAttackConfig meleeConfig && _meleeAttack != null &&
            _meleeAttack.TryConfigure(meleeConfig, parameters))
        {
            attackSource = _meleeAttack;
            RememberPreparedStrategy(weaponDefinition, modifiers, attackSource, gemEffects.AttackSpeedBonus);
            return true;
        }

        if (attackConfig is RangedAttackConfig rangedConfig && _rangedAttack != null &&
            _projectileSpawner != null && _projectileSpawner.TryConfigure(rangedConfig) &&
            _rangedAttack.TryConfigure(rangedConfig, parameters))
        {
            attackSource = _rangedAttack;
            RememberPreparedStrategy(weaponDefinition, modifiers, attackSource, gemEffects.AttackSpeedBonus);
            return true;
        }

        return false;
    }

    private void RememberPreparedStrategy(WeaponDefinition weapon, EquipmentUnitNetworkData modifiers,
        MonoBehaviour source, float attackSpeedBonus)
    {
        _preparedAttackSpeedBonus = attackSpeedBonus;
        _preparedWeapon = weapon;
        _preparedModifiers = modifiers;
        _preparedSource = source;
        _preparedAttributeRevision = _participantLink != null && _participantLink.TryGetCharacterAttributeRevision(out int revision)
            ? revision : int.MinValue;
    }

    // A weapon that owns its projectile spawn point passes it on; otherwise the ranged config's offset applies.
    // Rapidez (Doc 25 section 8) divides the normal attack interval and nothing else: damage, range, knockback, release
    // delay, execution window and reload are the weapon's own, and ability cooldowns never come through here.
    internal static AttackExecutionParameters CreateExecutionParameters(
        WeaponDefinition weaponDefinition,
        float effectiveDamage,
        float attackSpeedBonus = 0f,
        EquipmentImbue imbue = default)
    {
        return new AttackExecutionParameters(
            effectiveDamage,
            weaponDefinition.DamageType,
            GemEffectRules.AttackInterval(weaponDefinition.AttackIntervalSeconds, attackSpeedBonus),
            weaponDefinition.Range,
            weaponDefinition.KnockbackForce,
            weaponDefinition.AttackReleaseSeconds,
            weaponDefinition.HasProjectileSpawnDistance ? weaponDefinition.ProjectileSpawnDistance : null,
            weaponDefinition.WearsBreakableFloorAsHeavyAttack,
            imbue.Element);
    }

    /// <summary>
    /// The base damage of one hit of a weapon unit: <c>floor(BaseDamage x (1 + scaling))</c> from the attributes and the unit's
    /// scaling. A unit with no scaling modifier of its own (no primary and no secondary) is a plain weapon as far as damage goes
    /// (ItemInstanceArchitecture section 4.4) and takes its scaling from the template, whatever else its record carries: sockets,
    /// gems or an elemental imbuing never change the damage of the hit. Before TASK-348 only the all-zero record took the template
    /// projection, so a unit whose record held anything else (sockets only) decoded to zero scaling and dealt less than the same
    /// weapon without them whenever its template scales; the elemental part of an imbued hit is computed from this same value.
    /// </summary>
    internal static bool TryResolveWeaponHitDamage(
        WeaponDefinition weaponDefinition,
        in EquipmentUnitNetworkData record,
        LootDefinitionCatalog catalog,
        in CharacterAttributeState attributes,
        out float effectiveDamage) =>
        TryResolveWeaponHitDamage(weaponDefinition, record, catalog, attributes, out effectiveDamage, out _);

    /// <summary>
    /// The same resolution, also returning the elemental imbuing of the unit (none for a plain or un-imbued unit) decoded from the
    /// same record, so the elemental part of a hit is computed from this very damage.
    /// </summary>
    internal static bool TryResolveWeaponHitDamage(
        WeaponDefinition weaponDefinition,
        in EquipmentUnitNetworkData record,
        LootDefinitionCatalog catalog,
        in CharacterAttributeState attributes,
        out float effectiveDamage,
        out EquipmentImbue imbue)
    {
        effectiveDamage = 0f;
        imbue = default;
        if (weaponDefinition == null) return false;
        WeaponInstanceModifiers instance;
        if (record.IsEmpty)
            instance = EquipmentInstance.PlainCache(weaponDefinition).Modifiers ?? default;
        else if (!record.TryResolveWeapon(weaponDefinition.NaturalScalingAttribute, catalog, out instance, out _))
            return false;
        else
        {
            imbue = instance.Imbue;
            if (!instance.HasPrimary && !instance.HasSecondary)
                instance = EquipmentInstance.PlainCache(weaponDefinition).Modifiers ?? default;
        }
        if (!WeaponScalingContributionsResolver.TryResolve(
                instance,
                weaponDefinition.NaturalScalingAttribute,
                out WeaponScalingContributions contributions))
        {
            return false;
        }

        return WeaponDamageCalculator.TryCalculate(
            weaponDefinition.BaseDamage,
            attributes,
            contributions,
            out effectiveDamage) && effectiveDamage > 0f;
    }

    private bool CanMutateEquipment() => _character != null && _character.IsAlive &&
        !(PlayerDownedGate.IsDowned(_character) || PlayerConsumptionGate.IsConsuming(_character) ||
            PlayerStunGate.IsStunned(_character) || PlayerShieldDefenseGate.IsDefending(_character) ||
            PlayerManaFountainGate.IsChanneling(_character)) &&
        (_matchController == null || _matchController.Phase == NetworkMatchController.MatchPhase.InProgress);

    private bool MatchesSlot(EquipmentSlot slot, LootEntry? expected)
    {
        bool hasCurrent = TryGetSlotLoot(slot, out LootEntry current);
        return expected.HasValue ? hasCurrent && current == expected.Value : !hasCurrent;
    }

    private bool MatchesSlotOrigin(EquipmentSlot slot, RaidLootOrigin? expected)
    {
        bool hasCurrent = TryGetSlotRaidOrigin(slot, out RaidLootOrigin current);
        return expected.HasValue ? hasCurrent && current == expected.Value : !hasCurrent;
    }

    private int GetCatalogIndexPlusOne(EquipmentSlot slot) => IsEquipmentReadable
        ? slot switch
        {
            EquipmentSlot.WeaponSetAMainHand => WeaponSetAMainHandCatalogIndexPlusOne,
            EquipmentSlot.WeaponSetBMainHand => WeaponSetBMainHandCatalogIndexPlusOne,
            EquipmentSlot.WeaponSetAOffHand => WeaponSetAOffHandCatalogIndexPlusOne,
            EquipmentSlot.WeaponSetBOffHand => WeaponSetBOffHandCatalogIndexPlusOne,
            EquipmentSlot.Helmet => HelmetCatalogIndexPlusOne,
            EquipmentSlot.Armor => ArmorCatalogIndexPlusOne,
            EquipmentSlot.Gloves => GlovesCatalogIndexPlusOne,
            EquipmentSlot.Boots => BootsCatalogIndexPlusOne,
            EquipmentSlot.Necklace => NecklaceCatalogIndexPlusOne,
            _ => 0
        }
        : 0;

    private void SetCatalogIndexPlusOne(EquipmentSlot slot, int value)
    {
        switch (slot)
        {
            case EquipmentSlot.WeaponSetAMainHand: WeaponSetAMainHandCatalogIndexPlusOne = value; break;
            case EquipmentSlot.WeaponSetBMainHand: WeaponSetBMainHandCatalogIndexPlusOne = value; break;
            case EquipmentSlot.WeaponSetAOffHand: WeaponSetAOffHandCatalogIndexPlusOne = value; break;
            case EquipmentSlot.WeaponSetBOffHand: WeaponSetBOffHandCatalogIndexPlusOne = value; break;
            case EquipmentSlot.Helmet: HelmetCatalogIndexPlusOne = value; break;
            case EquipmentSlot.Armor: ArmorCatalogIndexPlusOne = value; break;
            case EquipmentSlot.Gloves: GlovesCatalogIndexPlusOne = value; break;
            case EquipmentSlot.Boots: BootsCatalogIndexPlusOne = value; break;
            case EquipmentSlot.Necklace: NecklaceCatalogIndexPlusOne = value; break;
        }

        SetSlotModifiers(slot, default);
    }

    private EquipmentUnitNetworkData GetSlotModifiers(EquipmentSlot slot) => IsEquipmentReadable
        ? slot switch
        {
            EquipmentSlot.WeaponSetAMainHand => WeaponSetAMainHandModifiers,
            EquipmentSlot.WeaponSetBMainHand => WeaponSetBMainHandModifiers,
            EquipmentSlot.WeaponSetAOffHand => WeaponSetAOffHandModifiers,
            EquipmentSlot.WeaponSetBOffHand => WeaponSetBOffHandModifiers,
            EquipmentSlot.Helmet => HelmetModifiers,
            EquipmentSlot.Armor => ArmorModifiers,
            EquipmentSlot.Gloves => GlovesModifiers,
            EquipmentSlot.Boots => BootsModifiers,
            EquipmentSlot.Necklace => NecklaceModifiers,
            _ => default
        }
        : default;

    private void SetSlotModifiers(EquipmentSlot slot, EquipmentUnitNetworkData value)
    {
        switch (slot)
        {
            case EquipmentSlot.WeaponSetAMainHand: WeaponSetAMainHandModifiers = value; break;
            case EquipmentSlot.WeaponSetBMainHand: WeaponSetBMainHandModifiers = value; break;
            case EquipmentSlot.WeaponSetAOffHand: WeaponSetAOffHandModifiers = value; break;
            case EquipmentSlot.WeaponSetBOffHand: WeaponSetBOffHandModifiers = value; break;
            case EquipmentSlot.Helmet: HelmetModifiers = value; break;
            case EquipmentSlot.Armor: ArmorModifiers = value; break;
            case EquipmentSlot.Gloves: GlovesModifiers = value; break;
            case EquipmentSlot.Boots: BootsModifiers = value; break;
            case EquipmentSlot.Necklace: NecklaceModifiers = value; break;
        }
    }

    /// <summary>
    /// Observes only the weapon state that can rebuild the combat strategy. Armor slots and the necklace are
    /// deliberately excluded so equipping a piece never reconfigures the active attack.
    /// </summary>
    private bool HasReplicatedWeaponStateChanged() =>
        _appliedSlot1 != WeaponSetAMainHandCatalogIndexPlusOne ||
        _appliedSlot2 != WeaponSetBMainHandCatalogIndexPlusOne ||
        _appliedOffHandA != WeaponSetAOffHandCatalogIndexPlusOne ||
        _appliedOffHandB != WeaponSetBOffHandCatalogIndexPlusOne ||
        !_appliedModifiers[0].Equals(WeaponSetAMainHandModifiers) ||
        !_appliedModifiers[1].Equals(WeaponSetBMainHandModifiers) ||
        !_appliedModifiers[2].Equals(WeaponSetAOffHandModifiers) ||
        !_appliedModifiers[3].Equals(WeaponSetBOffHandModifiers) ||
        _appliedActiveSlot != ActiveWeaponSetSlotValue ||
        _participantLink == null ||
        !_participantLink.TryGetCharacterAttributeRevision(out int attributeRevision) ||
        _appliedAttributeRevision != attributeRevision;

    private void CaptureAppliedState()
    {
        _appliedSlot1 = WeaponSetAMainHandCatalogIndexPlusOne;
        _appliedSlot2 = WeaponSetBMainHandCatalogIndexPlusOne;
        _appliedOffHandA = WeaponSetAOffHandCatalogIndexPlusOne;
        _appliedOffHandB = WeaponSetBOffHandCatalogIndexPlusOne;
        _appliedModifiers[0] = WeaponSetAMainHandModifiers;
        _appliedModifiers[1] = WeaponSetBMainHandModifiers;
        _appliedModifiers[2] = WeaponSetAOffHandModifiers;
        _appliedModifiers[3] = WeaponSetBOffHandModifiers;
        _appliedActiveSlot = ActiveWeaponSetSlotValue;
        _appliedAttributeRevision = _participantLink != null &&
            _participantLink.TryGetCharacterAttributeRevision(out int revision)
                ? revision
                : int.MinValue;
    }

    private void CacheDependencies()
    {
        _abilityRuntime = GetComponent<PlayerAbilityRuntimeNetworkController>();
        _character = _characterSource as ICharacter;
        _character ??= GetComponent<ICharacter>();
        _raidOriginState ??= GetComponent<PlayerRaidLootOriginState>();
        _participantLink ??= GetComponent<RaidAvatarParticipantLink>();
    }

    /// <summary>Dependencies every Equipment operation needs, weapons and armor alike.</summary>
    private bool ValidateEquipmentDependencies()
    {
        if (_lootCatalog != null && _lootReceiver != null && _character != null && _raidOriginState != null)
        {
            return true;
        }

        Debug.LogError($"{nameof(PlayerWeaponEquipmentNetworkController)} has missing Equipment dependencies.", this);
        return false;
    }

    /// <summary>
    /// Dependencies needed only to resolve, activate or rebuild a weapon. Equipping armor must
    /// never fail because a combat strategy is unassigned.
    /// </summary>
    private bool ValidateWeaponDependencies()
    {
        if (_combatController != null && _meleeAttack != null && _rangedAttack != null &&
            _projectileSpawner != null)
        {
            return true;
        }

        Debug.LogError($"{nameof(PlayerWeaponEquipmentNetworkController)} has missing weapon dependencies.", this);
        return false;
    }

    // The RPC transports the kind as int while the enum is byte-backed, so Enum.IsDefined would
    // reject the boxed value outright. The range check mirrors EquipmentSlotRules.IsValidSlotValue.
    private static bool IsValidRequestKind(int value) =>
        value == (int)EquipmentRequestKind.Equip || value == (int)EquipmentRequestKind.Unequip || value == (int)EquipmentRequestKind.ContainerEquip;

    private static bool WasAccepted(in RpcInvokeInfo invokeInfo, bool hasStateAuthority) =>
        invokeInfo.SendMessageResult == RpcSendMessageResult.Sent ||
        hasStateAuthority && invokeInfo.LocalInvokeResult == RpcLocalInvokeResult.Invoked;
}
