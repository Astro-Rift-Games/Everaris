#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Fusion;
using Grimhold.Backend;
using NUnit.Framework;
using Tests.PlayMode;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Assert = NUnit.Framework.Assert;

/// <summary>
/// The Town rejection popup in the real merchant shell: the real player prefab's <see cref="TownMerchantPresenter"/> opens the real
/// shop on the real merchant NPC, a confirmed rejection raises the popup, and the real <see cref="PlayerInputReader"/> close and
/// interact handlers close only the popup while it is open.
/// </summary>
public sealed class TownMerchantRejectionPopupPlayModeTests
{
    private const string SocialPlayerPrefabGuid = "b58bec13d63beb74ca61349f7d983c36";
    private const string MerchantPrefabGuid = "2b48446013b1f154b878ae1793dab811";
    private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
    private static readonly Vector3 PlayerPosition = new Vector3(2f, 0f, 0f);

    private NetworkRunner _runner;
    private PlayModeMerchantComposition _profile;
    private NetworkObject _player;
    private NetworkObject _merchantObject;
    private TownMerchantPresenter _merchantPresenter;
    private GameObject _readerObject;
    private PlayerInputReader _reader;
    private GameObject _upgradeServices;
    private GameObject _eventSystem;
    private UpgradeRemote _remote;
    private int _interactionSequence;
    private int _menuToggles;

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        if (_runner != null && _runner.IsRunning)
        {
            var shutdown = _runner.Shutdown();
            while (!shutdown.IsCompleted) yield return null;
        }
        if (_runner != null) UnityEngine.Object.DestroyImmediate(_runner.gameObject);
        if (_readerObject != null) UnityEngine.Object.DestroyImmediate(_readerObject);
        if (_upgradeServices != null) UnityEngine.Object.DestroyImmediate(_upgradeServices);
        if (_eventSystem != null) UnityEngine.Object.DestroyImmediate(_eventSystem);
        _profile?.Dispose();
        _profile = null;
    }

    [UnityTest]
    public IEnumerator ARejectedTrade_OpensThePopup_AndEntendidoClosesOnlyIt()
    {
        yield return Start();
        yield return OpenShop();
        MerchantShopUI shop = Shop();
        MerchantRejectionPopupView popup = shop.RejectionPopup;
        Assert.That(popup, Is.Not.Null, "The shell hosts the popup.");
        Assert.That(popup.IsOpen, Is.False);

        shop.PresentResult(MerchantTransactionResult.RejectedByProfile);

        Assert.That(popup.IsOpen, Is.True);
        Assert.That(popup.TitleText, Is.EqualTo("No se pudo completar la transacción"));
        Assert.That(popup.BodyText, Is.EqualTo("La transacción no se pudo aplicar. Comprueba que tienes Oro, objetos y espacio suficientes y confirma de nuevo."));
        Assert.That(EventSystemSelection(), Is.SameAs(AcknowledgeButton(popup).gameObject), "Focus goes to the only button.");

        AcknowledgeButton(popup).onClick.Invoke();

        Assert.That(popup.IsOpen, Is.False, "Entendido closes the popup.");
        Assert.That(ShopIsOpen(), Is.True, "and nothing else: the panel stays open.");
        Assert.That(_menuToggles, Is.Zero);
    }

    [UnityTest]
    public IEnumerator ASuccessfulTrade_OpensNoPopup()
    {
        yield return Start();
        yield return OpenShop();

        Shop().PresentResult(MerchantTransactionResult.Success);

        Assert.That(Shop().RejectionPopup.IsOpen, Is.False);
    }

    [UnityTest]
    public IEnumerator TheCloseInput_WithThePopupOpen_ClosesOnlyThePopup_ThenThePanel()
    {
        yield return Start();
        yield return OpenShop();
        MerchantRejectionPopupView popup = Shop().RejectionPopup;
        Shop().PresentResult(MerchantTransactionResult.RejectedByMerchant);
        Assert.That(popup.IsOpen, Is.True);

        PressClose();

        Assert.That(popup.IsOpen, Is.False, "The first press closes the popup.");
        Assert.That(ShopIsOpen(), Is.True, "The merchant panel stays open.");
        Assert.That(_menuToggles, Is.Zero, "The press was consumed, so the Raid/Town menu does not also open.");

        PressClose();

        Assert.That(ShopIsOpen(), Is.False, "With no popup the next press closes the panel as before.");
    }

    [UnityTest]
    public IEnumerator TheInteractPress_WithThePopupOpen_ClosesOnlyThePopup()
    {
        yield return Start();
        yield return OpenShop();
        MerchantRejectionPopupView popup = Shop().RejectionPopup;
        Shop().PresentResult(MerchantTransactionResult.RejectedByProfile);

        PressInteract();

        Assert.That(popup.IsOpen, Is.False);
        Assert.That(ShopIsOpen(), Is.True, "Interact closes the popup, not the merchant panel.");

        PressInteract();

        Assert.That(ShopIsOpen(), Is.False, "With no popup Interact closes the panel as before.");
    }

    [UnityTest]
    public IEnumerator ClosingThePanel_WithThePopupOpen_HidesIt_SoItNeverSwallowsTheNextClose()
    {
        yield return Start();
        yield return OpenShop();
        MerchantShopUI shop = Shop();
        shop.PresentResult(MerchantTransactionResult.RejectedByProfile);

        shop.OnCloseRequested.Invoke();

        Assert.That(ShopIsOpen(), Is.False);
        Assert.That(shop.RejectionPopup.IsOpen, Is.False);
    }

    [UnityTest]
    public IEnumerator ABlacksmithUpgradeRejectedByTheBackend_ReachesThePopup_ButTheBeforeSendChecksDoNot()
    {
        yield return Start();
        _merchantObject.GetComponent<TownMerchantNetworkController>().MerchantType = TownMerchantType.Blacksmith;
        _merchantPresenter.BindProfile(Source(snapshot =>
        {
            snapshot.Loadout.Add(new StashItem(new LootId("RES_BLACK_IRON"), 2, 6));
            snapshot.PreparedEquipment = default(PreparedEquipmentLoadout).With(EquipmentSlot.Armor,
                new LootId("heavy_armor_breastplate"), new EquipmentInstance("123456789012345678901234"));
        }));
        yield return OpenShop();
        MerchantRejectionPopupView popup = Shop().RejectionPopup;
        TownUpgradeSession upgrade = Field<TownUpgradeSession>("_upgrade");
        Assert.That(upgrade, Is.Not.Null, "The Blacksmith opens the Mejoras session.");
        TownUpgradeTarget armor = System.Linq.Enumerable.Single(upgrade.Targets());

        Assert.That(upgrade.Select(armor, NpcUpgradeOperation.PrimaryScaling), Is.False, "a before-send rejection");
        Assert.That(popup.IsOpen, Is.False, "nothing was sent, so the inline line is enough");

        Assert.That(upgrade.Select(armor, NpcUpgradeOperation.ArmorLevel), Is.True);
        _remote.UpgradeError = "INSUFFICIENT_FUNDS";
        Task confirm = upgrade.ConfirmAsync();
        while (!confirm.IsCompleted) yield return null;

        Assert.That(popup.IsOpen, Is.True);
        Assert.That(popup.TitleText, Is.EqualTo("No se pudo mejorar la armadura"));
        Assert.That(popup.BodyText, Is.EqualTo("Oro insuficiente para esta mejora"));
    }

    [UnityTest]
    public IEnumerator AnArcanistFusionRejectedByTheBackend_ReachesThePopup()
    {
        yield return Start();
        _merchantObject.GetComponent<TownMerchantNetworkController>().MerchantType = TownMerchantType.Arcanist;
        _merchantPresenter.BindProfile(Source(snapshot =>
        {
            for (int i = 0; i < 3; i++)
            {
                Assert.That(GemInstance.TryCreate((0x10 + i).ToString("x").PadLeft(24, 'a'), GemOrigin.Town, GemType.None,
                    out GemInstance instance, out string error), Is.True, error);
                snapshot.Loadout.Add(new StashItem(new LootId("GEM_SWIFTNESS_FRAGMENT"), 1, i, null, null, null, instance));
            }
        }));
        yield return OpenShop();
        MerchantRejectionPopupView popup = Shop().RejectionPopup;
        TownGemFusionSession fusion = Field<TownGemFusionSession>("_gemFusion");
        Assert.That(fusion, Is.Not.Null, "The Arcanist opens the fusion session.");
        for (int slot = 0; slot < 3; slot++) Assert.That(fusion.Toggle(InventoryList.Loadout, slot), Is.True);
        Assert.That(fusion.Begin(), Is.True);
        Assert.That(popup.IsOpen, Is.False, "freezing the request sends nothing");

        _remote.FuseError = "GEM_FUSION_MISMATCH";
        Task confirm = fusion.ConfirmAsync();
        while (!confirm.IsCompleted) yield return null;

        Assert.That(popup.IsOpen, Is.True);
        Assert.That(popup.TitleText, Is.EqualTo("No se pudo fusionar"));
        Assert.That(popup.BodyText, Is.EqualTo("Las 3 gemas deben ser del mismo tipo y tamaño"));
    }

    // ---- composition -----------------------------------------------------------------------------------------------------

    private IEnumerator Start()
    {
        _interactionSequence = 0;
        _menuToggles = 0;
        if (UnityEngine.EventSystems.EventSystem.current == null)
            _eventSystem = new GameObject("Rejection popup event system", typeof(UnityEngine.EventSystems.EventSystem));
        var merchantPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/TownMerchantNPC.prefab");
        var owned = merchantPrefab.GetComponent<TownMerchantNetworkController>().Stock[0].Item.LootId;
        _profile = new PlayModeMerchantComposition(10000, owned, 0);
        var owner = new GameObject("Town merchant rejection popup runner");
        _runner = owner.AddComponent<NetworkRunner>();
        owner.AddComponent<EntityRegistry>();
        var inputContext = owner.AddComponent<LocalInputContext>();
        owner.AddComponent<TownSenderIdentityContext>();
        owner.AddComponent<LocalPlayerJoinContext>().Initialize(new PlayerJoinData(_profile.ProfileId));
        _readerObject = new GameObject("Rejection popup input reader");
        _reader = _readerObject.AddComponent<PlayerInputReader>();
        _reader.MenuToggleRequested += () => _menuToggles++;
        Assert.That(inputContext.TryRegister(_reader), Is.True);
        var start = _runner.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Single,
            SessionName = "merchant-rejection-popup-test-" + Guid.NewGuid().ToString("N"),
            SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
            ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
        });
        yield return WaitFor(() => start.IsCompleted, "Runner startup");
        Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

        _player = Spawn(SocialPlayerPrefabGuid, PlayerPosition);
        _runner.SetPlayerObject(_runner.LocalPlayer, _player);
        _merchantObject = Spawn(MerchantPrefabGuid, Vector3.zero);
        _merchantObject.GetComponent<TownMerchantNetworkController>().TicketVerifier = _profile;
        _merchantPresenter = _player.GetComponent<TownMerchantPresenter>();
        Assert.That(_merchantPresenter, Is.Not.Null);
        Assert.That(_player.HasInputAuthority, Is.True);

        _merchantPresenter.BindProfile(new TownMerchantProfileSource(
            _profile.ProfileId, _profile.Inventory, _profile.Currency, _profile.Shop,
            _profile.BuybackLedger, _profile.Shop, () => true));
        yield return null;
    }

    /// <summary>A profile with the Mejoras and Gemas dependencies, backed by <see cref="UpgradeRemote"/>.</summary>
    private TownMerchantProfileSource Source(Action<LocalProfileSnapshot> fill)
    {
        var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
        var repository = new InMemoryLocalProfileRepository();
        Assert.That(repository.Initialize(_profile.ProfileId, catalog), Is.True);
        LocalProfileSnapshot next = repository.Snapshot.Clone();
        next.InventorySchemaVersion = 5;
        next.RemoteRevision = 7;
        next.Currency = 500;
        fill(next);
        Assert.That(repository.TrySave(next, out string error), Is.True, error);
        var store = new LocalProfileStore(repository, _profile.ProfileId, catalog);
        _upgradeServices = new GameObject("Rejection popup upgrade services");
        var stash = _upgradeServices.AddComponent<InMemoryPlayerStashService>();
        stash.Initialize(store);
        var loadout = _upgradeServices.AddComponent<InMemoryPlayerLoadoutService>();
        loadout.Initialize(store);
        _remote = new UpgradeRemote();
        var coordinator = new StashTransferCoordinator(_profile.ProfileId, stash, loadout, _remote, new Reconciled());
        return new TownMerchantProfileSource(_profile.ProfileId, _profile.Inventory, _profile.Currency, _profile.Shop,
            _profile.BuybackLedger, _profile.Shop, () => true, store, coordinator, catalog);
    }

    private NetworkObject Spawn(string guid, Vector3 position)
    {
        var id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
        var prefab = _runner.Config.PrefabTable.Load(id, true);
        Assert.That(prefab, Is.Not.Null, "Required prefab is absent from the Fusion PrefabTable: " + guid);
        return _runner.Spawn(prefab, position, Quaternion.identity, _runner.LocalPlayer);
    }

    /// <summary>Delivers the authoritative interaction result for a successful interaction with the merchant (no dialogue on the NPC's own trigger path is needed when it has none).</summary>
    private IEnumerator OpenShop()
    {
        var controller = _player.GetComponent<PlayerInteractionNetworkController>();
        MethodInfo enqueue = typeof(PlayerInteractionNetworkController).GetMethod(
            "EnqueueInteractionResult", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(enqueue, Is.Not.Null, "The interaction result delivery seam changed.");
        var dialogue = _player.GetComponent<DialoguePresenter>();
        for (int step = 0; step < 20; step++)
        {
            enqueue.Invoke(controller, new object[]
            {
                ++_interactionSequence, unchecked((int)_merchantObject.Id.Raw), 0,
                true, true, (int)InteractionFailureReason.None, (int)LootTransferFailureReason.None
            });
            yield return null;
            if (ShopIsOpen() && !dialogue.IsDialogueActive) break;
        }
        Assert.That(ShopIsOpen(), Is.True, "The shop opened after the greeting dialogue.");
    }

    private MerchantShopUI Shop() => _player.transform.Find("MerchantShopUI").GetComponent<MerchantShopUI>();

    private bool ShopIsOpen()
    {
        Transform shop = _player.transform.Find("MerchantShopUI");
        return shop != null && UiPanelVisibility.IsVisible(shop.gameObject);
    }

    private static Button AcknowledgeButton(MerchantRejectionPopupView popup) => popup.GetComponentInChildren<Button>(true);

    private static GameObject EventSystemSelection() => UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;

    private T Field<T>(string name) where T : class =>
        (T)typeof(TownMerchantPresenter).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_merchantPresenter);

    /// <summary>The reader's own handler of the LocalUI close action: it invokes every close handler and opens the menu when none consumed.</summary>
    private void PressClose() => typeof(PlayerInputReader).GetMethod("OnCloseInventoryPerformed", BindingFlags.Instance | BindingFlags.NonPublic)
        .Invoke(_reader, new object[] { default(InputAction.CallbackContext) });

    private void PressInteract() => typeof(PlayerInputReader).GetMethod("OnInteractPerformed", BindingFlags.Instance | BindingFlags.NonPublic)
        .Invoke(_reader, new object[] { default(InputAction.CallbackContext) });

    private static IEnumerator WaitFor(Func<bool> ready, string operation)
    {
        for (int frame = 0; frame < 120 && !ready(); frame++) yield return null;
        Assert.That(ready(), Is.True, operation + " did not complete within 120 frames");
    }

    private sealed class Reconciled : IProfileReconciliation
    {
        public Task<bool> ReconcileAsync() => Task.FromResult(true);
    }

    /// <summary>Backend that rejects every upgrade and fusion with the configured error code.</summary>
    private sealed class UpgradeRemote : IRemoteInventoryService, IRemoteUpgradeService, IRemoteGemOperationService
    {
        public string UpgradeError;
        public string FuseError;

        public Task<(bool success, UpgradeItemResult data, BackendError error)> UpgradeItemAsync(UpgradeItemRequest request) =>
            Task.FromResult((false, default(UpgradeItemResult), new BackendError { error = UpgradeError }));

        public Task<(bool success, GemOperationResult data, BackendError error)> FuseGemsAsync(FuseGemsRequest request) =>
            Task.FromResult((false, default(GemOperationResult), new BackendError { error = FuseError }));

        public Task<(bool success, GemOperationResult data, BackendError error)> ExtractGemsAsync(GemPieceOperationRequest request) =>
            throw new NotSupportedException();

        public Task<(bool success, GemOperationResult data, BackendError error)> RemoveGemsAsync(GemPieceOperationRequest request) =>
            throw new NotSupportedException();

        public Task<(bool success, GemOperationResult data, BackendError error)> ImbueGemAsync(ImbueGemRequest request) =>
            throw new NotSupportedException();

        public Task<(bool success, BackendError error)> OrderAsync(InventoryList list, IReadOnlyList<LootId> lootIds) => throw new NotSupportedException();
        public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId lootId, int amount) => throw new NotSupportedException();
        public Task<(bool success, BackendError error)> MoveToStashAsync(LootId lootId, int amount) => throw new NotSupportedException();
        public Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment) => throw new NotSupportedException();
    }
}
#endif
