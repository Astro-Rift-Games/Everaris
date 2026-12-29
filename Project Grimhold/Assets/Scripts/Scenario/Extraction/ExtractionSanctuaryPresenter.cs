using Fusion;
using UnityEngine;

/// <summary>
/// Presents one Sanctuary's confirmed reservation and ritual state.
/// The local owner identity is resolved afresh on every presentation update and
/// is never retained as a private presentation source.
/// </summary>
[DisallowMultipleComponent]
public sealed class ExtractionSanctuaryPresenter : MonoBehaviour
{
    private const float DefaultPulseFrequency = 1.5f;

    [System.Flags]
    private enum ObservedCues
    {
        None = 0,
        Assigned = 1,
        Started = 2,
        Cancelled = 4,
        Completed = 8
    }

    [SerializeField]
    private ExtractionSanctuary _sanctuary;

    [SerializeField]
    private SpriteRenderer _spriteRenderer;

    [SerializeField]
    private SpriteRenderer _onOverlayRenderer;

    [SerializeField]
    [Min(0f)]
    private float _pulseFrequency = DefaultPulseFrequency;

    [Header("Confirmed Ritual Cues")]
    [SerializeField] private CustomClip _assignedCue;
    [SerializeField] private CustomClip _ritualStartedCue;
    [SerializeField] private CustomClip _ritualCancelledCue;
    [SerializeField] private CustomClip _ritualCompletedCue;
    [SerializeField] private ParticleSystem _ritualCompletedParticles;

    private Sprite _originalSprite;
    private Color _originalColor;
    private Sprite _originalOverlaySprite;
    private Color _originalOverlayColor;
    private bool _originalStateCaptured;
    private bool _hasObservedSnapshot;
    private ExtractionRitualState _previousWorldState;
    private ExtractionRitualState _previousOwnState;
    private bool _previouslyReserved;
    private RaidTeamId _observedLocalTeamId;

    private void Awake()
    {
        CacheDependencies();
        CaptureOriginalState();
    }

    private void OnEnable()
    {
        CacheDependencies();
        if (_sanctuary == null || _spriteRenderer == null || _onOverlayRenderer == null ||
            _spriteRenderer == _onOverlayRenderer)
        {
            Debug.LogError("ExtractionSanctuaryPresenter requires a sanctuary and distinct Off and On overlay renderers.", this);
            enabled = false;
            return;
        }

        if (!_originalStateCaptured)
        {
            CacheDependencies();
            CaptureOriginalState();
        }

        _hasObservedSnapshot = false;
        PresentCurrentState();
    }

    private void LateUpdate()
    {
        PresentCurrentState();
    }

    private void OnDisable()
    {
        _hasObservedSnapshot = false;
        RestoreOriginalState();
    }

    private void OnDestroy()
    {
        RestoreOriginalState();
    }

    private void CacheDependencies()
    {
        if (_sanctuary == null)
        {
            _sanctuary = GetComponent<ExtractionSanctuary>();
        }

        if (_spriteRenderer == null)
        {
            _spriteRenderer = GetComponent<SpriteRenderer>();
        }
    }

    private void CaptureOriginalState()
    {
        if (_originalStateCaptured || _spriteRenderer == null || _onOverlayRenderer == null)
        {
            return;
        }

        _originalSprite = _spriteRenderer.sprite;
        _originalColor = _spriteRenderer.color;
        _originalOverlaySprite = _onOverlayRenderer.sprite;
        _originalOverlayColor = _onOverlayRenderer.color;
        _originalStateCaptured = true;
    }

    private void PresentCurrentState()
    {
        if (_spriteRenderer == null || _onOverlayRenderer == null || _sanctuary == null)
        {
            _hasObservedSnapshot = false;
            return;
        }

        NetworkObject networkObject = _sanctuary.Object;
        if (networkObject == null || !networkObject.IsValid || !networkObject.IsInSimulation)
        {
            _hasObservedSnapshot = false;
            PresentSnapshot(default, false, false);
            return;
        }

        IExtractionSanctuary sanctuary = _sanctuary;
        bool localTeamResolved = TryResolveLocalTeam(out RaidTeamId localTeamId);
        bool isLocalOwner = localTeamResolved && localTeamId.IsValid && sanctuary.IsAssignedToTeam(localTeamId);

        // Fallback for standalone/legacy unit tests
        if (!isLocalOwner && TryResolveLocalOwner(out EntityId localOwnerId))
        {
            isLocalOwner = sanctuary.IsOwnedBy(localOwnerId);
        }

        sanctuary.TryGetRitualProgress(out ExtractionRitualSnapshot aggregate);
        ExtractionRitualSnapshot ownSnapshot = default;
        bool isReserved = false;

        if (isLocalOwner && localTeamId.IsValid)
        {
            // Local assigned team keeps its private ritual state and reservation
            sanctuary.TryGetRitualProgress(localTeamId, out ownSnapshot);
            isReserved = sanctuary.IsAssignedToTeam(localTeamId);
        }

        // World signals follow the own ritual while it runs or is complete; otherwise any team's ritual lights the shared Sanctuary
        ExtractionRitualSnapshot worldSnapshot = ResolveWorldSnapshot(ownSnapshot, aggregate, isLocalOwner);

        ObserveTransition(localTeamId, worldSnapshot.State, ownSnapshot.State, isReserved, isLocalOwner);
        PresentSnapshot(worldSnapshot, isReserved, isLocalOwner);
    }

