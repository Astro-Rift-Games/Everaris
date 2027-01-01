using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using Grimhold.Backend;
using UnityEngine;

/// <summary>
/// Local presentation state for the extraction-to-Loadout transaction.
/// This is not replicated gameplay state; State Authority remains the source
/// of truth for the participant result and inventory contents.
/// </summary>
public enum ExtractionLootSaveStatus
{
    None,
    Pending,
    PersistenceFailed,
    Committed
}

/// <summary>
/// Coordinates the authoritative extraction result with the local player's
/// durable local Loadout commit. The commit travels as two reliable RPCs, a unit stage
/// (every equipment unit and the nine slot records) and a commit (the non-equipment
/// aggregates), that Input Authority pairs on the result sequence (TASK-344 T6a-5).
///
/// State Authority retains the raid snapshot until Input Authority acknowledges
/// an idempotent local commit. The raid inventory is therefore never cleared
/// before the local commit succeeds, and a lost RPC can be retried safely.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(PlayerExtractionController))]
[RequireComponent(typeof(PlayerLootReceiver))]
[RequireComponent(typeof(PlayerWeaponEquipmentNetworkController))]
[RequireComponent(typeof(ExtractedLootExperienceProducer))]
public sealed class PlayerExtractionLootSaver : NetworkBehaviour
{
    internal const int MaximumSnapshotEntries =
        PlayerLootReceiver.MaxDistinctLootTypes + EquipmentSlotRules.SlotCount;
    private const float RetryIntervalSeconds = 1f;

    private PlayerExtractionController _extractionController;
    private PlayerLootReceiver _lootReceiver;
    private PlayerWeaponEquipmentNetworkController _weaponEquipment;
    private ExtractedLootExperienceProducer _experienceProducer;
    private RaidAvatarParticipantLink _participantLink;
    private NetworkRaidParticipant _participant;
    private IReadOnlyList<LootEntry> _pendingSnapshot;
    private PlayerExpeditionLootSnapshot _pendingOwnershipSnapshot;
    private int[] _pendingCatalogIndices;
    private int[] _pendingAmounts;
    // Persistent provenance of each pending aggregate (FIX-104), parallel to _pendingCatalogIndices. Null means unresolved, and an
    // unresolved split labels nothing Dungeon.
    private ProvenanceStack[][] _pendingProvenance;
    private int _pendingResultSequence;
    private ExtractedLootExperienceCandidate? _pendingExperienceCandidate;

    // The staged equipment units (TASK-344 T6a-5): one catalog index and two record words per backpack unit, plain ones included,
    // and one catalog index and two record words per equipment slot in ExtractionPayloadBuilder.SlotOrder. Plain C# state, never
    // networked: State Authority rebuilds it from the restored Fusion inventory after a Host Migration (PreparePendingTransaction).
    private int[] _pendingSlotIndices = EmptySlotIndices();
    private int[] _pendingUnitIndices = System.Array.Empty<int>();
    private int[] _pendingUnitWords = System.Array.Empty<int>();
    private int[] _pendingSlotWords = new int[ExtractionPayloadBuilder.SlotWordCount];
    private List<StashItem> _pendingTraceabilityItems;
    private PreparedEquipmentLoadout _pendingTraceabilityPrepared;

    // Input Authority buffers of the two halves of one extraction, local only. They are kept apart from the pending fields above
    // because the Host that extracts its own avatar runs both RPCs on the component that holds State Authority's pending state:
    // an incoming half only reaches the pending fields after a successful pair.
    private ExtractionPayloadBuilder.StagedHalf? _incomingStage;
    private ExtractionPayloadBuilder.CommitHalf? _incomingCommit;
    private long _incomingConsolidatedExperience;
    private int _incomingResultingLevel;
    private long _incomingResultingExperience;
    private int _lastRejectionKey;
    private bool _localCommitAttempted;
    private int _authorityResultPublishedSequence;
    private bool _authorityPublishInFlight;
    private bool _restoredByHostMigration;

    [Networked]
    private TickTimer RetryTimer { get; set; }

    // Local copies of the resolver's authoritative prepared values, carried unchanged in the RPC.
    private long _pendingConsolidatedExperience;
    private int _pendingResultingLevel;
    private long _pendingResultingExperience;

    /// <summary>
    /// Gets the local commit state observed by the result presenter.
    /// </summary>
    public ExtractionLootSaveStatus LocalSaveStatus { get; private set; }
    /// <summary>Authoritative Host publication status for the active extraction (FIX-08).</summary>
    public AuthorityPublishStatus AuthorityPublishStatus => _authorityPublisher.Status;
    public BackendCommitFeedback BackendSaveFeedback { get; } = new BackendCommitFeedback(supportsLoginRecovery: true);

    private readonly ExtractionAuthorityPublishCoordinator _authorityPublisher = new ExtractionAuthorityPublishCoordinator();
    private int _backendCommitStartedSequence;

    private void Awake()
    {
        _extractionController = GetComponent<PlayerExtractionController>();
        _lootReceiver = GetComponent<PlayerLootReceiver>();
        _weaponEquipment = GetComponent<PlayerWeaponEquipmentNetworkController>();
        _experienceProducer = GetComponent<ExtractedLootExperienceProducer>();
        _participantLink = GetComponent<RaidAvatarParticipantLink>();
        LocalSaveStatus = ExtractionLootSaveStatus.None;
    }

    public override void Spawned()
    {
        _extractionController.ExtractionCompleted += HandleExtractionCompleted;
        _participantLink?.TryResolveParticipant(out _participant);
        _restoredByHostMigration = HostMigrationRestoreUtility.IsRestoreSpawn(this);

        if (HasStateAuthority && TryResolvePendingParticipant() &&
            _participant.State == RaidParticipantState.Extracted &&
            !_participant.IsExtractionProgressionComplete)
        {
            if (_participant.ExtractionExperiencePhase <=
                ExtractionExperienceTransactionPhase.AwaitingPersistenceAck)
            {
                PrepareOrScheduleRetry();
            }
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || !TryResolvePendingParticipant() ||
            _participant.State != RaidParticipantState.Extracted ||
            _participant.IsExtractionProgressionComplete)
        {
            return;
        }

        // The interval also paces preparation, so a persistent failure is reported once per retry instead of once per tick.
        if (!RetryTimer.ExpiredOrNotRunning(Runner))
        {
            return;
        }

        ExtractionExperienceTransactionPhase phase =
            _participant.ExtractionExperiencePhase;
        if (phase <= ExtractionExperienceTransactionPhase.AwaitingPersistenceAck &&
            !HasPendingTransaction() && !PrepareOrScheduleRetry())
        {
            return;
        }

        if (phase <= ExtractionExperienceTransactionPhase.AwaitingPersistenceAck)
        {
            SendPendingTransaction();
        }
        else
        {
            TryAdvanceConfirmedExperienceTransaction();
        }
        RetryTimer = TickTimer.CreateFromSeconds(Runner, RetryIntervalSeconds);
    }

