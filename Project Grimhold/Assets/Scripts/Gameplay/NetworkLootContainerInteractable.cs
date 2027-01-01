using System;
using Fusion;
using UnityEngine;

/// <summary>
/// Exposes a synchronized loot container through the shared interaction pipeline.
/// It owns only the interactable capability; the co-located container owns loot state and colliders.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(NetworkLootContainer))]
public sealed class NetworkLootContainerInteractable : NetworkBehaviour, IInteractable
{
    [SerializeField, Min(0)]
    private int _firstOpenProgressReward;

    [SerializeField, Min(0)]
    private long _firstOpenExperienceReward;

    private NetworkLootContainer _container;
    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _compositionValid;
    private bool _isRegistered;
    private bool _reportedInvalidComposition;

    [Networked]
    public NetworkBool FirstOpenResolved { get; private set; }

    [Networked]
    public NetworkBool FirstOpenExperienceResolved { get; private set; }

    [Networked]
    public NetworkString<_32> FirstOpenExperienceOwnerProfileId { get; private set; }

    public int FirstOpenProgressReward => _firstOpenProgressReward;
    public long FirstOpenExperienceReward => _firstOpenExperienceReward;

    public new EntityId Id => Object != null
        ? new EntityId(unchecked((int)Object.Id.Raw))
        : default;

    private void Awake()
    {
        ValidateComposition();
    }

    public override void Spawned()
    {
        string validationError = null;
        if (!ValidateComposition() || !TryValidate(out validationError))
        {
            if (!string.IsNullOrEmpty(validationError))
            {
                Debug.LogError($"{nameof(NetworkLootContainerInteractable)} is invalid. {validationError}", this);
            }

            return;
        }

        _registry = Runner.GetComponent<EntityRegistry>();
        _registeredId = Id;
        if (_registry == null || !_registry.TryRegisterInteractable(_registeredId, this))
        {
            Debug.LogError(
                $"{nameof(NetworkLootContainerInteractable)}: Failed to register interactable '{name}' with ID {_registeredId}.",
                this);
            _registry = null;
            return;
        }

        _isRegistered = true;

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            FirstOpenResolved = false;
            FirstOpenExperienceResolved = false;
            FirstOpenExperienceOwnerProfileId = default;
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (_isRegistered && _registry != null)
        {
            _registry.TryUnregisterInteractable(_registeredId, this);
        }

        _isRegistered = false;
        _registry = null;
    }

    public bool CanInteract(in InteractionRequest request)
    {
        return _compositionValid && _isRegistered && request.InteractorId.Value != 0 &&
            request.TargetId.Value != 0 && request.TargetId == Id &&
            _container.IsInitialized && _container.IsAvailable;
    }

    public InteractionResult Interact(in InteractionRequest request)
    {
        if (!HasStateAuthority)
        {
            return InteractionResult.Rejected(InteractionFailureReason.MissingStateAuthority);
        }

        if (!CanInteract(request) || HostMigrationLootGate.IsSuspended(Runner))
        {
            return InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
        }

        if (_container.IsLocked)
        {
            if (_registry == null ||
                !_registry.TryGetDamageable(request.InteractorId, out IDamageable damageable) ||
                damageable is not PlayerCharacter player ||
                !player.TryGetComponent(out PlayerInteractionNetworkController interaction))
            {
                return InteractionResult.Rejected(InteractionFailureReason.InteractorUnavailable);
            }

            return interaction.TryBeginLockpicking(_container, request);
        }

        if (_container.GenerationState == LootSourceGenerationState.Pending &&
            !_container.TryResolveRandomContent(request.InteractorId, out string generationError))
        {
            Debug.LogError(
                $"{nameof(NetworkLootContainerInteractable)} consumed Loot generation for '{name}' as Failed. {generationError}",
                this);
        }

        TryResolveFirstOpenExperience(request.InteractorId);

        if (!FirstOpenResolved)
        {
            bool containedLoot = !_container.IsEmpty;
            FirstOpenResolved = true;
            if (containedLoot && _firstOpenProgressReward > 0 &&
                _registry != null &&
                _registry.TryGetExtractionProgressReceiver(
                    request.InteractorId,
                    out IExtractionProgressReceiver receiver))
            {
                receiver.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.ContainerFirstOpen,
                    Id,
                    _firstOpenProgressReward,
                    request.SimulationTick));
            }

