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
/// durable local Loadout commit.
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
    private int _pendingResultSequence;
    private ExtractedLootExperienceCandidate? _pendingExperienceCandidate;
    private int _pendingWeaponSlot1Idx = -1;
    private int _pendingWeaponSlot2Idx = -1;
    private int _pendingHelmetIdx = -1;
    private int _pendingArmorIdx = -1;
    private int _pendingGlovesIdx = -1;
    private int _pendingBootsIdx = -1;
    private int _pendingOffHandAIdx = -1;
    private int _pendingOffHandBIdx = -1;
    private int[] _pendingModifiedIndices = System.Array.Empty<int>();
    private int[] _pendingModifiedPacked = System.Array.Empty<int>();
    private int[] _pendingHandPacked = new int[ExtractionPayloadBuilder.HandCount];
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
                PreparePendingTransaction();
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

        ExtractionExperienceTransactionPhase phase =
            _participant.ExtractionExperiencePhase;
        if (phase <= ExtractionExperienceTransactionPhase.AwaitingPersistenceAck &&
            !HasPendingTransaction() && !PreparePendingTransaction())
        {
            return;
        }

        if (!RetryTimer.ExpiredOrNotRunning(Runner))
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

        PreparePendingTransaction();
        RetryTimer = TickTimer.None;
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
        // Send only the backpack items to the Stash Loadout;
        // equipped items will be explicitly persisted to PreparedEquipment.
        IReadOnlyList<LootEntry> snapshot = ownershipSnapshot.Inventory;

        LootDefinitionCatalog catalog = _lootReceiver.LootCatalog;
        if (catalog == null || snapshot.Count > MaximumSnapshotEntries)
        {
            Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Extraction snapshot cannot be resolved.", this);
            return false;
        }

        var indices = new int[snapshot.Count];
        var amounts = new int[snapshot.Count];
        for (int i = 0; i < snapshot.Count; i++)
        {
            LootEntry entry = snapshot[i];
            if (!entry.IsValid || !catalog.TryGetIndex(entry.LootId, out int index) ||
                index < 0 || index >= PlayerLootReceiver.MaxCatalogEntries)
            {
                Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Invalid extraction snapshot entry.", this);
                return false;
            }

            for (int previous = 0; previous < i; previous++)
            {
                if (indices[previous] == index)
                {
                    Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Duplicate extraction snapshot entry.", this);
                    return false;
                }
            }

            indices[i] = index;
            amounts[i] = entry.Amount;
        }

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

        int GetEqIdx(LootEntry? entry) => (entry.HasValue && entry.Value.IsValid && catalog.TryGetIndex(entry.Value.LootId, out int idx)) ? idx : -1;

        if (!TryCaptureModifiers(out int[] modifiedIndices, out int[] modifiedPacked, out int[] handPacked))
        {
            Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: Weapon modifiers cannot be captured.", this);
            return false;
        }

        _pendingModifiedIndices = modifiedIndices;
        _pendingModifiedPacked = modifiedPacked;
        _pendingHandPacked = handPacked;
        _pendingOffHandAIdx = GetEqIdx(ownershipSnapshot.WeaponSetAOffHand);
        _pendingOffHandBIdx = GetEqIdx(ownershipSnapshot.WeaponSetBOffHand);
        _pendingWeaponSlot1Idx = GetEqIdx(ownershipSnapshot.WeaponSetAMainHand);
        _pendingWeaponSlot2Idx = GetEqIdx(ownershipSnapshot.WeaponSetBMainHand);
        _pendingHelmetIdx = GetEqIdx(ownershipSnapshot.Helmet);
        _pendingArmorIdx = GetEqIdx(ownershipSnapshot.Armor);
        _pendingGlovesIdx = GetEqIdx(ownershipSnapshot.Gloves);
        _pendingBootsIdx = GetEqIdx(ownershipSnapshot.Boots);

        _pendingSnapshot = snapshot;
        _pendingOwnershipSnapshot = ownershipSnapshot;
        _pendingCatalogIndices = indices;
        _pendingAmounts = amounts;
        _pendingResultSequence = resultSequence;
        _pendingExperienceCandidate = experienceCandidate;
        if (!TryPrepareAuthoritativeProgression(experienceCandidate))
        {
            return false;
        }
        LocalSaveStatus = ExtractionLootSaveStatus.Pending;
        _localCommitAttempted = false;
        return true;
    }

    /// <summary>
    /// Reads the weapon units that carry modifiers: one entry per backpack unit plus the four hand
    /// words. Plain units are implied by the aggregate amounts.
    /// </summary>
    private bool TryCaptureModifiers(out int[] indices, out int[] packed, out int[] handPacked)
    {
        var unitIndices = new List<int>();
        var unitPacked = new List<int>();
        handPacked = new int[ExtractionPayloadBuilder.HandCount];
        indices = null;
        packed = null;
        for (int slotIndex = 0; slotIndex < PlayerLootReceiver.PhysicalSlotCount; slotIndex++)
        {
            if (!_lootReceiver.TryGetInventorySlotModifiers(slotIndex, out WeaponInstanceModifiersNetworkData modifiers))
            {
                return false;
            }

            if (modifiers.IsEmpty)
            {
                continue;
            }

            if (!_lootReceiver.TryGetInventorySlot(slotIndex, out LootInventorySlot slot) ||
                !slot.IsValid || slot.Quantity != 1)
            {
                return false;
            }

            unitIndices.Add(slot.CatalogIndex);
            unitPacked.Add(modifiers.PackedValue);
        }

        // Interim boundary until TASK-344 T6a-5 carries the unit records: the four armor slots are not read here and the payload
        // rebuilds them plain, so a leveled or socketed piece in one of them must fail the capture explicitly, never extract lossy.
        var armorRecords = new EquipmentUnitNetworkData[ArmorSlots.Length];
        for (int armor = 0; armor < armorRecords.Length; armor++)
        {
            if (!_weaponEquipment.TryGetSlotRecord(ArmorSlots[armor], out armorRecords[armor])) return false;
        }

        if (!TryValidateArmorRecordsCarriable(armorRecords, out string armorError))
        {
            Debug.LogError($"{nameof(PlayerExtractionLootSaver)}: {armorError}", this);
            return false;
        }

        for (int hand = 0; hand < handPacked.Length; hand++)
        {
            if (!_weaponEquipment.TryGetSlotModifiers(ExtractionPayloadBuilder.HandSlots[hand], out var modifiers))
            {
                return false;
            }

            handPacked[hand] = modifiers.PackedValue;
        }

        indices = unitIndices.ToArray();
        packed = unitPacked.ToArray();
        return true;
    }

    private static readonly EquipmentSlot[] ArmorSlots =
        { EquipmentSlot.Helmet, EquipmentSlot.Armor, EquipmentSlot.Gloves, EquipmentSlot.Boots };

    /// <summary>
    /// Fails, with an explicit extraction error, when an equipped Helmet, Armor, Gloves or Boots piece (records in that order)
    /// carries a level or a socket: the extraction payload still rebuilds those slots as plain units, so extracting them would
    /// silently drop the level and the sockets (TASK-344 S8). TASK-344 T6a-5 replaces this guard with real transport.
    /// </summary>
    internal static bool TryValidateArmorRecordsCarriable(IReadOnlyList<EquipmentUnitNetworkData> armorSlotRecords, out string error)
    {
        error = null;
        if (armorSlotRecords == null || armorSlotRecords.Count != ArmorSlots.Length)
        {
            error = "Extraction cannot read the four armor slot records.";
            return false;
        }

        for (int index = 0; index < armorSlotRecords.Count; index++)
        {
            if (armorSlotRecords[index].IsEmpty) continue;
            error = $"The extraction cannot carry the sockets or upgrade level of the equipped {ArmorSlots[index]} yet; unequip it to extract.";
            return false;
        }

        return true;
    }

    private int[] PendingSlotIndices() => new[]
    {
        _pendingWeaponSlot1Idx, _pendingWeaponSlot2Idx, _pendingHelmetIdx, _pendingArmorIdx,
        _pendingGlovesIdx, _pendingBootsIdx, _pendingOffHandAIdx, _pendingOffHandBIdx
    };

    private bool TryBuildPendingPayload(
        out List<StashItem> items,
        out PreparedEquipmentLoadout preparedEquipment)
    {
        preparedEquipment = default;
        items = null;
        LootDefinitionCatalog catalog = _lootReceiver?.LootCatalog;
        return catalog != null &&
            ExtractionPayloadBuilder.TryBuildItems(
                catalog, _pendingCatalogIndices, _pendingAmounts,
                _pendingModifiedIndices, _pendingModifiedPacked, out items) &&
            ExtractionPayloadBuilder.TryBuildPrepared(
                catalog, PendingSlotIndices(), _pendingHandPacked, out preparedEquipment);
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

    private void DispatchCommitExtractionRpc()
    {
        RPC_CommitExtractionOnInputAuthority(
            _pendingResultSequence,
            _pendingCatalogIndices,
            _pendingAmounts,
            _pendingWeaponSlot1Idx,
            _pendingWeaponSlot2Idx,
            _pendingHelmetIdx,
            _pendingArmorIdx,
            _pendingGlovesIdx,
            _pendingBootsIdx,
            _pendingOffHandAIdx,
            _pendingOffHandBIdx,
            _pendingModifiedIndices,
            _pendingModifiedPacked,
            _pendingHandPacked[0],
            _pendingHandPacked[1],
            _pendingHandPacked[2],
            _pendingHandPacked[3],
            _pendingConsolidatedExperience,
            _pendingResultingLevel,
            _pendingResultingExperience);
    }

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
        int[] modifiedIndices,
        int[] modifiedPacked,
        int handAMainPacked,
        int handBMainPacked,
        int handAOffPacked,
        int handBOffPacked,
        long consolidatedExperience,
        int resultingLevel,
        long resultingExperience)
    {
        int[] handPacked = { handAMainPacked, handBMainPacked, handAOffPacked, handBOffPacked };
        if (consolidatedExperience < 0 ||
            !PlayerExpeditionProgressionResolver.IsValidBaseline(resultingLevel, resultingExperience))
        {
            LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
            return;
        }
        if (!ValidateIncomingPayload(catalogIndices, amounts) ||
            !ValidateIncomingModifiers(
                catalogIndices, amounts, modifiedIndices, modifiedPacked,
                new[] { weaponSlot1Idx, weaponSlot2Idx, helmetIdx, armorIdx, glovesIdx, bootsIdx, offHandAIdx, offHandBIdx },
                handPacked))
        {
            LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
            return;
        }

        if (LocalSaveStatus == ExtractionLootSaveStatus.PersistenceFailed &&
            _localCommitAttempted && _pendingResultSequence == resultSequence)
        {
            return;
        }

        _pendingResultSequence = resultSequence;
        if (!_pendingExperienceCandidate.HasValue ||
            !_pendingExperienceCandidate.Value.Matches(resultSequence))
        {
            _pendingExperienceCandidate = null;
        }
        _pendingCatalogIndices = (int[])catalogIndices.Clone();
        _pendingAmounts = (int[])amounts.Clone();
        _pendingSnapshot = BuildSnapshot(catalogIndices, amounts);
        if (_pendingSnapshot == null)
        {
            LocalSaveStatus = ExtractionLootSaveStatus.PersistenceFailed;
            return;
        }

        _pendingConsolidatedExperience = consolidatedExperience;
        _pendingResultingLevel = resultingLevel;
        _pendingResultingExperience = resultingExperience;
        _pendingWeaponSlot1Idx = weaponSlot1Idx;
        _pendingWeaponSlot2Idx = weaponSlot2Idx;
        _pendingHelmetIdx = helmetIdx;
        _pendingArmorIdx = armorIdx;
        _pendingGlovesIdx = glovesIdx;
        _pendingBootsIdx = bootsIdx;
        _pendingOffHandAIdx = offHandAIdx;
        _pendingOffHandBIdx = offHandBIdx;
        _pendingModifiedIndices = (int[])modifiedIndices.Clone();
        _pendingModifiedPacked = (int[])modifiedPacked.Clone();
        _pendingHandPacked = handPacked;

        _localCommitAttempted = false;
        LocalSaveStatus = ExtractionLootSaveStatus.Pending;
        TryCommitPendingLocally();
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

        ExtractionReceipt receipt = new ExtractionReceipt(
            _participant.RaidGenerationId.ToString(),
            localProfileId,
            _pendingResultSequence);
            
        TryResolveConsolidatedExtractionProgression(
            out long consolidatedExperience,
            out int resultingLevel,
            out long resultingExperience);

        StashOperationResult result = context.Store.TryCommitExtraction(
            receipt,
            items,
            preparedEquipment,
            consolidatedExperience,
            resultingLevel,
            resultingExperience);
            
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

        if (TryResolvePendingParticipant() && _participant.IsExtractionCommitConfirmed)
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

    private bool ValidateIncomingModifiers(
        int[] catalogIndices,
        int[] amounts,
        int[] modifiedIndices,
        int[] modifiedPacked,
        int[] slotIndices,
        int[] handPacked)
    {
        if (modifiedIndices == null || modifiedPacked == null ||
            modifiedIndices.Length != modifiedPacked.Length ||
            modifiedIndices.Length > PlayerLootReceiver.PhysicalSlotCount)
        {
            return false;
        }

        LootDefinitionCatalog catalog = _lootReceiver.LootCatalog;
        return ExtractionPayloadBuilder.TryBuildItems(
                catalog, catalogIndices, amounts, modifiedIndices, modifiedPacked, out _) &&
            ExtractionPayloadBuilder.TryBuildPrepared(catalog, slotIndices, handPacked, out _);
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
        return _pendingSnapshot != null && _pendingCatalogIndices != null &&
            _pendingAmounts != null && _pendingCatalogIndices.Length == _pendingAmounts.Length &&
            _pendingCatalogIndices.Length == _pendingSnapshot.Count &&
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
        _pendingModifiedIndices = System.Array.Empty<int>();
        _pendingModifiedPacked = System.Array.Empty<int>();
        _pendingHandPacked = new int[ExtractionPayloadBuilder.HandCount];
        _pendingOffHandAIdx = -1;
        _pendingOffHandBIdx = -1;
        _pendingResultSequence = 0;
        _pendingExperienceCandidate = null;
        _authorityResultPublishedSequence = 0;
        _authorityPublishInFlight = false;
        RetryTimer = TickTimer.None;
    }

    private bool TryResolvePendingParticipant()
    {
        if (_participant != null)
        {
            return true;
        }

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

    private bool TryPrepareAuthoritativeProgression(in ExtractedLootExperienceCandidate candidate) =>
        _participant.TryGetBehaviour(out PlayerExpeditionProgressionResolver resolver) &&
        resolver.TryPrepareExtractionProgression(candidate.ResultSequence,
            out _pendingConsolidatedExperience, out _pendingResultingLevel, out _pendingResultingExperience);
}