    private static ExtractionRitualSnapshot ResolveWorldSnapshot(
        ExtractionRitualSnapshot ownSnapshot,
        ExtractionRitualSnapshot aggregateSnapshot,
        bool isLocalOwner)
    {
        if (isLocalOwner &&
            (ownSnapshot.State == ExtractionRitualState.InProgress ||
             ownSnapshot.State == ExtractionRitualState.Completed))
        {
            return ownSnapshot;
        }

        return aggregateSnapshot;
    }

    private ObservedCues ObserveTransition(
        RaidTeamId localTeamId,
        ExtractionRitualState currentWorldState,
        ExtractionRitualState currentOwnState,
        bool isReserved,
        bool isLocalOwner)
    {
        // The local team can resolve after this Sanctuary is already presented. Its existing state is a new
        // baseline, not a transition to announce.
        if (localTeamId != _observedLocalTeamId)
        {
            _observedLocalTeamId = localTeamId;
            _hasObservedSnapshot = false;
        }

        ObservedCues cues = ResolveObservedCues(
            _hasObservedSnapshot,
            _previousWorldState,
            currentWorldState,
            _previousOwnState,
            currentOwnState,
            _previouslyReserved,
            isReserved,
            isLocalOwner);
        if (!_hasObservedSnapshot)
        {
            _hasObservedSnapshot = true;
            _previousWorldState = currentWorldState;
            _previousOwnState = currentOwnState;
            _previouslyReserved = isReserved;
            return cues;
        }

        if ((cues & ObservedCues.Started) != 0)
        {
            PlayCue(_ritualStartedCue);
        }
        if ((cues & ObservedCues.Cancelled) != 0)
        {
            PlayCue(_ritualCancelledCue);
        }
        if ((cues & ObservedCues.Completed) != 0)
        {
            PlayCue(_ritualCompletedCue, _ritualCompletedParticles);
        }
        if ((cues & ObservedCues.Assigned) != 0)
        {
            PlayCue(_assignedCue);
        }

        _previousWorldState = currentWorldState;
        _previousOwnState = currentOwnState;
        _previouslyReserved = isReserved;
        return cues;
    }

    private static ObservedCues ResolveObservedCues(
        bool hasPreviousSnapshot,
        ExtractionRitualState previousWorldState,
        ExtractionRitualState currentWorldState,
        ExtractionRitualState previousOwnState,
        ExtractionRitualState currentOwnState,
        bool previouslyReserved,
        bool currentlyReserved,
        bool isLocalOwner)
    {
        if (!hasPreviousSnapshot)
        {
            return ObservedCues.None;
        }

        ObservedCues cues = ObservedCues.None;
        if (previousWorldState != currentWorldState)
        {
            switch (currentWorldState)
            {
                case ExtractionRitualState.InProgress:
                    cues |= ObservedCues.Started;
                    break;
                case ExtractionRitualState.Completed:
                    cues |= ObservedCues.Completed;
                    break;
            }
        }

        // Cancellation is private to the owner's own ritual, whichever source drives the world signal.
        if (isLocalOwner &&
            previousOwnState != currentOwnState &&
            currentOwnState == ExtractionRitualState.Cancelled)
        {
            cues |= ObservedCues.Cancelled;
        }

        if (!previouslyReserved && currentlyReserved && isLocalOwner)
        {
            cues |= ObservedCues.Assigned;
        }

        return cues;
    }

    private void PresentSnapshot(ExtractionRitualSnapshot snapshot, bool isReserved, bool isLocalOwner)
    {
        // Reservation affects private cues, never the public world sprite.
        float frequency = Mathf.Max(0f, _pulseFrequency);
        float pulse = frequency > 0f
            ? (Mathf.Sin(Time.unscaledTime * frequency * Mathf.PI * 2f) + 1f) * 0.5f
            : 1f;
        _spriteRenderer.color = Color.white;
        _onOverlayRenderer.color = new Color(1f, 1f, 1f,
            SanctuaryActivationVisual.ResolveAlpha(snapshot.State, snapshot.Progress, pulse));
    }

