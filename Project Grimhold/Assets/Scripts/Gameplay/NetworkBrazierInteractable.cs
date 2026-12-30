using Fusion;
using UnityEngine;

/// <summary>
/// Interactable dungeon brazier/torch supporting an authoritative Off -> On transition
/// (GD-31 CON_D_002, CON_C_006). Only lighting an unlit brazier awards mission progress.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed class NetworkBrazierInteractable : NetworkBehaviour, IInteractable
{
    private const float DuoProximityRadius = 35f;

    [SerializeField] private Collider2D _interactionCollider;
    [SerializeField] private string _targetId = "brazier";
    [SerializeField] private string _zoneId;
    [SerializeField] private GameObject _unlitVisualRoot;
    [SerializeField] private GameObject _litVisualRoot;
    [SerializeField] private bool _startsLit;

    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _isRegistered;
    private bool _appliedLitVisual;
    private bool _visualInitialized;

    [Networked]
    public NetworkBool IsLit { get; private set; }

    public new EntityId Id => Object != null && Object.IsValid
        ? new EntityId(unchecked((int)Object.Id.Raw))
        : default;

    public string TargetId => _targetId;
    public string ZoneId => _zoneId;

    private void Awake()
    {
        if (_interactionCollider == null)
        {
            _interactionCollider = GetComponent<Collider2D>();
        }
    }

    public override void Spawned()
    {
        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            IsLit = _startsLit;
        }

        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _registeredId = Id;
        Collider2D[] colliders = _interactionCollider != null
            ? new[] { _interactionCollider }
            : GetComponentsInChildren<Collider2D>(true);

        _isRegistered = _registry != null && _registry.TryRegisterEntity(_registeredId, this, colliders);
        if (!_isRegistered)
        {
            Debug.LogError($"{nameof(NetworkBrazierInteractable)} failed to register entity {_registeredId}.", this);
        }

        ApplyVisualState(Object != null && Object.IsValid ? (bool)IsLit : _startsLit);
    }

    public override void Render()
    {
        if (Object != null && Object.IsValid)
        {
            ApplyVisualState((bool)IsLit);
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        Unregister();
    }

    private void OnDestroy()
    {
        Unregister();
    }

    public bool CanInteract(in InteractionRequest request)
    {
        if (!_isRegistered || request.InteractorId.Value == 0 || request.TargetId != Id)
        {
            return false;
        }

        return Object != null && Object.IsValid ? !(bool)IsLit : !_startsLit;
    }

    public InteractionResult Interact(in InteractionRequest request)
    {
        if (!HasStateAuthority)
        {
            return InteractionResult.Rejected(InteractionFailureReason.MissingStateAuthority);
        }

        if (!CanInteract(request))
        {
            return InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
        }

        IsLit = true;
        ApplyVisualState(true);
        AwardLitContribution(request.InteractorId);
        return InteractionResult.Succeeded();
    }

    private void AwardLitContribution(EntityId interactorId)
    {
        if (_registry == null ||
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

        string effectiveZoneId = !string.IsNullOrEmpty(_zoneId)
            ? _zoneId
            : (RaidZoneTrigger.TryResolveZoneIdAt(transform.position, out string spatialZone) ? spatialZone : string.Empty);
        ElevationBand? band = TryGetComponent(out IElevationProvider elevation)
            ? elevation.EffectiveBand
            : (ElevationBand?)null;
        string uniqueKey = $"brazier:{Id.Value}";

        PlayerMissionContributionLedger ledger = participant.GetComponent<PlayerMissionContributionLedger>();
        ledger?.RecordContribution(
            ObjectiveFamily.Interaccion,
            1,
            _targetId,
            effectiveZoneId,
            isCompanionContribution: false,
            elevationBand: band,
            uniqueKey: uniqueKey);

        AwardCompanionCredit(participant, player, effectiveZoneId, band, uniqueKey);
    }

    private void AwardCompanionCredit(
        NetworkRaidParticipant interactor,
        PlayerCharacter interactorAvatar,
        string effectiveZoneId,
        ElevationBand? band,
        string uniqueKey)
    {
        if (Runner == null) return;
        NetworkSpawnManager spawnManager = Runner.GetComponent<NetworkSpawnManager>();
        if (spawnManager == null || !spawnManager.TryGetRaidInitialAffiliations(out var affiliations)) return;
        if (!affiliations.TryGetTeam(interactor.RaidParticipantId, out var teamId)) return;

        Vector2 interactorPos = interactorAvatar.transform.position;
        for (int i = 0; i < RaidSessionRules.MaxParticipants; i++)
        {
            if (!RaidParticipantId.TryCreate(i + 1, out var teammateId) || teammateId == interactor.RaidParticipantId) continue;
            if (!affiliations.TryGetTeam(teammateId, out var candidateTeam) || candidateTeam != teamId) continue;

            if (spawnManager.TryGetRaidParticipant(teammateId, out var teammate) &&
                teammate.State == RaidParticipantState.Raiding &&
                teammate.TryResolveCurrentAvatar(out var avatarObj) &&
                avatarObj != null &&
                Vector2.Distance(interactorPos, avatarObj.transform.position) <= DuoProximityRadius)
            {
                teammate.GetComponent<PlayerMissionContributionLedger>()?.RecordContribution(
                    ObjectiveFamily.Interaccion,
                    1,
                    _targetId,
                    effectiveZoneId,
                    isCompanionContribution: true,
                    elevationBand: band,
                    uniqueKey: uniqueKey);
            }
        }
    }

    private void ApplyVisualState(bool lit)
    {
        if (_visualInitialized && _appliedLitVisual == lit)
        {
            return;
        }

        _appliedLitVisual = lit;
        _visualInitialized = true;

        if (_unlitVisualRoot != null)
        {
            _unlitVisualRoot.SetActive(!lit);
        }

        if (_litVisualRoot != null)
        {
            _litVisualRoot.SetActive(lit);
        }
    }

    private void Unregister()
    {
        if (_isRegistered && _registry != null)
        {
            _registry.TryUnregisterEntity(_registeredId, this);
        }

        _isRegistered = false;
        _registry = null;
    }
}
