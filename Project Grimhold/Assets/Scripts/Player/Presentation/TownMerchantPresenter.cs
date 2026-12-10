using System;
using Fusion;
using UnityEngine;

/// <summary>
/// Presents the local merchant shop after a confirmed interaction with a Town Merchant NPC.
/// Only Input Authority creates the Canvas and manages input. Each open session owns one
/// <see cref="TownMerchantTradeSession"/> (draft, preview, confirmation and outcome) and forwards
/// its view model to <see cref="MerchantShopUI"/>. Confirmed-profile dependencies are supplied by
/// the Town profile composition through <see cref="BindProfile"/>.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(PlayerInteractionNetworkController))]
public sealed class TownMerchantPresenter : NetworkBehaviour
{
    // Unlocks the draft only; accepted reservations are released by outcome reports, never by time.
    private const double SubmissionTimeoutSeconds = 35d;

    [SerializeField]
    private GameObject _merchantShopPrefab;

    [SerializeField]
    private PlayerInteractionNetworkController _interactionController;
    [SerializeField] private DialoguePresenter _dialoguePresenter;

    private TownMerchantView _view;
    private NetworkObject _openNpc;
    private IDisposable _inputSuppression;
    private PlayerInputReader _inputReader;
    private TownMerchantProfileSource _profile;
    private TownMerchantTradeSession _session;
    private TownUpgradeSession _upgrade;
    private TownUpgradePresentation _upgradePresentation;
    private TownGemFusionSession _gemFusion;
    private TownGemPieceOperationSession _gemPieces;
    private TownGemImbueSession _gemImbue;
    private TownGemOperationsPresentation _gemPresentation;

    /// <summary>Supplies the confirmed local profile. Rebinding closes any open session.</summary>
    public void BindProfile(TownMerchantProfileSource profile)
    {
        ClosePanel();
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        // The same Ready gate selects the Ready-lock dialogue instead of the shop greeting.
        SetDialogueBuildGate(profile.CanMutateBuild);
    }

    public void UnbindProfile()
    {
        ClosePanel();
        _profile = null;
        SetDialogueBuildGate(null);
    }

    private void SetDialogueBuildGate(Func<bool> canMutateBuild)
    {
        if (_dialoguePresenter != null)
        {
            _dialoguePresenter.SetBuildGate(canMutateBuild);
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

        _session?.Tick();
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
        if (!HasInputAuthority || _interactionController == null || _view != null)
        {
            return;
        }

        if (_merchantShopPrefab == null)
        {
            Debug.LogError("TownMerchantPresenter failed to bind because MerchantShopPrefab is not assigned in the Inspector.", this);
            return;
        }

        _view = TownMerchantView.Create(transform, _merchantShopPrefab);
        if (_view == null)
        {
            return;
        }

        _interactionController.InteractionResolved += OnInteractionResolved;
        if (_dialoguePresenter != null)
        {
            _dialoguePresenter.DialogueCompletedNormally += OnDialogueCompletedNormally;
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
            // Other interactions (like looting) destroy their target, so it is legitimately missing.
            return;
        }

        if (!target.TryGetBehaviour(out TownMerchantNpcInteractable _))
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
            !target.TryGetBehaviour(out TownMerchantNpcInteractable _) ||
            target.GetComponentInChildren<IDialogueTrigger>() == null)
        {
            return;
        }

        if (_view != null && _view.IsOpen)
        {
            return;
        }

        // A Ready player was told why the shop is closed; the dialogue ended instead of opening it.
        bool buildLocked = _profile?.CanMutateBuild != null && !_profile.CanMutateBuild();
        if (_view != null && !buildLocked)
        {
            OpenForTarget(target);
            if (_view.IsOpen)
            {
                return;
            }
        }

        target.GetComponentInChildren<TownNpcDirectionalView>()?.RestoreInitialFacing();
    }

    private void OpenForTarget(NetworkObject target)
    {
        if (!target.TryGetBehaviour(out TownMerchantNetworkController merchant))
        {
            Debug.LogError("Merchant NPC is missing TownMerchantNetworkController.", target);
            return;
        }

        if (_profile == null || _view.ShopUI == null)
        {
            Debug.LogWarning("Merchant is unavailable because the local profile is not bound.", this);
            return;
        }

        OpenSession(merchant, target);
    }

