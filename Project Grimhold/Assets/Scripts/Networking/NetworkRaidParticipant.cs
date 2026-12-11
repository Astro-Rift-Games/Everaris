using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using Grimhold.Backend;
using UnityEngine;

/// <summary>
/// Persistent-in-session identity for one admitted raid player.
///
/// This is the Fusion PlayerObject. State Authority owns its terminal result and
/// its current avatar reference; the avatar remains a separate network object so a
/// defeated body can remain in the raid after its owner returns to Town.
/// </summary>
[DisallowMultipleComponent]
public sealed class NetworkRaidParticipant : NetworkBehaviour, IInputAuthorityGained
{
    private const float ProgressionCommitRetryIntervalSeconds = 1f;
    [Networked]
    public NetworkString<_32> ProfileId { get; private set; }

    /// <summary>
    /// Display-only character name set once by the State Authority at admission (FIX-50 S3).
    /// Never identity; carried across Host Migration by the restored networked state.
    /// </summary>
    [Networked]
    public NetworkString<_32> DisplayName { get; private set; }

    [Networked]
    public RaidParticipantId RaidParticipantId { get; private set; }

    /// <summary>Identifies the runner-scoped raid generation that owns this participant.</summary>
    [Networked]
    public NetworkString<_32> RaidGenerationId { get; private set; }

    [Networked]
    public NetworkString<_64> LoadoutReservationId { get; private set; }

    [Networked]
    public RaidParticipantState State { get; private set; }

    [Networked]
    public NetworkId CurrentAvatarId { get; private set; }

    [Networked]
    public int ResultSequence { get; private set; }

    /// <summary>
    /// Result sequence of the defeat the State Authority already published to the backend. It is replicated
    /// state, not a one-shot notification, so an owner that was disconnected when it was published (TASK-327)
    /// still sees it after it reconnects. It gates the owner's local defeat commit and never drives gameplay.
    /// </summary>
    [Networked]
    public int PublishedDefeatSequence { get; private set; }

    [Networked]
    public ExtractionExperienceTransactionPhase ExtractionExperiencePhase { get; private set; }

    [Networked]
    public long ExtractedLootCandidateEligibleValue { get; private set; }

    [Networked]
    public long ExtractedLootCandidateExperience { get; private set; }

    // Presentation-only snapshot of the loot shown on this participant's Results screen.
    // State Authority writes it once, before the inventory is cleared; it never drives gameplay.
    [Networked]
    public RaidResultsLootKind ResultsLootKind { get; private set; }

    [Networked]
    public long ResultsLootTotalValue { get; private set; }

    // One entry per non-equipment type or equipment piece (TASK-344 S13): the key is (unitOrdinal << 8) | catalogIndex, see
    // RaidResultsLootWire. Capacity 39 = 30 Raid inventory slots + 9 equipment slots (the Necklace, US-95); each equipment slot
    // added one dictionary entry to this participant (see RaidLootOriginWordCountTests for the measured words).
    [Networked, Capacity(PlayerExtractionLootSaver.MaximumSnapshotEntries)]
    private NetworkDictionary<int, int> ResultsLootAmounts => default;

    [Networked]
    public ExpeditionProgressionFinalizationCause FinalizationCause { get; private set; }

    [Networked]
    public NetworkBool IsReturnAuthorized { get; private set; }

    // Counts Abandon attempts rejected because the corpse could not be generated (FIX-53 S7).
    // The requesting player observes it to report the failure; it never drives gameplay.
    [Networked]
    public int AbandonFailureSequence { get; private set; }

    public bool HasProgressionResultSnapshot =>
        _progressionResolver != null &&
        _progressionResolver.TryGetProgressionResult(out ExpeditionProgressionResult _);



    [Networked]
    private int CharacterVitality { get; set; }

    [Networked]
    private int CharacterResistance { get; set; }

    [Networked]
    private int CharacterStrength { get; set; }

    [Networked]
    private int CharacterDexterity { get; set; }

    [Networked]
    private int CharacterIntelligence { get; set; }

    [Networked]
    private int CharacterLuck { get; set; }

    [Networked]
    private int CharacterAvailableAttributePoints { get; set; }

    [Networked]
    private NetworkBool IsCharacterAttributeStateInitialized { get; set; }

    [Networked]
    private NetworkString<_64> PreparedAbilitySlot1 { get; set; }

    [Networked]
    private NetworkString<_64> PreparedAbilitySlot2 { get; set; }

    [Networked]
    private NetworkBool IsPreparedAbilitySnapshotInitialized { get; set; }

    public bool IsExtractionCommitConfirmed =>
        ExtractionExperiencePhase >= ExtractionExperienceTransactionPhase.ExtractedLootPending;

    public bool IsExtractionProgressionComplete =>
        ExtractionExperiencePhase == ExtractionExperienceTransactionPhase.Complete;

