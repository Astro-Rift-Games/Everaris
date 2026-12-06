using Fusion;
using UnityEngine;

/// <summary>
/// Adapts the Fusion player network lifecycle to update the local camera tracking target.
/// This component is the presentation adapter for local player tracking.
/// </summary>
[DisallowMultipleComponent]
public sealed class LocalPlayerCameraBinder : NetworkBehaviour
{
    /// <summary>
    /// Singleton reference to the current active local player binder.
    /// </summary>
    public static LocalPlayerCameraBinder LocalPlayerInstance { get; private set; }

    private bool _registeredAsLocalTarget;
    private bool _wasLocalTarget;
    private bool _focusedDefeatedCorpse;
    private bool _corpseOfAnotherPlayer;
    private RaidAvatarParticipantLink _participantLink;

    private void Awake()
    {
        _participantLink = GetComponent<RaidAvatarParticipantLink>();
    }

    public override void Spawned()
    {
        TryBindAsLocalPlayer();
    }

    public void TryBindAsLocalPlayer()
    {
        if (!HasInputAuthority || _registeredAsLocalTarget || !IsCurrentRaidAvatar())
        {
            return;
        }

        _registeredAsLocalTarget = true;
        _wasLocalTarget = true;
        LocalPlayerInstance = this;

        if (LocalCameraController.Instance != null)
        {
            LocalCameraController.Instance.SetTarget(transform, followCursor: true);
        }
    }

    public override void Render()
    {
        if (!HasInputAuthority)
        {
            UnregisterLocalTarget();
            TryFocusDefeatedCorpse();
            return;
        }

        if (!_registeredAsLocalTarget)
        {
            // The participant assigns CurrentAvatarId after runner.Spawn returns,
            // so the relationship may not be complete during Spawned.
            TryBindAsLocalPlayer();
            return;
        }

        if (!IsCurrentRaidAvatar())
        {
            UnregisterLocalTarget();
        }
    }

    private bool IsCurrentRaidAvatar()
    {
        if (_participantLink == null)
        {
            // SocialPlayer intentionally has no raid participant link.
            return true;
        }

        return _participantLink.TryResolveParticipant(out NetworkRaidParticipant participant) &&
            participant.TryResolveCurrentAvatar(out NetworkObject avatar) && avatar == Object;
    }

    /// <summary>
    /// A player readmitted after being defeated while disconnected (TASK-327) never owned a playable avatar
    /// on this runner. Its corpse is focused once so the defeated presentation shows where the defeat
    /// happened, which is where the camera of a connected defeated player stays.
    /// </summary>
    internal static bool ShouldFocusDefeatedCorpse(
        bool participantHasInputAuthority,
        RaidParticipantState participantState,
        bool wasLocalTarget,
        bool alreadyFocused)
    {
        return participantHasInputAuthority &&
            participantState == RaidParticipantState.Defeated &&
            !wasLocalTarget &&
            !alreadyFocused;
    }

    /// <summary>
    /// True only when the corpse definitively belongs to another connected player, so the per-frame
    /// participant lookup can stop. A readmitted owner receives Input Authority over its participant a few
    /// frames after the corpse renders, and until then the participant has no authority or still points at the
    /// previous connection (which is not an active player), so neither of those states is "not mine".
    /// </summary>
    internal static bool IsCorpseOfAnotherConnectedPlayer(
        bool participantHasInputAuthority,
        bool participantAuthorityIsNone,
        bool participantAuthorityIsActivePlayer)
    {
        return !participantHasInputAuthority &&
            !participantAuthorityIsNone &&
            participantAuthorityIsActivePlayer;
    }

    private void TryFocusDefeatedCorpse()
    {
        // Only an object without Input Authority can be the corpse of this player; this skips the
        // participant lookup for every living remote avatar.
        if (_focusedDefeatedCorpse || _wasLocalTarget || _corpseOfAnotherPlayer ||
            _participantLink == null ||
            !Object.InputAuthority.IsNone ||
            LocalCameraController.Instance == null ||
            !_participantLink.TryResolveParticipant(out NetworkRaidParticipant participant))
        {
            return;
        }

        PlayerRef participantAuthority = participant.Object.InputAuthority;
        if (IsCorpseOfAnotherConnectedPlayer(
                participant.HasInputAuthority,
                participantAuthority.IsNone,
                !participantAuthority.IsNone && Runner != null && Runner.IsPlayerValid(participantAuthority)))
        {
            // The authority of another connected player never moves to this client: stop looking up.
            _corpseOfAnotherPlayer = true;
            return;
        }

        if (!ShouldFocusDefeatedCorpse(
                participant.HasInputAuthority,
                participant.State,
                _wasLocalTarget,
                _focusedDefeatedCorpse))
        {
            return;
        }

        _focusedDefeatedCorpse = true;
        LocalCameraController.Instance.SetTarget(transform, followCursor: false);
    }

    private void ReleaseDefeatedCorpseFocus()
    {
        if (!_focusedDefeatedCorpse)
        {
            return;
        }

        if (LocalCameraController.Instance != null)
        {
            LocalCameraController.Instance.ClearTarget(transform);
        }

        _focusedDefeatedCorpse = false;
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        UnregisterLocalTarget();
        ReleaseDefeatedCorpseFocus();
    }

    private void OnDestroy()
    {
        UnregisterLocalTarget();
        ReleaseDefeatedCorpseFocus();
    }

    private void UnregisterLocalTarget()
    {
        if (!_registeredAsLocalTarget)
        {
            return;
        }

        if (LocalCameraController.Instance != null)
        {
            LocalCameraController.Instance.ClearTarget(transform);
        }

        if (LocalPlayerInstance == this)
        {
            LocalPlayerInstance = null;
        }

        _registeredAsLocalTarget = false;
    }
}
