using Fusion;
using UnityEngine;

/// <summary>
/// Interactable dungeon gravestone that credits <see cref="ObjectiveFamily.Interaccion"/>
/// on State Authority when read (GD-31 CON_C_001, CON_C_003).
/// Deduplication per gravestone instance is enforced via <c>uniqueKey</c>.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed class NetworkGravestoneInteractable : NetworkBehaviour, IInteractable
{
    private const float DuoProximityRadius = 35f;

    [SerializeField] private Collider2D _interactionCollider;
    [SerializeField] private string _targetId = "gravestone";
    [SerializeField] private string _zoneId;
    [SerializeField, TextArea(2, 5)] private string _inscriptionText = "Nombre desgastado en la piedra.";

    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _isRegistered;

    public new EntityId Id => Object != null && Object.IsValid
        ? new EntityId(unchecked((int)Object.Id.Raw))
        : default;

    public string TargetId => _targetId;
    public string ZoneId => _zoneId;
    public string InscriptionText => _inscriptionText;

    private void Awake()
    {
        if (_interactionCollider == null)
        {
            _interactionCollider = GetComponent<Collider2D>();
        }
    }

    public override void Spawned()
    {
        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _registeredId = Id;
        Collider2D[] colliders = _interactionCollider != null
            ? new[] { _interactionCollider }
            : GetComponentsInChildren<Collider2D>(true);

        _isRegistered = _registry != null && _registry.TryRegisterEntity(_registeredId, this, colliders);
        if (!_isRegistered)
        {
            Debug.LogError($"{nameof(NetworkGravestoneInteractable)} failed to register entity {_registeredId}.", this);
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
        return _isRegistered && request.InteractorId.Value != 0 && request.TargetId == Id;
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

        AwardReadContribution(request.InteractorId);
        return InteractionResult.Succeeded();
    }

    private void AwardReadContribution(EntityId interactorId)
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
        string uniqueKey = $"gravestone:{Id.Value}";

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
