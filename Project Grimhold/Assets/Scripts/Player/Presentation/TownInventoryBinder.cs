using Fusion;
using UnityEngine;

/// <summary>
/// Owns the local Town lifecycle that connects the shared inventory screen to the
/// confirmed application-level Loadout, and supplies the same confirmed-profile reads to the
/// local merchant and Ability Vendor presenters. It never owns or replicates inventory state.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownInventoryBinder : NetworkBehaviour
{
    [SerializeField]
    private RaidInventoryPresenter _inventoryPresenter;

    [SerializeField]
    private LootDefinitionCatalog _lootCatalog;

    [SerializeField]
    private TownMerchantPresenter _merchantPresenter;

    [SerializeField]
    private TownAbilityVendorPresenter _abilityVendorPresenter;

    [SerializeField]
    private TownMissionGuildPresenter _missionGuildPresenter;

    [SerializeField]
    private TownNarrativeChainPresenter _narrativeChainPresenter;

    [SerializeField]
    private TownPlayerMenuPresenter _menuPresenter;

    [SerializeField]
    private TownOptionsPresenter _optionsPresenter;

    [SerializeField]
    private TownAbilitiesPresenter _abilitiesPresenter;

    [SerializeField]
    private TownTrainerPresenter _trainerPresenter;

    private ApplicationStashContext _profileContext;
    private LocalInputContext _inputContext;
    private LocalLoadoutInventoryReadSource _inventorySource;
    private TownEquipmentMutationEndpoint _equipmentEndpoint;
    private QuickSlotController _quickSlots;
    private TownRaidPreparationDirectory _preparationDirectory;
    private ProfileId _localProfileId;
    private bool _isLifecycleBound;
    private bool _missingDependenciesReported;

    public override void Spawned()
    {
        TryBindLifecycle();
    }

    private void OnEnable()
    {
        if (Object != null && Object.IsValid)
        {
            TryBindLifecycle();
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        Cleanup();
    }

    private void OnDisable()
    {
        Cleanup();
    }

    private void OnDestroy()
    {
        Cleanup();
    }

    private void TryBindLifecycle()
    {
        if (_isLifecycleBound || Object == null || !Object.IsValid || !HasInputAuthority)
        {
            return;
        }

        LocalPlayerJoinContext joinContext = Runner != null
            ? Runner.GetComponent<LocalPlayerJoinContext>()
            : null;
        ProfileId localProfileId = joinContext != null
            ? joinContext.JoinData.ProfileId
            : default;

        _profileContext = FindAnyObjectByType<ApplicationStashContext>();
        _preparationDirectory = FindAnyObjectByType<TownRaidPreparationDirectory>();
        _inputContext = Runner != null ? Runner.GetComponent<LocalInputContext>() : null;
        if (_inventoryPresenter == null || _profileContext == null || !_profileContext.IsAvailable ||
            _profileContext.LoadoutService == null || _inputContext == null || _lootCatalog == null ||
            !localProfileId.IsValid || _profileContext.ProfileId != localProfileId)
        {
            ReportMissingDependencies();
            ClearReferences();
            return;
        }

        _localProfileId = localProfileId;
        _inventorySource = new LocalLoadoutInventoryReadSource(_profileContext, localProfileId);
        _equipmentEndpoint = new TownEquipmentMutationEndpoint(
            _profileContext.LoadoutService,
            localProfileId,
            _lootCatalog,
            CanMutateEquipment,
            SyncPreparedEquipmentAsync);
        _quickSlots = new QuickSlotController(
            _profileContext.Store,
            _inventorySource);
        _inputContext.ReaderChanged += OnInputReaderChanged;
        _isLifecycleBound = true;
        OnInputReaderChanged(_inputContext.Reader);
        if (_missionGuildPresenter == null)
        {
            _missionGuildPresenter = GetComponent<TownMissionGuildPresenter>();
        }
        if (_narrativeChainPresenter == null)
        {
            _narrativeChainPresenter = GetComponent<TownNarrativeChainPresenter>();
        }
        BindMerchantProfile();
        BindAbilityVendorProfile();
        BindMissionGuildProfile();
        BindNarrativeChainProfile();
        BindTrainerProfile();
    }

    private void BindMerchantProfile()
    {
        if (_merchantPresenter == null)
        {
            return;
        }

        if (_profileContext.CurrencyService == null || _profileContext.ShopTransactionService == null)
        {
            Debug.LogError($"{nameof(TownInventoryBinder)} could not bind the merchant: the profile has no Currency or shop service.", this);
            return;
        }

        _merchantPresenter.BindProfile(new TownMerchantProfileSource(
            _localProfileId,
            _inventorySource,
            _profileContext.CurrencyService,
            _profileContext.ShopTransactionService,
            _profileContext.BuybackLedger,
            _profileContext.BuybackService,
            CanMutateEquipment,
            _profileContext.Store,
            _profileContext.GetTransferCoordinator(),
            _lootCatalog));
    }

    private void BindAbilityVendorProfile()
    {
        if (_abilityVendorPresenter == null)
        {
            return;
        }

        if (_profileContext.Store == null)
        {
            Debug.LogError($"{nameof(TownInventoryBinder)} could not bind the ability vendor: the profile has no store.", this);
            return;
        }

        _abilityVendorPresenter.BindProfile(_profileContext.Store, _profileContext.AbilityPurchaseService);
    }

    private void BindMissionGuildProfile()
    {
        if (_missionGuildPresenter == null)
        {
            return;
        }

        if (_profileContext.Store == null)
        {
            Debug.LogError($"{nameof(TownInventoryBinder)} could not bind the mission guild: the profile has no store.", this);
            return;
        }

        _missionGuildPresenter.BindProfile(_profileContext.Store);
    }

    private void BindNarrativeChainProfile()
    {
        if (_narrativeChainPresenter == null)
        {
            return;
        }

        if (_profileContext.Store == null)
        {
            Debug.LogError($"{nameof(TownInventoryBinder)} could not bind narrative chains: the profile has no store.", this);
            return;
        }

        _narrativeChainPresenter.BindProfile(_profileContext.Store, _profileContext.MissionClaimService);
    }

    private void OnInputReaderChanged(PlayerInputReader inputReader)
    {
        if (!_isLifecycleBound || _inventoryPresenter == null)
        {
            return;
        }

        _menuPresenter?.UnregisterTab(TownMenuTabIds.Inventory);
        _optionsPresenter?.Unregister();
        _abilitiesPresenter?.Unregister();
        _inventoryPresenter.Unbind();
        if (inputReader == null)
        {
            _menuPresenter?.Unbind();
            return;
        }

        bool hosted = _menuPresenter != null;
        _inventoryPresenter.BindTown(
            _inventorySource,
            _inventorySource,
            _equipmentEndpoint,
            inputReader,
            hosted,
            _quickSlots,
            _profileContext.GetTransferCoordinator(),
            CanSortInventory,
            _inventorySource.ReadConfirmedAttributes,
            new TownGemInstallSession(_profileContext.Store, _profileContext.GetTransferCoordinator(), _lootCatalog));
        if (hosted)
        {
            _menuPresenter.RegisterTab(new TownMenuTabRegistration(
                TownMenuTabIds.Inventory,
                TownPlayerMenuLabels.For(TownMenuTabIds.Inventory),
                _inventoryPresenter.HostedContentRoot,
                _inventoryPresenter.ShowHosted,
                _inventoryPresenter.HideHosted));
            _abilitiesPresenter?.Register(_menuPresenter, _profileContext, CanMutateEquipment);
            _optionsPresenter?.Register(_menuPresenter);
            Transform uiParent = _inventoryPresenter.transform.parent != null
                ? _inventoryPresenter.transform.parent
                : _inventoryPresenter.transform;
            _menuPresenter.Bind(inputReader, uiParent);
        }
    }

    private bool CanSortInventory() =>
        _profileContext != null && _profileContext.IsAvailable &&
        _profileContext.Store.PendingReservation == null;

    private bool CanMutateEquipment() =>
        TownEquipmentMutationGate.CanMutate(_preparationDirectory, _localProfileId);

    private async void SyncPreparedEquipmentAsync()
    {
        // A training acknowledgement already includes authoritative equipment and revision.
        if (_equipmentEndpoint != null && _equipmentEndpoint.IsTrainingWeaponRequestInFlight) return;
        if (_profileContext != null && _profileContext.TryGetComponent<RemoteInventoryService>(out var remoteInventory))
        {
            _profileContext.TryGetComponent<ProfileReconciliationService>(out var reconciliationService);
            PreparedEquipmentLoadout prepared = _profileContext.LoadoutService.GetPreparedEquipment(_localProfileId);
            
            var (success, error) = await RemoteOperationPolicy.ExecuteWithReconciliationAsync(
                () => remoteInventory.UpdatePreparedEquipmentAsync(prepared),
                async () => reconciliationService != null && await reconciliationService.ReconcileAsync()
            );
            
            if (!success)
            {
                Debug.LogWarning($"[{nameof(TownInventoryBinder)}] Remote prepared equipment sync failed: {error.message}");
            }
        }
    }

    private void Cleanup()
    {
        if (_inputContext != null)
        {
            _inputContext.ReaderChanged -= OnInputReaderChanged;
        }

        _menuPresenter?.UnregisterTab(TownMenuTabIds.Inventory);
        _optionsPresenter?.Unregister();
        _abilitiesPresenter?.Unregister();
        _menuPresenter?.Unbind();
        _inventoryPresenter?.Unbind();
        if (_merchantPresenter != null)
        {
            _merchantPresenter.UnbindProfile();
        }

        if (_abilityVendorPresenter != null)
        {
            _abilityVendorPresenter.UnbindProfile();
        }

        if (_missionGuildPresenter != null)
        {
            _missionGuildPresenter.UnbindProfile();
        }

        _quickSlots?.Dispose();
        _quickSlots = null;
        _inventorySource?.Dispose();
        _inventorySource = null;
        _equipmentEndpoint = null;
        _localProfileId = default;
        _isLifecycleBound = false;
        ClearReferences();
    }

    private void ClearReferences()
    {
        _profileContext = null;
        _inputContext = null;
        _preparationDirectory = null;
    }

    private void ReportMissingDependencies()
    {
        if (_missingDependenciesReported)
        {
            return;
        }

        _missingDependenciesReported = true;
        Debug.LogError(
            $"{nameof(TownInventoryBinder)} could not bind the local persistent Loadout or input context.",
            this);
    }

    private void BindTrainerProfile()
    {
        if (_trainerPresenter == null)
        {
            Debug.LogError($"{nameof(TownInventoryBinder)} requires a serialized trainer presenter.", this);
            return;
        }

        var config = Grimhold.Backend.BackendConfigurationProvider.Resolve();
        if (config != null && _profileContext.TryGetComponent<RemoteInventoryService>(out var remoteInventory))
        {
            _profileContext.TryGetComponent<ProfileReconciliationService>(out var reconciliation);
            _equipmentEndpoint.BindTrainingBackend(_profileContext.Store, remoteInventory.MutationGate, request =>
                Grimhold.Backend.InventoryClient.RequestTrainingWeaponAsync(config,
                    ApplicationAuthContext.Instance?.Token, request),
                async () => reconciliation != null && await reconciliation.ReconcileAsync());
        }
        _trainerPresenter.BindEndpoint(_equipmentEndpoint, _profileContext.Store, _lootCatalog);
    }
}