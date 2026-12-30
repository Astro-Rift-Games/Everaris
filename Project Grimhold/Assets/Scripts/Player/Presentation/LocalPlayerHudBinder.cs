using Fusion;
using UnityEngine;

/// <summary>
/// Binds the local gameplay HUD to this peer's active raid avatar and retains its
/// terminal result UI for the supported local terminal outcomes.
/// All dependencies are serialized within the network player prefab.
/// </summary>
[DisallowMultipleComponent]
public sealed class LocalPlayerHudBinder : NetworkBehaviour
{
    [SerializeField]
    private GameObject _hudRoot;

    [SerializeField]
    private InteractionHudPresenter _interactionPresenter;

    [SerializeField]
    private LootHudPresenter _lootPresenter;

    [SerializeField]
    private RaidInventoryPresenter _inventoryPresenter;

    [SerializeField]
    private RaidHudPresenter _raidHudPresenter;

    [SerializeField]
    private RaidTeammateHudPresenter _teammateHudPresenter;

    [SerializeField]
    private RaidAbilityHudPresenter _abilityHudPresenter;

    [SerializeField]
    private RaidDownedHudPresenter _downedHudPresenter;

    [SerializeField]
    private LocalPlayerDownedPostProcessPresenter _downedPostProcessPresenter;

    [SerializeField]
    private LocalPlayerScreenDamagePresenter _screenDamagePresenter;

    [SerializeField]
    private RaidQuickSlotHudPresenter _quickSlotHudPresenter;

    [SerializeField]
    private RaidMinimapPresenter _raidMinimapPresenter;

    [SerializeField]
    private DungeonPressureHudPresenter _dungeonPressureHudPresenter;

    [SerializeField]
    private CombatFeedbackPresenter _combatFeedbackPresenter;

    [SerializeField]
    private RaidMissionTrackerPresenter _missionTrackerPresenter;

    [SerializeField]
    private RaidMenuPresenter _menuPresenter;

    [SerializeField]
    private LocalInteractionCandidateSource _candidateSource;

    [SerializeField]
    private PlayerInteractionNetworkController _interactionController;

    [SerializeField]
    private PlayerLootReceiver _lootReceiver;

    [SerializeField]
    private PlayerCharacter _playerCharacter;

    [SerializeField]
    private PlayerStaminaNetworkController _staminaController;

    [SerializeField]
    private PlayerManaNetworkController _manaController;

    [SerializeField]
    private PlayerAbilityRuntimeNetworkController _abilityController;

    [SerializeField]
    private PlayerCombatNetworkController _combatController;

    [SerializeField]
    private PlayerExtractionController _extractionController;

    [SerializeField]
    private PlayerExtractionProgressController _extractionProgressController;

    [SerializeField]
    private PlayerLootTransferNetworkController _lootTransferController;

    [SerializeField]
    private PlayerLootDropNetworkController _lootDropController;

    [SerializeField]
    private PlayerConsumableNetworkController _consumableController;

    [SerializeField]
    private PlayerWeaponEquipmentNetworkController _weaponEquipmentController;

    [SerializeField] private PlayerMovementNetworkController _movementController;
    [SerializeField] private EmpowerNetworkEffect _empowerEffect;
    [SerializeField] private PurificationNetworkEffect _purificationEffect;
    [SerializeField] private PlayerImmobilizationNetworkEffect _immobilizationEffect;

    [Header("Camera Shake")]
    [SerializeField]
    private LocalPlayerCameraShakeBinder _cameraShakeBinder;

    [SerializeField]
    private CameraShakeConfig _cameraShakeConfig;

    private bool _isBound;
    private bool _missingJoinContextReported;
    private LocalInputContext _inputContext;
    private LocalPlayerJoinContext _joinContext;
    private NetworkRunner _boundRunner;
    private ExtractionSanctuaryAssignmentService _assignmentService;
    private EntityRegistry _entityRegistry;
    private RaidAvatarParticipantLink _participantLink;
    private QuickSlotController _quickSlots;
    private PlayerLootSplitNetworkController _lootSplitController;
    private bool _missingQuickSlotDependenciesReported;

    // Resolved from the HUD instead of serialized: the HUD is nested in NetworkPlayer.prefab, whose references are not extended for it.
    private SocketAltarPresenter _socketAltarPresenter;
    private bool _missingSocketAltarPresenterReported;

    private void Awake()
    {
        _participantLink = GetComponent<RaidAvatarParticipantLink>();
        _lootSplitController = GetComponent<PlayerLootSplitNetworkController>();
    }

