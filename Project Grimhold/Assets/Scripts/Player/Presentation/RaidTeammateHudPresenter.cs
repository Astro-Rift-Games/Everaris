using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Resolves the frozen Raid teammate and projects replicated Health into the local HUD.
/// </summary>
[DisallowMultipleComponent]
public sealed class RaidTeammateHudPresenter : MonoBehaviour
{
    internal enum ProjectionMode
    {
        Unavailable,
        LiveHealth,
        ExtractedCache,
        Defeated
    }

    private enum PresentationMode
    {
        None,
        Unavailable,
        Connecting,
        Health,
        Defeated
    }

    [SerializeField]
    private RaidTeammateHudView _view;

    private readonly List<NetworkObject> _networkObjects = new();

    private NetworkRunner _runner;
    private NetworkRaidParticipant _localParticipant;
    private NetworkRaidParticipant _teammateParticipant;
    private PlayerCharacter _teammateCharacter;
    private ProfileId _teammateProfileId;
    private string _boundGenerationId;
    private NetworkId _observedAvatarId;
    private bool _isBound;
    private bool _hasTeammate;
    private bool _hasSeenTeammate;

    private bool _hasLastHealth;
    private float _lastHealth;
    private float _lastMaximumHealth;

    private PresentationMode _presentedMode;
    private bool _hasPresented;
    private float _presentedHealth;
    private float _presentedMaximumHealth;
    private bool _presentedHasMaximumHealth;
    private bool _presentedIsDisconnected;
    private int _presentedRemainingBudgetSeconds;
    private bool _presentedIsDecisionAvailable;
    private bool _presentedIsAbandoned;

    public void Bind(
        NetworkRunner runner,
        NetworkRaidParticipant localParticipant,
        RaidInitialAffiliationSnapshot affiliations)
    {
        Unbind();

        _runner = runner;
        _localParticipant = localParticipant;
        _boundGenerationId = localParticipant != null
            ? localParticipant.RaidGenerationId.ToString()
            : string.Empty;
        ProfileId localProfileId = default;
        _isBound = runner != null && localParticipant != null && affiliations != null &&
            TryReadProfileId(localParticipant, out localProfileId);
        _hasTeammate = _isBound &&
            affiliations.TryGetTeammateProfileId(localProfileId, out _teammateProfileId);

        if (_view != null)
        {
            _view.ContinueWithoutTeammateRequested -= OnContinueWithoutTeammateRequested;
            _view.ContinueWithoutTeammateRequested += OnContinueWithoutTeammateRequested;
        }

        _view?.SetVisible(_hasTeammate);
        if (!_hasTeammate)
        {
            return;
        }

        PresentUnresolvedTeammate();
        Refresh();
    }

    public void Unbind()
    {
        if (_view != null)
        {
            _view.ContinueWithoutTeammateRequested -= OnContinueWithoutTeammateRequested;
        }

        _runner = null;
        _localParticipant = null;
        _teammateParticipant = null;
        _teammateCharacter = null;
        _teammateProfileId = default;
        _boundGenerationId = string.Empty;
        _observedAvatarId = default;
        _isBound = false;
        _hasTeammate = false;
        _hasSeenTeammate = false;
        _hasLastHealth = false;
        _lastHealth = 0f;
        _lastMaximumHealth = 0f;
        _networkObjects.Clear();
        ResetPresentedState();
        _view?.PresentUnavailable();
        _view?.SetVisible(false);
    }

    private void OnContinueWithoutTeammateRequested()
    {
        if (_localParticipant != null && _teammateParticipant != null && _teammateParticipant.Object != null)
        {
            _localParticipant.RequestContinueWithoutTeammate(_teammateParticipant.Object.Id);
            _view?.SetContinueButtonVisible(false);
        }
    }

    private void OnEnable()
    {
        if (!_isBound || !_hasTeammate)
        {
            return;
        }

        ResetPresentedState();
        _view?.SetVisible(true);
        Refresh();
    }

    private void OnDisable()
    {
        ResetPresentedState();
        _view?.SetVisible(false);
    }

    private void OnDestroy()
    {
        Unbind();
    }

