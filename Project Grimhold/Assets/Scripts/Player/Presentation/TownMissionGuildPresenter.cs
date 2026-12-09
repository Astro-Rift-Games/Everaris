using System;
using System.Collections.Generic;
using System.Linq;
using Fusion;
using UnityEngine;

/// <summary>
/// Presents the Town Mission Guild UI after confirmed interaction with a <see cref="TownMissionNpcInteractable"/>.
/// Enforces rank filtering, max active mission limit (3 for Rank E MVP), safe abandonment,
/// and atomic claim with Stash capacity verification.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(PlayerInteractionNetworkController))]
public sealed class TownMissionGuildPresenter : NetworkBehaviour
{
    public const int MaxActiveContracts = 3;

    [SerializeField] private TownMissionGuildView _viewPrefab;
    [SerializeField] private MissionDefinitionCatalog _missionCatalog;
    [SerializeField] private PlayerInteractionNetworkController _interactionController;
    [SerializeField] private DialoguePresenter _dialoguePresenter;

    private TownMissionGuildView _view;
    private NetworkObject _openNpc;
    private IDisposable _inputSuppression;
    private PlayerInputReader _inputReader;
    private LocalProfileStore _store;
    private IRemoteMissionClaimService _remoteClaimService;
    private bool _isListening;
    private bool _isRefreshing;
    private bool _claimInFlight;
    private string _lastRenderedRotationWindowId;
    private string _lastRenderedWeeklyWindowId;
    private long _lastWeeklyTimerSecond = -1L;
    private MissionDefinition _selectedMission;

    public TownMissionGuildView View => _view;
    public bool IsOpen => _view != null && _view.IsOpen;

