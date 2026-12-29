using UnityEngine;
using Grimhold.Backend;

/// <summary>
/// Creates one process-local stash context that survives scene and NetworkRunner transitions.
/// Durable profile state will be supplied and confirmed by the authenticated backend flow.
///
/// Initialization is split into two phases:
/// 1. BeforeSceneLoad creates the DontDestroyOnLoad GameObject.
/// 2. InitializeWithProfile is called after login supplies the backend CharacterId.
/// </summary>
public static class ApplicationStashServiceBootstrapper
{
    private const string ContextName = "ApplicationStashContext";

    /// <summary>First backend inventory schema whose gems are non-stackable instances with id and Origin (TASK-343).</summary>
    public const int GemInstanceSchemaVersion = 4;

    /// <summary>First backend inventory schema with gem sockets on every equipment piece, up to its maximum (TASK-344).</summary>
    public const int GemSocketsSchemaVersion = 5;

    /// <summary>First backend inventory schema with an optional elemental imbuing on weapons, shields and armor (TASK-348).</summary>
    public const int ImbueSchemaVersion = GemImbuingRules.ImbueSchemaVersion;

    /// <summary>First backend inventory schema whose stackables carry provenance (origin + expedition, FIX-104).</summary>
    public const int ProvenanceSchemaVersion = ItemProvenance.SchemaVersion;

    /// <summary>First backend inventory schema carrying per-unit loot traceability and FIFO lots (US-102).</summary>
    public const int TraceabilitySchemaVersion = ItemProvenance.TraceabilitySchemaVersion;
    public const int MaxInventorySchemaVersion = TraceabilitySchemaVersion;

    /// <summary>
    /// Schemas whose Town protocol returns authoritative full snapshots with unique instances: v3 (equipment), v4
    /// (equipment and gems), v5 (gem sockets on every piece), v6 (elemental imbuing), v7 (loot provenance on stackables), and v8 (per-unit traceability). Town
    /// gates must use this instead of comparing against one version.
    /// </summary>
    public static bool IsInstanceSchema(int schema) => schema >= 3 && schema <= MaxInventorySchemaVersion;

    /// <summary>Schemas with physical Town slots: v2 stacks plus every instance schema.</summary>
    public static bool SupportsSlots(int schema) => schema == 2 || IsInstanceSchema(schema);

    private static ApplicationStashContext _context;
    private static LocalProfilePersistenceConfiguration _configuration;
    private static ProfileId _initializedProfileId;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset()
    {
        _context = null;
        _configuration = null;
        _initializedProfileId = default;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    public static void Initialize()
    {
        if (Object.FindAnyObjectByType<ApplicationStashContext>() != null)
        {
            return;
        }

        _configuration = Resources.Load<LocalProfilePersistenceConfiguration>("LocalProfilePersistenceConfiguration");
        if (_configuration == null ||
            _configuration.LootCatalog == null ||
            _configuration.AbilityCatalog == null)
        {
            Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Local profile configuration, loot catalog, or ability catalog is missing.");
            return;
        }

        var contextObject = new GameObject(ContextName);
        _context = contextObject.AddComponent<ApplicationStashContext>();
        Object.DontDestroyOnLoad(contextObject);

        // Attempt immediate initialization if a valid ProfileId is already available
        // (e.g. during an Editor domain reload mid-session).
        var profileId = LocalProfileProvider.GetOrCreateLocalProfile();
        if (profileId.IsValid)
        {
            InitializeStore(profileId);
        }
        else
        {
            Debug.Log($"[{nameof(ApplicationStashServiceBootstrapper)}] Context created. Waiting for login to provide a ProfileId.");
        }
    }

    /// <summary>
    /// Initializes the stash store for the given profile. Called by LoginFlowController
    /// after a successful login. Safe to call only once per profile per session.
    /// </summary>
    public static bool InitializeWithProfile(ProfileId profileId, Grimhold.Backend.InventoryData? inventoryData = null, Grimhold.Backend.ProgressionData? progressionData = null, bool allowCorruptCacheRecovery = false)
    {
        if (!profileId.IsValid)
        {
            Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] InitializeWithProfile called with an invalid ProfileId.");
            return false;
        }

        if (_initializedProfileId == profileId)
        {
            Debug.Log($"[{nameof(ApplicationStashServiceBootstrapper)}] Store already initialized for ProfileId {profileId.Value}. Skipping.");
            return _context != null && _context.IsAvailable;
        }

        if (_context == null)
        {
            Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Context not created yet. Was BeforeSceneLoad suppressed?");
            return false;
        }

        if (_configuration == null ||
            _configuration.LootCatalog == null ||
            _configuration.AbilityCatalog == null)
        {
            Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Configuration unavailable during deferred initialization.");
            return false;
        }

        return InitializeStore(profileId, inventoryData, progressionData, allowCorruptCacheRecovery);
    }

