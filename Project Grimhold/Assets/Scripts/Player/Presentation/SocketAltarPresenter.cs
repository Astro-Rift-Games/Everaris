using System;
using Fusion;
using UnityEngine;

/// <summary>
/// Local presentation of the Dungeon socket Altar (TASK-349 T4, S7). It never advances authoritative state: it opens the panel when the
/// local player's Interact on an Altar resolves, previews with the pure rules through <see cref="SocketAltarSession"/> and sends the two
/// existing requests (<c>TryRequestRitual</c>, <c>TryCancelRitual</c>). Opening the panel reserves nothing; the reservation starts when the
/// ritual is confirmed. Closing the panel while a ritual runs cancels it, through the same <c>InventoryCloseRequested</c> chain the Raid
/// inventory uses, so no input action was added.
/// <para>
/// <c>LocalPlayerHudBinder</c> binds it like the other HUD presenters, once the local avatar and input reader exist. The panel prefab is
/// instantiated under this object the first time it is bound, like <c>TownStashPresenter</c> instantiates its stash screen.
/// </para>
/// </summary>
[DisallowMultipleComponent]
public sealed class SocketAltarPresenter : MonoBehaviour
{
    [SerializeField] private GameObject _panelPrefab;

    private SocketAltarPanelView _view;
    private SocketAltarSession _session;
    private Action<string> _hudNotice;
    private Action<string> _hudRejection;
    private PlayerInteractionNetworkController _interaction;
    private PlayerCharacter _character;
    private PlayerInputReader _input;
    private NetworkRunner _runner;
    private NetworkObject _avatar;
    private NetworkSocketAltar _altar;
    private SocketAltarEndpointAdapter _endpoint;
    private IDisposable _inputSuppression;
    private int _lastConsumedSequence;
    private bool _isBound;

    public bool IsBound => _isBound;
    public bool IsOpen => _session != null && _session.IsOpen;
    public SocketAltarSession Session => _session;
    public SocketAltarPanelView View => _view;

    /// <summary>
    /// Binds the presenter to the local avatar. The two delegates are the non-blocking Raid HUD notice (unscaled time, a few seconds, no input
    /// capture) and the one channel of every Altar message: <paramref name="hudNotice"/> a completed ritual (<c>RaidHudPresenter.ShowNotice</c>)
    /// and <paramref name="hudRejection"/> a refused Interact and a rejected or interrupted ritual (<c>RaidHudPresenter.ShowRejectionNotice</c>,
    /// the Negative colour role paired with the words).
    /// </summary>
    public void Bind(NetworkRunner runner, NetworkObject avatar, PlayerLootReceiver receiver,
        PlayerWeaponEquipmentNetworkController equipment, PlayerInteractionNetworkController interaction, PlayerCharacter character,
        PlayerInputReader input, Action<string> hudNotice, Action<string> hudRejection)
    {
        Unbind();
        if (runner == null || avatar == null || receiver == null || equipment == null || interaction == null || character == null ||
            input == null || hudNotice == null || hudRejection == null)
        {
            Debug.LogError($"{nameof(SocketAltarPresenter)} has missing dependencies.", this);
            return;
        }

        if (!EnsureView()) return;

        _runner = runner;
        _avatar = avatar;
        _interaction = interaction;
        _character = character;
        _input = input;
        _hudNotice = hudNotice;
        _hudRejection = hudRejection;
        _session = new SocketAltarSession(new SocketAltarBackpackAdapter(receiver), new SocketAltarEquipmentAdapter(equipment));
        _session.Changed += OnSessionChanged;
        _session.Notice += OnNotice;
        _view.TargetSelected += _session.SelectTarget;
        _view.PaymentSelected += _session.SelectPayment;
        _view.SacrificeSelected += _session.SelectSacrifice;
        _view.ConfirmRequested += _session.Confirm;
        _view.CancelRitualRequested += _session.CancelRitual;
        _view.CloseRequested += _session.Close;
        _lastConsumedSequence = interaction.CurrentInteractionSequence;
        interaction.InteractionResolved += OnInteractionResolved;
        input.InventoryCloseRequested += OnCloseRequested;
        _view.Hide();
        _isBound = true;
    }

