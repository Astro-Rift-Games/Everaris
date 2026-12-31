using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Local-only Town view for creating or joining a raid through a six-digit session code.
/// It owns no connection state and emits explicit UI intentions to its presenter.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownRaidPreparationView : MonoBehaviour
{
    [SerializeField] private GameObject _promptRoot;
    [SerializeField] private TMP_Text _promptText;
    [SerializeField] private GameObject _panelRoot;
    [SerializeField] private GameObject _noPreparationPanel;
    [SerializeField] private TownRaidPreparationNoPreparationPanelView _noPreparationView;
    [SerializeField] private GameObject _preparationPanel;
    [SerializeField] private TownRaidPreparationWaitingPanelView _waitingPanel;
    [SerializeField] private TMP_Text _statusText;
    [SerializeField] private TMP_InputField _codeInput;
    [SerializeField] private Button _createButton;
    [SerializeField] private Button _joinButton;
    [SerializeField] private Button _reconnectButton;
    [SerializeField] private Button _discardReconnectButton;
    [SerializeField] private Button _closeButton;

    // Owned by the waiting panel when the view is authored with one; created by Build() otherwise.
    private Button _copyButton;
    private Button _readyButton;
    private Button _startButton;
    private Button _leaveButton;
    private Button _friendlyFireButton;
    private Button _preparationCloseButton;
    private TownRaidPreparationPresentation _lastPresentation;
    public const string AwaitingPartyCompletionMessage =
        "Tu compañero sigue en la Dungeon. Esperá a que termine su expedición.";

    private bool _localReady;
    private bool _awaitingPartyCompletion;
    private bool _busy;
    private string _rejectionNotice;
    private string _cancellationNotice;
    private string _startNotice;
    private string _actionNotice;
    private string _statusBody;
    private string _transientStatus;
    private TownRaidPreparationTone _statusBaseTone;

    public event Action<string> CreateRequested;
    public event Action<string> JoinRequested;
    public event Action<bool> ReadyRequested;
    public event Action StartRequested;
    public event Action LeaveRequested;
    public event Action CloseRequested;
    public event Action ReconnectRequested;
    public event Action DiscardReconnectRequested;
    public event Action<bool> FriendlyFireToggleRequested;

    public bool IsPanelOpen => UiPanelVisibility.IsVisible(_panelRoot);
    public TownRaidPreparationWaitingPanelView WaitingPanel => _waitingPanel;
    public Button ReconnectButton => _reconnectButton;
    public Button DiscardReconnectButton => _discardReconnectButton;
    public Button FriendlyFireButton => _friendlyFireButton;

#if UNITY_EDITOR
    public static TownRaidPreparationView CreateEditorSource(Transform owner)
    {
        var root = new GameObject(
            "TownRaidHud",
            typeof(RectTransform),
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(GraphicRaycaster),
            typeof(TownRaidPreparationView));
        root.transform.SetParent(owner, false);

        Canvas canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;

        CanvasScaler scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        TownRaidPreparationView view = root.GetComponent<TownRaidPreparationView>();
        view.Build();
        return view;
    }
#endif

    private void Awake()
    {
        CacheSerializedReferences();
    }

    private void CacheSerializedReferences()
    {
        if (_waitingPanel != null)
        {
            _copyButton = _waitingPanel.CopyButton;
            _readyButton = _waitingPanel.ReadyButton;
            _startButton = _waitingPanel.StartButton;
            _leaveButton = _waitingPanel.LeaveButton;
            _friendlyFireButton = _waitingPanel.FriendlyFireButton;
            _preparationCloseButton = _waitingPanel.CloseButton;
        }

        if (_panelRoot == null || _statusText == null || _codeInput == null)
        {
            return;
        }

        WireButton(_createButton, () => CreateRequested?.Invoke(null));
        WireButton(_joinButton, () => Submit(JoinRequested));
        WireButton(_copyButton, CopyCode);
        WireButton(_readyButton, RequestReady);
        WireButton(_startButton, () => StartRequested?.Invoke());
        WireButton(_leaveButton, RequestLeave);
        WireButton(_friendlyFireButton, RequestToggleFriendlyFire);
        WireButton(_reconnectButton, () => ReconnectRequested?.Invoke());
        WireButton(_discardReconnectButton, () => DiscardReconnectRequested?.Invoke());
        WireButton(_closeButton, RequestClose);
        WireButton(_preparationCloseButton, RequestClose);
    }

    /// <summary>True when the view is authored with the Waiting-state panel (the prefab); Build() views are flat.</summary>
    private bool UsesWaitingPanel => _waitingPanel != null && _preparationPanel != null;

    private bool IsLaunchingPreparation => _lastPresentation.Snapshot.RaidCode.IsValid && _lastPresentation.IsLaunching;

    /// <summary>
    /// True while the launch locks the panel (confirming participants and Conectando): nothing on it may act, and the
    /// presenter must not close it from input either.
    /// </summary>
    public bool IsLaunchLocked => IsLaunchingPreparation;

    /// <summary>Shows the compact no-preparation panel or the large Waiting-state panel (authored views only).</summary>
    private void ShowSubPanel(bool preparation)
    {
        if (!UsesWaitingPanel) return;
        if (_noPreparationPanel != null) _noPreparationPanel.SetActive(!preparation);
        _preparationPanel.SetActive(preparation);
        if (!preparation) _waitingPanel.HideTooltip();
    }

    private static void WireButton(Button button, UnityEngine.Events.UnityAction action)
    {
        if (button == null)
        {
            return;
        }

        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(action);
    }

    public void SetPrompt(bool visible, string action)
    {
        if (_promptRoot == null || _promptText == null)
        {
            return;
        }

        _promptRoot.SetActive(visible && !IsPanelOpen);
        if (visible)
        {
            _promptText.text = InteractionPromptText.Format(action);
        }
    }

    public void Open()
    {
        if (_promptRoot != null)
        {
            _promptRoot.SetActive(false);
        }

        UiPanelVisibility.SetVisible(_panelRoot, true);
        ShowSubPanel(false);

        _rejectionNotice = null;
        _cancellationNotice = null;
        _startNotice = null;
        _actionNotice = null;
        _transientStatus = null;
        _noPreparationView?.ClearCodeError();
        ShowStatus(TownRaidPreparationNoPreparationRules.DefaultStatus);
        SetBusy(false);
    }

    /// <param name="awaitingPartyCompletion">
    /// True while a Duo partner is still in the active Dungeon: no new expedition may be created or joined.
    /// </param>
    /// <param name="partySummary">The local Town party shown in the "Tu Party" block; none hides the block.</param>
    /// <param name="identityError">Why the local player cannot get a Party, which outranks every other status; or null.</param>
    public void PresentNoPreparation(
        bool awaitingPartyCompletion = false,
        TownRaidPreparationPartySummary partySummary = default,
        string identityError = null)
    {
        _lastPresentation = default;
        _startNotice = null;
        _actionNotice = null;
        _transientStatus = null;
        ShowSubPanel(false);
        _localReady = false;
        _awaitingPartyCompletion = awaitingPartyCompletion;
        HideReconnectOpportunity();
        _noPreparationView?.PresentParty(partySummary);
        _noPreparationView?.ClearCodeError();
        if (_codeInput != null)
        {
            _codeInput.text = string.Empty;
            _codeInput.interactable = true;
        }

        if (!string.IsNullOrEmpty(identityError))
        {
            ShowStatus(identityError, tone: TownRaidPreparationTone.Failed);
        }
        else if (awaitingPartyCompletion)
        {
            ShowStatus(AwaitingPartyCompletionMessage, tone: TownRaidPreparationTone.Pending);
        }
        else
        {
            ShowStatus(TownRaidPreparationNoPreparationRules.DefaultStatus);
        }

        if (_createButton != null)
        {
            _createButton.gameObject.SetActive(true);
            _createButton.interactable = !_busy && !awaitingPartyCompletion;
        }
        if (_joinButton != null)
        {
            _joinButton.gameObject.SetActive(true);
            _joinButton.interactable = !_busy && !awaitingPartyCompletion;
        }
        if (_copyButton != null) _copyButton.gameObject.SetActive(false);
        if (_readyButton != null) _readyButton.gameObject.SetActive(false);
        if (_startButton != null) _startButton.gameObject.SetActive(false);
        if (_friendlyFireButton != null) _friendlyFireButton.gameObject.SetActive(false);
        if (_leaveButton != null)
        {
            _leaveButton.gameObject.SetActive(false);
            TMP_Text label = UsesWaitingPanel ? null : _leaveButton.GetComponentInChildren<TMP_Text>();
            if (label != null)
            {
                label.text = "Abandonar preparación";
            }
        }
    }

    private bool CanToggleReady() => !_awaitingPartyCompletion || _localReady;

    private void RequestReady()
    {
        if (!_localReady)
        {
            var coordinator = SessionConnectionCoordinator.Instance;
            ExpeditionPreparationResult result = coordinator != null
                ? coordinator.ValidateLocalExpeditionEquipment()
                : ExpeditionPreparationResult.ProfileUnavailable;
            if (result != ExpeditionPreparationResult.Success)
            {
                ShowPreparationRejected(result);
                return;
            }
        }
        ReadyRequested?.Invoke(!_localReady);
    }

    public void Close()
    {
        HideTooltip();
        UiPanelVisibility.SetVisible(_panelRoot, false);
    }

    private void RequestClose()
    {
        HideTooltip();
        CloseRequested?.Invoke();
    }

    private void RequestLeave()
    {
        HideTooltip();
        LeaveRequested?.Invoke();
    }

    private void RequestToggleFriendlyFire()
    {
        FriendlyFireToggleRequested?.Invoke(!_lastPresentation.FriendlyFireEnabled);
    }

    private void HideTooltip()
    {
        if (_waitingPanel != null) _waitingPanel.HideTooltip();
    }

    private void OnDisable() => HideTooltip();

    public void SetBusy(bool busy, string status = null)
    {
        _busy = busy;
        if (_codeInput != null)
        {
            _codeInput.interactable = !busy;
        }

        bool hasActivePreparation = _lastPresentation.Snapshot.RaidCode.IsValid;
        bool canSetReady = (!hasActivePreparation || _lastPresentation.CanSetReady) && CanToggleReady();
        bool canLeave = !hasActivePreparation || _lastPresentation.CanLeave;
        if (_createButton != null) _createButton.interactable = !busy && !_awaitingPartyCompletion;
        if (_joinButton != null) _joinButton.interactable = !busy && !_awaitingPartyCompletion;
        bool launching = IsLaunchingPreparation;
        if (_copyButton != null) _copyButton.interactable = !busy && !launching;
        if (_readyButton != null) _readyButton.interactable = !busy && canSetReady;
        if (_startButton != null) _startButton.interactable = !busy && (!hasActivePreparation || _lastPresentation.CanStart) && !_awaitingPartyCompletion;
        if (_friendlyFireButton != null) _friendlyFireButton.interactable = !busy && _lastPresentation.CanToggleFriendlyFire;
        if (_leaveButton != null) _leaveButton.interactable = !busy && canLeave;
        if (_reconnectButton != null) _reconnectButton.interactable = !busy;
        if (_discardReconnectButton != null) _discardReconnectButton.interactable = !busy;
        if (_closeButton != null) _closeButton.interactable = !busy;
        if (_preparationCloseButton != null) _preparationCloseButton.interactable = !busy && !launching;

        if (!string.IsNullOrWhiteSpace(status))
        {
            ShowStatus(status, transient: true, tone: busy ? TownRaidPreparationTone.Pending : TownRaidPreparationTone.Neutral);
        }
    }

    /// <param name="awaitingPartyCompletion">
    /// True while a Duo partner is still in the active Dungeon: Ready and Start stay locked, while an
    /// already Ready member may still cancel Ready.
    /// </param>
    public void PresentPreparation(in TownRaidPreparationPresentation presentation, bool awaitingPartyCompletion = false)
    {
        _lastPresentation = presentation;
        _cancellationNotice = null;
        _startNotice = null;
        _actionNotice = null;
        _transientStatus = null;
        _awaitingPartyCompletion = awaitingPartyCompletion;
        TownRaidPreparationSnapshot snapshot = presentation.Snapshot;
        _localReady = presentation.LocalReady;
        if (_codeInput != null)
        {
            _codeInput.text = snapshot.RaidCode.Value;
            _codeInput.interactable = false;
        }

        bool waiting = UsesWaitingPanel;
        if (waiting)
        {
            // Marking Ready resolves a weapon rejection; every other notice lasts until the next snapshot.
            if (presentation.LocalReady) _rejectionNotice = null;
            ShowSubPanel(true);
            _waitingPanel.Present(presentation, ResolveFooter());
        }
        else
        {
            ShowStatus(BuildLegacyStatus(presentation, awaitingPartyCompletion));
        }

        if (_createButton != null) _createButton.gameObject.SetActive(false);
        if (_joinButton != null) _joinButton.gameObject.SetActive(false);
        if (_copyButton != null)
        {
            _copyButton.gameObject.SetActive(true);
            // The preparation is locked once the launch starts: nothing on the panel acts any more.
            _copyButton.interactable = !_busy && !presentation.IsLaunching;
        }
        if (_preparationCloseButton != null) _preparationCloseButton.interactable = !_busy && !presentation.IsLaunching;
        if (_readyButton != null)
        {
            _readyButton.gameObject.SetActive(true);
            if (!waiting)
            {
                _readyButton.GetComponentInChildren<TMP_Text>().text = presentation.LocalReady ? "Cancelar Ready" : "Ready";
            }

            _readyButton.interactable = !_busy && presentation.CanSetReady && CanToggleReady();
        }
        if (_startButton != null)
        {
            if (!waiting) _startButton.gameObject.SetActive(presentation.IsHost);
            _startButton.interactable = !_busy && presentation.CanStart && !awaitingPartyCompletion;
        }
        if (_friendlyFireButton != null)
        {
            if (!waiting)
            {
                _friendlyFireButton.gameObject.SetActive(true);
                TMP_Text label = _friendlyFireButton.GetComponentInChildren<TMP_Text>();
                if (label != null)
                {
                    label.text = presentation.FriendlyFireEnabled ? "Fuego amigo: Activado" : "Fuego amigo: Desactivado";
                }
            }

            _friendlyFireButton.interactable = !_busy && presentation.CanToggleFriendlyFire;
        }
        if (_leaveButton != null)
        {
            _leaveButton.gameObject.SetActive(waiting || presentation.CanLeave);
            _leaveButton.interactable = !_busy && presentation.CanLeave;
            TMP_Text label = waiting ? null : _leaveButton.GetComponentInChildren<TMP_Text>();
            if (label != null)
            {
                label.text = "Abandonar preparación";
            }
        }
        HideReconnectOpportunity();
    }

    /// <summary>The text roster and status of views without the Waiting-state panel (Build() views).</summary>
    private static string BuildLegacyStatus(in TownRaidPreparationPresentation presentation, bool awaitingPartyCompletion)
    {
        var status = new System.Text.StringBuilder();
        status.Append("Jugadores: ").Append(presentation.Members.Count)
            .Append(" / ").Append(TownRaidPreparationRules.MaxMembers).AppendLine();
        for (int index = 0; index < presentation.Members.Count; index++)
        {
            TownRaidPreparationPresentation.Member member = presentation.Members[index];
            status.Append(member.DisplayName);
            if (member.IsHost)
            {
                status.Append(" — Host");
            }

            status
                .Append(presentation.IsLaunching
                    ? (member.LaunchAcknowledged ? " — Confirmado" : " — Confirmando...")
                    : (member.IsReady ? " — Ready" : " — No Ready"))
                .AppendLine();
        }

        if (presentation.IsLaunching)
        {
            status.Append(TownRaidPreparationLaunchRules.SummaryText(presentation));
        }
        else
        {
            status.Append(presentation.IsHost ? "Preparación del Host." : "Esperando al Host...");
            string unreadyHint = TownRaidPreparationActionText.FormatUnreadyMembersHint(presentation);
            if (!string.IsNullOrEmpty(unreadyHint))
            {
                status.AppendLine().Append(unreadyHint);
            }
        }
        status.AppendLine().Append("Fuego amigo: ").Append(presentation.FriendlyFireEnabled ? "Activado" : "Desactivado");
        if (awaitingPartyCompletion)
        {
            status.AppendLine().Append(AwaitingPartyCompletionMessage);
        }

        return status.ToString();
    }

    /// <summary>The footer line for the current notices, transient message and presentation.</summary>
    private TownRaidPreparationFooterStatus ResolveFooter() =>
        TownRaidPreparationFooterRules.Resolve(
            _lastPresentation, HighestPriorityNotice(), _transientStatus, _awaitingPartyCompletion, ResolveNoticeTone());

    // Same precedence the stacked status text has always used: Start, action, cancellation, then rejection.
    private string HighestPriorityNotice()
    {
        if (!string.IsNullOrEmpty(_startNotice)) return _startNotice;
        if (!string.IsNullOrEmpty(_actionNotice)) return _actionNotice;
        if (!string.IsNullOrEmpty(_cancellationNotice)) return _cancellationNotice;
        return _rejectionNotice;
    }

    private void RefreshFooter()
    {
        if (UsesWaitingPanel && _preparationPanel.activeSelf && _lastPresentation.Snapshot.RaidCode.IsValid)
        {
            _waitingPanel.PresentFooter(ResolveFooter());
        }
    }

    public void PresentReconnectOpportunity(in RaidReconnectTicket ticket)
    {
        _lastPresentation = default;
        _startNotice = null;
        _actionNotice = null;
        _transientStatus = null;
        ShowSubPanel(false);
        _localReady = false;
        if (_codeInput != null)
        {
            _codeInput.text = ticket.RaidCode.Value;
            _codeInput.interactable = false;
        }

        _noPreparationView?.SetReconnectMode(true);
        ShowStatus(
            $"Tenés una expedición en curso (Raid {ticket.RaidCode.Value}).\nPodés volver a la raid o descartar la oportunidad.",
            tone: TownRaidPreparationTone.Pending);

        if (_reconnectButton != null) _reconnectButton.gameObject.SetActive(true);
        if (_discardReconnectButton != null) _discardReconnectButton.gameObject.SetActive(true);

        if (_createButton != null) _createButton.gameObject.SetActive(false);
        if (_joinButton != null) _joinButton.gameObject.SetActive(false);
        if (_copyButton != null) _copyButton.gameObject.SetActive(false);
        if (_readyButton != null) _readyButton.gameObject.SetActive(false);
        if (_startButton != null) _startButton.gameObject.SetActive(false);
        if (_friendlyFireButton != null) _friendlyFireButton.gameObject.SetActive(false);
        if (_leaveButton != null) _leaveButton.gameObject.SetActive(false);
    }

    public void HideReconnectOpportunity()
    {
        _noPreparationView?.SetReconnectMode(false);
        if (_reconnectButton != null) _reconnectButton.gameObject.SetActive(false);
        if (_discardReconnectButton != null) _discardReconnectButton.gameObject.SetActive(false);
    }

    public void ShowInvalidCode()
    {
        // The authored panel shows it under the code field; the flat view shows it as its status.
        ShowStatus(TownRaidPreparationCodeRules.InvalidCodeMessage, transient: true, tone: TownRaidPreparationTone.Failed);
        _noPreparationView?.ShowCodeError(TownRaidPreparationCodeRules.InvalidCodeMessage);
    }

    public void ShowTransitionFailure(SessionTransitionResult result)
    {
        SetBusy(false);
        if (!SessionTransitionFailureText.TryGetMessage(result, out string message))
        {
            return;
        }

        ShowStatus(message, transient: true, tone: TownRaidPreparationTone.Failed);
    }

    /// <summary>
    /// Reports why the local expedition preparation was rejected. The cohort dissolves a moment
    /// later and repaints the panel, so the notice sticks until the player reopens it.
    /// </summary>
    public void ShowPreparationRejected(ExpeditionPreparationResult reason)
    {
        SetBusy(false);
        _rejectionNotice = Describe(reason);
        _cancellationNotice = null;
        ShowStatus(_rejectionNotice, tone: TownRaidPreparationTone.Failed);
    }

    /// <summary>
    /// Reports why the preparation dissolved or a launch was cancelled. Sticks across the
    /// subsequent PresentNoPreparation repaint until the player enters a new preparation or reopens the panel.
    /// </summary>
    public void ShowCancellationNotice(TownRaidPreparationCancelReason reason)
    {
        if (!TownRaidCancellationText.TryGetMessage(reason, out string message))
        {
            return;
        }

        // Preserve a more specific local rejection reason when the local player caused MemberRejectedLaunch.
        if (reason == TownRaidPreparationCancelReason.MemberRejectedLaunch &&
            !string.IsNullOrEmpty(_rejectionNotice))
        {
            return;
        }

        SetBusy(false);
        _cancellationNotice = message;
        ShowStatus(_statusBody ?? message, tone: _statusBaseTone);
    }

    /// <summary>
    /// Tells the requesting Host why Start was refused, above the current preparation status.
    /// The notice lasts until the next preparation snapshot, the end of the preparation or a reopen.
    /// </summary>
    public void ShowStartRejected(TownRaidStartResult result)
    {
        if (!TownRaidStartRejectionText.TryGetMessage(result, out string message))
        {
            return;
        }

        _startNotice = message;
        ShowStatus(_statusBody ?? string.Empty, tone: _statusBaseTone);
    }

    /// <summary>
    /// Reports why a Create, Join, Ready, Leave or Start request was refused, keeping the
    /// underlying status visible until the next snapshot, end of preparation or panel reopen.
    /// </summary>
    public void ShowActionRejected(TownRaidPreparationActionResult result)
    {
        if (!TownRaidPreparationActionText.TryGetMessage(result, out string message))
        {
            return;
        }

        _actionNotice = message;
        ShowStatus(_statusBody ?? string.Empty, tone: _statusBaseTone);
        // The directory can refuse a code the client already accepted: it belongs under the code field like the local check.
        if (result == TownRaidPreparationActionResult.InvalidCode) _noPreparationView?.ShowCodeError(message);
    }

    private static string Describe(ExpeditionPreparationResult reason) => reason switch
    {
        ExpeditionPreparationResult.InvalidPreparedWeapon =>
            "La preparación de arma no es válida. Revisá tus Weapon Sets en el Stash.",
        ExpeditionPreparationResult.AttributeRequirementsNotMet =>
            "Tus atributos actuales no cumplen los requisitos del arma preparada.",
        ExpeditionPreparationResult.PreparedWeaponRequired =>
            TownRaidPreparationFooterRules.WeaponRequiredMessage,
        ExpeditionPreparationResult.LoadoutFull =>
            "No hay espacio en el Loadout para preparar un arma.",
        ExpeditionPreparationResult.ReservationFailed =>
            "No se pudo reservar el loadout de la expedición.",
        ExpeditionPreparationResult.ExtractionPending =>
            "Tu última extracción todavía se está guardando. Esperá unos segundos; si sigue igual, volvé a iniciar sesión.",
        ExpeditionPreparationResult.ProfileUnavailable =>
            "El perfil local no está disponible.",
        _ => "No se pudo preparar la expedición."
    };

    private void Build()
    {
        _promptRoot = CreatePanel("InteractionPrompt", transform, new Vector2(0f, 110f), new Vector2(430f, 64f));
        _promptText = CreateText("PromptText", _promptRoot.transform, 28f, TextAlignmentOptions.Center);

        _panelRoot = CreatePanel("RaidCodePanel", transform, Vector2.zero, new Vector2(620f, 440f));
        var layout = _panelRoot.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(28, 28, 24, 24);
        layout.spacing = 14f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childControlHeight = false;
        layout.childControlWidth = true;
        layout.childForceExpandHeight = false;

        TMP_Text title = CreateText("Title", _panelRoot.transform, 34f, TextAlignmentOptions.Center);
        title.text = "Expedición";
        SetPreferredHeight(title.gameObject, 50f);

        _statusText = CreateText("Status", _panelRoot.transform, 21f, TextAlignmentOptions.Center);
        SetPreferredHeight(_statusText.gameObject, 62f);

        _codeInput = CreateCodeInput(_panelRoot.transform);
        _createButton = CreateButton(
            "Crear raid",
            _panelRoot.transform,
            () => CreateRequested?.Invoke(null),
            out _);
        _joinButton = CreateButton(
            "Unirse con este código",
            _panelRoot.transform,
            () => Submit(JoinRequested),
            out _);
        _copyButton = CreateButton("Copiar código", _panelRoot.transform, CopyCode, out _);
        _readyButton = CreateButton("Ready", _panelRoot.transform, RequestReady, out _);
        _startButton = CreateButton("Iniciar raid", _panelRoot.transform, () => StartRequested?.Invoke(), out _);
        _friendlyFireButton = CreateButton("Fuego amigo: Desactivado", _panelRoot.transform, RequestToggleFriendlyFire, out _);
        _leaveButton = CreateButton("Abandonar preparacion", _panelRoot.transform, RequestLeave, out _);
        _reconnectButton = CreateButton("Volver a la raid", _panelRoot.transform, () => ReconnectRequested?.Invoke(), out _);
        _discardReconnectButton = CreateButton("Descartar reconexion", _panelRoot.transform, () => DiscardReconnectRequested?.Invoke(), out _);
        _closeButton = CreateButton("Cerrar", _panelRoot.transform, RequestClose, out _);

        _panelRoot.SetActive(false);
        _promptRoot.SetActive(false);
        _readyButton.gameObject.SetActive(false);
        _startButton.gameObject.SetActive(false);
        _friendlyFireButton.gameObject.SetActive(false);
        _leaveButton.gameObject.SetActive(false);
        _reconnectButton.gameObject.SetActive(false);
        _discardReconnectButton.gameObject.SetActive(false);
    }

    private void Submit(Action<string> action)
    {
        if (!RaidCode.TryParse(_codeInput?.text, out RaidCode raidCode))
        {
            ShowInvalidCode();
            return;
        }

        action?.Invoke(raidCode.Value);
    }

    private void CopyCode()
    {
        if (!RaidCode.TryParse(_codeInput?.text, out RaidCode raidCode))
        {
            ShowInvalidCode();
            return;
        }

        GUIUtility.systemCopyBuffer = raidCode.Value;
        ShowStatus("Código copiado.", transient: true);
    }

    /// <param name="transient">
    /// True for a one-off message (copied code, busy status, failure): the Waiting-state footer shows it until
    /// the next snapshot, below any notice.
    /// </param>
    /// <param name="tone">Colour of the no-preparation notice line when no notice outranks it.</param>
    private void ShowStatus(string status, bool transient = false, TownRaidPreparationTone tone = TownRaidPreparationTone.Neutral)
    {
        if (transient) _transientStatus = status;
        _statusBaseTone = tone;
        RefreshFooter();
        if (_statusText == null)
        {
            return;
        }

        _statusBody = status;
        string text = string.IsNullOrEmpty(_rejectionNotice) || status == _rejectionNotice
            ? status
            : $"{_rejectionNotice}\n{status}";
        if (!string.IsNullOrEmpty(_cancellationNotice) && text != _cancellationNotice)
        {
            text = string.IsNullOrEmpty(text) ? _cancellationNotice : $"{_cancellationNotice}\n{text}";
        }
        if (!string.IsNullOrEmpty(_actionNotice))
        {
            text = string.IsNullOrEmpty(text) ? _actionNotice : $"{_actionNotice}\n{text}";
        }
        text = string.IsNullOrEmpty(_startNotice) ? text : $"{_startNotice}\n{text}";
        if (_noPreparationView != null && text.EndsWith("\n" + TownRaidPreparationNoPreparationRules.DefaultStatus, StringComparison.Ordinal))
        {
            // The authored panel's subtitle already says the default hint; under a notice it would only repeat it.
            text = text.Substring(0, text.Length - TownRaidPreparationNoPreparationRules.DefaultStatus.Length - 1);
        }

        _statusText.text = text;
        _noPreparationView?.PresentNotice(text, ResolveNoticeTone());
    }

    /// <summary>A refused action or rejection is a failure, a cancellation is a wait, anything else keeps its own tone.</summary>
    private TownRaidPreparationTone ResolveNoticeTone()
    {
        if (!string.IsNullOrEmpty(_startNotice) || !string.IsNullOrEmpty(_actionNotice) || !string.IsNullOrEmpty(_rejectionNotice))
        {
            return TownRaidPreparationTone.Failed;
        }

        return !string.IsNullOrEmpty(_cancellationNotice) ? TownRaidPreparationTone.Pending : _statusBaseTone;
    }

    private static TMP_InputField CreateCodeInput(Transform parent)
    {
        var inputObject = new GameObject(
            "RaidCodeInput",
            typeof(RectTransform),
            typeof(Image),
            typeof(TMP_InputField),
            typeof(LayoutElement));
        inputObject.transform.SetParent(parent, false);
        inputObject.GetComponent<Image>().color = new Color(0.10f, 0.13f, 0.18f, 1f);
        SetPreferredHeight(inputObject, 58f);

        TMP_Text text = CreateText("Text", inputObject.transform, 28f, TextAlignmentOptions.Center);
        TMP_Text placeholder = CreateText("Placeholder", inputObject.transform, 22f, TextAlignmentOptions.Center);
        placeholder.text = "Código de 6 números";
        placeholder.color = new Color(1f, 1f, 1f, 0.45f);

        TMP_InputField input = inputObject.GetComponent<TMP_InputField>();
        input.textComponent = text;
        input.placeholder = placeholder;
        input.contentType = TMP_InputField.ContentType.IntegerNumber;
        input.characterLimit = RaidCode.Length;
        input.lineType = TMP_InputField.LineType.SingleLine;
        return input;
    }

    private static GameObject CreatePanel(string name, Transform parent, Vector2 anchoredPosition, Vector2 size)
    {
        var panel = new GameObject(name, typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(parent, false);
        RectTransform rect = panel.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;
        panel.GetComponent<Image>().color = new Color(0.045f, 0.055f, 0.07f, 0.94f);
        return panel;
    }

    private static TMP_Text CreateText(string name, Transform parent, float fontSize, TextAlignmentOptions alignment)
    {
        var textObject = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        textObject.transform.SetParent(parent, false);
        var text = textObject.GetComponent<TextMeshProUGUI>();
        text.fontSize = fontSize;
        text.alignment = alignment;
        text.color = Color.white;
        RectTransform rect = text.rectTransform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(14f, 8f);
        rect.offsetMax = new Vector2(-14f, -8f);
        return text;
    }

    private static Button CreateButton(string label, Transform parent, Action callback, out TMP_Text labelText)
    {
        var buttonObject = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
        buttonObject.transform.SetParent(parent, false);
        buttonObject.GetComponent<Image>().color = new Color(0.18f, 0.24f, 0.32f, 1f);
        Button button = buttonObject.GetComponent<Button>();
        button.onClick.AddListener(() => callback());
        SetPreferredHeight(buttonObject, 48f);
        labelText = CreateText("Label", buttonObject.transform, 21f, TextAlignmentOptions.Center);
        labelText.text = label;
        return button;
    }

    private static void SetPreferredHeight(GameObject target, float height)
    {
        LayoutElement element = target.GetComponent<LayoutElement>();
        if (element == null)
        {
            element = target.AddComponent<LayoutElement>();
        }

        element.preferredHeight = height;
    }
}