    private void OpenSession(TownMerchantNetworkController merchant, NetworkObject npc)
    {
        TownMerchantProfileSource profile = _profile;
        MerchantShopUI shopUI = _view.ShopUI;

        _session = new TownMerchantTradeSession(
            profile.ProfileId,
            merchant,
            profile.ShopTransactionService,
            profile.Inventory,
            () => profile.Currency.GetCurrency(profile.ProfileId),
            shopUI.Present,
            () => Time.unscaledTimeAsDouble,
            SubmissionTimeoutSeconds,
            buybackLedger: profile.BuybackLedger,
            buybackService: profile.BuybackService,
            // Trades also wait for an upgrade or a gem operation in flight; all share the confirmed profile.
            canMutateBuild: () => (profile.CanMutateBuild?.Invoke() ?? true) && _upgrade?.IsPending != true &&
                _gemFusion?.IsPending != true && _gemPieces?.IsPending != true && _gemImbue?.IsPending != true,
            // The Arcanist's gem offers come from the backend shop state, not from the Fusion merchant stock (TASK-350).
            gemOffers: merchant.MerchantType == TownMerchantType.Arcanist ? MerchantGemOfferSource.CreateRemote() : null,
            // The General merchant's weekly stock per player (Rune Fragment, utilities) comes from the backend shop state too (TASK-365).
            stockOffers: merchant.MerchantType == TownMerchantType.General ? MerchantStockOfferSource.CreateRemote() : null);
        _session.TradeCompleted += shopUI.PresentResult;
        _session.TradeCompleted += result =>
        {
            if (result == MerchantTransactionResult.Success)
            {
                TownMissionProgressReporter.TryReportTownActivity(
                    profile.Store,
                    TownMissionActivityTargets.Trade,
                    $"trade:{System.Guid.NewGuid():N}");
            }
        };
        shopUI.Bind(_session);
        shopUI.RejectionConfirmed += PresentRejection;

        if (merchant.MerchantType != TownMerchantType.General && profile.SupportsUpgrades)
        {
            TownMerchantTradeSession trade = _session;
            _upgrade = new TownUpgradeSession(profile.Store, profile.TransferCoordinator, profile.LootCatalog,
                merchant.MerchantType, profile.CanMutateBuild,
                () => trade.IsSubmissionInFlight || _gemFusion?.IsPending == true || _gemPieces?.IsPending == true ||
                    _gemImbue?.IsPending == true);
            _upgradePresentation = new TownUpgradePresentation(_upgrade, profile.LootCatalog);
            _upgrade.ConfirmedRejection += PresentRejection;

            // Gemas tab: Arcanist fusion and extraction (TASK-347), Blacksmith gem removal and imbuing (TASK-348); no other merchant shows it.
            if (MerchantGemTabPolicy.HasTab(merchant.MerchantType))
            {
                Func<bool> blocked = () => trade.IsSubmissionInFlight || _upgrade?.IsPending == true;
                if (merchant.MerchantType == TownMerchantType.Arcanist)
                    _gemFusion = new TownGemFusionSession(profile.Store, profile.TransferCoordinator, profile.CanMutateBuild, blocked);
                _gemPieces = new TownGemPieceOperationSession(profile.Store, profile.TransferCoordinator, profile.LootCatalog,
                    merchant.MerchantType, profile.CanMutateBuild, blocked);
                if (merchant.MerchantType == TownMerchantType.Blacksmith)
                    _gemImbue = new TownGemImbueSession(profile.Store, profile.TransferCoordinator, profile.LootCatalog,
                        profile.CanMutateBuild, blocked);
                _gemPresentation = new TownGemOperationsPresentation(merchant.MerchantType, _gemFusion, _gemPieces, profile.LootCatalog,
                    _gemImbue);
                if (_gemFusion != null) _gemFusion.ConfirmedRejection += PresentRejection;
                _gemPieces.ConfirmedRejection += PresentRejection;
                if (_gemImbue != null) _gemImbue.ConfirmedRejection += PresentRejection;
            }
        }
        shopUI.BindUpgrades(_upgradePresentation);
        shopUI.BindGems(_gemPresentation);
        shopUI.OnCloseRequested.AddListener(ClosePanelFromUI);

        _openNpc = npc;
        _view.Open();
        if (_view.IsOpen)
        {
            npc.GetComponentInChildren<TownNpcDirectionalView>()?.FaceTarget(transform.position);
        }
        AcquireInputSuppression();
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
        if (_view == null || !_view.IsOpen)
        {
            return false;
        }

        // A rejection popup closes first and consumes the press; the panel behind it stays open.
        if (TryCloseRejectionPopup())
        {
            return true;
        }

        ClosePanel();
        return true;
    }

    private void ClosePanelFromInteraction()
    {
        if (_view == null || !_view.IsOpen || TryCloseRejectionPopup())
        {
            return;
        }

        ClosePanel();
    }

    private void PresentRejection(MerchantRejectionNotice notice)
    {
        if (_view == null || !_view.IsOpen || _view.ShopUI == null)
        {
            return; // The panel closed while the request was in flight: there is nothing left to warn on.
        }

        MerchantRejectionPopupView popup = _view.ShopUI.RejectionPopup;
        if (popup == null)
        {
            Debug.LogError("The merchant shell has no rejection popup assigned; the rejection stays on the inline line only.", this);
            return;
        }

        popup.Present(notice.Title, notice.Body);
    }

    private bool TryCloseRejectionPopup()
    {
        MerchantRejectionPopupView popup = _view != null && _view.ShopUI != null ? _view.ShopUI.RejectionPopup : null;
        if (popup == null || !popup.IsOpen)
        {
            return false;
        }

        popup.Hide();
        return true;
    }

    private void ClosePanelFromUI()
    {
        ClosePanel();
    }

    /// <summary>Closing discards the draft; the confirmed profile is unchanged by construction.</summary>
    private void ClosePanel()
    {
        _session?.Dispose();
        _session = null;
        _upgradePresentation?.Dispose();
        _upgradePresentation = null;
        _upgrade?.Dispose();
        _upgrade = null;
        _gemPresentation?.Dispose();
        _gemPresentation = null;
        _gemFusion?.Dispose();
        _gemFusion = null;
        _gemPieces?.Dispose();
        _gemPieces = null;
        _gemImbue?.Dispose();
        _gemImbue = null;

        if (_view != null && _view.ShopUI != null)
        {
            _view.ShopUI.OnCloseRequested.RemoveListener(ClosePanelFromUI);
            _view.ShopUI.RejectionConfirmed -= PresentRejection;
            _view.ShopUI.Unbind();
        }

        _view?.Close();
        if (_openNpc != null)
        {
            _openNpc.GetComponentInChildren<TownNpcDirectionalView>()?.RestoreInitialFacing();
        }
        _openNpc = null;
        ReleaseInputSuppression();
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

        ClosePanel();

        if (_view != null)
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

#if UNITY_EDITOR
    private void OnValidate()
    {
        CacheDependencies();
    }
#endif
}