    private PlayerExpeditionProgressionResolver _progressionResolver;
    private ApplicationStashContext _localStashContext;
    private RuntimeAttributeOverrideNetworkController _runtimeAttributeOverride;
    private int _localProgressionResultSequence;
    private float _nextProgressionCommitRetryAt;
    private float _nextDefeatPublishRetryAt;
    private RemoteInventoryService _defeatRemoteService;
    private bool _localDefeatCommitCompleted;
    public BackendCommitFeedback BackendDefeatFeedback { get; } = new BackendCommitFeedback(supportsLoginRecovery: true, retiresMissingDefeatResult: true);
    private int _authorityDefeatPublishedSequence;
    private bool _authorityDefeatPublishInFlight;

    /// <summary>
    /// Reads the single effective attribute snapshot consumed by Raid gameplay.
    /// It composes the frozen admitted state with session-only testing offsets.
    /// </summary>
    public bool TryGetCharacterAttributeState(out CharacterAttributeState state)
    {
        state = default;
        if (!TryGetPersistentCharacterAttributeState(out CharacterAttributeState persistent))
        {
            return false;
        }

        _runtimeAttributeOverride ??= GetComponent<RuntimeAttributeOverrideNetworkController>();
        return _runtimeAttributeOverride != null &&
            _runtimeAttributeOverride.TryGetEffectiveState(persistent, out state);
    }

    /// <summary>Reads the immutable snapshot admitted from the persistent profile.</summary>
    public bool TryGetPersistentCharacterAttributeState(out CharacterAttributeState state)
    {
        state = default;
        if (Object == null || !Object.IsValid)
        {
            return false;
        }

        return TryBuildCharacterAttributeState(
            IsCharacterAttributeStateInitialized,
            CharacterVitality,
            CharacterResistance,
            CharacterStrength,
            CharacterDexterity,
            CharacterIntelligence,
            CharacterLuck,
            CharacterAvailableAttributePoints,
            out state);
    }

    /// <summary>Reads the immutable prepared-ability entitlement admitted for this participation.</summary>
    public bool TryGetPreparedAbilityLoadout(out PreparedAbilityLoadout preparedAbilities)
    {
        preparedAbilities = default;
        if (Object == null || !Object.IsValid)
        {
            return false;
        }

        return TryBuildPreparedAbilityLoadout(
            IsPreparedAbilitySnapshotInitialized,
            PreparedAbilitySlot1.ToString(),
            PreparedAbilitySlot2.ToString(),
            out preparedAbilities);
    }

    public bool TryGetCharacterAttributeRevision(out int revision)
    {
        revision = 0;
        if (Object == null || !Object.IsValid)
        {
            return false;
        }

        _runtimeAttributeOverride ??= GetComponent<RuntimeAttributeOverrideNetworkController>();
        if (_runtimeAttributeOverride == null)
        {
            return false;
        }

        revision = _runtimeAttributeOverride.ObservedRevision;
        return true;
    }

    internal static bool TryBuildCharacterAttributeState(
        bool initialized,
        int vitality,
        int resistance,
        int strength,
        int dexterity,
        int intelligence,
        int luck,
        int availablePoints,
        out CharacterAttributeState state)
    {
        state = default;
        return initialized && CharacterAttributeState.TryCreate(
            vitality,
            resistance,
            strength,
            dexterity,
            intelligence,
            luck,
            availablePoints,
            out state);
    }

    internal static bool TryBuildPreparedAbilityLoadout(
        bool initialized,
        string slot1,
        string slot2,
        out PreparedAbilityLoadout preparedAbilities)
    {
        preparedAbilities = default;
        if (!initialized ||
            !TryParseOptionalAbilityId(slot1, out AbilityId slot1Id) ||
            !TryParseOptionalAbilityId(slot2, out AbilityId slot2Id))
        {
            return false;
        }

        var candidate = new PreparedAbilityLoadout(slot1Id, slot2Id);
        if (!PreparedAbilityLoadout.TryValidateTransportShape(candidate, out _))
        {
            return false;
        }

        preparedAbilities = candidate;
        return true;
    }

    private static bool TryParseOptionalAbilityId(string value, out AbilityId abilityId)
    {
        abilityId = default;
        return string.IsNullOrEmpty(value) || AbilityId.TryCreate(value, out abilityId);
    }

    /// <summary>
    /// Resolves the current avatar without changing simulation state.
    /// </summary>
    public bool TryResolveCurrentAvatar(out NetworkObject avatar)
    {
        avatar = null;
        return Runner != null && CurrentAvatarId.IsValid &&
            Runner.TryFindObject(CurrentAvatarId, out avatar) && avatar != null;
    }

