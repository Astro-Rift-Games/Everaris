using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using Grimhold.Backend;
using UnityEngine;

/// <summary>
/// Orchestrates Town NPC narrative chains on the local player (US-100 / TASK-381):
/// - Presents a Choice Menu when interacting with a service NPC that also hosts a narrative chain
/// - Drives state-based NPC dialogue via <see cref="DialoguePresenter"/>
/// - Handles auto-claim & seamless continuation on turn-in, or opens <see cref="TownNarrativeMissionView"/>
///   for Accept / Abandon / Claim retry.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownNarrativeChainPresenter : NetworkBehaviour
{
    [Header("Configuration")]
    [SerializeField, Min(0.5f)] private float _maxInteractionDistance = 3.5f;
    [SerializeField] private DialoguePresenter _dialoguePresenter;

    private LocalProfileStore _store;
    private IRemoteMissionClaimService _remoteClaimService;
    private TownNpcInteractionChoiceView _choiceView;
    private TownNarrativeMissionView _missionView;

    private NetworkObject _activeNpc;
    private EntityId _activeTargetId;
    private TownNarrativeChainNpc _activeChainNpc;
    private IDisposable _inputSuppression;
    private PlayerInputReader _inputReader;
    private bool _hasSyncedChains;
    private bool _isClaimInFlight;

    public bool IsAnyOverlayOpen =>
        (_choiceView != null && _choiceView.IsOpen) ||
        (_missionView != null && _missionView.IsOpen);

    private void Awake()
    {
        if (_dialoguePresenter == null)
        {
            _dialoguePresenter = GetComponent<DialoguePresenter>();
        }
    }

    public override void Spawned()
    {
        if (_dialoguePresenter == null)
        {
            _dialoguePresenter = GetComponent<DialoguePresenter>();
        }

        RegisterInterceptor();
    }

    public override void Render()
    {
        if (!HasInputAuthority || !IsAnyOverlayOpen)
        {
            return;
        }

        if (_activeNpc == null || (Runner != null && Runner.IsRunning && !_activeNpc.IsValid))
        {
            CloseAllPanels();
            return;
        }

        if (Vector3.Distance(transform.position, _activeNpc.transform.position) > _maxInteractionDistance)
        {
            CloseAllPanels();
        }
    }

    private void OnDestroy()
    {
        UnregisterInterceptor();
        CloseAllPanels();
    }

    public void BindProfile(LocalProfileStore store, IRemoteMissionClaimService remoteClaimService = null)
    {
        _store = store;
        _remoteClaimService = remoteClaimService;
        if (_dialoguePresenter == null)
        {
            _dialoguePresenter = GetComponent<DialoguePresenter>();
        }

        RegisterInterceptor();

        if (!_hasSyncedChains && _store != null && _store.IsAvailable)
        {
            _hasSyncedChains = true;
            _ = SyncRemoteChainsAsync();
        }
    }

    public void SetViewsForTest(
        TownNpcInteractionChoiceView choiceView,
        TownNarrativeMissionView missionView,
        DialoguePresenter dialoguePresenter = null)
    {
        UnbindViewEvents();
        _choiceView = choiceView;
        _missionView = missionView;
        if (dialoguePresenter != null)
        {
            _dialoguePresenter = dialoguePresenter;
        }
        BindViewEvents();
        RegisterInterceptor();
    }

    private void RegisterInterceptor()
    {
        if (_dialoguePresenter != null && (HasInputAuthority || Object == null))
        {
            _dialoguePresenter.SetInteractionInterceptor(TryInterceptInteraction);
        }
    }

    private void UnregisterInterceptor()
    {
        if (_dialoguePresenter != null)
        {
            _dialoguePresenter.SetInteractionInterceptor(null);
        }
    }

    public bool TryInterceptInteraction(NetworkObject target, EntityId targetId)
    {
        if (_store == null || !_store.IsAvailable || target == null)
        {
            return false;
        }

        TownNarrativeChainNpc chainNpc = target.GetComponentInChildren<TownNarrativeChainNpc>(true);
        if (chainNpc == null || chainNpc.ChainDefinition == null)
        {
            return false;
        }

        if (IsAnyOverlayOpen)
        {
            return true;
        }

        _activeNpc = target;
        _activeTargetId = targetId;
        _activeChainNpc = chainNpc;

        if (chainNpc.HasServicePanel())
        {
            EnsureViews();
            NarrativeChainStatus status = _store.EvaluateNarrativeChain(chainNpc.ChainDefinition);
            AcquireInputSuppression();
            _choiceView.Open(chainNpc.NpcDisplayName, chainNpc.ServiceOptionLabel, chainNpc.MissionOptionLabel, status);
            return true;
        }

        StartNarrativeFlow(target, targetId, chainNpc);
        return true;
    }

    private void StartNarrativeFlow(NetworkObject target, EntityId targetId, TownNarrativeChainNpc npc)
    {
        if (_store == null || !_store.IsAvailable || npc == null || npc.ChainDefinition == null)
        {
            CloseAllPanels();
            return;
        }

        _activeNpc = target;
        _activeTargetId = targetId;
        _activeChainNpc = npc;

        NarrativeChainStatus status = _store.EvaluateNarrativeChain(npc.ChainDefinition);
        DialogueSequence dialogue = status.DialogueToPlay;

        if (_dialoguePresenter != null &&
            dialogue != null &&
            dialogue.Lines != null &&
            dialogue.Lines.Length > 0 &&
            _dialoguePresenter.StartCustomDialogue(
                target,
                targetId,
                dialogue,
                onCompletedNormally: () => _ = HandleNarrativeDialogueCompletedAsync(target, targetId, npc),
                onAborted: CloseAllPanels))
        {
            return;
        }

        _ = HandleNarrativeDialogueCompletedAsync(target, targetId, npc);
    }

    internal async Task HandleNarrativeDialogueCompletedAsync(
        NetworkObject target,
        EntityId targetId,
        TownNarrativeChainNpc npc)
    {
        if (_store == null || !_store.IsAvailable || npc == null || npc.ChainDefinition == null)
        {
            CloseAllPanels();
            return;
        }

        _activeNpc = target;
        _activeTargetId = targetId;
        _activeChainNpc = npc;

        NarrativeChainStatus status = _store.EvaluateNarrativeChain(npc.ChainDefinition);
        if (status.State == NarrativeChainState.Completada)
        {
            CloseAllPanels();
            return;
        }

        if (status.State == NarrativeChainState.ListaParaReclamar && status.CurrentMission != null)
        {
            var (claimResult, feedback) = await ExecuteClaimAsync(status.CurrentMission);
            if (claimResult == StashOperationResult.Success || claimResult == StashOperationResult.AlreadyApplied)
            {
                // Auto-claim succeeded: advance straight into next step's offer dialogue or final completion dialogue!
                StartNarrativeFlow(target, targetId, npc);
                return;
            }

            // Authoritative claim failed (e.g., INVENTORY_FULL / missing delivery / network error):
            // keep chain step unchanged and open detail panel with error & retry button.
            OpenMissionPanel(status, feedbackMessage: feedback, feedbackIsError: true);
            return;
        }

        OpenMissionPanel(status);
    }

    private void OpenMissionPanel(
        NarrativeChainStatus status,
        string feedbackMessage = null,
        bool feedbackIsError = false)
    {
        if (status.CurrentMission == null)
        {
            CloseAllPanels();
            return;
        }

        EnsureViews();
        AcquireInputSuppression();
        bool canAccept = CanAcceptMissionNow(status, out string unavailableReason);
        _missionView.Present(status, canAccept, unavailableReason, feedbackMessage, feedbackIsError);
    }

    private bool CanAcceptMissionNow(NarrativeChainStatus status, out string reason)
    {
        reason = null;
        if (_store == null || !_store.IsAvailable || status.CurrentMission == null)
        {
            reason = "Perfil no disponible.";
            return false;
        }

        if (status.State != NarrativeChainState.SinIniciar &&
            status.State != NarrativeChainState.SiguientePasoDisponible)
        {
            return false;
        }

        if (!status.IsRankSufficient)
        {
            reason = $"Requiere rango de gremio {status.RequiredRank}.";
            return false;
        }

        var activeTypes = new List<MissionType>();
        IReadOnlyList<MissionInstanceState> active = _store.GetActiveMissions();
        MissionDefinitionCatalog catalog = _store.MissionCatalog;
        if (catalog != null && active != null)
        {
            for (int i = 0; i < active.Count; i++)
            {
                MissionInstanceState inst = active[i];
                if (inst == null ||
                    inst.State == MissionState.Reclamada ||
                    inst.State == MissionState.Abandonada ||
                    inst.State == MissionState.Expirada)
                {
                    continue;
                }

                if (catalog.TryGet(inst.MissionId.Value, out MissionDefinition def) && def != null)
                {
                    activeTypes.Add(def.Type);
                }
            }
        }

        if (!MissionLifecycleRules.CanAcceptMission(status.CurrentMission.Type, activeTypes))
        {
            reason = $"Límite de {MissionLifecycleRules.MaxNormalMissions} contratos activos alcanzado. Abandoná uno antes de aceptar.";
            return false;
        }

        return true;
    }

    private void OnChoiceServiceSelected()
    {
        EntityId targetId = _activeTargetId;
        CloseAllPanels();
        _dialoguePresenter?.CompleteServiceInteraction(targetId);
    }

    private void OnChoiceMissionSelected()
    {
        NetworkObject target = _activeNpc;
        EntityId targetId = _activeTargetId;
        TownNarrativeChainNpc npc = _activeChainNpc;
        _choiceView?.Close();
        ReleaseInputSuppression();
        StartNarrativeFlow(target, targetId, npc);
    }

    private void OnAcceptMissionRequested(MissionDefinition mission)
    {
        if (_store == null || !_store.IsAvailable || mission == null || _activeChainNpc == null)
        {
            return;
        }

        StashOperationResult result = _store.TryAcceptMission(mission);
        NarrativeChainStatus updatedStatus = _store.EvaluateNarrativeChain(_activeChainNpc.ChainDefinition);

        if (result == StashOperationResult.Success)
        {
            OpenMissionPanel(updatedStatus, "¡Misión aceptada!", feedbackIsError: false);
        }
        else if (result == StashOperationResult.PersistenceFailed)
        {
            OpenMissionPanel(updatedStatus, $"Límite de {MissionLifecycleRules.MaxNormalMissions} contratos activos alcanzado.", feedbackIsError: true);
        }
        else if (result == StashOperationResult.AlreadyApplied)
        {
            OpenMissionPanel(updatedStatus, "Esta misión ya fue aceptada o completada.", feedbackIsError: true);
        }
        else
        {
            OpenMissionPanel(updatedStatus, "No se pudo aceptar la misión (verificá el rango o prerrequisitos).", feedbackIsError: true);
        }
    }

    private void OnAbandonMissionRequested(MissionDefinition mission)
    {
        if (_store == null || !_store.IsAvailable || mission == null || _activeChainNpc == null)
        {
            return;
        }

        StashOperationResult result = _store.TryAbandonMission(mission.MissionId);
        NarrativeChainStatus updatedStatus = _store.EvaluateNarrativeChain(_activeChainNpc.ChainDefinition);

        if (result == StashOperationResult.Success)
        {
            OpenMissionPanel(updatedStatus, "Misión abandonada. Podés aceptarla nuevamente desde el principio cuando quieras.", feedbackIsError: false);
        }
        else if (result == StashOperationResult.ClaimPending)
        {
            OpenMissionPanel(updatedStatus, "No podés abandonar una misión con un reclamo pendiente en proceso.", feedbackIsError: true);
        }
        else
        {
            OpenMissionPanel(updatedStatus, "No se pudo abandonar la misión actual.", feedbackIsError: true);
        }
    }

    private async void OnClaimMissionRequested(MissionDefinition mission)
    {
        if (_store == null || !_store.IsAvailable || mission == null || _activeChainNpc == null || _isClaimInFlight)
        {
            return;
        }

        _missionView?.SetClaimInteractable(false);
        var (result, feedback) = await ExecuteClaimAsync(mission);
        _missionView?.SetClaimInteractable(true);

        if (result == StashOperationResult.Success || result == StashOperationResult.AlreadyApplied)
        {
            NetworkObject target = _activeNpc;
            EntityId targetId = _activeTargetId;
            TownNarrativeChainNpc npc = _activeChainNpc;
            _missionView?.Close();
            ReleaseInputSuppression();
            StartNarrativeFlow(target, targetId, npc);
            return;
        }

        NarrativeChainStatus updatedStatus = _store.EvaluateNarrativeChain(_activeChainNpc.ChainDefinition);
        OpenMissionPanel(updatedStatus, feedback, feedbackIsError: true);
    }

    private async Task<(StashOperationResult result, string feedback)> ExecuteClaimAsync(MissionDefinition mission)
    {
        if (_isClaimInFlight)
        {
            return (StashOperationResult.ClaimPending, "El reclamo ya se está procesando.");
        }

        _isClaimInFlight = true;
        try
        {
            if (_remoteClaimService != null)
            {
                return await _remoteClaimService.ClaimMissionAsync(mission);
            }

            if (_store.CanClaimMission(mission, out string reason))
            {
                StashOperationResult localResult = _store.TryClaimMission(mission);
                return localResult == StashOperationResult.Success
                    ? (StashOperationResult.Success, $"¡Recompensa de '{mission.Title}' reclamada con éxito!")
                    : (localResult, $"No se pudo reclamar la misión ({localResult}).");
            }

            bool isFull = reason != null && reason.Contains("Espacio insuficiente");
            return (isFull ? StashOperationResult.InventoryFull : StashOperationResult.InvalidInventory, reason);
        }
        finally
        {
            _isClaimInFlight = false;
        }
    }

    private async Task SyncRemoteChainsAsync()
    {
        if (!Application.isPlaying ||
            ApplicationAuthContext.Instance == null ||
            string.IsNullOrEmpty(ApplicationAuthContext.Instance.Token))
        {
            return;
        }

        BackendConfiguration config = BackendConfigurationProvider.Resolve();
        if (config == null)
        {
            return;
        }

        try
        {
            var (success, data, _) = await MissionClient.GetNarrativeChainsAsync(config, ApplicationAuthContext.Instance.Token);
            if (success && data?.chains != null && _store != null && _store.IsAvailable)
            {
                var remoteStates = new List<NarrativeChainProgressState>(data.chains.Length);
                for (int i = 0; i < data.chains.Length; i++)
                {
                    var item = data.chains[i];
                    if (item == null || string.IsNullOrWhiteSpace(item.chainId)) continue;
                    remoteStates.Add(new NarrativeChainProgressState(item.chainId, item.claimedMissionIds));
                }

                _store.ApplyRemoteNarrativeChains(remoteStates);
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[TownNarrativeChainPresenter] Failed to sync remote narrative chains: {ex.Message}");
        }
    }

    private void EnsureViews()
    {
        if (_choiceView == null)
        {
            _choiceView = TownNpcInteractionChoiceView.Create(transform);
            BindChoiceViewEvents();
        }

        if (_missionView == null)
        {
            _missionView = TownNarrativeMissionView.Create(transform);
            BindMissionViewEvents();
        }
    }

    private void BindViewEvents()
    {
        BindChoiceViewEvents();
        BindMissionViewEvents();
    }

    private void BindChoiceViewEvents()
    {
        if (_choiceView == null) return;
        _choiceView.ServiceChosen -= OnChoiceServiceSelected;
        _choiceView.ServiceChosen += OnChoiceServiceSelected;
        _choiceView.MissionChosen -= OnChoiceMissionSelected;
        _choiceView.MissionChosen += OnChoiceMissionSelected;
        _choiceView.CancelRequested -= CloseAllPanels;
        _choiceView.CancelRequested += CloseAllPanels;
    }

    private void BindMissionViewEvents()
    {
        if (_missionView == null) return;
        _missionView.AcceptRequested -= OnAcceptMissionRequested;
        _missionView.AcceptRequested += OnAcceptMissionRequested;
        _missionView.AbandonRequested -= OnAbandonMissionRequested;
        _missionView.AbandonRequested += OnAbandonMissionRequested;
        _missionView.ClaimRequested -= OnClaimMissionRequested;
        _missionView.ClaimRequested += OnClaimMissionRequested;
        _missionView.CloseRequested -= CloseAllPanels;
        _missionView.CloseRequested += CloseAllPanels;
    }

    private void UnbindViewEvents()
    {
        if (_choiceView != null)
        {
            _choiceView.ServiceChosen -= OnChoiceServiceSelected;
            _choiceView.MissionChosen -= OnChoiceMissionSelected;
            _choiceView.CancelRequested -= CloseAllPanels;
        }

        if (_missionView != null)
        {
            _missionView.AcceptRequested -= OnAcceptMissionRequested;
            _missionView.AbandonRequested -= OnAbandonMissionRequested;
            _missionView.ClaimRequested -= OnClaimMissionRequested;
            _missionView.CloseRequested -= CloseAllPanels;
        }
    }

    public void CloseAllPanels()
    {
        _choiceView?.Close();
        _missionView?.Close();
        _activeNpc = null;
        _activeTargetId = default;
        _activeChainNpc = null;
        ReleaseInputSuppression();
    }

    private void AcquireInputSuppression()
    {
        if (_inputSuppression != null || Runner == null)
        {
            return;
        }

        LocalInputContext context = Runner.GetComponent<LocalInputContext>();
        if (context == null || context.Reader == null)
        {
            return;
        }

        _inputReader = context.Reader;
        _inputReader.InventoryCloseRequested += TryCloseFromInput;
        _inputSuppression = _inputReader.AcquireGameplayInputSuppression();
    }

    private void ReleaseInputSuppression()
    {
        if (_inputReader != null)
        {
            _inputReader.InventoryCloseRequested -= TryCloseFromInput;
            _inputReader = null;
        }

        _inputSuppression?.Dispose();
        _inputSuppression = null;
    }

    private bool TryCloseFromInput()
    {
        if (!IsAnyOverlayOpen)
        {
            return false;
        }

        CloseAllPanels();
        return true;
    }
}