    public void BindProfile(LocalProfileStore store)
    {
        ClosePanel();
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public void SetRemoteClaimService(IRemoteMissionClaimService service)
    {
        _remoteClaimService = service;
    }

    public void UnbindProfile()
    {
        ClosePanel();
        _store = null;
        _remoteClaimService = null;
    }

    public void SetView(TownMissionGuildView view)
    {
        if (_view != null && _view != view)
        {
            UnbindViewEvents();
        }

        _view = view;
        if (_view != null)
        {
            BindViewEvents();
        }
    }

    private void Awake()
    {
        CacheDependencies();
    }

    public override void Spawned()
    {
        CacheDependencies();
        Bind();
    }

    private void OnEnable()
    {
        if (Object != null && Object.IsValid)
        {
            Bind();
        }
    }

    public override void Render()
    {
        if (!HasInputAuthority || _view == null || !_view.IsOpen)
        {
            return;
        }

        if (Runner == null || !Runner.IsRunning || _openNpc == null || !_openNpc.IsValid)
        {
            ClosePanel();
            return;
        }

        if (_store != null && _store.IsAvailable)
        {
            string activeWindowId = _store.GetCurrentDailyRotationWindow().WindowId;
            WeeklyRotationWindow weeklyWindow = _store.GetCurrentWeeklyRotationWindow();
            if (!string.Equals(activeWindowId, _lastRenderedRotationWindowId, StringComparison.Ordinal) ||
                !string.Equals(weeklyWindow.WindowId, _lastRenderedWeeklyWindowId, StringComparison.Ordinal))
            {
                Refresh();
            }
            else if (_view.ActiveTab == GuildViewTab.Weekly)
            {
                long nowSec = _store.MissionClock.UtcNow.ToUnixTimeSeconds();
                if (nowSec != _lastWeeklyTimerSecond)
                {
                    _lastWeeklyTimerSecond = nowSec;
                    _view.PresentWeeklyCycleTimer(weeklyWindow.GetRemainingTime(_store.MissionClock.UtcNow), visible: true);
                }
            }
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        Unbind();
    }

    private void OnDisable()
    {
        Unbind();
    }

    private void OnDestroy()
    {
        Unbind();
    }

    private void Bind()
    {
        if (!HasInputAuthority || _interactionController == null)
        {
            return;
        }

        if (_view == null)
        {
            _view = FindAnyObjectByType<TownMissionGuildView>(FindObjectsInactive.Include);
        }

        if (_view == null && _viewPrefab != null)
        {
            _view = TownMissionGuildView.Create(transform, _viewPrefab);
        }

        if (_view != null)
        {
            BindViewEvents();
        }

        _interactionController.InteractionResolved += OnInteractionResolved;
        if (_dialoguePresenter != null)
        {
            _dialoguePresenter.DialogueCompletedNormally += OnDialogueCompletedNormally;
        }
    }

    private void BindViewEvents()
    {
        if (_view == null) return;
        _view.AcceptRequested += OnAcceptRequested;
        _view.AbandonRequested += OnAbandonRequested;
        _view.ClaimRequested += OnClaimRequested;
        _view.CloseRequested += ClosePanel;
        _view.MissionSelected += OnMissionSelected;
        _view.TabChanged += OnTabChanged;
    }

    private void UnbindViewEvents()
    {
        if (_view == null) return;
        _view.AcceptRequested -= OnAcceptRequested;
        _view.AbandonRequested -= OnAbandonRequested;
        _view.ClaimRequested -= OnClaimRequested;
        _view.CloseRequested -= ClosePanel;
        _view.MissionSelected -= OnMissionSelected;
        _view.TabChanged -= OnTabChanged;
    }

    private void Unbind()
    {
        if (_interactionController != null)
        {
            _interactionController.InteractionResolved -= OnInteractionResolved;
        }

        if (_dialoguePresenter != null)
        {
            _dialoguePresenter.DialogueCompletedNormally -= OnDialogueCompletedNormally;
        }

        UnbindViewEvents();
        ClosePanel();

        if (_view != null && _viewPrefab != null)
        {
            Destroy(_view.gameObject);
            _view = null;
        }
    }

    private void CacheDependencies()
    {
        if (_interactionController == null)
        {
            _interactionController = GetComponent<PlayerInteractionNetworkController>();
        }

        if (_dialoguePresenter == null)
        {
            _dialoguePresenter = GetComponent<DialoguePresenter>();
        }
    }

    private void OnInteractionResolved(InteractionPresentationEvent interactionEvent)
    {
        if (!interactionEvent.Success || interactionEvent.TargetId.Value == 0 || Runner == null || _view == null || _view.IsOpen)
        {
            return;
        }

        var networkId = new NetworkId { Raw = unchecked((uint)interactionEvent.TargetId.Value) };
        if (!Runner.TryFindObject(networkId, out NetworkObject target) || target == null)
        {
            return;
        }

        if (!target.TryGetBehaviour(out TownMissionNpcInteractable _))
        {
            return;
        }

        if (target.GetComponentInChildren<IDialogueTrigger>() != null)
        {
            return;
        }

        OpenForTarget(target);
    }

    private void OnDialogueCompletedNormally(EntityId targetId)
    {
        var networkId = new NetworkId { Raw = unchecked((uint)targetId.Value) };
        if (Runner == null || !Runner.IsRunning ||
            !Runner.TryFindObject(networkId, out NetworkObject target) || target == null ||
            !target.TryGetBehaviour(out TownMissionNpcInteractable _) ||
            target.GetComponentInChildren<IDialogueTrigger>() == null)
        {
            return;
        }

        if (_view != null && _view.IsOpen)
        {
            return;
        }

        if (_view != null)
        {
            OpenForTarget(target);
            if (_view.IsOpen)
            {
                return;
            }
        }

        target.GetComponentInChildren<TownNpcDirectionalView>()?.RestoreInitialFacing();
    }

    public void OpenForTarget(NetworkObject target)
    {
        EnsureStore();

        if (_store == null || !_store.IsAvailable)
        {
            Debug.LogWarning("Mission Guild is unavailable because the local profile is not bound.", this);
            return;
        }

        _openNpc = target;
        _selectedMission = null;

        if (_view == null)
        {
            _view = FindAnyObjectByType<TownMissionGuildView>(FindObjectsInactive.Include);
            if (_view == null && _viewPrefab != null)
            {
                _view = TownMissionGuildView.Create(transform, _viewPrefab);
            }
            if (_view != null) BindViewEvents();
        }

        if (_view != null)
        {
            var catalog = _missionCatalog != null ? _missionCatalog : _store.MissionCatalog;
            _store.EnsureWeeklyMissionsCurrent(catalog);
            _ = SyncRemoteWeeklyStateAsync(catalog);
            _view.ShowFeedback(string.Empty);
            _view.Open();
            Refresh();
        }

        if (_openNpc != null)
        {
            _openNpc.GetComponentInChildren<TownNpcDirectionalView>()?.FaceTarget(transform.position);
        }

        StartListening();
        AcquireInputSuppression();
    }

    public void ClosePanel()
    {
        StopListening();
        if (_view != null)
        {
            _view.Close();
        }

        if (_openNpc != null)
        {
            _openNpc.GetComponentInChildren<TownNpcDirectionalView>()?.RestoreInitialFacing();
        }

        _openNpc = null;
        ReleaseInputSuppression();
    }

    private void EnsureStore()
    {
        if (_store == null || _remoteClaimService == null)
        {
            var stashContext = FindAnyObjectByType<ApplicationStashContext>();
            if (stashContext != null && stashContext.IsAvailable)
            {
                if (_store == null)
                {
                    _store = stashContext.Store;
                }
                if (_remoteClaimService == null)
                {
                    _remoteClaimService = stashContext.MissionClaimService;
                }
            }
        }
    }

    private void StartListening()
    {
        if (_isListening || _store == null) return;
        _store.ProfileCommitted += OnProfileCommitted;
        _isListening = true;
    }

    private void StopListening()
    {
        if (!_isListening) return;
        if (_store != null)
        {
            _store.ProfileCommitted -= OnProfileCommitted;
        }
        _isListening = false;
    }

    private void OnProfileCommitted(ProfileId profileId)
    {
        if (_view != null && _view.IsOpen)
        {
            Refresh();
        }
    }

    public void Refresh()
    {
        if (_isRefreshing) return;
        EnsureStore();
        if (_store == null || _view == null) return;

        _isRefreshing = true;
        try
        {
            var catalog = _missionCatalog != null ? _missionCatalog : _store.MissionCatalog;
            IReadOnlyList<MissionDefinition> dailyOffered = catalog != null
                ? _store.GetDailyOfferedMissions(catalog)
                : Array.Empty<MissionDefinition>();
            _lastRenderedRotationWindowId = _store.GetCurrentDailyRotationWindow().WindowId;
            WeeklyRotationWindow weeklyWindow = _store.GetCurrentWeeklyRotationWindow();
            _lastRenderedWeeklyWindowId = weeklyWindow.WindowId;
            _lastWeeklyTimerSecond = _store.MissionClock.UtcNow.ToUnixTimeSeconds();

            var activeMissions = _store.GetActiveMissions();
            int activeCount = _store.CountOccupiedContractSlots(activeMissions, catalog);
            MissionRank currentRank = _store.GuildRank;

            _view.PresentHeader(_store.GetGuildRankProgress(), _store.GuildReputation, activeCount, MaxActiveContracts);
            _view.PresentWeeklyCycleTimer(
                weeklyWindow.GetRemainingTime(_store.MissionClock.UtcNow),
                visible: _view.ActiveTab == GuildViewTab.Weekly);

            // Filter missions according to active tab
            List<MissionDefinition> displayList = new List<MissionDefinition>();

            if (catalog != null)
            {
                if (_view.ActiveTab == GuildViewTab.Weekly)
                {
                    IReadOnlyList<MissionDefinition> weeklyMissions = _store.GetWeeklyMissions(catalog);
                    activeMissions = _store.GetActiveMissions();
                    for (int i = 0; i < weeklyMissions.Count; i++)
                    {
                        if (weeklyMissions[i] != null)
                        {
                            displayList.Add(weeklyMissions[i]);
                        }
                    }
                }
                else if (_view.ActiveTab == GuildViewTab.Available)
                {
                    var addedIds = new HashSet<string>(StringComparer.Ordinal);

                    // 1. Daily repeatable contracts from the current global rotation
                    for (int i = 0; i < dailyOffered.Count; i++)
                    {
                        var def = dailyOffered[i];
                        if (def == null || !addedIds.Add(def.Id)) continue;

                        var instance = activeMissions.FirstOrDefault(m => m.MissionId == def.MissionId);
                        bool isBlocked = MissionLifecycleRules.IsBlockedInCurrentRotation(def.Type, instance, _lastRenderedRotationWindowId);

                        if (!isBlocked && def.RankRequired <= currentRank)
                        {
                            displayList.Add(def);
                        }
                    }

                    // 2. Unique missions do not depend on daily rotation (Doc 12 §12.2), excluding NPC narrative chain missions
                    for (int i = 0; i < catalog.DefinitionCount; i++)
                    {
                        if (!catalog.TryGetByIndex(i, out var def) || def == null) continue;
                        if (def.Type != MissionType.Unica || _store.IsNarrativeChainMission(def.MissionId) || !addedIds.Add(def.Id)) continue;

                        var instance = activeMissions.FirstOrDefault(m => m.MissionId == def.MissionId);
                        bool isBlocked = MissionLifecycleRules.IsBlockedInCurrentRotation(def.Type, instance, _lastRenderedRotationWindowId);

                        if (!isBlocked && def.RankRequired <= currentRank)
                        {
                            displayList.Add(def);
                        }
                    }
                }
                else // Active tab: accepted normal/unique contracts (weeklies live in dedicated Weekly tab)
                {
                    for (int i = 0; i < catalog.DefinitionCount; i++)
                    {
                        if (!catalog.TryGetByIndex(i, out var def) || def == null) continue;
                        if (!MissionLifecycleRules.CountsTowardActiveContractSlotLimit(def.Type)) continue;

                        var instance = activeMissions.FirstOrDefault(m => m.MissionId == def.MissionId);
                        bool isActive = instance != null && (instance.State == MissionState.Activa || instance.State == MissionState.PendienteDeReclamar);

                        if (isActive)
                        {
                            displayList.Add(def);
                        }
                    }
                }
            }

            // Keep current selected if in list, otherwise select first or null
            if (_selectedMission == null || !displayList.Contains(_selectedMission))
            {
                _selectedMission = displayList.FirstOrDefault();
            }

            _view.PresentMissionList(displayList, activeMissions, _selectedMission);
            PresentSelectedDetails(activeMissions, activeCount);
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void PresentSelectedDetails(IReadOnlyList<MissionInstanceState> activeMissions, int activeCount)
    {
        if (_selectedMission == null)
        {
            _view.PresentMissionDetails(null, null, false, false, false);
            return;
        }

        var instance = activeMissions.FirstOrDefault(m => m.MissionId == _selectedMission.MissionId);
        bool isBlocked = MissionLifecycleRules.IsBlockedInCurrentRotation(_selectedMission.Type, instance, _lastRenderedRotationWindowId);

        bool canAccept = MissionLifecycleRules.RequiresManualAcceptance(_selectedMission.Type) &&
                         !isBlocked &&
                         activeCount < MaxActiveContracts &&
                         _selectedMission.RankRequired <= _store.GuildRank;
        bool canAbandon = MissionLifecycleRules.CanAbandonMission(_selectedMission.Type, instance);
        bool canClaim = instance != null && instance.State == MissionState.PendienteDeReclamar;

        string claimWarning = null;
        if (instance != null && instance.PendingClaim != null)
        {
            // A claim the backend may already hold: never gated on local possession (the delivered units may already be gone), never
            // abandoned; pressing Claim resumes the same request (FIX-104 N1, N5).
            canAbandon = false;
            canClaim = true;
            claimWarning = PendingClaimMessage;
        }
        else if (canClaim)
        {
            if (!_store.CanClaimMission(_selectedMission, out string failureReason))
            {
                claimWarning = failureReason;
                canClaim = false;
            }
        }

        _view.PresentMissionDetails(_selectedMission, instance, canAccept, canAbandon, canClaim, claimWarning);
    }

    internal void OnTabChanged(GuildViewTab tab)
    {
        if (_view != null)
        {
            _view.ClearFeedback();
        }
        _selectedMission = null;
        Refresh();
    }

    internal void OnMissionSelected(MissionDefinition def)
    {
        if (_selectedMission != def && _view != null)
        {
            _view.ClearFeedback();
        }
        _selectedMission = def;
        if (_store == null || _view == null) return;
        var catalog = _missionCatalog != null ? _missionCatalog : _store.MissionCatalog;
        var activeMissions = _store.GetActiveMissions();
        int activeCount = _store.CountOccupiedContractSlots(activeMissions, catalog);
        PresentSelectedDetails(activeMissions, activeCount);
    }

    public void OnAcceptRequested(MissionDefinition def)
    {
        if (def == null || _store == null) return;
        if (!MissionLifecycleRules.RequiresManualAcceptance(def.Type)) return;

        var catalog = _missionCatalog != null ? _missionCatalog : _store.MissionCatalog;
        var activeMissions = _store.GetActiveMissions();
        int activeCount = _store.CountOccupiedContractSlots(activeMissions, catalog);

        if (activeCount >= MaxActiveContracts)
        {
            _view.ShowFeedback($"Límite alcanzado: no puedes tener más de {MaxActiveContracts} contratos activos simultáneos.", isError: true);
            return;
        }

        var result = _store.TryAcceptMission(def);
        if (result == StashOperationResult.Success)
        {
            _view.ShowFeedback($"Contrato '{def.Title}' aceptado.");
            Refresh();
        }
        else if (result == StashOperationResult.BlockedInCurrentRotation)
        {
            _view.ShowFeedback(
                $"El contrato '{def.Title}' está cerrado en la rotación actual. Se podrá aceptar de nuevo a partir de la próxima rotación.",
                isError: true);
        }
        else
        {
            _view.ShowFeedback($"Error al aceptar contrato: {result}", isError: true);
        }
    }

    public void OnAbandonRequested(MissionDefinition def)
    {
        if (def == null || _store == null) return;

        var result = _store.TryAbandonMission(def.MissionId);
        if (result == StashOperationResult.Success)
        {
            _view.ShowFeedback($"Contrato '{def.Title}' abandonado.");
            Refresh();
        }
        else
        {
            _view.ShowFeedback(
                result == StashOperationResult.ClaimPending
                    ? "No podés abandonar un contrato con un reclamo pendiente de confirmación con el servidor."
                    : $"Error al abandonar contrato: {result}",
                isError: true);
        }
    }

    private const string PendingClaimMessage =
        "Reclamo pendiente de confirmación con el servidor. Pulsá Reclamar para reintentar: no se perderá la recompensa.";

    public void OnClaimRequested(MissionDefinition def)
    {
        if (def == null || _store == null || _claimInFlight) return;

        // A pending claim is resumed as it is: the local possession check cannot apply, because the backend may already have consumed
        // the delivered units and a reconcile may have hydrated a loadout without them (FIX-104 N1, N4).
        bool pending = _store.GetPendingClaim(def.MissionId) != null;
        if (!pending && !_store.CanClaimMission(def, out string reason))
        {
            _view.ShowFeedback(reason, isError: true);
            return;
        }

        if (_remoteClaimService != null)
        {
            _ = ClaimMissionRemotelyAsync(def);
            return;
        }

        var result = _store.TryClaimMission(def);
        if (result == StashOperationResult.Success)
        {
            _view.ShowFeedback($"¡Recompensa del contrato '{def.Title}' reclamada con éxito!");
            Refresh();
        }
        else
        {
            _view.ShowFeedback($"Error al reclamar recompensa: {result}", isError: true);
        }
    }

    private async System.Threading.Tasks.Task ClaimMissionRemotelyAsync(MissionDefinition def)
    {
        _claimInFlight = true;
        try
        {
            var (result, message) = await _remoteClaimService.ClaimMissionAsync(def);
            if (_view != null)
            {
                _view.ShowFeedback(
                    string.IsNullOrEmpty(message) ? $"Error al reclamar recompensa: {result}" : message,
                    isError: result != StashOperationResult.Success);
            }

            if (result == StashOperationResult.Success && _view != null)
            {
                Refresh();
            }
        }
        finally
        {
            _claimInFlight = false;
        }
    }

    private async System.Threading.Tasks.Task SyncRemoteWeeklyStateAsync(MissionDefinitionCatalog catalog)
    {
        if (!Application.isPlaying ||
            ApplicationAuthContext.Instance == null ||
            string.IsNullOrEmpty(ApplicationAuthContext.Instance.Token))
        {
            return;
        }

        var config = Grimhold.Backend.BackendConfigurationProvider.Resolve();
        if (config == null) return;

        try
        {
            var (success, data, _) = await Grimhold.Backend.MissionClient.GetWeeklyMissionsAsync(
                config, ApplicationAuthContext.Instance.Token);
            if (success && data != null && _store != null && _store.IsAvailable)
            {
                _store.ApplyRemoteWeeklyMissions(data, catalog);
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[TownMissionGuildPresenter] Failed to sync remote weekly missions: {ex.Message}");
        }
    }

    private void AcquireInputSuppression()
    {
        if (_inputSuppression != null || Runner == null) return;

        LocalInputContext context = Runner.GetComponent<LocalInputContext>();
        if (context == null || context.Reader == null) return;

        _inputReader = context.Reader;
        _inputReader.InventoryCloseRequested += TryClosePanelFromInput;
        _inputReader.InteractPressedLocally += ClosePanelFromInteraction;
        _inputSuppression = _inputReader.AcquireGameplayInputSuppression();
    }

    private void ReleaseInputSuppression()
    {
        if (_inputReader != null)
        {
            _inputReader.InventoryCloseRequested -= TryClosePanelFromInput;
            _inputReader.InteractPressedLocally -= ClosePanelFromInteraction;
            _inputReader = null;
        }

        _inputSuppression?.Dispose();
        _inputSuppression = null;
    }

    private bool TryClosePanelFromInput()
    {
        if (_view == null || !_view.IsOpen) return false;
        ClosePanel();
        return true;
    }

    private void ClosePanelFromInteraction()
    {
        if (_view != null && _view.IsOpen)
        {
            ClosePanel();
        }
    }
}