    public override void Render()
    {
        if (HasStateAuthority || LocalSaveStatus != ExtractionLootSaveStatus.Pending ||
            _localCommitAttempted || !HasValidPendingPayload())
        {
            return;
        }

        // Fusion may deliver the RPC before the participant's Extracted state
        // is visible on this peer. Keep the validated payload and retry once
        // the replicated participant state catches up.
        TryCommitPendingLocally();
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (_extractionController != null)
        {
            _extractionController.ExtractionCompleted -= HandleExtractionCompleted;
        }

        _participant = null;
        ClearPendingTransaction();
    }

    /// <summary>
    /// Requests one retry after a local aggregate commit failure. Network
    /// retransmission remains automatic, but it never reopens a failed local
    /// operation without an explicit retry.
    /// </summary>
    public void RetryLocalCommit()
    {
        if (LocalSaveStatus != ExtractionLootSaveStatus.PersistenceFailed ||
            !HasValidPendingPayload())
        {
            return;
        }

        _localCommitAttempted = false;
        LocalSaveStatus = ExtractionLootSaveStatus.Pending;
        TryCommitPendingLocally();
    }

    private void HandleExtractionCompleted(PlayerExtractionController controller)
    {
        if (!HasStateAuthority || controller != _extractionController ||
            !TryResolvePendingParticipant() ||
            _participant.State != RaidParticipantState.Extracted ||
            _participant.ExtractionExperiencePhase >
                ExtractionExperienceTransactionPhase.AwaitingPersistenceAck)
        {
            return;
        }

        if (PrepareOrScheduleRetry())
        {
            RetryTimer = TickTimer.None;
        }
    }

    private bool PrepareOrScheduleRetry()
    {
        if (PreparePendingTransaction())
        {
            return true;
        }

        RetryTimer = TickTimer.CreateFromSeconds(Runner, RetryIntervalSeconds);
        return false;
    }