            TryAwardMissionProgress(request.InteractorId);
        }

        return InteractionResult.Succeeded(isConsumed: false);
    }

    private void TryResolveFirstOpenExperience(EntityId interactorId)
    {
        if (_firstOpenExperienceReward <= 0 || FirstOpenExperienceResolved || _registry == null ||
            !_registry.TryGetDamageable(interactorId, out IDamageable damageable) ||
            damageable is not PlayerCharacter player)
        {
            return;
        }

        RaidAvatarParticipantLink participantLink = player.GetComponent<RaidAvatarParticipantLink>();
        if (participantLink == null ||
            !participantLink.TryResolveParticipant(out NetworkRaidParticipant participant) ||
            participant.State != RaidParticipantState.Raiding ||
            !participant.TryResolveCurrentAvatar(out NetworkObject currentAvatar) ||
            currentAvatar != player.Object)
        {
            return;
        }

        string participantProfileId = participant.ProfileId.ToString();
        if (string.IsNullOrWhiteSpace(participantProfileId))
        {
            return;
        }

        string ownerProfileId = FirstOpenExperienceOwnerProfileId.ToString();
        if (string.IsNullOrWhiteSpace(ownerProfileId))
        {
            FirstOpenExperienceOwnerProfileId = participant.ProfileId;
        }
        else if (!string.Equals(ownerProfileId, participantProfileId, StringComparison.Ordinal))
        {
            return;
        }

        PlayerExpeditionExperienceLedger ledger =
            participant.GetComponent<PlayerExpeditionExperienceLedger>();
        if (ledger == null ||
            !ledger.TryRegisterNormalReward(
                ExpeditionExperienceSource.FirstOpenChest,
                _firstOpenExperienceReward,
                out _))
        {
            return;
        }

        FirstOpenExperienceResolved = true;
    }

    private void TryAwardMissionProgress(EntityId interactorId)
    {
        if (_registry == null ||
            !_registry.TryGetMissionProgressInteractionSource(Id, out IMissionProgressInteractionSource source) ||
            !_registry.TryGetDamageable(interactorId, out IDamageable damageable) ||
            damageable is not PlayerCharacter player)
        {
            return;
        }

        RaidAvatarParticipantLink participantLink = player.GetComponent<RaidAvatarParticipantLink>();
        if (participantLink == null ||
            !participantLink.TryResolveParticipant(out NetworkRaidParticipant participant) ||
            !participant.TryResolveCurrentAvatar(out NetworkObject currentAvatar) ||
            currentAvatar != player.Object)
        {
            return;
        }

        string effectiveZoneId = !string.IsNullOrEmpty(source.ZoneId)
            ? source.ZoneId
            : (RaidZoneTrigger.TryResolveZoneIdAt(transform.position, out string spatialZoneId) ? spatialZoneId : string.Empty);
        ElevationBand? containerBand = TryGetComponent(out IElevationProvider elevation)
            ? elevation.EffectiveBand
            : (ElevationBand?)null;
        string containerUniqueKey = $"container:{Id.Value}";

        PlayerMissionContributionLedger ledger = participant.GetComponent<PlayerMissionContributionLedger>();
        if (ledger != null)
        {
            ledger.RecordContribution(
                ObjectiveFamily.Interaccion,
                source.InteractionProgressAmount,
                source.TargetId,
                effectiveZoneId,
                isCompanionContribution: false,
                elevationBand: containerBand,
                uniqueKey: containerUniqueKey);
        }

        TryAwardCompanionInteractionProgress(participant, player, source, effectiveZoneId, containerBand, containerUniqueKey);
    }

    private void TryAwardCompanionInteractionProgress(
        NetworkRaidParticipant interactor,
        PlayerCharacter interactorAvatar,
        IMissionProgressInteractionSource source,
        string effectiveZoneId,
        ElevationBand? containerBand,
        string containerUniqueKey)
    {
        if (Runner == null) return;
        var spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        if (spawnManager == null || !spawnManager.TryGetRaidInitialAffiliations(out var affiliations)) return;

        if (!affiliations.TryGetTeam(interactor.RaidParticipantId, out var teamId)) return;

        const float DuoProximityRadius = 35f;
        Vector2 interactorPos = interactorAvatar.transform.position;

        for (int i = 0; i < RaidSessionRules.MaxParticipants; i++)
        {
            if (!RaidParticipantId.TryCreate(i + 1, out var teammateId) || teammateId == interactor.RaidParticipantId) continue;
            if (!affiliations.TryGetTeam(teammateId, out var candidateTeam) || candidateTeam != teamId) continue;

            if (spawnManager.TryGetRaidParticipant(teammateId, out var teammate) &&
                teammate.State == RaidParticipantState.Raiding &&
                teammate.TryResolveCurrentAvatar(out var avatarObj) &&
                avatarObj != null)
            {
                float distance = Vector2.Distance(interactorPos, avatarObj.transform.position);
                if (distance <= DuoProximityRadius)
                {
                    var teammateLedger = teammate.GetComponent<PlayerMissionContributionLedger>();
                    if (teammateLedger != null)
                    {
                        teammateLedger.RecordContribution(
                            ObjectiveFamily.Interaccion,
                            source.InteractionProgressAmount,
                            source.TargetId,
                            effectiveZoneId,
                            isCompanionContribution: true,
                            elevationBand: containerBand,
                            uniqueKey: containerUniqueKey);
                    }
                }
            }
        }
    }

    public bool TryValidate(out string error)
    {
        error = null;
        if (_firstOpenProgressReward < 0)
        {
            error = "First-open progress reward must be non-negative.";
            return false;
        }

        if (_firstOpenExperienceReward < 0)
        {
            error = "First-open Experience reward must be non-negative.";
            return false;
        }

        return true;
    }

    private bool ValidateComposition()
    {
        _container = GetComponent<NetworkLootContainer>();
        NetworkObject rootObject = GetComponent<NetworkObject>();
        _compositionValid = _container != null && rootObject != null &&
            (_container.Object == null || ReferenceEquals(_container.Object, rootObject)) &&
            (Object == null || ReferenceEquals(Object, rootObject));

        if (_compositionValid || _reportedInvalidComposition)
        {
            return _compositionValid;
        }

        _reportedInvalidComposition = true;
        Debug.LogError(
            $"{nameof(NetworkLootContainerInteractable)} requires {nameof(NetworkLootContainer)} and {nameof(NetworkObject)} on the same root and network identity.",
            this);
        enabled = false;
        return false;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        _firstOpenProgressReward = Mathf.Max(0, _firstOpenProgressReward);
        if (_firstOpenExperienceReward < 0)
        {
            _firstOpenExperienceReward = 0;
        }

        if (!Application.isPlaying)
        {
            _container = GetComponent<NetworkLootContainer>();
        }
    }
#endif
}