    private static bool InitializeStore(ProfileId profileId, Grimhold.Backend.InventoryData? inventoryData = null, Grimhold.Backend.ProgressionData? progressionData = null, bool allowCorruptCacheRecovery = false)
    {
        var contextObject = _context.gameObject;

        var fileStore = new LocalProfileFileStore();
        var repository = new LocalProfileRepository(
            fileStore,
            Application.persistentDataPath,
            _configuration.AbilityCatalog);
        if (!PrepareRepositoryForLogin(repository, profileId, _configuration.LootCatalog,
                _configuration.AbilityCatalog, inventoryData, progressionData, allowCorruptCacheRecovery))
        {
            return false;
        }

        var missionClock = new AdjustableMissionClock(SystemUtcMissionClock.Instance);
        var store = new LocalProfileStore(
            repository,
            profileId,
            _configuration.LootCatalog,
            _configuration.MissionCatalog,
            _configuration.AbilityCatalog,
            _configuration.StashCapacity,
            _configuration.MissionGuildConfiguration,
            missionClock,
            narrativeChainCatalog: _configuration.NarrativeChainCatalog);
        Grimhold.Backend.ExtractionReceiptData pendingServerExtraction = default;
        bool hasPendingServerExtraction = store.PendingExtractionCommit == null &&
            HasPendingServerAuthoritativeExtraction(inventoryData, out pendingServerExtraction);
        string usedReservationId = hasPendingServerExtraction
            ? null
            : ResolveAdmissionMarkOnLogin(store, inventoryData);
        bool? orphanRollback = null;
        string orphanReservationId = store.PendingReservation?.ReservationId;
        // The extraction succeeded locally, so its own reservation is never rolled back. Only that one may be
        // released later as a loss, so the retry receives the proven id and never the orphan id.
        string playedReservationId = ConfirmPlayedReservationOnLogin(store, inventoryData);
        if (store.PendingDefeatCommit != null)
        {
            // Do not orphan-rollback either the played reservation or a later one. The
            // receipt-bound completion discards only the exact played reservation in one write.
        }
        else if (store.PendingExtractionCommit != null)
        {
            Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] Retrying pending extraction commit from a previous session crash.");
            
            // Start the retry only after the application reconciliation service is initialized.
        }
        else if (hasPendingServerExtraction)
        {
            // FIX-09: The Host published an authoritative extraction result before the client
            // disconnected prior to receiving the ACK RPC. Do NOT clear pendingReservation as a loss;
            // consume and reconcile the authoritative result once services are initialized.
            Debug.LogWarning(
                $"[{nameof(ApplicationStashServiceBootstrapper)}] Unconsumed authoritative extraction detected on backend " +
                $"(raidId={pendingServerExtraction.raidId}, seq={pendingServerExtraction.resultSequence}). Recovering instead of discarding reservation.");
        }
        else if (store.PendingReservation != null)
        {
            bool admitted = inventoryData.HasValue &&
                !string.IsNullOrEmpty(inventoryData.Value.pendingReservation.admittedAt);
            Debug.LogWarning(admitted
                ? $"[{nameof(ApplicationStashServiceBootstrapper)}] Discarding admitted orphaned loadout reservation as a loss."
                : $"[{nameof(ApplicationStashServiceBootstrapper)}] Rolling back orphaned loadout reservation from a previous session crash.");
            StashOperationResult recovery = TryResolveOrphanedReservation(store, admitted);
            // Login stays available, as before: the backend is left untouched and the next
            // hydration retries the orphan.
            if (recovery != StashOperationResult.Success)
                Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Orphan reservation recovery failed: {recovery}. Backend cleanup skipped.");
            else
                orphanRollback = !admitted;
        }

        var stashService = contextObject.AddComponent<InMemoryPlayerStashService>();
        var loadoutService = contextObject.AddComponent<InMemoryPlayerLoadoutService>();
        var currencyService = contextObject.AddComponent<InMemoryPlayerCurrencyService>();
        var shopTransactionService = contextObject.AddComponent<RemoteShopTransactionService>();
        
        // Add RemoteInventoryService to handle backend operations
        var remoteInventoryService = contextObject.AddComponent<RemoteInventoryService>();
        remoteInventoryService.Initialize(_configuration, store, _context.BuybackLedger);
        if (orphanRollback.HasValue)
        {
            _ = ClearOrphanedReservationAsync(remoteInventoryService, orphanRollback.Value, orphanReservationId);
        }
        if (usedReservationId != null)
        {
            _ = ResolveAdmissionMarkedReservationAsync(remoteInventoryService, usedReservationId);
        }

        // Add ProfileReconciliationService to handle automatic retry and hydration on conflicts
        var reconciliationService = contextObject.AddComponent<ProfileReconciliationService>();
        reconciliationService.Initialize(_configuration, store, _context.BuybackLedger);

        stashService.Initialize(store);
        loadoutService.Initialize(store);
        currencyService.Initialize(store);
        var abilityPurchaseService = contextObject.AddComponent<RemoteAbilityPurchaseService>();
        abilityPurchaseService.Initialize(store, reconciliationService);
        var missionClaimService = contextObject.AddComponent<RemoteMissionClaimService>();
        missionClaimService.Initialize(store, reconciliationService);
        shopTransactionService.Initialize(store, _configuration, reconciliationService, _context.BuybackLedger);
        _context.Initialize(store, stashService, loadoutService, currencyService, shopTransactionService, abilityPurchaseService, missionClaimService);
        // HydrateSnapshot deliberately excludes this memory-only, backend-owned ledger.
        if (inventoryData.HasValue) _context.HydrateBuyback(inventoryData.Value);

        if (store.PendingExtractionCommit != null)
        {
            var authToken = ApplicationAuthContext.Instance?.Token;
            var backendConfig = BackendConfigurationProvider.Resolve();
            if (!string.IsNullOrEmpty(authToken) && backendConfig != null)
                _ = RetryPendingExtractionAsync(store, backendConfig, authToken, reconciliationService,
                    remoteInventoryService, playedReservationId);
        }
        else if (hasPendingServerExtraction)
        {
            var authToken = ApplicationAuthContext.Instance?.Token;
            var backendConfig = BackendConfigurationProvider.Resolve();
            if (!string.IsNullOrEmpty(authToken) && backendConfig != null)
            {
                _ = RecoverPendingAuthoritativeExtractionAsync(
                    pendingServerExtraction,
                    request => InventoryClient.CommitExtractionUnifiedAsync(backendConfig, authToken, request),
                    () => reconciliationService.ReconcileAsync());
            }
        }