    /// <summary>Closes the panel (cancelling a running ritual), releases the input suppression and drops every subscription.</summary>
    public void Unbind()
    {
        if (_interaction != null) _interaction.InteractionResolved -= OnInteractionResolved;
        if (_input != null) _input.InventoryCloseRequested -= OnCloseRequested;
        ForgetAltar();
        if (_view != null && _session != null)
        {
            _view.TargetSelected -= _session.SelectTarget;
            _view.PaymentSelected -= _session.SelectPayment;
            _view.SacrificeSelected -= _session.SelectSacrifice;
            _view.ConfirmRequested -= _session.Confirm;
            _view.CancelRitualRequested -= _session.CancelRitual;
            _view.CloseRequested -= _session.Close;
        }

        if (_session != null)
        {
            _session.Changed -= OnSessionChanged;
            _session.Notice -= OnNotice;
            _session.Dispose();
        }

        ReleaseSuppression();
        if (_view != null) _view.Hide();
        _session = null;
        _interaction = null;
        _input = null;
        _runner = null;
        _avatar = null;
        _character = null;
        _hudNotice = null;
        _hudRejection = null;
        _isBound = false;
    }

    private void Update()
    {
        if (!_isBound || _session == null || !_session.IsOpen) return;

        if (_altar == null || !_altar.IsReady || _character == null || !_character.IsAlive || PlayerDownedGate.IsDowned(_character))
        {
            // The Altar is gone or the player can no longer use it; a running ritual is cancelled (or already interrupted) by State Authority.
            _session.Close();
            return;
        }

        _session.Refresh();
        if (_session.Stage == SocketAltarStage.Ritual) _view.SetProgress(_session.Progress);
    }

    private void OnDisable() => Unbind();

    private void OnDestroy() => Unbind();

    private bool EnsureView()
    {
        if (_view != null) return true;
        if (_panelPrefab == null)
        {
            Debug.LogError($"{nameof(SocketAltarPresenter)} has no panel prefab assigned.", this);
            return false;
        }

        GameObject instance = Instantiate(_panelPrefab, transform, false);
        instance.name = "SocketAltarPanel";
        _view = instance.GetComponent<SocketAltarPanelView>();
        if (_view != null) return true;
        Debug.LogError($"The Altar panel prefab has no {nameof(SocketAltarPanelView)} on its root.", this);
        Destroy(instance);
        return false;
    }

    // ---- opening ----------------------------------------------------------------------------------------------------------

    private void OnInteractionResolved(InteractionPresentationEvent interactionEvent)
    {
        if (interactionEvent.Sequence <= _lastConsumedSequence) return;
        _lastConsumedSequence = interactionEvent.Sequence;
        if (interactionEvent.TargetId.Value == 0 || _runner == null) return;

        var networkId = new NetworkId { Raw = unchecked((uint)interactionEvent.TargetId.Value) };
        if (!_runner.TryFindObject(networkId, out NetworkObject target) || target == null ||
            !target.TryGetBehaviour(out NetworkSocketAltar altar)) return;

        if (!interactionEvent.Success)
        {
            // Spent or reserved by another player: the interaction prompt only pulsed, so the reason is told here.
            if (interactionEvent.FailureReason == InteractionFailureReason.TargetUnavailable)
                _hudRejection?.Invoke(SocketAltarText.InteractionRejected(altar.PromptState));
            return;
        }

        if (_session.IsOpen) return;
        Open(altar);
    }

    private void Open(NetworkSocketAltar altar)
    {
        if (_altar != altar)
        {
            ForgetAltar();
            _altar = altar;
            _endpoint = new SocketAltarEndpointAdapter(altar, _avatar, _runner.LocalPlayer);
            _altar.OutcomeObserved += OnOutcomeObserved;
        }

        if (_inputSuppression == null) _inputSuppression = _input.AcquireGameplayInputSuppression();
        _session.Open(_endpoint);
    }

    private void ForgetAltar()
    {
        if (_altar != null) _altar.OutcomeObserved -= OnOutcomeObserved;
        _altar = null;
        _endpoint = null;
    }

    // ---- session events ---------------------------------------------------------------------------------------------------

    private void OnSessionChanged()
    {
        if (_view == null || _session == null) return;
        _view.Present(_session);
        if (!_session.IsOpen) ReleaseSuppression();
    }

    private void OnNotice(string message, bool isRejection) => (isRejection ? _hudRejection : _hudNotice)?.Invoke(message);

    private void OnOutcomeObserved(SocketAltarOutcomeEvent outcome) => _session?.Observe(outcome);

    /// <summary>
    /// Escape and the inventory key close the panel, and closing cancels a running ritual. Returning true consumes the press so the Raid
    /// menu does not also open.
    /// </summary>
    private bool OnCloseRequested()
    {
        if (_session == null || !_session.IsOpen) return false;
        _session.Close();
        return true;
    }

    private void ReleaseSuppression()
    {
        _inputSuppression?.Dispose();
        _inputSuppression = null;
    }
}