    /// <summary>
    /// Initializes this participant during the State Authority spawn callback.
    /// </summary>
    internal void Initialize(
        string profileId,
        RaidParticipantId raidParticipantId,
        in CharacterAttributeState characterAttributes,
        int baselineLevel,
        long baselineExperience,
        string raidGenerationId = null,
        string loadoutReservationId = null,
        int baselineResultSequence = 0,
        PreparedAbilityLoadout preparedAbilities = default,
        string displayName = null)
    {
        if (!HasStateAuthority)
        {
            throw new System.InvalidOperationException(
                "Only State Authority can initialize a Raid participant.");
        }

        if (!raidParticipantId.IsValid)
        {
            throw new System.ArgumentException("Raid participant identity must be valid.", nameof(raidParticipantId));
        }

        if (baselineResultSequence < 0 || baselineResultSequence == int.MaxValue)
        {
            throw new System.ArgumentOutOfRangeException(
                nameof(baselineResultSequence),
                "The progression watermark must allow exactly one following result.");
        }

        if (!PreparedAbilityLoadout.TryValidateTransportShape(preparedAbilities, out string abilityError))
        {
            throw new System.ArgumentException(abilityError, nameof(preparedAbilities));
        }

        _progressionResolver ??= GetComponent<PlayerExpeditionProgressionResolver>();
        if (_progressionResolver == null ||
            !_progressionResolver.TryInitializeBaseline(baselineLevel, baselineExperience))
        {
            throw new System.ArgumentException(
                "Progression baseline must be valid for the current curve.",
                nameof(baselineLevel));
        }

        ProfileId = profileId;
        // Display-only; sanitized again here so no caller can replicate an unclamped name.
        DisplayName = RaidDisplayNamePolicy.Sanitize(displayName);
        RaidParticipantId = raidParticipantId;
        RaidGenerationId = raidGenerationId ?? string.Empty;
        LoadoutReservationId = loadoutReservationId ?? string.Empty;
        CharacterVitality = characterAttributes.Vitality;
        CharacterResistance = characterAttributes.Resistance;
        CharacterStrength = characterAttributes.Strength;
        CharacterDexterity = characterAttributes.Dexterity;
        CharacterIntelligence = characterAttributes.Intelligence;
        CharacterLuck = characterAttributes.Luck;
        CharacterAvailableAttributePoints = characterAttributes.AvailablePoints;
        State = RaidParticipantState.Raiding;
        CurrentAvatarId = default;
        ResultSequence = baselineResultSequence;
        PublishedDefeatSequence = 0;
        ExtractionExperiencePhase = ExtractionExperienceTransactionPhase.None;
        ExtractedLootCandidateEligibleValue = 0;
        ExtractedLootCandidateExperience = 0;
        ResultsLootKind = RaidResultsLootKind.None;
        ResultsLootTotalValue = 0;
        ResultsLootAmounts.Clear();
        FinalizationCause = ExpeditionProgressionFinalizationCause.None;
        IsReturnAuthorized = false;
        IsCharacterAttributeStateInitialized = true;
        PreparedAbilitySlot1 = preparedAbilities.Slot1.ToString();
        PreparedAbilitySlot2 = preparedAbilities.Slot2.ToString();
        IsPreparedAbilitySnapshotInitialized = true;
    }

    public PlayerExpeditionExperienceLedger ExperienceLedger { get; private set; }

    private void Awake()
    {
        _progressionResolver = GetComponent<PlayerExpeditionProgressionResolver>();
        _runtimeAttributeOverride = GetComponent<RuntimeAttributeOverrideNetworkController>();
        ExperienceLedger = GetComponent<PlayerExpeditionExperienceLedger>();
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority || _progressionResolver == null)
        {
            return;
        }

        if (State == RaidParticipantState.Defeated)
        {
            var cause = FinalizationCause == ExpeditionProgressionFinalizationCause.DefeatWhileDisconnectedConfirmed
                ? ExpeditionProgressionFinalizationCause.DefeatWhileDisconnectedConfirmed
                : ExpeditionProgressionFinalizationCause.DefeatConfirmed;
            _progressionResolver.TryFinalize(cause);
            TryPublishAuthoritativeDefeatResult();
            return;
        }

        if (FinalizationCause ==
            ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed)
        {
            TryAdvanceVoluntaryAbandon();
            return;
        }