    private bool TryResolveLocalTeam(out RaidTeamId teamId)
    {
        teamId = default;
        NetworkRunner runner = _sanctuary != null ? _sanctuary.Runner : null;
        if (runner == null || runner.LocalPlayer.IsNone)
        {
            return false;
        }

        if (runner.TryGetPlayerObject(runner.LocalPlayer, out NetworkObject playerObject) &&
            playerObject != null && playerObject.IsValid)
        {
            if (playerObject.TryGetComponent(out PlayerExtractionProgressController progressController) &&
                progressController.TryGetTeamId(out teamId) && teamId.IsValid)
            {
                return true;
            }

            if (playerObject.TryGetBehaviour(out NetworkRaidParticipant participant) && participant != null)
            {
                if (participant.TryResolveCurrentAvatar(out NetworkObject avatar) && avatar != null &&
                    avatar.TryGetComponent(out PlayerExtractionProgressController avatarProgress) &&
                    avatarProgress.TryGetTeamId(out teamId) && teamId.IsValid)
                {
                    return true;
                }

                NetworkSpawnManager spawnManager = runner.GetComponent<NetworkSpawnManager>();
                if (spawnManager != null && spawnManager.TryGetRaidInitialAffiliations(out RaidInitialAffiliationSnapshot affiliations) &&
                    affiliations.TryGetTeam(participant.RaidParticipantId, out teamId) && teamId.IsValid)
                {
                    return true;
                }
            }

            if (playerObject.TryGetBehaviour(out RaidAvatarParticipantLink link) &&
                link.TryResolveParticipant(out NetworkRaidParticipant linkedPart) && linkedPart != null)
            {
                NetworkSpawnManager spawnManager = runner.GetComponent<NetworkSpawnManager>();
                if (spawnManager != null && spawnManager.TryGetRaidInitialAffiliations(out RaidInitialAffiliationSnapshot affiliations) &&
                    affiliations.TryGetTeam(linkedPart.RaidParticipantId, out teamId) && teamId.IsValid)
                {
                    return true;
                }
            }
        }

        // No team stands in for an unresolved local player: private state belongs to the assigned team only.
        teamId = default;
        return false;
    }

    private bool TryResolveLocalOwner(out EntityId localOwnerId)
    {
        localOwnerId = default;
        NetworkRunner runner = _sanctuary != null ? _sanctuary.Runner : null;
        if (runner == null || runner.LocalPlayer.IsNone)
        {
            return false;
        }

        if (runner.TryGetPlayerObject(runner.LocalPlayer, out NetworkObject playerObject) &&
            playerObject != null && playerObject.IsValid)
        {
            if (playerObject.TryGetBehaviour(out NetworkRaidParticipant participant) &&
                participant != null &&
                participant.TryResolveCurrentAvatar(out NetworkObject avatar) && avatar != null)
            {
                localOwnerId = new EntityId(unchecked((int)avatar.Id.Raw));
                return localOwnerId.Value != 0;
            }

            localOwnerId = new EntityId(unchecked((int)playerObject.Id.Raw));
            return localOwnerId.Value != 0;
        }

        return false;
    }

    private void PlayCue(CustomClip clip, ParticleSystem particles = null)
    {
        if (clip.IsValid && AudioManager.Instance != null)
        {
            IElevationProvider elev = GetComponentInParent<IElevationProvider>();
            byte floor = elev != null ? elev.FloorIndex : (byte)0;
            ElevationBand band = elev != null ? elev.EffectiveBand : ElevationBand.Base;
            AudioManager.Instance.PlaySfxAtElevation(in clip, transform.position, floor, band);
        }

        GameObject effect = ParticleEffectPlayer.InstantiateAndPlay(particles, transform.position);
        if (effect != null && effect.TryGetComponent(out ParticleSystem instance))
        {
            ParticleSystem.MainModule main = instance.main;
            main.stopAction = ParticleSystemStopAction.Destroy;
        }
    }

    private void RestoreOriginalState()
    {
        if (!_originalStateCaptured || _spriteRenderer == null)
        {
            return;
        }

        _spriteRenderer.sprite = _originalSprite;
        _spriteRenderer.color = _originalColor;
        if (_onOverlayRenderer != null)
        {
            _onOverlayRenderer.sprite = _originalOverlaySprite;
            _onOverlayRenderer.color = _originalOverlayColor;
        }
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        CacheDependencies();
        _pulseFrequency = Mathf.Max(0f, _pulseFrequency);
    }
#endif
}