    private void Update()
    {
        if (_isBound && _hasTeammate)
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        if (!HasValidBinding())
        {
            Unbind();
            return;
        }

        if (!IsValidTeammate(_teammateParticipant) && !TryResolveTeammateParticipant())
        {
            InvalidateAvatar();
            PresentUnresolvedTeammate();
            return;
        }

        _hasSeenTeammate = true;
        NetworkId currentAvatarId = _teammateParticipant.CurrentAvatarId;
        if (currentAvatarId != _observedAvatarId || !IsValidCharacter(_teammateCharacter))
        {
            _observedAvatarId = currentAvatarId;
            _teammateCharacter = null;
            TryResolveCurrentCharacter();
        }

        bool hasValidCharacter = IsValidCharacter(_teammateCharacter);
        switch (ResolveProjectionMode(
                    _teammateParticipant.State,
                    hasValidCharacter,
                    _hasLastHealth))
        {
            case ProjectionMode.LiveHealth:
                float health = _teammateCharacter.Health;
                float maximumHealth = _teammateCharacter.MaxHealth;
                _hasLastHealth = true;
                _lastHealth = health;
                _lastMaximumHealth = maximumHealth;
                PresentHealth(health, maximumHealth);
                return;
            case ProjectionMode.ExtractedCache:
                PresentHealth(_lastHealth, _lastMaximumHealth);
                return;
            case ProjectionMode.Defeated:
                bool isAbandoned = _teammateParticipant != null &&
                    _teammateParticipant.TryGetBehaviour(out RaidParticipantConnectivity defeatedConnectivity) &&
                    defeatedConnectivity.IsAbsenceConfirmed;
                PresentDefeated(isAbandoned);
                return;
            default:
                PresentUnavailable();
                return;
        }
    }

    private bool HasValidBinding()
    {
        if (_runner == null || !_runner.IsRunning || _localParticipant == null ||
            _localParticipant.Object == null || !_localParticipant.Object.IsValid ||
            _localParticipant.Runner != _runner)
        {
            return false;
        }

        return string.Equals(
            _localParticipant.RaidGenerationId.ToString(),
            _boundGenerationId,
            StringComparison.Ordinal);
    }

    private bool TryResolveTeammateParticipant()
    {
        _teammateParticipant = null;
        NetworkRaidParticipant resolved = null;

        foreach (PlayerRef player in _runner.ActivePlayers)
        {
            NetworkObject playerObject = _runner.GetPlayerObject(player);
            if (playerObject != null &&
                playerObject.TryGetBehaviour(out NetworkRaidParticipant candidate) &&
                IsMatchingTeammate(candidate))
            {
                resolved = candidate;
                break;
            }
        }

        _networkObjects.Clear();
        _runner.GetAllNetworkObjects(_networkObjects);
        for (int index = 0; index < _networkObjects.Count; index++)
        {
            NetworkObject networkObject = _networkObjects[index];
            if (networkObject == null ||
                !networkObject.TryGetBehaviour(out NetworkRaidParticipant candidate) ||
                !IsMatchingTeammate(candidate))
            {
                continue;
            }

            if (resolved != null && !ReferenceEquals(resolved, candidate))
            {
                _teammateParticipant = null;
                return false;
            }

            resolved = candidate;
        }

        _teammateParticipant = resolved;
        InvalidateAvatar();
        return _teammateParticipant != null;
    }

    private bool IsValidTeammate(NetworkRaidParticipant participant) =>
        participant != null && participant.Object != null && participant.Object.IsValid &&
        participant.Runner == _runner && IsMatchingTeammate(participant);

    private bool IsMatchingTeammate(NetworkRaidParticipant participant)
    {
        return participant != null && participant != _localParticipant &&
            string.Equals(
                participant.ProfileId.ToString(),
                _teammateProfileId.Value,
                StringComparison.Ordinal) &&
            string.Equals(
                participant.RaidGenerationId.ToString(),
                _boundGenerationId,
                StringComparison.Ordinal);
    }

    private void TryResolveCurrentCharacter()
    {
        if (!_observedAvatarId.IsValid || _teammateParticipant == null ||
            !_teammateParticipant.TryResolveCurrentAvatar(out NetworkObject avatar) ||
            avatar == null || !avatar.IsValid || avatar.Id != _observedAvatarId ||
            avatar.Runner != _runner || !avatar.TryGetBehaviour(out _teammateCharacter))
        {
            _teammateCharacter = null;
        }
    }

    private bool IsValidCharacter(PlayerCharacter character) =>
        character != null && character.Object != null && character.Object.IsValid &&
        character.Runner == _runner && character.Object.Id == _observedAvatarId;

    /// <summary>The currently resolved, valid Duo teammate avatar; false while unresolved.</summary>
    internal bool TryGetTeammateCharacter(out PlayerCharacter character)
    {
        character = _isBound && _hasTeammate && IsValidCharacter(_teammateCharacter) ? _teammateCharacter : null;
        return character != null;
    }

    private void InvalidateAvatar()
    {
        _observedAvatarId = default;
        _teammateCharacter = null;
    }

    /// <summary>
    /// The Raid waits for the whole Party before it starts, so a teammate never seen here is still
    /// connecting; one that was seen and disappeared has no data to show.
    /// </summary>
    private void PresentUnresolvedTeammate()
    {
        if (_hasSeenTeammate)
        {
            PresentUnavailable();
            return;
        }

        if (_hasPresented && _presentedMode == PresentationMode.Connecting)
        {
            return;
        }

        RecordPresentation(PresentationMode.Connecting, 0f, 0f, false);
        _view?.PresentConnecting();
    }