        if (State == RaidParticipantState.Aborted &&
            FinalizationCause ==
                ExpeditionProgressionFinalizationCause.DefinitiveDisconnectConfirmed)
        {
            _progressionResolver.TryFinalize(
                ExpeditionProgressionFinalizationCause.DefinitiveDisconnectConfirmed);
        }
    }

    public override void Render()
    {
        if (!HasInputAuthority ||
            _progressionResolver == null || ResultSequence <= 0 ||
            FinalizationCause ==
                ExpeditionProgressionFinalizationCause.DefinitiveDisconnectConfirmed ||
            !_progressionResolver.TryGetResolution(out ExpeditionExperienceResolution resolution) ||
            !_progressionResolver.TryGetApplication(out ConsolidatedExperienceApplication application))
        {
            return;
        }

        if (ShouldCommitDefeatLocally(
                HasInputAuthority, State, ResultSequence, PublishedDefeatSequence, !ShouldRetryLocalDefeatCommit))
        {
            TryCommitDefeatProgressionLocally(resolution, application);
        }
    }

    /// <summary>
    /// The owner commits its defeat locally once the State Authority published the matching result sequence
    /// and the local commit has not completed. The sequence is replicated, so it also reaches an owner that
    /// reconnected after the result was published.
    /// </summary>
    internal static bool ShouldCommitDefeatLocally(
        bool hasInputAuthority,
        RaidParticipantState state,
        int resultSequence,
        int publishedDefeatSequence,
        bool commitAlreadyCompleted)
    {
        return hasInputAuthority &&
            state == RaidParticipantState.Defeated &&
            resultSequence > 0 &&
            publishedDefeatSequence == resultSequence &&
            !commitAlreadyCompleted;
    }

    private void TryPublishAuthoritativeDefeatResult()
    {
        if (!HasStateAuthority || _progressionResolver == null ||
            _authorityDefeatPublishedSequence == ResultSequence ||
            _authorityDefeatPublishInFlight ||
            !_progressionResolver.TryGetResolution(out ExpeditionExperienceResolution resolution) ||
            !TryBeginDefeatPublishAttempt(Time.unscaledTime))
        {
            return;
        }

        ApplicationStashContext context = ResolveLocalStashContext();
        if (_defeatRemoteService == null && context != null)
            _defeatRemoteService = context.GetComponent<RemoteInventoryService>();
        var remoteService = _defeatRemoteService;
        if (remoteService != null && ApplicationAuthContext.Instance != null && ApplicationAuthContext.Instance.IsAuthenticated)
        {
            _authorityDefeatPublishInFlight = true;
            int sequenceToPublish = ResultSequence;
            _ = PublishDefeatResultOnAuthorityAsync(remoteService, sequenceToPublish, resolution.ConsolidatedExperience);
        }
        else
        {
            _authorityDefeatPublishedSequence = ResultSequence;
            PublishedDefeatSequence = ResultSequence;
        }
    }

    private async Task PublishDefeatResultOnAuthorityAsync(
        RemoteInventoryService remoteService,
        int resultSequence,
        long consolidatedExperience)
    {
        try
        {
            var targetProfileId = new ProfileId(ProfileId.Value);
            var (success, error) = await remoteService.PublishDefeatResultAsync(
                RaidGenerationId.ToString(),
                targetProfileId,
                resultSequence,
                consolidatedExperience);

            if (success)
            {
                _authorityDefeatPublishedSequence = resultSequence;
                if (this != null && Object != null && Object.IsValid && HasStateAuthority)
                {
                    PublishedDefeatSequence = resultSequence;
                }
            }
            else
            {
                Debug.LogError(
                    $"[{nameof(NetworkRaidParticipant)}] Failed to publish authoritative defeat result for profile '{targetProfileId.Value}'. Error={error.error}: {error.message}");
            }
        }
        finally
        {
            _nextDefeatPublishRetryAt = Time.unscaledTime + ProgressionCommitRetryIntervalSeconds;
            _authorityDefeatPublishInFlight = false;
        }
    }

    private void TryCommitDefeatProgressionLocally(
        in ExpeditionExperienceResolution resolution,
        in ConsolidatedExperienceApplication application)
    {
        // Consume the budget before every possible failure, including absent context/profile drift.
        if (!TryBeginLocalDefeatCommitAttempt(Time.unscaledTime)) return;
        ApplicationStashContext context = ResolveLocalStashContext();
        if (context?.Store == null)
        {
            return;
        }

        ProfileId expectedProfileId = new ProfileId(ProfileId.Value);
        if (context.Store.ProfileId != expectedProfileId)
        {
            return;
        }

        var receipt = new ProgressionReceipt(
            RaidGenerationId.ToString(),
            expectedProfileId,
            ResultSequence,
            resolution.ConsolidatedExperience,
            application.Result.ResultingLevel);

        StashOperationResult result = context.Store.TryCommitDefeatProgression(
            receipt,
            application.Result.ResultingLevel,
            application.Result.ResultingExperience,
            LoadoutReservationId.ToString());

        if (AcceptLocalDefeatCommitResult(result))
        {
            var remoteService = context.GetComponent<RemoteInventoryService>();
            if (remoteService != null)
            {
                Task defeatTask = CommitDefeatToBackendAsync(remoteService, context.Store);
                SessionConnectionCoordinator.Instance?.RegisterParticipationOutcomeTask(defeatTask);
            }
            else
            {
                BackendDefeatFeedback.DeferHydration();
            }
        }
    }

    private ApplicationStashContext ResolveLocalStashContext()
    {
        if (_localStashContext == null)
            _localStashContext = FindAnyObjectByType<ApplicationStashContext>();
        return _localStashContext;
    }

    internal bool TryBeginLocalDefeatCommitAttempt(float now)
    {
        if (_localDefeatCommitCompleted || now < _nextProgressionCommitRetryAt) return false;
        _nextProgressionCommitRetryAt = now + ProgressionCommitRetryIntervalSeconds;
        return true;
    }

    internal bool TryBeginDefeatPublishAttempt(float now)
    {
        if (_authorityDefeatPublishInFlight || now < _nextDefeatPublishRetryAt) return false;
        _nextDefeatPublishRetryAt = now + ProgressionCommitRetryIntervalSeconds;
        return true;
    }

    internal bool ShouldRetryLocalDefeatCommit => !_localDefeatCommitCompleted;

    internal bool AcceptLocalDefeatCommitResult(StashOperationResult result)
    {
        bool accepted = result == StashOperationResult.Success || result == StashOperationResult.AlreadySecured;
        if (accepted || result == StashOperationResult.ReservationPending)
            _localDefeatCommitCompleted = true;
        if (result == StashOperationResult.ReservationPending)
            BackendDefeatFeedback.RejectLocalDefeat();
        return accepted;
    }

    private async Task CommitDefeatToBackendAsync(RemoteInventoryService service, LocalProfileStore store)
    {
        BackendDefeatFeedback.Begin();
        BackendError error = default;
        var reconciliation = service.GetComponent<ProfileReconciliationService>();
        bool saved = await ApplicationStashServiceBootstrapper.RetryPendingDefeatAsync(store, async receipt =>
        {
            var outcome = await service.CommitDefeatUnifiedAsync(receipt, BackendDefeatFeedback.Retrying);
            error = outcome.error;
            return outcome;
        }, reconciliation != null ? reconciliation.ReconcileAsync : null,
            async id => (await service.ClearPendingReservationAsync(id)).success);
        BackendDefeatFeedback.Complete(saved, error);
    }

    /// <summary>
    /// Associates the only controllable avatar with this participant.
    /// </summary>
    internal bool TrySetCurrentAvatar(NetworkObject avatar)
    {
        if (!HasStateAuthority || State != RaidParticipantState.Raiding || avatar == null || !avatar.Id.IsValid)
        {
            return false;
        }

        if (CurrentAvatarId.IsValid)
        {
            return CurrentAvatarId == avatar.Id;
        }

        CurrentAvatarId = avatar.Id;
        return true;
    }

    /// <summary>
    /// Completes the defeated result only after the avatar has produced its lootable body.
    /// </summary>
    internal bool TryMarkDefeated(NetworkObject avatar)
    {
        if (!HasStateAuthority || !IsCurrentRaidingAvatar(avatar))
        {
            return false;
        }

        return TryMarkDefeatedWithoutAvatar();
    }

    /// <summary>
    /// Completes the defeated result when no avatar is resolvable (e.g. absolute collapse or lost avatar).
    /// </summary>
    internal bool TryMarkDefeatedWithoutAvatar()
    {
        if (!HasStateAuthority) return false;
        bool disconnected = TryGetBehaviour(out RaidParticipantConnectivity connectivity) &&
            (connectivity.IsDisconnected || connectivity.IsAbsenceConfirmed);
        if (!AbsoluteClosureRules.TryResolveDefeat(HasStateAuthority, State, ResultSequence, disconnected,
            out var state, out int sequence, out var cause)) return false;
        State = state;
        CurrentAvatarId = default;
        ResultSequence = sequence;
        FinalizationCause = cause;
        _progressionResolver?.TryFinalize(FinalizationCause);
        return true;
    }

    /// <summary>
    /// Records extraction. TASK-80 must subsequently confirm the matching sequence before return is allowed.
    /// </summary>
    internal bool TryMarkExtracted(NetworkObject avatar)
    {
        if (!HasStateAuthority || !IsCurrentRaidingAvatar(avatar))
        {
            return false;
        }

        State = RaidParticipantState.Extracted;
        ResultSequence++;
        ExtractionExperiencePhase =
            ExtractionExperienceTransactionPhase.AwaitingExperiencePreparation;
        return true;
    }

    /// <summary>
    /// Marks an active participant as aborted during an authoritative raid-wide close.
    /// No inventory or stash operation is performed by this transition.
    /// </summary>
    internal bool TryAbortForClosure()
    {
        return TryTransitionToAborted(
            ExpeditionProgressionFinalizationCause.None,
            authorizeReturn: true);
    }

    public void InputAuthorityGained()
    {
        Runner?.GetComponent<NetworkSpawnManager>()?
            .NotifyHostMigrationAuthorityChanged();
    }

    /// <summary>
    /// Terminalizes a raiding participant that did not recover a peer during Host Migration.
    /// This is not a voluntary Return and therefore never publishes Return authorization.
    /// </summary>
    internal PlayerExpeditionProgressionFinalizationResult
        TryFinalizeDefinitiveDisconnectAfterMaterialClosure()
    {
        if (State == RaidParticipantState.Raiding)
        {
            if (!TryTransitionToAborted(
                    ExpeditionProgressionFinalizationCause.DefinitiveDisconnectConfirmed,
                    authorizeReturn: false))
            {
                return PlayerExpeditionProgressionFinalizationResult.FromStatus(
                    PlayerExpeditionProgressionFinalizationStatus.IncompatibleLifecycle);
            }
        }
        else if (!HasStateAuthority || State != RaidParticipantState.Aborted ||
                 FinalizationCause !=
                    ExpeditionProgressionFinalizationCause.DefinitiveDisconnectConfirmed)
        {
            return PlayerExpeditionProgressionFinalizationResult.FromStatus(
                PlayerExpeditionProgressionFinalizationStatus.IncompatibleLifecycle);
        }

        return _progressionResolver != null
            ? _progressionResolver.TryFinalize(
                ExpeditionProgressionFinalizationCause.DefinitiveDisconnectConfirmed)
            : PlayerExpeditionProgressionFinalizationResult.FromStatus(
                PlayerExpeditionProgressionFinalizationStatus.IncompatibleLifecycle);
    }

    /// <summary>
    /// Called by TASK-80 after an idempotent local Loadout commit has been acknowledged.
    /// </summary>
    internal bool TryConfirmExtractionCommit(int resultSequence)
    {
        if (!HasStateAuthority || State != RaidParticipantState.Extracted ||
            resultSequence != ResultSequence ||
            ExtractionExperiencePhase !=
                ExtractionExperienceTransactionPhase.AwaitingPersistenceAck)
        {
            return false;
        }

        ExtractionExperiencePhase = ExtractionExperienceTransactionPhase.ExtractedLootPending;
        return true;
    }

    internal bool TryStoreExtractedLootCandidate(
        in ExtractedLootExperienceCandidate candidate)
    {
        if (!HasStateAuthority || State != RaidParticipantState.Extracted ||
            ExtractionExperiencePhase !=
                ExtractionExperienceTransactionPhase.AwaitingExperiencePreparation ||
            !candidate.Matches(ResultSequence))
        {
            return false;
        }

        ExtractedLootCandidateEligibleValue = candidate.EligibleValue;
        ExtractedLootCandidateExperience = candidate.AwardedExperience;
        ExtractionExperiencePhase =
            ExtractionExperienceTransactionPhase.AwaitingPersistenceAck;
        return true;
    }

    /// <summary>
    /// Publishes the Results loot summary once per participation. Later calls are ignored so
    /// retries and repeated transactions cannot rewrite what the player was shown.
    /// </summary>
    internal bool TryStoreResultsLoot(RaidResultsLootSummary summary, LootDefinitionCatalog catalog)
    {
        if (!HasStateAuthority || catalog == null || ResultsLootKind != RaidResultsLootKind.None ||
            !RaidResultsLootWire.TryEncode(
                summary,
                catalog.TryGetIndex,
                PlayerExtractionLootSaver.MaximumSnapshotEntries,
                PlayerLootReceiver.MaxCatalogEntries,
                out int[] keys,
                out int[] amounts,
                out _))
        {
            return false;
        }

        ResultsLootAmounts.Clear();
        for (int index = 0; index < keys.Length; index++)
        {
            ResultsLootAmounts.Set(keys[index], amounts[index]);
        }

        ResultsLootTotalValue = summary.TotalValue;
        ResultsLootKind = summary.Kind;
        return true;
    }

    /// <summary>Reads the published Results loot summary, if State Authority has written it.</summary>
    public bool TryGetResultsLoot(LootDefinitionCatalog catalog, out RaidResultsLootSummary summary)
    {
        summary = null;
        if (catalog == null || Object == null || !Object.IsValid ||
            ResultsLootKind == RaidResultsLootKind.None)
        {
            return false;
        }

        var keys = new List<int>(ResultsLootAmounts.Count);
        foreach (KeyValuePair<int, int> pair in ResultsLootAmounts)
        {
            keys.Add(pair.Key);
        }

        keys.Sort();
        var amounts = new List<int>(keys.Count);
        for (int index = 0; index < keys.Count; index++)
        {
            amounts.Add(ResultsLootAmounts[keys[index]]);
        }

        bool TryGetLootId(int catalogIndex, out LootId lootId)
        {
            lootId = default;
            if (!catalog.TryGetByIndex(catalogIndex, out LootDefinition definition))
            {
                return false;
            }

            lootId = definition.LootId;
            return true;
        }

        return RaidResultsLootWire.TryDecode(
            ResultsLootKind,
            ResultsLootTotalValue,
            keys,
            amounts,
            TryGetLootId,
            out summary);
    }

    internal bool TryGetExtractedLootCandidate(out ExtractedLootExperienceCandidate candidate)
    {
        candidate = default;
        if (State != RaidParticipantState.Extracted || ResultSequence <= 0 ||
            ExtractionExperiencePhase <
                ExtractionExperienceTransactionPhase.AwaitingPersistenceAck ||
            ExtractionExperiencePhase >
                ExtractionExperienceTransactionPhase.ProgressionPending)
        {
            return false;
        }

        candidate = new ExtractedLootExperienceCandidate(
            ResultSequence,
            new ExtractedLootExperienceCalculation(
                ExtractedLootCandidateEligibleValue,
                ExtractedLootCandidateExperience));
        return candidate.IsValid;
    }

    internal bool TryAdvanceToProgressionPending(int resultSequence)
    {
        if (!HasStateAuthority || State != RaidParticipantState.Extracted ||
            resultSequence != ResultSequence ||
            ExtractionExperiencePhase !=
                ExtractionExperienceTransactionPhase.ExtractedLootPending)
        {
            return false;
        }

        ExtractionExperiencePhase = ExtractionExperienceTransactionPhase.ProgressionPending;
        return true;
    }

    internal PlayerExpeditionProgressionFinalizationResult TryFinalizeExtractionProgression()
    {
        if (_progressionResolver == null)
        {
            return PlayerExpeditionProgressionFinalizationResult.FromStatus(
                PlayerExpeditionProgressionFinalizationStatus.IncompatibleLifecycle);
        }

        PlayerExpeditionProgressionFinalizationResult result =
            _progressionResolver.TryFinalize(
                ExpeditionProgressionFinalizationCause.ExtractionConfirmed);
        if (result.IsCompleted &&
            ExtractionExperiencePhase ==
                ExtractionExperienceTransactionPhase.ProgressionPending)
        {
            ExtractedLootCandidateEligibleValue = 0;
            ExtractedLootCandidateExperience = 0;
            ExtractionExperiencePhase = ExtractionExperienceTransactionPhase.Complete;
        }

        return result;
    }

    /// <summary>
    /// Applies the dynamic-object remap produced by Host Migration restoration.
    /// </summary>
    internal void SetRestoredCurrentAvatar(NetworkId avatarId)
    {
        if (HasStateAuthority)
        {
            CurrentAvatarId = avatarId;
        }
    }

    /// <summary>
    /// Requests an authoritative abandonment. This is a discrete request, never a simulation tick RPC.
    /// </summary>
    public void RequestAbandon()
    {
        if (HasInputAuthority)
        {
            RPC_RequestAbandon();
        }
    }

    /// <summary>
    /// Requests permission to leave the raid after a terminal participant result.
    /// </summary>
    public void RequestReturn()
    {
        if (HasInputAuthority)
        {
            RPC_RequestReturn();
        }
    }

    /// <summary>
    /// Requests to continue the raid without a disconnected teammate whose budget is exhausted.
    /// </summary>
    public void RequestContinueWithoutTeammate(NetworkId targetParticipantId)
    {
        if (HasInputAuthority)
        {
            RPC_RequestContinueWithoutTeammate(targetParticipantId);
        }
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
    private void RPC_RequestContinueWithoutTeammate(NetworkId targetParticipantId, RpcInfo info = default)
    {
        NetworkSpawnManager spawnManager = Runner != null
            ? Runner.GetComponent<NetworkSpawnManager>()
            : null;

        if (spawnManager == null)
        {
            Debug.LogWarning(
                "[RaidTeammate] Continue without teammate rejected: missing NetworkSpawnManager.",
                this);
            return;
        }

        spawnManager.TryConfirmTeammateAbsence(this, targetParticipantId, out _);
    }

    // HostMode: the operational Host invokes this on its own participant (FIX-50). The default
    // SourceIsServer reports PlayerRef.None, which TryResolveReturnRequester rejects, leaving the
    // Host unable to leave after Defeat or Extraction (L13).
    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, HostMode = RpcHostMode.SourceIsHostPlayer)]
    private void RPC_RequestAbandon(RpcInfo info = default)
    {
        if (State != RaidParticipantState.Raiding)
        {
            return;
        }

        NetworkSpawnManager spawnManager = Runner != null
            ? Runner.GetComponent<NetworkSpawnManager>()
            : null;
        string rejectionReason = null;
        if (spawnManager == null ||
            !spawnManager.TryResolveReturnRequester(
                this,
                info.Source,
                out bool requesterIsHost,
                out rejectionReason) ||
            !HostHandoffPolicy.AcceptsExitRequest(
                requesterIsHost,
                IsRaidInProgress(spawnManager)))
        {
            Debug.LogWarning(
                $"[HM-MULTI] FIX-50 Abandon rejected for an invalid requester. " +
                $"Reason={rejectionReason ?? "Operational Host can only abandon during an active Raid"}.",
                this);
            return;
        }

        bool isNewAbandonRequest = FinalizationCause !=
            ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed;
        FinalizationCause =
            ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed;
        if (isNewAbandonRequest)
        {
            Debug.Log(
                $"[FIX-53] Abandon accepted. RequesterIsHost={requesterIsHost}, " +
                $"State={State}.",
                this);
        }

        TryAdvanceVoluntaryAbandon();
    }

    // HostMode: the operational Host invokes this on its own participant (FIX-50). The default
    // SourceIsServer reports PlayerRef.None, which TryResolveReturnRequester rejects, leaving the
    // Host unable to leave after Defeat or Extraction (L13).
    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, HostMode = RpcHostMode.SourceIsHostPlayer)]
    private void RPC_RequestReturn(RpcInfo info = default)
    {
        if (IsReturnAuthorized)
        {
            return;
        }

        NetworkSpawnManager spawnManager = Runner != null
            ? Runner.GetComponent<NetworkSpawnManager>()
            : null;
        string rejectionReason = null;
        if (spawnManager == null ||
            !spawnManager.TryResolveReturnRequester(
                this,
                info.Source,
                out bool requesterIsHost,
                out rejectionReason))
        {
            Debug.LogWarning(
                $"[HM-MULTI] FIX-50 Return rejected because requester identity could not be resolved. " +
                $"Reason={rejectionReason ?? "Missing NetworkSpawnManager"}.",
                this);
            return;
        }

        if (!HostHandoffPolicy.AcceptsExitRequest(
                requesterIsHost,
                IsRaidInProgress(spawnManager)))
        {
            Debug.LogWarning(
                "[HM-MULTI] FIX-50 Operational Host Return rejected outside an active Raid; " +
                "the Host uses the Results return path.",
                this);
            return;
        }

        bool hasProgressionResultSnapshot = _progressionResolver != null &&
            _progressionResolver.TryGetProgressionResult(out ExpeditionProgressionResult _);
        if (!RaidResultsReturnPolicy.CanRequestClientReturn(
                State,
                FinalizationCause,
                IsExtractionProgressionComplete,
                hasProgressionResultSnapshot,
                spawnManager.IsResultsReturnPhaseCompatible))
        {
            Debug.LogWarning(
                $"[HM-MULTI] FIX-50 Return rejected: result not accepted. State={State}, " +
                $"Cause={FinalizationCause}, ExtractionComplete={IsExtractionProgressionComplete}, " +
                $"HasSnapshot={hasProgressionResultSnapshot}, " +
                $"PhaseCompatible={spawnManager.IsResultsReturnPhaseCompatible}, " +
                $"RequesterIsHost={requesterIsHost}.",
                this);
            return;
        }

        if (!HostHandoffPolicy.CanAuthorizeReturn(
                requesterIsHost,
                FinalizationCause,
                _progressionResolver != null && _progressionResolver.Committed))
        {
            Debug.LogWarning(
                "[HM-MULTI] FIX-49 Host Return after Abandon deferred: progression not durably committed.",
                this);
            return;
        }

        if (State == RaidParticipantState.Defeated)
        {
            if (!spawnManager.TryRegisterControlledReturn(this, out rejectionReason))
            {
                Debug.LogWarning(
                    $"[RAID-SPECTATOR] Client Return rejected. Reason={rejectionReason}.",
                    this);
                return;
            }
        }

        IsReturnAuthorized = true;
    }

    private static bool IsRaidInProgress(NetworkSpawnManager spawnManager)
    {
        NetworkMatchController matchController = spawnManager.MatchController;
        return matchController != null &&
               matchController.Phase == NetworkMatchController.MatchPhase.InProgress;
    }

    private bool IsCurrentRaidingAvatar(NetworkObject avatar)
    {
        return State == RaidParticipantState.Raiding && avatar != null &&
            avatar.Id.IsValid && avatar.Id == CurrentAvatarId;
    }

    private void TryAdvanceVoluntaryAbandon()
    {
        if (!HasStateAuthority ||
            FinalizationCause !=
                ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed ||
            IsReturnAuthorized)
        {
            return;
        }

        NetworkObject avatar = null;
        if (State == RaidParticipantState.Raiding)
        {
            bool avatarResolved = TryResolveCurrentAvatar(out avatar) && avatar != null;
            bool corpseConverted = avatarResolved &&
                avatar.TryGetBehaviour(out PlayerCorpseGenerationController corpseGeneration) &&
                corpseGeneration.TryConvertInventoryToCorpseLoot(Runner.Tick);
            SoloAbandonCorpseResolution resolution = SoloAbandonCorpseResolution.Resolve(
                corpseConverted,
                FinalizationCause,
                AbandonFailureSequence);
            if (!resolution.ProceedsToAborted)
            {
                // The participant keeps raiding with its equipment; the pending abandon is dropped
                // (no per-tick retry) and the requesting player is told through the counter.
                FinalizationCause = resolution.FinalizationCause;
                AbandonFailureSequence = resolution.FailureSequence;
                Debug.LogWarning(
                    $"[FIX-53] Abandon rejected: corpse generation failed, participant stays Raiding " +
                    $"with its equipment. AvatarResolved={avatarResolved}, " +
                    $"FailureSequence={resolution.FailureSequence}.",
                    this);
                return;
            }

            State = RaidParticipantState.Aborted;
            CurrentAvatarId = default;
            ResultSequence++;
            if (!avatar.InputAuthority.IsNone)
            {
                avatar.AssignInputAuthority(PlayerRef.None);
            }
        }

        if (State != RaidParticipantState.Aborted || _progressionResolver == null)
        {
            return;
        }

        if (!_progressionResolver.Committed)
        {
            _progressionResolver.TryFinalize(
                ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed);
        }

        // Return stays an explicit request for every participant, the Host included (FIX-49).
    }

    private bool TryTransitionToAborted(
        ExpeditionProgressionFinalizationCause cause,
        bool authorizeReturn)
    {
        if (!HasStateAuthority || State != RaidParticipantState.Raiding)
        {
            return false;
        }

        State = RaidParticipantState.Aborted;
        CurrentAvatarId = default;
        ResultSequence++;
        FinalizationCause = cause;
        IsReturnAuthorized = authorizeReturn;
        return true;
    }
}