    private bool PreparePendingTransaction()
    {
        _pendingExperienceCandidate = null;
        string snapshotError = null;
        if (!TryResolvePendingParticipant() ||
            _participant.State != RaidParticipantState.Extracted ||
            _participant.ExtractionExperiencePhase >
                ExtractionExperienceTransactionPhase.AwaitingPersistenceAck ||
            _lootReceiver == null || _weaponEquipment == null ||
            !PlayerExpeditionLootSnapshot.TryCapture(
                _lootReceiver,
                _weaponEquipment,
                out PlayerExpeditionLootSnapshot ownershipSnapshot,
                out snapshotError))
        {
            if (!string.IsNullOrEmpty(snapshotError))
            {
                Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: {snapshotError}", this);
            }
            return false;
        }
        // The backpack aggregates are the non-equipment items only: no equipment stacks (TASK-344 S13), so every equipment piece
        // travels as a staged unit with its own record instead (TryCaptureUnits). The ownership snapshot keeps its per-template
        // equipment counters for Raid origin and XP accounting.
        IReadOnlyList<LootEntry> inventory = ownershipSnapshot.Inventory;

        LootDefinitionCatalog catalog = _lootReceiver.LootCatalog;
        if (catalog == null || inventory.Count > MaximumSnapshotEntries)
        {
            Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Extraction snapshot cannot be resolved.", this);
            return false;
        }

        var aggregateEntries = new List<LootEntry>(inventory.Count);
        var indicesList = new List<int>(inventory.Count);
        var amountsList = new List<int>(inventory.Count);
        for (int i = 0; i < inventory.Count; i++)
        {
            LootEntry entry = inventory[i];
            if (!entry.IsValid || !catalog.TryGetIndex(entry.LootId, out int index) ||
                index < 0 || index >= PlayerLootReceiver.MaxCatalogEntries ||
                !catalog.TryGetByIndex(index, out LootDefinition entryDefinition))
            {
                Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Invalid extraction snapshot entry.", this);
                return false;
            }

            if (indicesList.Contains(index))
            {
                Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Duplicate extraction snapshot entry.", this);
                return false;
            }

            if (EquipmentInstance.IsEquipment(entryDefinition))
            {
                continue;
            }

            aggregateEntries.Add(entry);
            indicesList.Add(index);
            amountsList.Add(entry.Amount);
        }

        int[] indices = indicesList.ToArray();
        int[] amounts = amountsList.ToArray();
        ProvenanceStack[][] provenance = ResolveProvenance(
            catalog, indices, amounts, ownershipSnapshot.InventoryOrigins, ResolveAdmittedProvenance());
        IReadOnlyList<LootEntry> snapshot = aggregateEntries.AsReadOnly();

        int resultSequence = _participant.ResultSequence;
        ExtractedLootExperienceCandidate experienceCandidate;
        if (_participant.ExtractionExperiencePhase ==
            ExtractionExperienceTransactionPhase.AwaitingPersistenceAck)
        {
            if (!_participant.TryGetExtractedLootCandidate(out experienceCandidate))
            {
                Debug.LogError(
                    $"{nameof(PlayerExtractionLootSaver)}: Stored extracted-Loot candidate is invalid.",
                    this);
                return false;
            }
        }
        else if (_experienceProducer == null)
        {
            Debug.LogError(
                $"{nameof(PlayerExtractionLootSaver)}: Missing {nameof(ExtractedLootExperienceProducer)}; " +
                "the extraction remains pending.",
                this);
            return false;
        }
        else
        {
            NetworkSpawnManager spawnManager = Runner?.GetComponent<NetworkSpawnManager>();
            if (spawnManager == null ||
                !spawnManager.TryGetRaidInitialAffiliations(out RaidInitialAffiliationSnapshot affiliations))
            {
                Debug.LogError(
                    $"{nameof(PlayerExtractionLootSaver)}: Initial Raid affiliations are unavailable; " +
                    "the extraction remains pending.",
                    this);
                return false;
            }
            else if (_experienceProducer.TryPrepare(
                         resultSequence,
                         _participant.RaidParticipantId,
                         ownershipSnapshot,
                         affiliations,
                         out ExtractedLootExperienceCandidate preparedCandidate,
                         out string experienceError))
            {
                experienceCandidate = preparedCandidate;
                if (!_participant.TryStoreExtractedLootCandidate(experienceCandidate))
                {
                    Debug.LogError(
                        $"{nameof(PlayerExtractionLootSaver)}: Could not store the extracted-Loot candidate.",
                        this);
                    return false;
                }

                PublishResultsLootSummary(ownershipSnapshot, affiliations);
            }
            else
            {
                Debug.LogError(
                    $"{nameof(PlayerExtractionLootSaver)}: {experienceError ?? "Extracted Loot Experience could not be calculated."} " +
                    "The extraction remains pending.",
                    this);
                return false;
            }
        }

        if (!TryCaptureUnits(
                ownershipSnapshot, catalog, out int[] unitIndices, out int[] unitWords,
                out int[] slotIndices, out int[] slotWords, out string captureError))
        {
            Debug.LogError(
                $"{nameof(PlayerExtractionLootSaver)}: The equipment units cannot be captured: {captureError}",
                this);
            return false;
        }

        _pendingUnitIndices = unitIndices;
        _pendingUnitWords = unitWords;
        _pendingSlotIndices = slotIndices;
        _pendingSlotWords = slotWords;

        _pendingSnapshot = snapshot;
        _pendingOwnershipSnapshot = ownershipSnapshot;
        _pendingCatalogIndices = indices;
        _pendingAmounts = amounts;
        _pendingProvenance = provenance;
        _pendingResultSequence = resultSequence;
        _pendingExperienceCandidate = experienceCandidate;
        _pendingTraceabilityItems = null;
        _pendingTraceabilityPrepared = default;
        if (!TryPrepareAuthoritativeProgression(experienceCandidate))
        {
            return false;
        }
        if (Runner != null && RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger) &&
            BuildRawPendingPayload(catalog, out List<StashItem> rawItems, out PreparedEquipmentLoadout rawPrepared))
        {
            var extractorProfile = new ProfileId(_participant.ProfileId.Value);
            if (ledger.ResolveExtractionPayload(_lootReceiver.Id, extractorProfile, catalog, rawItems, rawPrepared,
                out List<StashItem> resolvedItems, out PreparedEquipmentLoadout resolvedPrepared))
            {
                _pendingTraceabilityItems = resolvedItems;
                _pendingTraceabilityPrepared = resolvedPrepared;
            }
        }
        LocalSaveStatus = ExtractionLootSaveStatus.Pending;
        _localCommitAttempted = false;
        return true;
    }

    /// <summary>
    /// Stages every equipment unit of the ownership snapshot (TASK-344 T6a-5, S7, S8, S13): one catalog index and two record words
    /// per backpack unit, plain ones included, and one catalog index and two record words per equipment slot in
    /// <see cref="ExtractionPayloadBuilder.SlotOrder"/> (-1 and zero for an empty slot). It reads the same
    /// <see cref="PlayerExpeditionLootSnapshot.EquipmentUnits"/> that the ACK clears, so the staged set and the cleared set
    /// cannot disagree. Fails, naming the reason, for anything it cannot stage; never truncates or drops a unit.
    /// </summary>
    internal static bool TryCaptureUnits(
        PlayerExpeditionLootSnapshot snapshot,
        LootDefinitionCatalog catalog,
        out int[] unitIndices,
        out int[] unitWords,
        out int[] slotIndices,
        out int[] slotWords,
        out string error)
    {
        unitIndices = null;
        unitWords = null;
        slotIndices = EmptySlotIndices();
        slotWords = new int[ExtractionPayloadBuilder.SlotWordCount];
        error = null;
        if (snapshot == null || catalog == null)
        {
            error = "The ownership snapshot or the loot catalog is unavailable.";
            return false;
        }

        // The snapshot lists the backpack units first, then the occupied equipment slots in EquipmentSlotRules.AllSlots order.
        IReadOnlyList<ExpeditionEquipmentUnit> units = snapshot.EquipmentUnits;
        int occupiedSlots = 0;
        foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
        {
            if (SlotEntry(snapshot, slot).HasValue) occupiedSlots++;
        }

        int backpackUnits = units.Count - occupiedSlots;
        if (backpackUnits < 0 || backpackUnits > ExtractionPayloadBuilder.MaxStagedUnits)
        {
            error = $"The snapshot holds {backpackUnits} backpack equipment units; the extraction stages at most {ExtractionPayloadBuilder.MaxStagedUnits}.";
            return false;
        }

        var indices = new int[backpackUnits];
        var words = new int[backpackUnits * ExtractionPayloadBuilder.WordsPerUnit];
        for (int unit = 0; unit < backpackUnits; unit++)
        {
            if (!catalog.TryGetIndex(units[unit].LootId, out indices[unit]) || indices[unit] < 0 ||
                indices[unit] >= PlayerLootReceiver.MaxCatalogEntries)
            {
                error = $"The unit '{units[unit].LootId.Value}' has no catalog index.";
                return false;
            }

            words[unit * 2] = units[unit].Record.Word0;
            words[unit * 2 + 1] = units[unit].Record.Word1;
        }

        int next = backpackUnits;
        foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
        {
            LootEntry? entry = SlotEntry(snapshot, slot);
            if (!entry.HasValue) continue;
            ExpeditionEquipmentUnit unit = units[next++];
            int position = System.Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, slot);
            if (position < 0 || unit.LootId != entry.Value.LootId || !catalog.TryGetIndex(unit.LootId, out int index) ||
                index < 0 || index >= PlayerLootReceiver.MaxCatalogEntries)
            {
                error = $"The equipment slot {slot} does not match its staged unit.";
                return false;
            }

            slotIndices[position] = index;
            slotWords[position * 2] = unit.Record.Word0;
            slotWords[position * 2 + 1] = unit.Record.Word1;
        }

        unitIndices = indices;
        unitWords = words;
        return true;
    }

    private static LootEntry? SlotEntry(PlayerExpeditionLootSnapshot snapshot, EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.WeaponSetAMainHand => snapshot.WeaponSetAMainHand,
        EquipmentSlot.WeaponSetBMainHand => snapshot.WeaponSetBMainHand,
        EquipmentSlot.WeaponSetAOffHand => snapshot.WeaponSetAOffHand,
        EquipmentSlot.WeaponSetBOffHand => snapshot.WeaponSetBOffHand,
        EquipmentSlot.Helmet => snapshot.Helmet,
        EquipmentSlot.Armor => snapshot.Armor,
        EquipmentSlot.Gloves => snapshot.Gloves,
        EquipmentSlot.Boots => snapshot.Boots,
        EquipmentSlot.Necklace => snapshot.Necklace,
        _ => null
    };

    private static int[] EmptySlotIndices()
    {
        var indices = new int[ExtractionPayloadBuilder.SlotCount];
        for (int slot = 0; slot < indices.Length; slot++) indices[slot] = -1;
        return indices;
    }

    private bool TryBuildPendingPayload(
        out List<StashItem> items,
        out PreparedEquipmentLoadout preparedEquipment)
    {
        if (_pendingTraceabilityItems != null)
        {
            items = new List<StashItem>(_pendingTraceabilityItems);
            preparedEquipment = _pendingTraceabilityPrepared;
            return true;
        }

        preparedEquipment = default;
        items = null;
        LootDefinitionCatalog catalog = _lootReceiver?.LootCatalog;
        if (!BuildRawPendingPayload(catalog, out items, out preparedEquipment)) return false;

        if (Runner != null && _lootReceiver != null && _participant != null &&
            RaidLootTraceabilityLedger.TryGet(Runner, out RaidLootTraceabilityLedger ledger))
        {
            var extractorProfile = new ProfileId(_participant.ProfileId.Value);
            if (ledger.ResolveExtractionPayload(_lootReceiver.Id, extractorProfile, catalog, items, preparedEquipment,
                out List<StashItem> resolvedItems, out PreparedEquipmentLoadout resolvedPrepared))
            {
                items = resolvedItems;
                preparedEquipment = resolvedPrepared;
            }
        }
        return true;
    }

    private bool BuildRawPendingPayload(
        LootDefinitionCatalog catalog,
        out List<StashItem> items,
        out PreparedEquipmentLoadout preparedEquipment)
    {
        preparedEquipment = default;
        items = null;
        string expeditionId = _participant != null ? _participant.RaidGenerationId.ToString() : null;
        return catalog != null &&
            ExtractionPayloadBuilder.TryBuildItems(
                catalog, _pendingCatalogIndices, _pendingAmounts,
                _pendingUnitIndices, _pendingUnitWords, out items,
                expeditionId: expeditionId,
                origin: null,
                aggregateProvenance: _pendingProvenance) &&
            ExtractionPayloadBuilder.TryBuildPrepared(
                catalog, _pendingSlotIndices, _pendingSlotWords, out preparedEquipment);
    }

    /// <summary>
    /// Presentation only: a failure is reported but never blocks the extraction transaction.
    /// </summary>
    private void PublishResultsLootSummary(
        PlayerExpeditionLootSnapshot ownershipSnapshot,
        RaidInitialAffiliationSnapshot affiliations)
    {
        if (!_experienceProducer.TryPrepareExtractedResultsSummary(
                _participant.RaidParticipantId,
                ownershipSnapshot,
                affiliations,
                out RaidResultsLootSummary summary,
                out string summaryError) ||
            !_participant.TryStoreResultsLoot(summary, _lootReceiver.LootCatalog))
        {
            Debug.LogError(
                $"{nameof(PlayerExtractionLootSaver)}: The Results loot summary could not be published. " +
                $"{summaryError ?? "Participant rejected the summary."}",
                this);
        }
    }

    private void SendPendingTransaction()
    {
        if (!HasValidPendingPayload() || !TryResolvePendingParticipant())
        {
            return;
        }

        if (ShouldPublishAuthoritativeResultBeforeRpc(out RemoteInventoryService remoteInventoryService) &&
            !_authorityPublisher.ShouldDispatchCommitRpc(_pendingResultSequence))
        {
            if (!_authorityPublishInFlight &&
                _authorityPublisher.CanStartAttempt(_pendingResultSequence, Time.unscaledTime))
            {
                _ = PublishPendingTransactionOnAuthorityAsync(remoteInventoryService);
            }
            return;
        }

        DispatchCommitExtractionRpc();
    }

    private bool ShouldPublishAuthoritativeResultBeforeRpc(out RemoteInventoryService remoteInventoryService)
    {
        remoteInventoryService = null;
        if (!HasStateAuthority ||
            ApplicationAuthContext.Instance == null ||
            !ApplicationAuthContext.Instance.IsAuthenticated)
        {
            return false;
        }

        ApplicationStashContext context = FindAnyObjectByType<ApplicationStashContext>();
        if (context == null)
        {
            return false;
        }

        remoteInventoryService = context.GetComponent<RemoteInventoryService>();
        return remoteInventoryService != null;
    }

    private async Task PublishPendingTransactionOnAuthorityAsync(RemoteInventoryService remoteInventoryService)
    {
        if (!HasValidPendingPayload() || !TryResolvePendingParticipant() || _lootReceiver?.LootCatalog == null)
        {
            return;
        }

        int resultSequence = _pendingResultSequence;
        if (!TryBuildPendingPayload(out List<StashItem> items, out PreparedEquipmentLoadout preparedEquipment))
        {
            Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: The extraction payload cannot be built.", this);
            return;
        }

        ProfileId targetProfileId = new ProfileId(_participant.ProfileId.Value);
        ExtractionReceipt receipt = new ExtractionReceipt(
            _participant.RaidGenerationId.ToString(),
            targetProfileId,
            resultSequence);

        TryResolveConsolidatedExtractionProgression(
            out long experienceGranted,
            out _,
            out _);

        _authorityPublishInFlight = true;
        _authorityPublisher.MarkAttemptStarted(resultSequence);
        RPC_NotifyAuthorityPublishStatus(resultSequence, (byte)_authorityPublisher.Status);
        try
        {
            var (pubSuccess, pubError) = await remoteInventoryService.PublishExtractionResultAsync(
                receipt,
                items,
                preparedEquipment,
                experienceGranted);

            if (!pubSuccess)
            {
                bool isRetryable = BackendErrorUtility.IsTransportFailure(pubError.error) ||
                                   BackendErrorClassifier.Classify(pubError.error) == BackendErrorClass.Retryable;
                AuthorityPublishStatus nextStatus = _authorityPublisher.MarkAttemptFailed(
                    resultSequence, Time.unscaledTime, isRetryable);
                Debug.LogError(
                    $"{nameof(PlayerExtractionLootSaver)}: Failed to publish authoritative extraction result for profile '{targetProfileId.Value}'. " +
                    $"Error={pubError.error}: {pubError.message}. Status={nextStatus}.");
                if (this != null && Object != null && HasStateAuthority)
                {
                    RPC_NotifyAuthorityPublishStatus(resultSequence, (byte)nextStatus);
                }
                // FIX-08: Never dispatch RPC_CommitExtractionOnInputAuthority before publication succeeds;
                // FixedUpdateNetwork retries while Retrying, or stops cleanly with Failed feedback.
                return;
            }

            _authorityResultPublishedSequence = resultSequence;
            _authorityPublisher.MarkAttemptSucceeded(resultSequence);
            if (this != null && Object != null && HasStateAuthority)
            {
                RPC_NotifyAuthorityPublishStatus(resultSequence, (byte)AuthorityPublishStatus.Published);
            }
        }
        finally
        {
            _authorityPublishInFlight = false;
        }

        if (this == null || Object == null || !HasStateAuthority ||
            _pendingResultSequence != resultSequence || !HasValidPendingPayload())
        {
            return;
        }

        DispatchCommitExtractionRpc();
    }

    /// <summary>
    /// Exposes the Host's in-flight authoritative publication state to the extracting client's
    /// Results UI so transient retries and terminal publish failures are always visible (FIX-08).
    /// </summary>
    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_NotifyAuthorityPublishStatus(int resultSequence, byte rawStatus)
    {
        if (resultSequence <= 0 || LocalSaveStatus == ExtractionLootSaveStatus.Committed)
        {
            return;
        }

        var status = (AuthorityPublishStatus)rawStatus;
        switch (status)
        {
            case AuthorityPublishStatus.Publishing:
                BackendSaveFeedback.Begin();
                break;
            case AuthorityPublishStatus.Retrying:
                BackendSaveFeedback.Retrying(new BackendError
                {
                    error = "NETWORK_ERROR",
                    message = "Retrying authoritative extraction publication."
                });
                break;
            case AuthorityPublishStatus.Failed:
                LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
                BackendSaveFeedback.Complete(false, new BackendError
                {
                    error = "NO_AUTHORITATIVE_RESULT",
                    message = "Authoritative extraction publication failed."
                });
                break;
        }
    }

    /// <summary>
    /// Sends the two halves of the extraction to Input Authority: the unit stage and the commit (non-equipment aggregates, the
    /// slot indices, and the count and digest of the stage). The halves are paired there on the result sequence and nothing
    /// assumes which one arrives first; a State Authority retry sends both again.
    /// </summary>
    private void DispatchCommitExtractionRpc()
    {
        int stagedDigest = ExtractionPayloadBuilder.ComputeDigest(
            _pendingResultSequence, _pendingUnitIndices, _pendingUnitWords, _pendingSlotIndices, _pendingSlotWords);
        RPC_StageExtractionUnitsOnInputAuthority(
            _pendingResultSequence,
            _pendingUnitIndices,
            _pendingUnitWords,
            _pendingSlotWords);
        RPC_CommitExtractionOnInputAuthority(
            _pendingResultSequence,
            _pendingCatalogIndices,
            _pendingAmounts,
            _pendingSlotIndices[0],
            _pendingSlotIndices[1],
            _pendingSlotIndices[2],
            _pendingSlotIndices[3],
            _pendingSlotIndices[4],
            _pendingSlotIndices[5],
            _pendingSlotIndices[6],
            _pendingSlotIndices[7],
            _pendingSlotIndices[8],
            _pendingUnitIndices.Length,
            stagedDigest,
            _pendingConsolidatedExperience,
            _pendingResultingLevel,
            _pendingResultingExperience);
    }

    /// <summary>
    /// Unit-staging half of the extraction commit (TASK-344 T6a-5): one catalog index and two record words per backpack equipment
    /// unit, plain ones included, plus the two record words of each equipment slot. At most 107 ints, bounded by the slot counts.
    /// </summary>
    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_StageExtractionUnitsOnInputAuthority(
        int resultSequence,
        int[] unitCatalogIndices,
        int[] unitWords,
        int[] slotWords)
    {
        var stage = new ExtractionPayloadBuilder.StagedHalf(
            resultSequence,
            (int[])unitCatalogIndices?.Clone(),
            (int[])unitWords?.Clone(),
            (int[])slotWords?.Clone());
        ReceiveUnitStage(stage, ResolveConfirmedResultSequence());
    }

    /// <summary>
    /// Buffers one unit stage. <paramref name="confirmedResultSequence"/> is the result sequence State Authority already confirmed,
    /// or zero while the extraction awaits its ACK.
    /// </summary>
    internal void ReceiveUnitStage(in ExtractionPayloadBuilder.StagedHalf stage, int confirmedResultSequence)
    {
        int resultSequence = stage.ResultSequence;
        if (IsAlreadyConfirmed(resultSequence, confirmedResultSequence) || IsAlreadyCommittedLocally(resultSequence))
        {
            return;
        }

        string shapeError = null;
        if (resultSequence <= 0 || !ExtractionPayloadBuilder.IsStageShapeValid(stage, out shapeError))
        {
            RejectIncomingExtraction(resultSequence, shapeError ?? "The unit stage has no result sequence.");
            return;
        }

        if (IsStaleIncomingHalf(resultSequence))
        {
            return;
        }

        DropIncomingHalvesOlderThan(resultSequence);
        _incomingStage = stage;
        TryProcessIncomingExtraction();
    }

    /// <summary>
    /// Commit half of the extraction commit: the non-equipment aggregates, the nine slot catalog indices, the count and digest of
    /// the stage, and the prepared progression values. It commits nothing until its stage has arrived and agrees with it.
    /// </summary>
    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void RPC_CommitExtractionOnInputAuthority(
        int resultSequence,
        int[] catalogIndices,
        int[] amounts,
        int weaponSlot1Idx,
        int weaponSlot2Idx,
        int helmetIdx,
        int armorIdx,
        int glovesIdx,
        int bootsIdx,
        int offHandAIdx,
        int offHandBIdx,
        int necklaceIdx,
        int stagedUnitCount,
        int stagedDigest,
        long consolidatedExperience,
        int resultingLevel,
        long resultingExperience)
    {
        var commit = new ExtractionPayloadBuilder.CommitHalf(
            resultSequence,
            (int[])catalogIndices?.Clone(),
            (int[])amounts?.Clone(),
            new[]
            {
                weaponSlot1Idx, weaponSlot2Idx, helmetIdx, armorIdx, glovesIdx, bootsIdx, offHandAIdx, offHandBIdx, necklaceIdx
            },
            stagedUnitCount,
            stagedDigest);
        if (ReceiveCommitHalf(
                commit, consolidatedExperience, resultingLevel, resultingExperience, ResolveConfirmedResultSequence()))
        {
            RPC_AcknowledgeExtractionCommit(resultSequence);
        }
    }

    /// <summary>
    /// Buffers one commit half and, once its stage is here, runs the local commit. <paramref name="confirmedResultSequence"/> is the
    /// result sequence State Authority already confirmed, or zero while the extraction awaits its ACK. Returns true when the half
    /// repeats an extraction this peer already committed and State Authority has not confirmed yet, so the ACK must be sent again.
    /// </summary>
    internal bool ReceiveCommitHalf(
        in ExtractionPayloadBuilder.CommitHalf commit,
        long consolidatedExperience,
        int resultingLevel,
        long resultingExperience,
        int confirmedResultSequence)
    {
        int resultSequence = commit.ResultSequence;
        if (IsAlreadyConfirmed(resultSequence, confirmedResultSequence))
        {
            return false;
        }

        if (IsAlreadyCommittedLocally(resultSequence))
        {
            return true;
        }

        if (resultSequence <= 0 || consolidatedExperience < 0 ||
            !PlayerExpeditionProgressionResolver.IsValidBaseline(resultingLevel, resultingExperience))
        {
            LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
            return false;
        }

        if (IsStaleIncomingHalf(resultSequence))
        {
            return false;
        }

        DropIncomingHalvesOlderThan(resultSequence);
        _incomingConsolidatedExperience = consolidatedExperience;
        _incomingResultingLevel = resultingLevel;
        _incomingResultingExperience = resultingExperience;
        _incomingCommit = commit;
        TryProcessIncomingExtraction();
        return false;
    }

    /// <summary>State Authority accepted the ACK already: a late duplicate has nothing left to do on this peer.</summary>
    private static bool IsAlreadyConfirmed(int resultSequence, int confirmedResultSequence) =>
        resultSequence > 0 && resultSequence <= confirmedResultSequence;

    /// <summary>This peer committed the extraction, but State Authority may still wait for the ACK.</summary>
    private bool IsAlreadyCommittedLocally(int resultSequence) =>
        resultSequence > 0 && LocalSaveStatus == ExtractionLootSaveStatus.Committed && resultSequence == _pendingResultSequence;

    private int ResolveConfirmedResultSequence() =>
        TryResolvePendingParticipant() && _participant.IsExtractionCommitConfirmed ? _participant.ResultSequence : 0;

    private bool IsStaleIncomingHalf(int resultSequence) =>
        (_incomingStage.HasValue && _incomingStage.Value.ResultSequence > resultSequence) ||
        (_incomingCommit.HasValue && _incomingCommit.Value.ResultSequence > resultSequence);

    private void DropIncomingHalvesOlderThan(int resultSequence)
    {
        if (_incomingStage.HasValue && _incomingStage.Value.ResultSequence < resultSequence) _incomingStage = null;
        if (_incomingCommit.HasValue && _incomingCommit.Value.ResultSequence < resultSequence) _incomingCommit = null;
    }

    /// <summary>
    /// Pairs the two halves once both are here. A lone half waits for the other (the retry re-sends both), a disagreement or an
    /// unrepresentable unit is rejected explicitly with no partial commit, and a consistent pair becomes the pending payload and
    /// follows the existing local commit path.
    /// </summary>
    private void TryProcessIncomingExtraction()
    {
        LootDefinitionCatalog catalog = _lootReceiver != null ? _lootReceiver.LootCatalog : null;
        ExtractionPayloadBuilder.PairOutcome outcome = ExtractionPayloadBuilder.TryPair(
            _incomingStage, _incomingCommit, catalog, out _, out _, out string pairError);
        if (outcome == ExtractionPayloadBuilder.PairOutcome.Incomplete)
        {
            return;
        }

        ExtractionPayloadBuilder.StagedHalf stage = _incomingStage.Value;
        ExtractionPayloadBuilder.CommitHalf commit = _incomingCommit.Value;
        _incomingStage = null;
        _incomingCommit = null;
        if (outcome == ExtractionPayloadBuilder.PairOutcome.Rejected)
        {
            RejectIncomingExtraction(commit.ResultSequence, pairError);
            return;
        }

        if (!ValidateIncomingPayload(commit.AggregateIndices, commit.AggregateAmounts))
        {
            RejectIncomingExtraction(commit.ResultSequence, "The commit aggregates are malformed.");
            return;
        }

        if (LocalSaveStatus == ExtractionLootSaveStatus.PersistenceFailed &&
            _localCommitAttempted && _pendingResultSequence == commit.ResultSequence)
        {
            return;
        }

        _pendingResultSequence = commit.ResultSequence;
        if (!_pendingExperienceCandidate.HasValue ||
            !_pendingExperienceCandidate.Value.Matches(commit.ResultSequence))
        {
            _pendingExperienceCandidate = null;
        }
        _pendingCatalogIndices = (int[])commit.AggregateIndices.Clone();
        _pendingAmounts = (int[])commit.AggregateAmounts.Clone();
        IReadOnlyList<RaidLootOriginEntry> localOrigins = _lootReceiver != null &&
            _lootReceiver.TryGetRaidLootOriginEntries(out IReadOnlyList<RaidLootOriginEntry> resolvedOrigins)
            ? resolvedOrigins
            : null;
        _pendingProvenance = ResolveProvenance(catalog, _pendingCatalogIndices, _pendingAmounts, localOrigins, ResolveAdmittedProvenance());
        _pendingSnapshot = BuildSnapshot(commit.AggregateIndices, commit.AggregateAmounts);
        if (_pendingSnapshot == null)
        {
            LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
            return;
        }

        _pendingConsolidatedExperience = _incomingConsolidatedExperience;
        _pendingResultingLevel = _incomingResultingLevel;
        _pendingResultingExperience = _incomingResultingExperience;
        _pendingSlotIndices = (int[])commit.SlotIndices.Clone();
        _pendingUnitIndices = (int[])stage.UnitIndices.Clone();
        _pendingUnitWords = (int[])stage.UnitWords.Clone();
        _pendingSlotWords = (int[])stage.SlotWords.Clone();

        _localCommitAttempted = false;
        LocalSaveStatus = ExtractionLootSaveStatus.Pending;
        TryCommitPendingLocally();
    }

    private void RejectIncomingExtraction(int resultSequence, string reason)
    {
        LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
        // State Authority re-sends both halves every second until the ACK, so the same rejection is logged once.
        int key = System.HashCode.Combine(resultSequence, reason);
        if (key == _lastRejectionKey)
        {
            return;
        }

        _lastRejectionKey = key;
        Debug.LogError(
            $"{nameof(PlayerExtractionLootSaver)}: The extraction (result sequence {resultSequence}) was rejected and nothing was " +
            $"committed: {reason}",
            this);
    }

    private void TryCommitPendingLocally()
    {
        if (!TryResolvePendingParticipant() || !HasValidPendingPayload() ||
            _participant.State != RaidParticipantState.Extracted ||
            _pendingResultSequence != _participant.ResultSequence)
        {
            // The payload is valid, but the participant snapshot has not caught
            // up on this peer yet. Render() will retry without committing locally.
            return;
        }

        _localCommitAttempted = true;

        ApplicationStashContext context = FindAnyObjectByType<ApplicationStashContext>();
        ProfileId expectedProfileId = new ProfileId(_participant.ProfileId.Value);
        if (context?.Store == null || context.Store.ProfileId != expectedProfileId)
        {
            Debug.LogError(
                $"{nameof(PlayerExtractionLootSaver)}: Local stash context is unavailable or belongs to another profile.",
                this);
            LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
            return;
        }

        ProfileId localProfileId = context.Store.ProfileId;

        if (!TryBuildPendingPayload(out List<StashItem> items, out PreparedEquipmentLoadout preparedEquipment))
        {
            LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
            return;
        }

        // An owner below inventory schema 5 cannot hold the new forms (a socketed non-weapon, a weapon with more than two sockets):
        // reject explicitly before committing instead of writing a save that profile could not read back.
        if (!ExtractionPayloadBuilder.TryRequireOwnerSchema(items, preparedEquipment, context.Store.InventorySchemaVersion, out string schemaError))
        {
            Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: The extraction was rejected and nothing was committed: {schemaError}", this);
            LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
            return;
        }

        ExtractionReceipt receipt = new ExtractionReceipt(
            _participant.RaidGenerationId.ToString(),
            localProfileId,
            _pendingResultSequence);
            
        TryResolveConsolidatedExtractionProgression(
            out long consolidatedExperience,
            out int resultingLevel,
            out long resultingExperience);

        DungeonPressurePhase? pressurePhase = ResolveExtractionPressurePhase();
        StashOperationResult result = context.Store.TryCommitExtraction(
            receipt,
            items,
            preparedEquipment,
            consolidatedExperience,
            resultingLevel,
            resultingExperience,
            pressurePhase);
            
        if (result != StashOperationResult.Success && result != StashOperationResult.AlreadySecured)
        {
            Debug.LogError(
                $"{nameof(PlayerExtractionLootSaver)}: Local extraction commit failed with {result}. " +
                $"Persistence={context.PersistenceStatus}; Error={context.PersistenceError ?? "none"}.",
                this);
            LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
            return;
        }

        LocalSaveStatus = ExtractionLootSaveStatus.Committed;
        RPC_AcknowledgeExtractionCommit(_pendingResultSequence);

        // Fire-and-forget: persist extraction to backend.
        // The ACK to Fusion is NOT blocked on this call to preserve Fusion's network timing.
        // The backend endpoint is idempotent, so Unity can retry safely if the first attempt fails.
        _ = CommitExtractionToBackendAsync(receipt, items, preparedEquipment, consolidatedExperience, resultingLevel, context.Store);
    }

    private async Task CommitExtractionToBackendAsync(
        ExtractionReceipt receipt,
        IReadOnlyList<StashItem> items,
        PreparedEquipmentLoadout preparedEquipment,
        long consolidatedExperience,
        int resultingLevel,
        LocalProfileStore store)
    {
        // RPC retransmission must not open another retry budget for the same extraction.
        if (_backendCommitStartedSequence == receipt.ResultSequence) return;
        _backendCommitStartedSequence = receipt.ResultSequence;
        BackendSaveFeedback.Begin();
        ApplicationStashContext context = FindAnyObjectByType<ApplicationStashContext>();
        if (context == null)
        {
            BackendSaveFeedback.DeferHydration();
            return;
        }

        var remoteInventoryService = context.GetComponent<RemoteInventoryService>();
        if (remoteInventoryService == null)
        {
            Debug.LogWarning($"{nameof(PlayerExtractionLootSaver)}: RemoteInventoryService not found. Extraction not persisted to backend.");
            BackendSaveFeedback.DeferHydration();
            return;
        }

        if (HasStateAuthority && _authorityResultPublishedSequence != receipt.ResultSequence)
        {
            var (pubSuccess, pubError) = await remoteInventoryService.PublishExtractionResultAsync(
                receipt, items, preparedEquipment, consolidatedExperience);

            if (!pubSuccess)
            {
                Debug.LogError(
                    $"{nameof(PlayerExtractionLootSaver)}: Failed to publish authoritative extraction result. " +
                    $"Error={pubError.error}: {pubError.message}. The commit will likely fail.");
            }
            else
            {
                _authorityResultPublishedSequence = receipt.ResultSequence;
            }
        }

        var (success, result, error) = await remoteInventoryService.CommitExtractionUnifiedAsync(
            receipt, items, preparedEquipment, consolidatedExperience, resultingLevel,
            BackendSaveFeedback.Retrying);

        if (!success)
        {
            BackendSaveFeedback.Complete(false, error);
            Debug.LogError(
                $"{nameof(PlayerExtractionLootSaver)}: Backend extraction commit failed. " +
                $"Error={error.error}: {error.message}. " +
                $"The local commit is intact. The backend will accept a retry on next login.");
        }
        else
        {
            BackendSaveFeedback.Begin();
            var reconciliation = context.GetComponent<ProfileReconciliationService>();
            if (reconciliation == null || !await reconciliation.CompleteExtractionAsync(receipt, result.revision))
            {
                BackendSaveFeedback.DeferHydration();
                Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Backend extraction succeeded but authoritative hydration failed. Pending extraction retained for login retry.");
            }
            else
            {
                BackendSaveFeedback.Complete(true, default);
            }
        }
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
    private void RPC_AcknowledgeExtractionCommit(int resultSequence)
    {
        if (!HasStateAuthority || !TryResolvePendingParticipant() ||
            _participant.State != RaidParticipantState.Extracted ||
            _participant.ExtractionExperiencePhase !=
                ExtractionExperienceTransactionPhase.AwaitingPersistenceAck ||
            resultSequence != _participant.ResultSequence ||
            resultSequence != _pendingResultSequence ||
            !HasValidPendingPayload())
        {
            return;
        }

        string clearError = null;
        if (_pendingOwnershipSnapshot == null ||
            !_pendingOwnershipSnapshot.TryClearExact(_lootReceiver, _weaponEquipment, out clearError))
        {
            Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Extraction inventory changed before ACK: {clearError}.", this);
            return;
        }

        if (!_participant.TryConfirmExtractionCommit(resultSequence))
        {
            Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Could not confirm extraction result.", this);
            return;
        }

        if (_restoredByHostMigration)
        {
            // FIX-51: the commit started before a Host handoff completed on the replacement Host.
            _restoredByHostMigration = false;
            Debug.Log(
                $"[HM-MULTI] FIX-51 pending extraction commit completed after migration. " +
                $"ProfileId={_participant.ProfileId}, ResultSequence={resultSequence}.",
                this);
        }

        TryAdvanceConfirmedExperienceTransaction();
    }

    private bool ValidateIncomingPayload(int[] catalogIndices, int[] amounts)
    {
        if (catalogIndices == null || amounts == null ||
            catalogIndices.Length != amounts.Length ||
            catalogIndices.Length > MaximumSnapshotEntries ||
            _lootReceiver.LootCatalog == null)
        {
            return false;
        }

        return ValidatePayloadShape(
            catalogIndices,
            amounts,
            MaximumSnapshotEntries,
            PlayerLootReceiver.MaxCatalogEntries,
            index => _lootReceiver.LootCatalog.TryGetByIndex(index, out _));
    }

    /// <summary>
    /// Validates the complete wire payload before any local commit begins.
    /// </summary>
    internal static bool ValidatePayloadShape(
        int[] catalogIndices,
        int[] amounts,
        int maximumEntries,
        int maximumCatalogEntries,
        Func<int, bool> isKnownIndex)
    {
        if (catalogIndices == null || amounts == null ||
            catalogIndices.Length != amounts.Length ||
            catalogIndices.Length > maximumEntries || maximumCatalogEntries <= 0 || isKnownIndex == null)
        {
            return false;
        }

        for (int i = 0; i < catalogIndices.Length; i++)
        {
            if (catalogIndices[i] < 0 || catalogIndices[i] >= maximumCatalogEntries ||
                amounts[i] <= 0 || !isKnownIndex(catalogIndices[i]))
            {
                return false;
            }

            for (int previous = 0; previous < i; previous++)
            {
                if (catalogIndices[previous] == catalogIndices[i])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool HasValidPendingPayload()
    {
        // The staged units are part of the payload: a commit half alone is never enough to commit.
        return _pendingSnapshot != null && _pendingCatalogIndices != null &&
            _pendingAmounts != null && _pendingCatalogIndices.Length == _pendingAmounts.Length &&
            _pendingCatalogIndices.Length == _pendingSnapshot.Count &&
            _pendingUnitIndices != null && _pendingUnitWords != null &&
            _pendingUnitIndices.Length <= ExtractionPayloadBuilder.MaxStagedUnits &&
            _pendingUnitWords.Length == _pendingUnitIndices.Length * ExtractionPayloadBuilder.WordsPerUnit &&
            _pendingSlotIndices != null && _pendingSlotIndices.Length == ExtractionPayloadBuilder.SlotCount &&
            _pendingSlotWords != null && _pendingSlotWords.Length == ExtractionPayloadBuilder.SlotWordCount &&
            _pendingResultSequence > 0 && _pendingResultingLevel > 0;
    }

    private IReadOnlyList<LootEntry> BuildSnapshot(int[] catalogIndices, int[] amounts)
    {
        LootDefinitionCatalog catalog = _lootReceiver.LootCatalog;
        var snapshot = new List<LootEntry>(catalogIndices.Length);
        for (int i = 0; i < catalogIndices.Length; i++)
        {
            if (!catalog.TryGetByIndex(catalogIndices[i], out LootDefinition definition))
            {
                return null;
            }

            snapshot.Add(new LootEntry(definition.LootId, amounts[i]));
        }

        return snapshot.AsReadOnly();
    }

    private bool HasPendingTransaction()
    {
        return HasValidPendingPayload();
    }

    private void TryAdvanceConfirmedExperienceTransaction()
    {
        if (!TryResolvePendingParticipant())
        {
            return;
        }

        if (_participant.ExtractionExperiencePhase ==
            ExtractionExperienceTransactionPhase.ExtractedLootPending &&
            !TryResolveExtractedLootExperience())
        {
            return;
        }

        if (_participant.ExtractionExperiencePhase !=
            ExtractionExperienceTransactionPhase.ProgressionPending)
        {
            return;
        }

        PlayerExpeditionProgressionFinalizationResult result =
            _participant.TryFinalizeExtractionProgression();
        if (!result.IsCompleted)
        {
            Debug.LogError(
                $"{nameof(PlayerExtractionLootSaver)}: Extraction Progression remains pending " +
                $"({result.Status}).",
                this);
            return;
        }

        ClearPendingTransaction();
    }

    private bool TryResolveExtractedLootExperience()
    {
        if (_experienceProducer == null ||
            !_participant.TryGetExtractedLootCandidate(out ExtractedLootExperienceCandidate candidate))
        {
            Debug.LogError(
                $"{nameof(PlayerExtractionLootSaver)}: Confirmed extraction has no valid " +
                "extracted-Loot candidate.",
                this);
            return false;
        }

        ExtractedLootExperienceRegistrationStatus status =
            _experienceProducer.TryApplyConfirmed(
                _participant,
                candidate,
                out ExpeditionExperienceLedgerFailure failure);
        if (status == ExtractedLootExperienceRegistrationStatus.Failed)
        {
            Debug.LogError(
                $"{nameof(PlayerExtractionLootSaver)}: Confirmed extraction could not resolve " +
                $"Extracted Loot Experience ({failure}).",
                this);
            return false;
        }

        return _participant.TryAdvanceToProgressionPending(candidate.ResultSequence);
    }

    internal static bool CandidateMatchesPendingTransaction(
        in ExtractedLootExperienceCandidate candidate,
        int acknowledgedResultSequence,
        int pendingResultSequence,
        int participantResultSequence) =>
        candidate.Matches(acknowledgedResultSequence) &&
        acknowledgedResultSequence == pendingResultSequence &&
        acknowledgedResultSequence == participantResultSequence;

    private void ClearPendingTransaction()
    {
        _pendingSnapshot = null;
        _pendingOwnershipSnapshot = null;
        _pendingCatalogIndices = null;
        _pendingAmounts = null;
        _pendingProvenance = null;
        _pendingUnitIndices = System.Array.Empty<int>();
        _pendingUnitWords = System.Array.Empty<int>();
        _pendingSlotIndices = EmptySlotIndices();
        _pendingSlotWords = new int[ExtractionPayloadBuilder.SlotWordCount];
        _pendingTraceabilityItems = null;
        _pendingTraceabilityPrepared = default;
        _incomingStage = null;
        _incomingCommit = null;
        _pendingResultSequence = 0;
        _pendingExperienceCandidate = null;
        _authorityResultPublishedSequence = 0;
        _authorityPublishInFlight = false;
        RetryTimer = TickTimer.None;
    }

    private bool TryResolvePendingParticipant()
    {
        // A corpse outlives its participant once the participation is closed (TASK-403), so a cached reference can be despawned.
        if (_participant != null && _participant.Object != null && _participant.Object.IsValid)
        {
            return true;
        }

        _participant = null;
        return _participantLink != null && _participantLink.TryResolveParticipant(out _participant);
    }

    private bool TryResolveConsolidatedExtractionProgression(
        out long consolidatedExperience,
        out int resultingLevel,
        out long resultingExperience)
    {
        consolidatedExperience = _pendingConsolidatedExperience;
        resultingLevel = _pendingResultingLevel;
        resultingExperience = _pendingResultingExperience;
        return resultingLevel > 0;
    }

    /// <summary>
    /// Maps this participant's Raid loot origin to persistent provenance (FIX-104): Raid Dungeon units are Dungeon of this expedition,
    /// carried units keep their admitted provenance, units from a partner and anything unresolved are Town. Fail closed: when the origin
    /// snapshot or the participant cannot be resolved nothing is labeled Dungeon.
    /// </summary>
    private ProvenanceStack[][] ResolveProvenance(
        LootDefinitionCatalog catalog,
        int[] catalogIndices,
        int[] totalAmounts,
        IReadOnlyList<RaidLootOriginEntry> originEntries,
        IReadOnlyList<AdmittedProvenanceEntry> admitted)
    {
        if (originEntries == null || !TryResolvePendingParticipant()) return null;
        return ExtractionProvenanceResolver.ResolveAggregates(
            catalog, catalogIndices, totalAmounts, originEntries, _participant.RaidParticipantId, admitted,
            _participant.RaidGenerationId.ToString());
    }

    /// <summary>
    /// The provenance the carried units were admitted with: the Host-side record kept at admission or, on the participant's own peer,
    /// the admission data it joined with (the local reservation is already consumed by then). Only this participant's own admission is
    /// ever used. Empty means every carried unit is Town, for example for an avatar restored by a Host Migration (fail closed).
    /// </summary>
    private IReadOnlyList<AdmittedProvenanceEntry> ResolveAdmittedProvenance()
    {
        IReadOnlyList<AdmittedProvenanceEntry> recorded = _lootReceiver != null ? _lootReceiver.AdmittedProvenance : null;
        if (recorded != null && recorded.Count > 0) return recorded;
        if (!TryResolvePendingParticipant() || Runner == null) return null;
        LocalPlayerJoinContext joinContext = Runner.GetComponent<LocalPlayerJoinContext>();
        if (joinContext == null || !joinContext.HasRaidAdmission ||
            joinContext.RaidAdmission.ProfileId != new ProfileId(_participant.ProfileId.Value)) return null;
        return joinContext.RaidAdmission.CarriedProvenance;
    }

    private bool TryPrepareAuthoritativeProgression(in ExtractedLootExperienceCandidate candidate) =>
        _participant.TryGetBehaviour(out PlayerExpeditionProgressionResolver resolver) &&
        resolver.TryPrepareExtractionProgression(candidate.ResultSequence,
            out _pendingConsolidatedExperience, out _pendingResultingLevel, out _pendingResultingExperience);

    private DungeonPressurePhase? ResolveExtractionPressurePhase()
    {
        if (Runner != null &&
            Runner.TryGetComponent(out EntityRegistry registry) &&
            registry.TryGetDungeonInstabilitySink(out IDungeonInstabilitySink sink) &&
            sink is DungeonPressureController pressureController &&
            pressureController.TryGetPhase(out DungeonPressurePhase phase))
        {
            return phase;
        }

        DungeonPressureController fallbackController = FindAnyObjectByType<DungeonPressureController>();
        if (fallbackController != null && fallbackController.TryGetPhase(out DungeonPressurePhase fallbackPhase))
        {
            return fallbackPhase;
        }

        return null;
    }
}