    private void PresentUnavailable()
    {
        if (_hasPresented && _presentedMode == PresentationMode.Unavailable)
        {
            return;
        }

        RecordPresentation(PresentationMode.Unavailable, 0f, 0f, false);
        _view?.PresentUnavailable();
    }

    private void PresentHealth(float health, float maximumHealth)
    {
        bool isDisconnected = false;
        int remainingBudgetSeconds = -1;
        bool isDecisionAvailable = false;
        if (_teammateParticipant != null &&
            _teammateParticipant.TryGetBehaviour(out RaidParticipantConnectivity connectivity))
        {
            isDisconnected = connectivity.IsDisconnected;
            if (isDisconnected)
            {
                int tickRate = _runner != null && _runner.TickRate > 0 ? _runner.TickRate : 60;
                remainingBudgetSeconds = Mathf.CeilToInt((float)connectivity.RemainingBudgetTicks / tickRate);
                isDecisionAvailable = connectivity.IsDecisionAvailable && _localParticipant != null &&
                    RaidTeammateAbsenceDecisionRules.IsEligibleDecider(isConnected: true, _localParticipant.State);
            }
        }

        if (_hasPresented && _presentedMode == PresentationMode.Health &&
            Mathf.Approximately(_presentedHealth, health) &&
            Mathf.Approximately(_presentedMaximumHealth, maximumHealth) &&
            _presentedIsDisconnected == isDisconnected &&
            _presentedRemainingBudgetSeconds == remainingBudgetSeconds &&
            _presentedIsDecisionAvailable == isDecisionAvailable)
        {
            return;
        }

        RecordPresentation(PresentationMode.Health, health, maximumHealth, true, isDisconnected, remainingBudgetSeconds, isDecisionAvailable);
        _view?.PresentHealth(health, maximumHealth, isDisconnected, remainingBudgetSeconds, isDecisionAvailable);
    }

    private void PresentDefeated(bool isAbandoned = false)
    {
        bool hasMaximumHealth = _hasLastHealth;
        float maximumHealth = hasMaximumHealth ? _lastMaximumHealth : 0f;
        if (_hasPresented && _presentedMode == PresentationMode.Defeated &&
            _presentedHasMaximumHealth == hasMaximumHealth &&
            Mathf.Approximately(_presentedMaximumHealth, maximumHealth) &&
            _presentedIsAbandoned == isAbandoned)
        {
            return;
        }

        RecordPresentation(PresentationMode.Defeated, 0f, maximumHealth, hasMaximumHealth, isAbandoned: isAbandoned);
        _view?.PresentDefeated(maximumHealth, hasMaximumHealth, isAbandoned);
    }

    private void RecordPresentation(
        PresentationMode mode,
        float health,
        float maximumHealth,
        bool hasMaximumHealth,
        bool isDisconnected = false,
        int remainingBudgetSeconds = -1,
        bool isDecisionAvailable = false,
        bool isAbandoned = false)
    {
        _hasPresented = true;
        _presentedMode = mode;
        _presentedHealth = health;
        _presentedMaximumHealth = maximumHealth;
        _presentedHasMaximumHealth = hasMaximumHealth;
        _presentedIsDisconnected = isDisconnected;
        _presentedRemainingBudgetSeconds = remainingBudgetSeconds;
        _presentedIsDecisionAvailable = isDecisionAvailable;
        _presentedIsAbandoned = isAbandoned;
    }

    private void ResetPresentedState()
    {
        _hasPresented = false;
        _presentedMode = PresentationMode.None;
        _presentedHealth = 0f;
        _presentedMaximumHealth = 0f;
        _presentedHasMaximumHealth = false;
        _presentedIsDisconnected = false;
        _presentedRemainingBudgetSeconds = -1;
        _presentedIsDecisionAvailable = false;
        _presentedIsAbandoned = false;
    }

    private static bool TryReadProfileId(
        NetworkRaidParticipant participant,
        out ProfileId profileId)
    {
        profileId = participant != null
            ? new ProfileId(participant.ProfileId.ToString())
            : default;
        return profileId.IsValid;
    }

    internal static ProjectionMode ResolveProjectionMode(
        RaidParticipantState state,
        bool hasValidCharacter,
        bool hasCachedHealth)
    {
        if (state == RaidParticipantState.Defeated)
        {
            return ProjectionMode.Defeated;
        }

        if (state == RaidParticipantState.Aborted)
        {
            return ProjectionMode.Unavailable;
        }

        if (hasValidCharacter)
        {
            return ProjectionMode.LiveHealth;
        }

        return state == RaidParticipantState.Extracted && hasCachedHealth
            ? ProjectionMode.ExtractedCache
            : ProjectionMode.Unavailable;
    }
}