        if (store.PendingDefeatCommit != null)
            _ = RetryPendingDefeatAsync(store, receipt => remoteInventoryService.CommitDefeatUnifiedAsync(receipt),
                reconciliationService.ReconcileAsync,
                async id => (await remoteInventoryService.ClearPendingReservationAsync(id)).success);

        _initializedProfileId = profileId;
        Debug.Log($"[{nameof(ApplicationStashServiceBootstrapper)}] Store initialized for ProfileId {profileId.Value}.");
        return true;
    }

    private static bool PrepareRepositoryForLogin(
        LocalProfileRepository repository,
        ProfileId profileId,
        LootDefinitionCatalog catalog,
        AbilityDefinitionCatalog abilityCatalog,
        InventoryData? inventoryData,
        ProgressionData? progressionData,
        bool recoveryAllowed)
    {
        if (!repository.Initialize(profileId, catalog))
        {
            if (recoveryAllowed && repository.CanRecoverCorruptCache &&
                inventoryData.HasValue && progressionData.HasValue &&
                inventoryData.Value.revision == progressionData.Value.revision)
            {
                var candidate = new LocalProfileSnapshot { ProfileId = profileId };
                if (!HydrateSnapshot(profileId, candidate, inventoryData, progressionData, catalog, abilityCatalog))
                    return false;

                if (!repository.TryRecoverCorruptCache(profileId, candidate, out string recoveryError))
                {
                    Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Corrupt profile recovery could not be saved: {recoveryError}");
                    return false;
                }

                Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] Corrupt local cache replaced from authenticated backend data. Unsent local state cannot be recovered.");
                return true;
            }

            Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Local profile unavailable: {repository.LastError}");
            return false;
        }

        if (inventoryData.HasValue || progressionData.HasValue)
        {
            // Hydrate a clone and persist it, so the repository only ever holds a snapshot
            // that passed the same save path every later Commit uses.
            LocalProfileSnapshot hydrated = repository.Snapshot.Clone();
            if (!HydrateSnapshot(profileId, hydrated, inventoryData, progressionData, catalog, abilityCatalog))
            {
                return false;
            }

            if (!repository.TrySave(hydrated, out string saveError))
            {
                Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Hydrated profile could not be saved: {saveError}");
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Updates the local snapshot with authoritative data from the backend.
    /// Note: The following local-only or unsynced fields are NOT overwritten by the backend:
    /// - ActiveMissions
    /// - PreparedAbilities (unless revalidation fails due to attribute changes)
    /// - QuickSlots
    /// - Shop receipts
    /// - PendingExtractionCommit
    /// - PendingDefeatCommit and its unsent progression/attributes/receipt watermark
    /// - Off Hand weapon assignments
    ///
    /// Every input is validated before anything is written, so a rejected payload leaves the
    /// snapshot untouched. Item lists are normalized to what the save codec accepts: unknown
    /// LootIds and non-positive amounts are skipped; physical entries are never merged. A Loadout over
    /// its slot capacity is accepted as is; the Store only allows operations that reduce it.
    /// </summary>
    public static bool HydrateSnapshot(
        ProfileId profileId,
        LocalProfileSnapshot snapshot,
        Grimhold.Backend.InventoryData? inventoryData,
        Grimhold.Backend.ProgressionData? progressionData,
        LootDefinitionCatalog catalog,
        AbilityDefinitionCatalog abilityCatalog)
    {
        CharacterAttributeState? validatedAttributes = null;
        PreparedAbilityLoadout? validatedAbilities = null;
        System.Collections.Generic.List<AbilityId> backendUnlockedAbilities = null;

        if (progressionData.HasValue)
        {
            var prog = progressionData.Value;
            var attr = prog.characterAttributes;
            if (!CharacterAttributeState.TryCreate(
                attr.vitality, attr.resistance, attr.strength,
                attr.dexterity, attr.intelligence, attr.luck, attr.availablePoints,
                out var state))
            {
                Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Hydration failed: invalid character attributes.");
                return false;
            }

            if (prog.unlockedAbilities != null)
            {
                backendUnlockedAbilities = new System.Collections.Generic.List<AbilityId>();
                foreach (var rawId in prog.unlockedAbilities)
                {
                    if (string.IsNullOrWhiteSpace(rawId)) continue;
                    var abilityId = new AbilityId(rawId);
                    if (abilityCatalog != null && !abilityCatalog.TryGet(abilityId, out _))
                    {
                        Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] Hydration skipped unknown ability '{rawId}'.");
                        continue;
                    }
                    if (!backendUnlockedAbilities.Contains(abilityId))
                    {
                        backendUnlockedAbilities.Add(abilityId);
                    }
                }
            }

            var abilityContext = backendUnlockedAbilities ?? snapshot.UnlockedAbilities;
            if (!PreparedAbilityLoadout.TryRevalidateAfterAttributeChange(
                    snapshot.PreparedAbilities,
                    abilityContext,
                    snapshot.PendingDefeatCommit != null ? snapshot.CharacterAttributes : state,
                    abilityCatalog,
                    out PreparedAbilityLoadout revalidatedAbilities,
                    out string abilityError))
            {
                Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] Hydration found invalid prepared abilities ({abilityError}). Clearing local abilities.");
                revalidatedAbilities = default;
            }

            validatedAttributes = state;
            validatedAbilities = revalidatedAbilities;
        }

        System.Collections.Generic.List<StashItem> stash = null;
        System.Collections.Generic.List<StashItem> loadout = null;
        System.Collections.Generic.List<StashItem> reservationItems = null;
        PreparedEquipmentLoadout equipment = default, reservedEquipment = default;
        bool legacySockets = false;
        if (inventoryData.HasValue)
        {
            var data = inventoryData.Value;
            if (data.currency < 0)
            {
                Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Hydration failed: negative currency.");
                return false;
            }

            int schema = data.inventorySchemaVersion == 0 ? 1 : data.inventorySchemaVersion;
            // Documents older than schema 4 may still hold the retired placeholder gems in weapon sockets (the backend keeps them
            // readable while the gem gate is off): keep them as stored and stay gated until a schema 4 hydration replaces them.
            legacySockets = schema < GemInstanceSchemaVersion && AllowsLegacyGemSockets(data, catalog);
            if ((schema < 1 || schema > MaxInventorySchemaVersion) ||
                !TryNormalizeItems(data.stash, catalog, "stash", out stash, schema, legacySockets) ||
                !TryNormalizeItems(data.loadout, catalog, "loadout", out loadout, schema, legacySockets) ||
                (!string.IsNullOrEmpty(data.pendingReservation.reservationId) &&
                 !TryNormalizeItems(data.pendingReservation.items, catalog, "reservation", out reservationItems, schema, legacySockets)))
            {
                return false;
            }
            bool traceability = schema >= TraceabilitySchemaVersion;
            if (!data.preparedEquipment.TryToLoadout(catalog, schema >= 3, out equipment, out _, schema >= GemInstanceSchemaVersion, legacySockets, schema >= GemSocketsSchemaVersion, schema >= ImbueSchemaVersion, traceability) ||
                (!string.IsNullOrEmpty(data.pendingReservation.reservationId) &&
                 !data.pendingReservation.preparedEquipment.TryToLoadout(catalog, schema >= 3, out reservedEquipment, out _, schema >= GemInstanceSchemaVersion, legacySockets, schema >= GemSocketsSchemaVersion, schema >= ImbueSchemaVersion, traceability))) return false;
            if (schema >= 3 && !HaveUniqueInstanceIds(stash, loadout, reservationItems, equipment, reservedEquipment)) return false;
        }

        if (inventoryData.HasValue)
        {
            var data = inventoryData.Value;
            snapshot.Currency = data.currency;
            snapshot.RequiresEquipmentHydration = legacySockets;
            snapshot.InventorySchemaVersion = data.inventorySchemaVersion == 0 ? 1 : data.inventorySchemaVersion;
            snapshot.Stash.Clear();
            snapshot.Stash.AddRange(stash);

            if (data.loadout != null && snapshot.PendingExtractionCommit == null)
            {
                snapshot.Loadout.Clear();
                snapshot.Loadout.AddRange(loadout);
            }

            if (snapshot.PendingExtractionCommit == null)
            {
                snapshot.PreparedEquipment = equipment;
            }

            if (!string.IsNullOrEmpty(data.pendingReservation.reservationId))
            {
                var res = data.pendingReservation;
                snapshot.PendingReservation = new PendingLoadoutReservation(res.reservationId, reservationItems, reservedEquipment);
            }
            else if (snapshot.PendingExtractionCommit == null)
            {
                snapshot.PendingReservation = null;
            }

            if (data.lastAppliedExtractionReceipt.resultSequence > 0)
            {
                snapshot.AppliedExtractionReceipts.Clear();
                snapshot.AppliedExtractionReceipts.Add(new ExtractionReceipt(
                    data.lastAppliedExtractionReceipt.raidId,
                    profileId,
                    data.lastAppliedExtractionReceipt.resultSequence
                ));
            }
            
            snapshot.RemoteRevision = data.revision;
        }

        if (progressionData.HasValue)
        {
            var prog = progressionData.Value;
            if (snapshot.PendingDefeatCommit == null)
            {
                snapshot.Level = prog.level > 0 ? prog.level : 1;
                snapshot.CurrentExperience = prog.experience > 0 ? prog.experience : 0;
                if (prog.lastAppliedProgressionResultSequence > 0)
                {
                    snapshot.LastAppliedProgressionResultSequence = prog.lastAppliedProgressionResultSequence;
                    var receipt = new ProgressionReceipt(
                        "backend-sync", profileId, prog.lastAppliedProgressionResultSequence,
                        snapshot.CurrentExperience, snapshot.Level);
                    snapshot.LastProgressionReceipt = receipt;
                    snapshot.AppliedProgressionReceipts.Clear();
                    snapshot.AppliedProgressionReceipts.Add(receipt);
                }
                else
                {
                    snapshot.LastAppliedProgressionResultSequence = 0;
                    snapshot.LastProgressionReceipt = null;
                    snapshot.AppliedProgressionReceipts.Clear();
                }
                snapshot.CharacterAttributes = validatedAttributes.Value;
            }
            
            if (backendUnlockedAbilities != null)
            {
                snapshot.UnlockedAbilities.Clear();
                snapshot.UnlockedAbilities.AddRange(backendUnlockedAbilities);
            }

            snapshot.PreparedAbilities = validatedAbilities.Value;
            snapshot.RemoteRevision = prog.revision;
        }

        return true;
    }

    public static bool TryNormalizeItems(
        InventoryItemData[] items,
        LootDefinitionCatalog catalog,
        string label,
        out System.Collections.Generic.List<StashItem> normalized,
        int inventorySchemaVersion,
        bool legacySockets = false)
    {
        normalized = new System.Collections.Generic.List<StashItem>();
        if (items == null) return true;

        var slots = new System.Collections.Generic.HashSet<int>();
        for (int index = 0; index < items.Length; index++)
        {
            var item = items[index];
            int slot = inventorySchemaVersion >= 2 ? item.slot : index;
            if (slot < 0 || !slots.Add(slot))
            {
                Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Hydration failed: {label} has invalid or duplicate slots.");
                return false;
            }
            if (string.IsNullOrWhiteSpace(item.lootId) || catalog == null || !catalog.TryGet(item.lootId, out var definition))
                continue;
            EquipmentInstance instance = null;
            GemInstance gemInstance = default;
            // Schema v4 (TASK-343): every gem is one unit with its own instance; v3 gems are plain stacks.
            bool gem = definition.GemDefinition != null && inventorySchemaVersion >= GemInstanceSchemaVersion;
            if (inventorySchemaVersion >= 3 &&
                (((EquipmentInstance.IsEquipment(definition) || gem) != (item.instance != null)) ||
                 (item.instance != null && item.amount != 1))) return false;
            if (item.amount <= 0) continue;
            bool traceability = inventorySchemaVersion >= TraceabilitySchemaVersion;
            if (gem)
            {
                if (!item.instance.TryToGemInstance(definition, out gemInstance, out _, traceability)) return false;
            }
            else if (item.instance != null &&
                !item.instance.TryToInstance(definition, inventorySchemaVersion >= 3, out instance, out _, legacySockets ? null : catalog, inventorySchemaVersion >= GemInstanceSchemaVersion,
                    inventorySchemaVersion >= GemSocketsSchemaVersion, inventorySchemaVersion >= ImbueSchemaVersion, traceability)) return false;
            // Schema 8 stackables carry FIFO traceability lots; schema 7 carries flat provenance; older schemas are non-eligible.
            LootTraceabilityLot[] lots = null;
            string origin = null, expeditionId = null;
            if (traceability && instance == null && !gem)
            {
                if (item.lots != null)
                {
                    if (!LootTraceabilityLotData.TryToLots(item.lots, item.amount, out lots, out _)) return false;
                }
                else
                {
                    lots = LootTraceabilityLotRules.LegacyFromV7Provenance(item.amount, item.origin, item.expeditionId);
                }
            }
            else if (inventorySchemaVersion >= ItemProvenance.SchemaVersion && instance == null && !gem)
            {
                ItemProvenance.FromWire(item.origin, item.expeditionId, out origin, out expeditionId);
            }
            normalized.Add(new StashItem(definition.LootId, item.amount, slot, instance, expeditionId, origin, gemInstance, lots));
        }
        normalized.Sort((a, b) => a.Slot.CompareTo(b.Slot));

        return true;
    }

    /// <summary>
    /// True when the inventory document holds a legacy placeholder gem id (<see cref="GemCatalogRules.LegacyV3GemIds"/>) in a
    /// weapon socket and every other installed gem is a valid catalog gem. Legacy sockets are kept as stored without catalog
    /// validation, so any other invalid socket anywhere in the document withholds the tolerance and the document is rejected.
    /// </summary>
    public static bool AllowsLegacyGemSockets(InventoryData data, LootDefinitionCatalog catalog)
    {
        bool hasLegacy = false, hasInvalid = false;
        static void Scan(InventoryItemData[] items, LootDefinitionCatalog catalog, ref bool hasLegacy, ref bool hasInvalid)
        {
            if (items == null) return;
            foreach (var item in items)
                item.instance?.ScanLegacyTolerance(catalog, ref hasLegacy, ref hasInvalid);
        }
        static void ScanPrepared(PreparedEquipmentData equipment, LootDefinitionCatalog catalog, ref bool hasLegacy, ref bool hasInvalid)
        {
            if (equipment.instances == null) return;
            foreach (var instance in equipment.instances.Values)
                instance?.ScanLegacyTolerance(catalog, ref hasLegacy, ref hasInvalid);
        }
        Scan(data.stash, catalog, ref hasLegacy, ref hasInvalid);
        Scan(data.loadout, catalog, ref hasLegacy, ref hasInvalid);
        Scan(data.pendingReservation.items, catalog, ref hasLegacy, ref hasInvalid);
        ScanPrepared(data.preparedEquipment, catalog, ref hasLegacy, ref hasInvalid);
        ScanPrepared(data.pendingReservation.preparedEquipment, catalog, ref hasLegacy, ref hasInvalid);
        return hasLegacy && !hasInvalid;
    }

    public static bool HaveUniqueInstanceIds(
        System.Collections.Generic.IReadOnlyList<StashItem> stash,
        System.Collections.Generic.IReadOnlyList<StashItem> loadout,
        System.Collections.Generic.IReadOnlyList<StashItem> reservation,
        PreparedEquipmentLoadout equipment, PreparedEquipmentLoadout reservedEquipment)
    {
        // Equipment and gems share one id space (TASK-343), including gems installed in weapon sockets.
        var ids = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        foreach (var list in new[] { stash, loadout, reservation })
        {
            if (list == null) continue;
            foreach (var item in list)
                if (!TryClaimInstanceIds(ids, item.Instance) || (item.GemInstance.IsPresent && !ids.Add(item.GemInstance.InstanceId))) return false;
        }
        foreach (var prepared in new[] { equipment, reservedEquipment })
            foreach (var slot in EquipmentSlotRules.AllSlots)
                if (!TryClaimInstanceIds(ids, prepared.GetInstance(slot))) return false;
        return true;
    }

    private static bool TryClaimInstanceIds(System.Collections.Generic.HashSet<string> ids, EquipmentInstance instance)
    {
        if (instance == null) return true;
        if (instance.HasIdentity && !ids.Add(instance.InstanceId)) return false;
        // Weapon sockets and the sockets of every other piece (TASK-344) share the id space.
        for (int socket = 0; socket < instance.GemSocketCount; socket++)
            if (instance.TryGetGemSocket(socket, out var gem) &&
                gem.Instance.IsPresent && !ids.Add(gem.Instance.InstanceId)) return false;
        return true;
    }

    /// <summary>
    /// Replays the exact durable receipt through the authenticated remote boundary. Only an
    /// uncreditable NO_AUTHORITATIVE_RESULT retires a failed receipt, then uses ordinary hydration.
    /// Other failures, including an unproven consumed result, retain it.
    /// Shared by login and the live defeat path; the remote service owns bounded transport retries.
    /// </summary>
    public static async System.Threading.Tasks.Task<bool> RetryPendingDefeatAsync(
        LocalProfileStore store,
        System.Func<ProgressionReceipt, System.Threading.Tasks.Task<(bool success, CommitDefeatUnifiedResult result, BackendError error)>> commit,
        System.Func<System.Threading.Tasks.Task<bool>> reconcile = null,
        System.Func<string, System.Threading.Tasks.Task<bool>> clearLoss = null)
    {
        var pending = store.PendingDefeatCommit;
        if (pending == null) return true;
        var outcome = await commit(pending.Receipt);
        if (!outcome.success)
        {
            if (outcome.error.error == "NO_AUTHORITATIVE_RESULT" &&
                store.TryRetireDefeatCommit(pending.Receipt) == StashOperationResult.Success)
            {
                Debug.LogWarning("[ApplicationStashServiceBootstrapper] Pending defeat retired: the backend can no longer credit this result. Backend progression remains authoritative.");
                // Never use the service's unguarded omitted-ID fallback for an old receipt.
                // A failed clear leaves an orphan for the next login, but cannot keep XP pending.
                if (clearLoss != null && !string.IsNullOrEmpty(pending.ReservationId))
                    await clearLoss(pending.ReservationId);
                if (reconcile != null) await reconcile();
            }
            // Retirement is not a successful credit; the live feedback must not report Saved.
            return false;
        }
        return store.TryCompleteDefeatCommit(pending.Receipt, outcome.result) == StashOperationResult.Success;
    }

    /// <summary>
    /// FIX-25: discards locally the reservation played in the raid of the pending extraction and returns its id,
    /// or null. Only the backend's raid binding proves which raid a reservation belongs to; one of another raid,
    /// or not bound to any, is left untouched for the ordinary orphan recovery of a later login. A pending defeat
    /// owns the reservation through its own receipt-bound completion.
    /// </summary>
    internal static string ConfirmPlayedReservationOnLogin(LocalProfileStore store, Grimhold.Backend.InventoryData? inventoryData)
    {
        string reservationId = store.PendingReservation?.ReservationId;
        if (string.IsNullOrEmpty(reservationId) || store.PendingExtractionCommit == null ||
            store.PendingDefeatCommit != null || !inventoryData.HasValue) return null;

        Grimhold.Backend.PendingReservationData backend = inventoryData.Value.pendingReservation;
        if (backend.reservationId != reservationId || backend.raidId != store.PendingExtractionCommit.Receipt.RaidId)
        {
            Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] The active reservation is not proven to belong to the pending extraction; it is kept.");
            return null;
        }

        return store.TryConfirmLoadoutReservation(reservationId) == StashOperationResult.Success ? reservationId : null;
    }

    /// <summary>
    /// Login replay transport: a pending extraction blocks the next raid, so a transient failure must not cost a
    /// whole session. A missing result cannot be cured by waiting and is returned at once.
    /// </summary>
    internal static System.Threading.Tasks.Task<(bool success, CommitExtractionUnifiedResult result, BackendError error)> CommitPendingExtractionWithRetryAsync(
        System.Func<System.Threading.Tasks.Task<(bool success, CommitExtractionUnifiedResult result, BackendError error)>> commitAsync) =>
        RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(
            commitAsync, retryRevisionConflict: true, stopOnError: "NO_AUTHORITATIVE_RESULT");

    internal static bool HasPendingServerAuthoritativeExtraction(
        Grimhold.Backend.InventoryData? inventoryData,
        out Grimhold.Backend.ExtractionReceiptData receipt)
    {
        receipt = default;
        if (!inventoryData.HasValue)
        {
            return false;
        }

        Grimhold.Backend.ExtractionReceiptData candidate = inventoryData.Value.pendingAuthoritativeExtraction;
        if (string.IsNullOrWhiteSpace(candidate.raidId) || candidate.resultSequence <= 0)
        {
            return false;
        }

        // FIX-25: that result can only consume the reservation of its own raid; another raid's keeps its own recovery.
        string reservationRaidId = inventoryData.Value.pendingReservation.raidId;
        if (!string.IsNullOrEmpty(reservationRaidId) && reservationRaidId != candidate.raidId)
        {
            return false;
        }

        receipt = candidate;
        return true;
    }

    /// <summary>
    /// FIX-09: Recovers an unconsumed authoritative extraction published by the Host when the client
    /// disconnected before receiving the extraction commit RPC. Consumes the authoritative result
    /// idempotently on the backend and reconciles the local profile with the authoritative state.
    /// </summary>
    internal static async System.Threading.Tasks.Task<bool> RecoverPendingAuthoritativeExtractionAsync(
        Grimhold.Backend.ExtractionReceiptData pendingReceipt,
        System.Func<CommitExtractionUnifiedRequest, System.Threading.Tasks.Task<(bool success, CommitExtractionUnifiedResult result, BackendError error)>> commitAsync,
        System.Func<System.Threading.Tasks.Task<bool>> reconcileAsync)
    {
        if (string.IsNullOrWhiteSpace(pendingReceipt.raidId) || pendingReceipt.resultSequence <= 0 || commitAsync == null)
        {
            return false;
        }

        var request = new CommitExtractionUnifiedRequest
        {
            raidId = pendingReceipt.raidId,
            resultSequence = pendingReceipt.resultSequence,
            items = System.Array.Empty<InventoryItemData>()
        };

        var (success, _, error) = await RemoteIdempotentRetryPolicy.ExecuteWithRetryAsync(
            () => commitAsync(request),
            retryRevisionConflict: true);

        if (!success)
        {
            Debug.LogError(
                $"[{nameof(ApplicationStashServiceBootstrapper)}] Failed to recover unconsumed authoritative extraction " +
                $"(raidId={pendingReceipt.raidId}, seq={pendingReceipt.resultSequence}): {error.error} - {error.message}");
            return false;
        }

        bool reconciled = reconcileAsync != null && await reconcileAsync();
        if (reconciled)
        {
            Debug.Log(
                $"[{nameof(ApplicationStashServiceBootstrapper)}] Recovered unconsumed authoritative extraction " +
                $"(raidId={pendingReceipt.raidId}, seq={pendingReceipt.resultSequence}) and hydrated authoritative inventory.");
        }
        else
        {
            Debug.LogWarning(
                $"[{nameof(ApplicationStashServiceBootstrapper)}] Authoritative extraction recovered on backend, but local reconciliation did not complete.");
        }

        return reconciled;
    }

    private static System.Threading.Tasks.Task<bool> RetryPendingExtractionAsync(
        LocalProfileStore store,
        BackendConfiguration backendConfig,
        string authToken,
        ProfileReconciliationService reconciliationService,
        RemoteInventoryService remoteInventoryService,
        string reservationId) =>
        RetryPendingExtractionAsync(
            store,
            request => CommitPendingExtractionWithRetryAsync(
                () => InventoryClient.CommitExtractionUnifiedAsync(backendConfig, authToken, request)),
            reconciliationService.CompleteExtractionAsync,
            reconciliationService.ReconcileAsync,
            reservationId,
            async id => (await remoteInventoryService.ClearPendingReservationAsync(id)).success);

    /// <summary>
    /// Login replay of the exact durable extraction receipt. A success completes it through
    /// <paramref name="complete"/>. A <c>NO_AUTHORITATIVE_RESULT</c> response cannot be cured by waiting
    /// (the Host publishes the result before the client commit RPC, and unconsumed results never expire),
    /// so it retires the matching record in one write, then <paramref name="reconcile"/> applies the backend
    /// state. Retirement is not a credit; the raid's loot is lost.
    /// <c>RESULT_ALREADY_CONSUMED</c> and <c>RESULT_RESERVATION_MISMATCH</c> are equally final (the result was
    /// settled, or its reservation is gone), so they retire and reconcile too, but release no reservation: the
    /// commit that consumed the result may still be writing. Every other failure retains the record.
    /// The backend keeps the retired raid's reservation (a no-result outcome never clears it) and
    /// reconciliation would restore it locally, blocking the next raid, so after a successful retirement
    /// <paramref name="reservationId"/> (the reservation the profile held for that raid at login) is released as a
    /// loss through <paramref name="clearLoss"/> before reconciling. The release is guarded by that exact id; a
    /// failed release leaves an orphan for the next login's recovery and never skips reconciliation.
    /// </summary>
    internal static async System.Threading.Tasks.Task<bool> RetryPendingExtractionAsync(
        LocalProfileStore store,
        System.Func<CommitExtractionUnifiedRequest, System.Threading.Tasks.Task<(bool success, CommitExtractionUnifiedResult result, BackendError error)>> commitAsync,
        System.Func<ExtractionReceipt, int, System.Threading.Tasks.Task<bool>> complete,
        System.Func<System.Threading.Tasks.Task<bool>> reconcile,
        string reservationId = null,
        System.Func<string, System.Threading.Tasks.Task<bool>> clearLoss = null)
    {
        var commit = store.PendingExtractionCommit;
        if (commit == null) return true;

        var requestItems = new InventoryItemData[commit.Items.Count];
        for (int i = 0; i < commit.Items.Count; i++)
        {
            requestItems[i] = new InventoryItemData
            {
                lootId = commit.Items[i].LootId.Value,
                amount = commit.Items[i].Amount
            };
        }

        var request = new CommitExtractionUnifiedRequest
        {
            raidId = commit.Receipt.RaidId,
            resultSequence = commit.Receipt.ResultSequence,
            items = requestItems,
            preparedEquipment = PreparedEquipmentData.FromLoadoutIds(commit.PreparedEquipment, null),
            progression = new ExtractionProgressionData
            {
                consolidatedExperience = commit.ConsolidatedExperience,
                resultingLevel = commit.ResultingLevel
            }
        };

        var (success, result, error) = await commitAsync(request);

        if (success)
        {
            if (await complete(commit.Receipt, result.revision))
            {
                Debug.Log($"[{nameof(ApplicationStashServiceBootstrapper)}] Successfully recovered pending extraction commit.");
                return true;
            }
            Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Backend extraction succeeded but authoritative hydration failed. Pending extraction retained for retry.");
            return false;
        }

        if (error.error == "NO_AUTHORITATIVE_RESULT" &&
            store.TryRetireExtractionCommit(commit.Receipt) == StashOperationResult.Success)
        {
            Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] Pending extraction retired: the backend can no longer credit this result. The loot of this raid is lost; backend inventory remains authoritative.");
            // Retirement is not a credit; never report the extraction as saved.
            if (clearLoss != null && !string.IsNullOrEmpty(reservationId))
                await clearLoss(reservationId);
            if (reconcile != null) await reconcile();
            return false;
        }

        if (error.error is "RESULT_ALREADY_CONSUMED" or "RESULT_RESERVATION_MISMATCH" &&
            store.TryRetireExtractionCommit(commit.Receipt) == StashOperationResult.Success)
        {
            Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] Pending extraction retired: the backend already settled this result ({error.error}). Backend inventory remains authoritative.");
            if (reconcile != null) await reconcile();
            return false;
        }

        Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Failed to recover pending extraction commit: {error.error} - {error.message}");
        return false;
    }

    /// <summary>
    /// Resets the application stash context so that a new authenticated profile can be loaded.
    /// This destroys the in-memory services but preserves the DDOL GameObject.
    /// </summary>
    public static void ResetForLogout()
    {
        if (_context != null)
        {
            var contextObject = _context.gameObject;
            
            // Destroy all dynamically added service components
            foreach (var comp in contextObject.GetComponents<MonoBehaviour>())
            {
                // We don't want to destroy the context itself, just the services
                if (comp != _context)
                {
                    Object.Destroy(comp);
                }
            }

            _context.Initialize(null, null, null, null, null);
        }

        _initializedProfileId = default;
        Debug.Log($"[{nameof(ApplicationStashServiceBootstrapper)}] Context reset for logout.");
    }

    /// <summary>
    /// Resolves only an orphan, never a pending extraction. Confirmation already implements
    /// the transactional discard we need: it removes the reservation without returning ownership.
    /// Admission metadata comes from the authenticated inventory payload, not the local cache.
    /// </summary>
    public static StashOperationResult TryResolveOrphanedReservation(LocalProfileStore store, bool admitted)
    {
        if (store == null || !store.IsAvailable) return StashOperationResult.InvalidInventory;
        if (store.PendingExtractionCommit != null || store.PendingDefeatCommit != null)
            return StashOperationResult.ReservationPending;
        if (store.PendingReservation == null) return StashOperationResult.InvalidInventory;
        string reservationId = store.PendingReservation.ReservationId;
        return admitted
            ? store.TryConfirmLoadoutReservation(reservationId)
            : store.TryRollbackLoadoutReservation(reservationId);
    }

    /// <summary>
    /// FIX-56: a reservation confirmed locally for a raid whose backend admission never completed is a used
    /// reservation, not an orphan. Hydration restored it from the backend; its items are already spent, so it
    /// is discarded as a loss and never rolled back. Returns the reservation id whose backend admission and
    /// loss clear still have to run, or null. A mark the backend contradicts (no reservation, another id, or
    /// already admitted) is cleared: the backend itself is the proof. Pending commits keep their own recovery.
    /// </summary>
    internal static string ResolveAdmissionMarkOnLogin(LocalProfileStore store, Grimhold.Backend.InventoryData? inventoryData)
    {
        if (store == null || !store.IsAvailable || !inventoryData.HasValue) return null;
        string mark = store.AdmissionPendingReservationId;
        if (string.IsNullOrEmpty(mark)) return null;
        if (store.PendingExtractionCommit != null || store.PendingDefeatCommit != null) return null;

        Grimhold.Backend.PendingReservationData backend = inventoryData.Value.pendingReservation;
        if (backend.reservationId != mark || !string.IsNullOrEmpty(backend.admittedAt))
        {
            store.TryClearReservationAdmission(mark);
            return null;
        }

        if (store.PendingReservation?.ReservationId != mark) return null;
        StashOperationResult discarded = TryResolveOrphanedReservation(store, admitted: true);
        if (discarded == StashOperationResult.Success) return mark;
        Debug.LogError($"[{nameof(ApplicationStashServiceBootstrapper)}] Used reservation could not be discarded locally: {discarded}. Backend cleanup skipped.");
        return null;
    }

    /// <summary>
    /// Completes a used reservation on the backend: confirm its admission, then clear it as a loss. A failed
    /// admission rolls nothing back; the local mark stays so the next login retries.
    /// </summary>
    internal static async System.Threading.Tasks.Task<bool> ResolveAdmissionMarkedReservationAsync(
        RemoteInventoryService service, string reservationId)
    {
        var (admitted, admitError) = await service.EnsureReservationAdmittedAsync(reservationId);
        if (!admitted)
        {
            Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] Used reservation not admitted yet: {admitError.error}. It stays marked and is not rolled back.");
            return false;
        }

        var (cleared, clearError) = await service.ClearPendingReservationAsync(reservationId);
        if (!cleared && clearError.error != "EXTRACTION_RESULT_PENDING")
            Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] Used reservation loss clear failed: {clearError.error} - {clearError.message}");
        return cleared;
    }

    private static async System.Threading.Tasks.Task ClearOrphanedReservationAsync(
        RemoteInventoryService service, bool rollback, string expectedReservationId)
    {
        var (success, error) = rollback
            ? await service.RollbackPendingReservationAsync(expectedReservationId)
            : await service.ClearPendingReservationAsync(expectedReservationId);
        // The loss service already warns for this protected authoritative result.
        // Do not retry as rollback, reconcile, or discard a pending extraction.
        if (!success && error.error != "EXTRACTION_RESULT_PENDING")
        {
            Debug.LogWarning($"[{nameof(ApplicationStashServiceBootstrapper)}] Orphan reservation cleanup failed: {error.error} - {error.message}");
        }
    }
}