    public override void Spawned()
    {
        if (!ShouldOwnLocalHud())
        {
            SetHudActive(false);
            return;
        }

        BindLocalHud();
    }

    public void TryBindAsLocalPlayer()
    {
        if (!ShouldOwnLocalHud())
        {
            return;
        }
        BindLocalHud();
    }

    private void OnEnable()
    {
        if (Object != null && Object.IsValid && ShouldOwnLocalHud())
        {
            BindLocalHud();
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        UnbindLocalHud();
    }

    public override void Render()
    {
        if (!ShouldOwnLocalHud())
        {
            if (_isBound)
            {
                UnbindLocalHud();
            }

            return;
        }

        if (!_isBound)
        {
            // CurrentAvatarId is assigned after runner.Spawn returns and can also
            // arrive after this avatar on a remote peer.
            BindLocalHud();
        }
    }

    private void OnDisable()
    {
        UnbindLocalHud();
    }

    private void OnDestroy()
    {
        UnbindLocalHud();
    }

    private void BindLocalHud()
    {
        if (_isBound)
        {
            return;
        }

        if (_hudRoot == null || _interactionPresenter == null || _lootPresenter == null ||
            _inventoryPresenter == null || _raidHudPresenter == null || _teammateHudPresenter == null ||
            _combatFeedbackPresenter == null || _abilityHudPresenter == null ||
            _abilityController == null || _manaController == null ||
            _candidateSource == null || _interactionController == null || _lootReceiver == null ||
            _lootTransferController == null || _lootDropController == null || _lootSplitController == null || _consumableController == null ||
            _weaponEquipmentController == null ||
            _playerCharacter == null || _staminaController == null ||
            _combatController == null || _extractionController == null)
        {
            Debug.LogError($"{nameof(LocalPlayerHudBinder)} has missing HUD dependencies.", this);
            SetHudActive(false);
            return;
        }

        _boundRunner = Runner;
        if (_boundRunner == null)
        {
            Debug.LogError($"{nameof(LocalPlayerHudBinder)} has no active runner.", this);
            ClearRunnerReferences();
            SetHudActive(false);
            return;
        }

        _assignmentService = _boundRunner.GetComponent<ExtractionSanctuaryAssignmentService>();
        _entityRegistry = _boundRunner.GetComponent<EntityRegistry>();

        _inputContext = _boundRunner.GetComponent<LocalInputContext>();
        if (_inputContext == null)
        {
            Debug.LogError($"{nameof(LocalPlayerHudBinder)} could not resolve {nameof(LocalInputContext)}.", this);
            ClearRunnerReferences();
            SetHudActive(false);
            return;
        }

        TryCacheJoinContext();
        SetHudActive(true);
        _interactionPresenter.Bind(_candidateSource, _interactionController, Runner);
        if (_socketAltarPresenter == null && _hudRoot != null)
        {
            _socketAltarPresenter = _hudRoot.GetComponentInChildren<SocketAltarPresenter>(true);
            if (_socketAltarPresenter == null && !_missingSocketAltarPresenterReported)
            {
                // Without it the Dungeon socket Altar can be reached but never opens its panel.
                _missingSocketAltarPresenterReported = true;
                Debug.LogError(
                    $"{nameof(LocalPlayerHudBinder)} found no {nameof(SocketAltarPresenter)} in its HUD: the socket Altar panel is unavailable.",
                    this);
            }
        }
        _lootPresenter.Bind(_lootReceiver);
        _raidHudPresenter.Bind(
            _playerCharacter,
            _staminaController,
            _manaController,
            _combatController,
            _weaponEquipmentController,
            _extractionController,
            _extractionProgressController,
            _assignmentService,
            _entityRegistry);
        _raidHudPresenter.BindStatusFeedback(_empowerEffect, _purificationEffect, _immobilizationEffect,
            _movementController, _consumableController);
        _raidHudPresenter.BindDislodgeFeedback(_lootDropController);
        _abilityHudPresenter.Bind(_abilityController, _manaController, _staminaController);
        BindTeammateHud();
        if (_downedHudPresenter != null)
        {
            _downedHudPresenter.Bind(_playerCharacter, _teammateHudPresenter);
        }
        if (_downedPostProcessPresenter != null)
        {
            _downedPostProcessPresenter.Bind(_playerCharacter);
        }
        if (_screenDamagePresenter != null)
        {
            _screenDamagePresenter.Bind(_playerCharacter);
        }
        if (_raidMinimapPresenter != null)
        {
            _raidMinimapPresenter.Bind(
                _boundRunner,
                Object,
                transform,
                _extractionController,
                _assignmentService,
                _entityRegistry,
                _extractionProgressController);
        }
        if (_dungeonPressureHudPresenter != null)
        {
            _dungeonPressureHudPresenter.Bind(
                _boundRunner,
                _boundRunner.GetComponent<NetworkSpawnManager>());
        }
        _combatFeedbackPresenter.Bind(_combatController, _playerCharacter);

        if (_cameraShakeBinder != null)
        {
            _cameraShakeBinder.Bind(_cameraShakeConfig, _entityRegistry);
        }

        if (_missionTrackerPresenter == null)
        {
            _missionTrackerPresenter = GetComponentInChildren<RaidMissionTrackerPresenter>(true);
        }
        if (_missionTrackerPresenter != null)
        {
            var stashContext = FindAnyObjectByType<ApplicationStashContext>();
            if (stashContext != null && stashContext.Store != null)
            {
                _missionTrackerPresenter.Bind(stashContext.Store, stashContext.Store.MissionCatalog);
            }
        }

        _inputContext.ReaderChanged += OnInputReaderChanged;
        _isBound = true;

        OnInputReaderChanged(_inputContext.Reader);
    }

    private void UnbindLocalHud()
    {
        if (_socketAltarPresenter != null)
        {
            _socketAltarPresenter.Unbind();
        }

        if (_interactionPresenter != null)
        {
            _interactionPresenter.Unbind();
        }

        if (_missionTrackerPresenter != null)
        {
            _missionTrackerPresenter.Unbind();
        }

        if (_lootPresenter != null)
        {
            _lootPresenter.Unbind();
        }

        if (_raidHudPresenter != null)
        {
            _raidHudPresenter.Unbind();
        }

        if (_abilityHudPresenter != null)
        {
            _abilityHudPresenter.Unbind();
        }

        if (_downedHudPresenter != null)
        {
            _downedHudPresenter.Unbind();
        }

        if (_downedPostProcessPresenter != null)
        {
            _downedPostProcessPresenter.Unbind();
        }
        if (_screenDamagePresenter != null)
        {
            _screenDamagePresenter.Unbind();
        }

        if (_teammateHudPresenter != null)
        {
            _teammateHudPresenter.Unbind();
        }

        if (_raidMinimapPresenter != null)
        {
            _raidMinimapPresenter.Unbind();
        }

        if (_dungeonPressureHudPresenter != null)
        {
            _dungeonPressureHudPresenter.Unbind();
        }

        if (_combatFeedbackPresenter != null)
        {
            _combatFeedbackPresenter.Unbind();
        }

        if (_cameraShakeBinder != null)
        {
            _cameraShakeBinder.Unbind();
        }

        if (_inputContext != null)
        {
            _inputContext.ReaderChanged -= OnInputReaderChanged;
            _inputContext = null;
        }

        if (_inventoryPresenter != null)
        {
            _inventoryPresenter.Unbind();
        }

        DisposeQuickSlots();

        if (_menuPresenter != null)
        {
            _menuPresenter.Unbind();
        }

        if (_missionTrackerPresenter != null)
        {
            _missionTrackerPresenter.Unbind();
        }
        _isBound = false;
        _missingQuickSlotDependenciesReported = false;
        _missingJoinContextReported = false;
        ClearRunnerReferences();
        SetHudActive(false);
    }

    private void OnInputReaderChanged(PlayerInputReader inputReader)
    {
        _raidHudPresenter?.SetFeedbackInputReader(inputReader);
        if (!_isBound || _inventoryPresenter == null)
        {
            return;
        }

        if (_joinContext == null)
        {
            TryCacheJoinContext();
        }

        _inventoryPresenter.Unbind();
        DisposeQuickSlots();
        if (_menuPresenter != null)
        {
            _menuPresenter.Unbind();
        }

        if (_socketAltarPresenter != null)
        {
            _socketAltarPresenter.Unbind();
        }

        if (inputReader != null)
        {
            _quickSlots = CreateQuickSlots();
            if (_quickSlots != null && _quickSlotHudPresenter != null)
            {
                _quickSlotHudPresenter.Bind(_quickSlots, _consumableController, inputReader, _playerCharacter);
            }

            _inventoryPresenter.Bind(
                _lootReceiver,
                inputReader,
                _interactionController,
                _lootTransferController,
                _lootDropController,
                _consumableController,
                _weaponEquipmentController,
                Runner,
                transform,
                _quickSlots,
                _lootSplitController,
                _raidHudPresenter.ShowRejectionNotice);

            if (_menuPresenter != null)
            {
                _menuPresenter.Bind(
                    _playerCharacter,
                    inputReader,
                    _inventoryPresenter,
                    Runner);
            }

            // After the interaction presenter (bound with the HUD): both handle the same interaction event and this one must run last.
            // Its messages go through the Raid HUD notice (non-blocking, unscaled time), the same channel the quick slot rejections use.
            if (_socketAltarPresenter != null)
            {
                _socketAltarPresenter.Bind(
                    Runner,
                    Object,
                    _lootReceiver,
                    _weaponEquipmentController,
                    _interactionController,
                    _playerCharacter,
                    inputReader,
                    _raidHudPresenter.ShowNotice,
                    _raidHudPresenter.ShowRejectionNotice);
            }
        }
    }

    private QuickSlotController CreateQuickSlots()
    {
        ProfileId profileId = _joinContext != null ? _joinContext.JoinData.ProfileId : default;
        ApplicationStashContext profileContext = FindAnyObjectByType<ApplicationStashContext>();
        if (_quickSlotHudPresenter == null || profileContext == null || !profileContext.IsAvailable ||
            !profileId.IsValid || profileContext.ProfileId != profileId)
        {
            if (!_missingQuickSlotDependenciesReported)
            {
                _missingQuickSlotDependenciesReported = true;
                Debug.LogError(
                    $"{nameof(LocalPlayerHudBinder)} could not bind Quick Slots: the HUD presenter or the matching local profile is missing.",
                    this);
            }

            return null;
        }

        return new QuickSlotController(profileContext.Store, _lootReceiver);
    }

    private void DisposeQuickSlots()
    {
        if (_quickSlotHudPresenter != null)
        {
            _quickSlotHudPresenter.Unbind();
        }

        _quickSlots?.Dispose();
        _quickSlots = null;
    }

    private void TryCacheJoinContext()
    {
        if (_joinContext != null || _boundRunner == null)
        {
            return;
        }

        _joinContext = _boundRunner.GetComponent<LocalPlayerJoinContext>();
        if (_joinContext == null && !_missingJoinContextReported)
        {
            Debug.LogError(
                $"{nameof(LocalPlayerHudBinder)} could not resolve {nameof(LocalPlayerJoinContext)}. Class presentation will remain unavailable.",
                this);
            _missingJoinContextReported = true;
        }
    }

    private void BindTeammateHud()
    {
        _teammateHudPresenter.Unbind();
        if (_participantLink == null ||
            !_participantLink.TryResolveParticipant(out NetworkRaidParticipant localParticipant))
        {
            return;
        }

        NetworkSpawnManager spawnManager = _boundRunner.GetComponent<NetworkSpawnManager>();
        if (spawnManager == null ||
            !spawnManager.TryGetRaidInitialAffiliations(
                out RaidInitialAffiliationSnapshot affiliations))
        {
            return;
        }

        _teammateHudPresenter.Bind(_boundRunner, localParticipant, affiliations);
    }

    private void ClearRunnerReferences()
    {
        _joinContext = null;
        _boundRunner = null;
        _assignmentService = null;
        _entityRegistry = null;
    }

    private void SetHudActive(bool active)
    {
        if (_hudRoot != null && _hudRoot.activeSelf != active)
        {
            _hudRoot.SetActive(active);
        }
    }

    private bool ShouldOwnLocalHud()
    {
        if (_participantLink == null)
        {
            return HasInputAuthority;
        }

        if (!_participantLink.TryResolveParticipant(out NetworkRaidParticipant participant) ||
            !participant.HasInputAuthority)
        {
            return false;
        }

        if (ShouldRetainTerminalHud(
                participant.State,
                participant.FinalizationCause))
        {
            return true;
        }

        return HasInputAuthority &&
            participant.TryResolveCurrentAvatar(out NetworkObject avatar) && avatar == Object;
    }

    internal static bool ShouldRetainTerminalHud(
        RaidParticipantState state,
        ExpeditionProgressionFinalizationCause finalizationCause) =>
        state == RaidParticipantState.Defeated ||
        (state == RaidParticipantState.Aborted &&
         finalizationCause ==
            ExpeditionProgressionFinalizationCause.VoluntaryAbandonConfirmed);
}
