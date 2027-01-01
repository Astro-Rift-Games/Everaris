#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.UI;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Presentation
{
    public sealed class RaidInventoryPresenterInteractionTests
    {
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string ChestPrefabPath = "Assets/Prefabs/LootContainer.prefab";
        private const string EnemyPrefabPath = "Assets/Prefabs/Enemies/NetworkEnemy.prefab";
        private const string PhysicalUiCategory = "PhysicalRaidUi";

        private GameObject _playerInstance;
        private GameObject _inventoryCanvas;
        private GameObject _inputReaderHolder;
        private GameObject _chestInstance;
        private GameObject _enemyInstance;
        private PlayerInputReader _inputReader;
        private RaidInventoryPresenter _presenter;
        private RaidInventoryView _view;
        private Keyboard _keyboard;
        private Action _localInteractHandler;
        private object _inputTestFixture;
        private Type _inputTestFixtureType;
        private NetworkRunner _uiRunner;
        private ExtractionProgressSimulationDriver _uiDriver;
        private PlayerLootReceiver _uiReceiver;
        private LootDefinitionCatalog _uiCatalog;
        private bool _createdEquipmentContent;
        private bool _fixtureNeedsCleanup;
        private static readonly LootId Bone = new("RES_WITHERED_BONE");

        [SetUp]
        public void SetUp()
        {
            _fixtureNeedsCleanup = true;
            _inputTestFixture = null;
            _keyboard = null;
            // Keep legacy keyboard tests isolated. Runner-backed gesture tests do not reset
            // the Input System underneath the production prefab's DefaultInputActions modules.
            if (!Equals(TestContext.CurrentContext.Test.Properties.Get("Category"), PhysicalUiCategory))
            {
                _inputTestFixtureType = Type.GetType(
                    "UnityEngine.InputSystem.InputTestFixture, Unity.InputSystem.TestFramework", true);
                _inputTestFixture = Activator.CreateInstance(_inputTestFixtureType);
                _inputTestFixtureType.GetMethod("Setup").Invoke(_inputTestFixture, null);
                _keyboard = InputSystem.AddDevice<Keyboard>();
            }
            else
            {
                LogAssert.ignoreFailingMessages = false;
            }

            GameObject playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.That(playerPrefab, Is.Not.Null);

            _playerInstance = InstantiateWithoutUiInputModules(playerPrefab);
            _playerInstance.SetActive(false);

            _inputReaderHolder = new GameObject("PlayerInputReaderHolder");
            _inputReader = _inputReaderHolder.AddComponent<PlayerInputReader>();
            _presenter = _playerInstance.GetComponentInChildren<RaidInventoryPresenter>(true);
            _view = _playerInstance.GetComponentInChildren<RaidInventoryView>(true);

            Assert.That(_inputReader, Is.Not.Null);
            Assert.That(_presenter, Is.Not.Null);
            Assert.That(_view, Is.Not.Null);

            // Keep the network-player shell inactive and the presenter manually driven, but
            // give the real view an active hierarchy. Otherwise Show cannot run OnEnable on
            // an already-initialized transition, and pooled context buttons never run Awake
            // to install their real Button.onClick listeners.
            Assert.That(_presenter.gameObject, Is.SameAs(_view.gameObject));
            _presenter.enabled = false;
            _view.SetScreenVisible(false);
            _inventoryCanvas = new GameObject("RaidInventoryInteractionTestCanvas", typeof(RectTransform), typeof(Canvas));
            _inventoryCanvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            _view.transform.SetParent(_inventoryCanvas.transform, false);
            _view.gameObject.SetActive(true);
            Assert.That(_view.isActiveAndEnabled, Is.True);
            Assert.That(_view.IsOpen, Is.False);

            SetPresenterField(_presenter, "_inputReader", _inputReader);

            PlayerInputActions actions = ReadInputActions(_inputReader);
            if (_keyboard != null) actions.asset.devices = new InputDevice[] { _keyboard };
            EnsureInputEnabled(_inputReader);

            _chestInstance = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(ChestPrefabPath));
            _chestInstance.SetActive(false);

            _enemyInstance = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(EnemyPrefabPath));
            _enemyInstance.SetActive(false);
        }

        [TearDown]
        public void TearDown()
        {
            // NUnit and Unity teardown ordering must not destroy a runner's registered
            // input reader before its asynchronous shutdown has completed.
            if (_uiRunner == null) CleanupFixture();
        }

        private void CleanupFixture()
        {
            if (!_fixtureNeedsCleanup) return;
            _fixtureNeedsCleanup = false;
            UnsubscribeLocalInteract();
            if (_playerInstance != null) UnityEngine.Object.DestroyImmediate(_playerInstance);
            if (_inventoryCanvas != null) UnityEngine.Object.DestroyImmediate(_inventoryCanvas);
            if (_inputReaderHolder != null) UnityEngine.Object.DestroyImmediate(_inputReaderHolder);
            if (_chestInstance != null) UnityEngine.Object.DestroyImmediate(_chestInstance);
            if (_enemyInstance != null) UnityEngine.Object.DestroyImmediate(_enemyInstance);

            if (_keyboard != null) InputSystem.RemoveDevice(_keyboard);
            if (_inputTestFixture != null) _inputTestFixtureType.GetMethod("TearDown").Invoke(_inputTestFixture, null);
        }

        // InputTestFixture keeps action states resolved before its Setup, so enabling the shared
        // DefaultInputActions here could bind controls of devices outside the isolated test system.
        private static GameObject InstantiateWithoutUiInputModules(GameObject prefab)
        {
            GameObject staging = new GameObject("InactivePlayerStaging");
            staging.SetActive(false);
            try
            {
                GameObject instance = UnityEngine.Object.Instantiate(prefab, staging.transform);
                foreach (InputSystemUIInputModule module in instance.GetComponentsInChildren<InputSystemUIInputModule>(true))
                {
                    module.enabled = false;
                }

                instance.transform.SetParent(null, false);
                return instance;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(staging);
            }
        }

        [Test]
        public async System.Threading.Tasks.Task TownSort_PersistsThroughSharedQueue_AllowedWhileReady()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            var profile = new ProfileId("49494949494949494949494949494949");
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(profile, catalog), Is.True);
            var snapshot = repository.Snapshot.Clone();
            snapshot.InventorySchemaVersion = 2; // Sort must cross the migrated-inventory mutation gate.
            var sorted = StashDisplayOrder.SortedCopy(new[] {
                new StashItem(new LootId("RES_WITHERED_BONE"), 2), new StashItem(new LootId("rapier"), 1) }, catalog);
            // Stored addresses remain sparse until the explicit Sort compacts them.
            var initial = new[] { sorted[1].AtSlot(3), sorted[0].AtSlot(7) };
            var expected = new[] { sorted[0].AtSlot(0), sorted[1].AtSlot(1) };
            snapshot.Loadout.AddRange(initial);
            Assert.That(repository.TrySave(snapshot, out _), Is.True);
            var services = new GameObject("Town sort services");
            LocalLoadoutInventoryReadSource source = null;
            try
            {
                var store = new LocalProfileStore(repository, profile, catalog);
                var stash = services.AddComponent<InMemoryPlayerStashService>();
                stash.Initialize(store);
                var loadout = services.AddComponent<InMemoryPlayerLoadoutService>();
                loadout.Initialize(store);
                var remote = services.AddComponent<LobbyStashPresenterPlayModeTests.FakeRemoteComponent>();
                var context = services.AddComponent<ApplicationStashContext>();
                context.Initialize(store, stash, loadout, null, null);
                source = new LocalLoadoutInventoryReadSource(context, profile);
                SetPresenterField(_presenter, "_lootCatalog", catalog);
                _presenter.BindTown(source, source,
                    new TownEquipmentMutationEndpoint(loadout, profile, catalog, () => false),
                    _inputReader, true, null, context.GetTransferCoordinator(), () => store.PendingReservation == null);
                SetPresenterMode(_presenter, 1);
                Assert.That(typeof(RaidInventoryPresenter).GetProperty("CanSortInventory",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_presenter), Is.True,
                    "Ready blocks Equipment, not Sort.");
                InvokeMethod(_presenter, "UpdateSortInteractable");
                Assert.That(_view.SortButton.gameObject.activeSelf, Is.True, "Town keeps Sort visible.");
                Assert.That(_view.SortButton.interactable, Is.True);
                var gate = new System.Threading.Tasks.TaskCompletionSource<bool>();
                remote.Gates.Enqueue(gate.Task);
                var task = (System.Threading.Tasks.Task)InvokeMethod(_presenter, "SortTownAsync");
                Assert.That(store.GetLoadout(), Is.EqualTo(initial), "Remote first: preserve both entries and their addresses until acknowledgement.");
                gate.SetResult(true);
                await task;
                Assert.That(store.GetLoadout(), Is.EqualTo(expected));
                Assert.That(remote.Calls, Has.Count.EqualTo(1));
                Assert.That(context.GetTransferCoordinator(), Is.SameAs(context.GetTransferCoordinator()));
                // A valid reservation requires prepared Main Hand equipment, not just carried loot.
                Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.WeaponSetAMainHand, new LootId("rapier")),
                    Is.EqualTo(StashOperationResult.Success));
                Assert.That(loadout.TryCreateLoadoutReservation(profile, "sort-pending", out _), Is.EqualTo(StashOperationResult.Success));
                InvokeMethod(_presenter, "OnSortRequested");
                Assert.That(remote.Calls, Has.Count.EqualTo(1), "Pending reservation rejects Sort.");
            }
            finally
            {
                _presenter.Unbind();
                source?.Dispose();
                UnityEngine.Object.DestroyImmediate(services);
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        public void Downed_ObservesEntryAndRecovery_WithoutClosingScreen(int mode)
        {
            bool downed = false;
            SetPresenterField(_presenter, "_inventorySource", new SortSource());
            SetPresenterField(_presenter, "_isBound", true);
            SetPresenterField(_presenter, "_isRaidBinding", true);
            SetPresenterField(_presenter, "_readDowned", (Func<bool>)(() => downed));
            SetPresenterMode(_presenter, mode);
            SetViewScreenVisible(_view, true);
            InvokeMethod(_presenter, "ObserveDowned");
            var drag = new DragPayload(new LootId("RES_WITHERED_BONE"), DragSlotLocation.Inventory,
                default, null, 1, default, default);
            SetPresenterField(_presenter, "_activeDrag", drag);
            var takeAll = (RaidLootTakeAllState)typeof(RaidInventoryPresenter).GetField("_takeAllState",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_presenter);
            Assert.That(takeAll.TryBegin(new[] { new LootEntry(new LootId("RES_WITHERED_BONE"), 1) }), Is.True);
            downed = true;
            InvokeMethod(_presenter, "ObserveDowned");
            Assert.That(((DragPayload)typeof(RaidInventoryPresenter).GetField("_activeDrag",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_presenter)).IsValid, Is.False);
            Assert.That(takeAll.IsActive, Is.False);
            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(mode));
            Assert.That(_presenter.IsOpen, Is.True);
            Assert.That(_view.TransferFeedbackText.text,
                Is.EqualTo("Estás abatido: el inventario es de solo lectura."));
            Assert.That(_view.TakeAllButton.interactable, Is.False);
            Assert.That(_view.SortButton.interactable, Is.False);
            Assert.That(_view.SortButton.gameObject.activeSelf, Is.True, "Raid keeps Sort visible even while Downed.");
            _view.ShowTransferFeedback("Late confirmation");
            Assert.That(_view.TransferFeedbackText.text,
                Is.EqualTo("Estás abatido: el inventario es de solo lectura."));
            downed = false;
            InvokeMethod(_presenter, "ObserveDowned");
            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(mode));
            Assert.That(_view.TransferFeedbackText.text, Is.Empty);
            Assert.That(_view.SortButton.gameObject.activeSelf, Is.True, "Raid keeps Sort visible on recovery.");
            downed = true;
            InvokeMethod(_presenter, "ObserveDowned");
            _presenter.SetGameplayMutationsBlocked(true);
            Assert.That(_presenter.IsOpen, Is.False);
            downed = true;
            InvokeMethod(_presenter, "ObserveDowned");
            downed = false;
            InvokeMethod(_presenter, "ObserveDowned");
            Assert.That(_presenter.GameplayMutationsBlocked, Is.True);
            Assert.That(_presenter.IsOpen, Is.False);
        }

        [Test]
        public void Downed_RejectsMutationEntryPoints_AndClearsOnUnbind()
        {
            SetPresenterField(_presenter, "_inventorySource", new SortSource());
            SetPresenterField(_presenter, "_isBound", true);
            SetPresenterField(_presenter, "_isRaidBinding", true);
            SetPresenterField(_presenter, "_readDowned", (Func<bool>)(() => true));
            SetPresenterMode(_presenter, 1);
            InvokeMethod(_presenter, "ObserveDowned");
            // Missing mutation endpoints deliberately make any escaped gate fail immediately.
            var drag = new DragPayload(new LootId("RES_WITHERED_BONE"), DragSlotLocation.Inventory,
                default, null, 1, default, default);
            InvokeMethod(_presenter, "OnDragStarted", drag);
            Assert.That(((DragPayload)typeof(RaidInventoryPresenter).GetField("_activeDrag",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_presenter)).IsValid, Is.False);
            SetPresenterField(_presenter, "_activeDrag", drag);
            InvokeMethod(_presenter, "OnDropReceived", DragSlotLocation.Equipment, EquipmentSlot.WeaponSetAMainHand);
            InvokeMethod(_presenter, "OnDropReceived", DragSlotLocation.Container, default(EquipmentSlot));
            SetPresenterField(_presenter, "_activeDrag", new DragPayload(new LootId("RES_WITHERED_BONE"),
                DragSlotLocation.Equipment, EquipmentSlot.WeaponSetAMainHand, null, 1, default, default));
            InvokeMethod(_presenter, "OnDropReceived", DragSlotLocation.Inventory, default(EquipmentSlot));
            InvokeMethod(_presenter, "OnPlayerSlotContextRequested", new LootId("RES_WITHERED_BONE"), null);
            InvokeMethod(_presenter, "OnContextActionRequested", default(LootContextActionId));
            InvokeMethod(_presenter, "OnEquipmentUnequipRequested", EquipmentSlot.WeaponSetAMainHand);
            InvokeMethod(_presenter, "OnEquipmentSlotContextRequested", EquipmentSlot.WeaponSetAMainHand, null);
            InvokeMethod(_presenter, "OnPlayerSlotSelected", new LootId("RES_WITHERED_BONE"), LootTransferQuantityMode.SingleUnit);
            InvokeMethod(_presenter, "OnContainerSlotSelected", new LootId("RES_WITHERED_BONE"), LootTransferQuantityMode.SingleUnit);
            InvokeMethod(_presenter, "OnTakeAllRequested");
            InvokeMethod(_presenter, "TryStartNextTakeAllTransfer");
            InvokeMethod(_presenter, "OnQuickSlotDropReceived", 0);
            InvokeMethod(_presenter, "TryClearQuickSlot", 0);
            InvokeMethod(_presenter, "OnSortRequested");
            Assert.That(typeof(RaidInventoryPresenter).GetMethod("CanMutateQuickSlots",
                BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_presenter, null), Is.False);
            _presenter.Unbind();
            Assert.That(typeof(RaidInventoryPresenter).GetField("_downedReadOnly",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_presenter), Is.False);
        }

        [Test]
        public void Downed_TownBindingIgnoresPredicate()
        {
            SetPresenterField(_presenter, "_readDowned", (Func<bool>)(() => true));
            SetPresenterMode(_presenter, 1);
            InvokeMethod(_presenter, "ObserveDowned");
            Assert.That(typeof(RaidInventoryPresenter).GetMethod("CanMutateQuickSlots",
                BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_presenter, null), Is.True);
        }

        private sealed class SortSource : IInventoryReadSource
        {
            public readonly System.Collections.Generic.List<LootEntry> Items = new();
            public int SlotCapacity => 8;
            public int Revision => 0;
            public event Action Changed { add { } remove { } }
            public bool TryGetLootContent(out System.Collections.Generic.IReadOnlyList<LootEntry> content)
            {
                content = Items;
                return true;
            }
        }

        [Test]
        public void RaidSort_VisibleInPersonalAndContainerModes_AndNeverCreatesALocalDisplayOrder()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            var a = new LootEntry(new LootId("RES_WITHERED_BONE"), 2);
            var b = new LootEntry(new LootId("rapier"), 1);
            var source = new SortSource();
            bool aFirst = StashDisplayOrder.Compare(new StashItem(a.LootId, 2), new StashItem(b.LootId, 1), catalog) < 0;
            source.Items.Add(aFirst ? b : a);
            source.Items.Add(aFirst ? a : b);
            SetPresenterField(_presenter, "_inventorySource", source);
            SetPresenterField(_presenter, "_lootCatalog", catalog);
            SetPresenterField(_presenter, "_isBound", true);
            SetPresenterField(_presenter, "_isRaidBinding", true);
            LootEntry[] before = source.Items.ToArray();
            var order = (RaidInventoryDisplayOrder)GetPresenterField(_presenter, "_displayOrder");
            foreach (int mode in new[] { 1, 2 })
            {
                SetPresenterMode(_presenter, mode);
                InvokeMethod(_presenter, "UpdateSortInteractable");
                Assert.That(_view.SortButton.gameObject.activeSelf, Is.True, "Raid shows Sort in Personal and ContainerLoot modes.");
                // Without a PlayerLootReceiver, CanSortInventory is false and clicking Sort mutates nothing locally.
                Assert.That(_view.SortButton.interactable, Is.False);
                InvokeMethod(_presenter, "OnSortRequested");
                Assert.That(order.Entries, Is.Empty, "Raid sorting may not create a local visual order.");
                Assert.That(source.Items, Is.EqualTo(before));
            }
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator RaidSort_ClickSendsAuthoritativeSortRequest_AndRefreshesBackpackWithoutLocalDisplayOrder()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() =>
            {
                var loadout = new System.Collections.Generic.List<LootEntry> { new(UiSword, 1), new(Bone, 2) };
                Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
                Assert.That(_uiReceiver.TryInitializeRaidLoadout(loadout, pid, out string e), Is.True, e);
            });
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            Assert.That(_view.SortButton.gameObject.activeSelf, Is.True);
            Assert.That(_view.SortButton.interactable, Is.True);

            int revBefore = _uiReceiver.Revision;
            _view.SortButton.onClick.Invoke();
            yield return WaitForUi(() => _uiReceiver.Revision > revBefore && !_uiReceiver.HasSortRequestInFlight);

            InvokeMethod(_presenter, "RefreshPlayerPanel");
            RaidInventorySlotView[] slots = PlayerSlots();
            Assert.That(SlotData(slots[0]).LootId, Is.EqualTo(Bone));
            Assert.That(SlotData(slots[1]).LootId, Is.EqualTo(UiSword));
            Assert.That(((RaidInventoryDisplayOrder)GetPresenterField(_presenter, "_displayOrder")).Entries, Is.Empty);
        }

        [TestCase(2)]
        [TestCase(3)]
        public void LocalInteractPress_WhileLootIsOpenOrPending_ClosesScreenAndReleasesSuppression(int mode)
        {
            SetPresenterMode(_presenter, mode);
            SetViewScreenVisible(_view, true);
            SetViewContainerVisible(_view, true);
            IDisposable suppression = _inputReader.AcquireGameplayInputSuppression();
            SetPresenterField(_presenter, "_inputSuppression", suppression);
            SetPresenterField(_presenter, "_inputReader", _inputReader);

            SubscribeLocalInteract();

            SetKey(_keyboard, Key.F, true);

            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(0)); // ScreenMode.Closed
            Assert.That(_view.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(0));
        }

        [Test]
        public void LocalInteractPress_WhileInPersonalMode_DoesNotCloseOrChangeMode()
        {
            SetPresenterMode(_presenter, 1); // ScreenMode.Personal
            SetViewScreenVisible(_view, true);
            Assert.That(_view.IsOpen, Is.True, "The fixture must actually open the view before testing the input edge.");
            Assert.That(_view.ScreenRootRect.gameObject.activeInHierarchy, Is.True);
            IDisposable suppression = _inputReader.AcquireGameplayInputSuppression();
            SetPresenterField(_presenter, "_inputSuppression", suppression);
            SetPresenterField(_presenter, "_inputReader", _inputReader);

            SubscribeLocalInteract();

            SetKey(_keyboard, Key.F, true);

            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(1)); // ScreenMode.Personal
            Assert.That(_view.IsOpen, Is.True);
            Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(1));

            suppression.Dispose();
        }

        [TestCase(1)] // ScreenMode.Personal
        [TestCase(2)] // ScreenMode.ContainerLoot
        [TestCase(3)] // ScreenMode.OpeningContainer
        public void Escape_WhileInventoryIsOpen_ClosesScreenAndReleasesSuppression(int mode)
        {
            SetPresenterMode(_presenter, mode);
            SetViewScreenVisible(_view, true);
            SetViewContainerVisible(_view, mode == 2);
            IDisposable suppression = _inputReader.AcquireGameplayInputSuppression();
            SetPresenterField(_presenter, "_inputSuppression", suppression);

            Func<bool> closeHandler = () => (bool)InvokeMethod(_presenter, "OnInventoryCloseRequested");
            _inputReader.InventoryCloseRequested += closeHandler;
            try
            {
                SetKey(_keyboard, Key.Escape, true);

                Assert.That(GetPresenterMode(_presenter), Is.EqualTo(0));
                Assert.That(_view.IsOpen, Is.False);
                Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(0));
            }
            finally
            {
                _inputReader.InventoryCloseRequested -= closeHandler;
            }
        }

        [Test]
        public void Escape_WhileInventoryIsClosed_DoesNotOpenIt()
        {
            SetPresenterMode(_presenter, 0);
            SetViewScreenVisible(_view, false);

            Func<bool> closeHandler = () => (bool)InvokeMethod(_presenter, "OnInventoryCloseRequested");
            _inputReader.InventoryCloseRequested += closeHandler;
            try
            {
                SetKey(_keyboard, Key.Escape, true);

                Assert.That(GetPresenterMode(_presenter), Is.EqualTo(0));
                Assert.That(_view.IsOpen, Is.False);
                Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(0));
            }
            finally
            {
                _inputReader.InventoryCloseRequested -= closeHandler;
            }
        }

        [TestCase("OnInventoryToggleRequested")]
        [TestCase("OnDisable")]
        [TestCase("Unbind")]
        public void PendingOpeningCancellation_ReleasesInputWithoutReopening(string method)
        {
            SetPresenterMode(_presenter, 3);
            SetPresenterField(_presenter, "_inputSuppression", _inputReader.AcquireGameplayInputSuppression());
            InvokeMethod(_presenter, method);
            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(0));
            Assert.That(_view.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.Zero);
            Assert.That(_presenter.IsOpen, Is.False);
        }

        [Test]
        public void DefeatWhileOpening_CancelsPendingScreenAndInputSuppression()
        {
            SetPresenterMode(_presenter, 3);
            SetPresenterField(_presenter, "_inputSuppression", _inputReader.AcquireGameplayInputSuppression());
            _presenter.SetGameplayMutationsBlocked(true);
            Assert.That(_presenter.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.Zero);
            Assert.That(_view.IsOpen, Is.False);
        }

        [UnityTest]
        [Category(PhysicalUiCategory)]
        public IEnumerator OnInteractionResolved_LockpickingStarted_DoesNotOpenContainerLoot()
        {
            yield return BeginPhysicalUi();
            _presenter.Close();
            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(0));

            var interactionEvent = new InteractionPresentationEvent(
                99,
                _uiReceiver.Id,
                new EntityId(999),
                10,
                true,
                false,
                InteractionFailureReason.LockpickingStarted);

            InvokeMethod(_presenter, "OnInteractionResolved", interactionEvent);

            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(0));
            Assert.That(_view.IsOpen, Is.False);
            yield return StopPhysicalUi();
        }

        [Test]
        public void LostTargetWhileOpening_CancelsPendingScreenAndInputSuppression()
        {
            SetPresenterMode(_presenter, 3);
            SetPresenterField(_presenter, "_isBound", true);
            SetPresenterField(_presenter, "_isRaidBinding", true);
            SetPresenterField(_presenter, "_inventorySource", _playerInstance.GetComponent<PlayerLootReceiver>());
            SetPresenterField(_presenter, "_inputSuppression", _inputReader.AcquireGameplayInputSuppression());
            InvokeMethod(_presenter, "Update");
            Assert.That(_presenter.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.Zero);
            Assert.That(_view.IsOpen, Is.False);
        }

        [Test]
        public void ClosingLootMode_DoesNotModifyContainerContentOrAvailability()
        {
            NetworkLootContainer chestContainer = _chestInstance.GetComponent<NetworkLootContainer>();
            NetworkLootContainerInteractable chestInteractable = _chestInstance.GetComponent<NetworkLootContainerInteractable>();
            Assert.That(chestContainer, Is.Not.Null);
            Assert.That(chestInteractable, Is.Not.Null);

            SetPresenterMode(_presenter, 2);
            SetPresenterField(_presenter, "_container", chestContainer);
            SetPresenterField(_presenter, "_containerInteractable", chestInteractable);
            IDisposable suppression = _inputReader.AcquireGameplayInputSuppression();
            SetPresenterField(_presenter, "_inputSuppression", suppression);
            SetPresenterField(_presenter, "_inputReader", _inputReader);

            SubscribeLocalInteract();

            SetKey(_keyboard, Key.F, true);

            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(0));
            Assert.That(GetPresenterField(_presenter, "_container"), Is.Null);
            Assert.That(GetPresenterField(_presenter, "_containerInteractable"), Is.Null);
        }

        [Test]
        public void ChestAndEnemyCorpse_ContainMatchingContainerAndAdapterComposition()
        {
            NetworkLootContainer chestContainer = _chestInstance.GetComponent<NetworkLootContainer>();
            NetworkLootContainerInteractable chestInteractable = _chestInstance.GetComponent<NetworkLootContainerInteractable>();
            Assert.That(_enemyInstance.GetComponent<NetworkLootContainer>(), Is.Null);
            Assert.That(_enemyInstance.GetComponent<NetworkLootContainerInteractable>(), Is.Null);

            GameObject corpsePrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Prefabs/Enemies/EnemyCorpseLootContainer.prefab");
            Assert.That(corpsePrefab, Is.Not.Null);
            NetworkLootContainer corpseContainer = corpsePrefab.GetComponent<NetworkLootContainer>();
            NetworkLootContainerInteractable corpseInteractable = corpsePrefab.GetComponent<NetworkLootContainerInteractable>();

            Assert.That(chestContainer, Is.Not.Null);
            Assert.That(chestInteractable, Is.Not.Null);
            Assert.That(corpseContainer, Is.Not.Null);
            Assert.That(corpseInteractable, Is.Not.Null);
            Assert.That(chestInteractable.GetType(), Is.EqualTo(corpseInteractable.GetType()));
            Assert.That(chestContainer.GetType(), Is.EqualTo(corpseContainer.GetType()));
            Assert.That(corpseContainer.StartsAvailable, Is.True);
        }

        [Test]
        public void Close_IsIdempotentAndReleasesSuppressionOnce()
        {
            SetPresenterMode(_presenter, 2);
            SetViewScreenVisible(_view, true);
            IDisposable suppression = _inputReader.AcquireGameplayInputSuppression();
            SetPresenterField(_presenter, "_inputSuppression", suppression);

            _presenter.Close();
            _presenter.Close();

            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(0));
            Assert.That(_view.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(0));
        }

        [Test]
        public void Reentrancy_ClosingInCallbackPreventsNetworkInputLeaking()
        {
            SetPresenterMode(_presenter, 2);
            IDisposable suppression = _inputReader.AcquireGameplayInputSuppression();
            SetPresenterField(_presenter, "_inputSuppression", suppression);
            SetPresenterField(_presenter, "_inputReader", _inputReader);

            SubscribeLocalInteract();

            SetKey(_keyboard, Key.F, true);

            PlayerNetworkInput networkInput = _inputReader.ConsumeNetworkInput();
            Assert.That(networkInput.Buttons.IsSet(PlayerInputButton.Interact), Is.False);
        }

        [Test]
        public void PhysicalReleaseRequired_AfterClosingWhileEHeldDown()
        {
            SetPresenterMode(_presenter, 2);
            IDisposable suppression = _inputReader.AcquireGameplayInputSuppression();
            SetPresenterField(_presenter, "_inputSuppression", suppression);
            SetPresenterField(_presenter, "_inputReader", _inputReader);

            SubscribeLocalInteract();

            SetKey(_keyboard, Key.F, true); // Press F to close

            Assert.That(GetPresenterMode(_presenter), Is.EqualTo(0));

            // While E remains held down, network input MUST NOT have Interact set
            Assert.That(_inputReader.ConsumeNetworkInput().Buttons.IsSet(PlayerInputButton.Interact), Is.False);

            // Release E physically
            SetKey(_keyboard, Key.F, false);

            // Press F physically again
            SetKey(_keyboard, Key.F, true);
            InvokeReaderLifecycle(_inputReader, "Update");

            // Now Interact should be transported!
            Assert.That(_inputReader.ConsumeNetworkInput().Buttons.IsSet(PlayerInputButton.Interact), Is.True);
        }

        [Test]
        public void ConsumeConfirmation_ShowsSuccessFeedbackAndKeepsRejectionDistinct()
        {
            SetPresenterMode(_presenter, 1); // ScreenMode.Personal

            InvokeMethod(_presenter, "OnConsumeConfirmed", new LootId("health_potion"));

            Assert.That(_view.TransferFeedbackText.gameObject.activeSelf, Is.True);
            Assert.That(_view.TransferFeedbackText.text, Is.EqualTo("Consumible usado."));

            InvokeMethod(_presenter, "OnConsumeRejected", ConsumableFailureReason.HealthFull);

            Assert.That(_view.TransferFeedbackText.gameObject.activeSelf, Is.True);
            Assert.That(_view.TransferFeedbackText.text, Is.EqualTo("Tu salud ya está al máximo."));
        }

        [Test]
        public void ConsumePresentation_MissingCatalogDoesNotThrow()
        {
            ConsumableParticlePresenter presenter = _playerInstance.GetComponent<ConsumableParticlePresenter>();
            Assert.That(presenter, Is.Not.Null);
            typeof(ConsumableParticlePresenter)
                .GetField("_lootCatalog", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(presenter, null);

            MethodInfo callback = typeof(ConsumableParticlePresenter).GetMethod(
                "OnConsumeConfirmed",
                BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.That(callback, Is.Not.Null);
            Assert.DoesNotThrow(() => callback.Invoke(presenter, new object[] { new LootId("health_potion") }));
        }

        [TestCase(LootTransferFailureReason.Uninitialized, "No se pudo retirar el loot")]
        [TestCase(LootTransferFailureReason.None, "No se pudo retirar el loot")]
        [TestCase(LootTransferFailureReason.InvalidLoot, "Loot no válido")]
        [TestCase(LootTransferFailureReason.InvalidAmount, "Cantidad no válida")]
        [TestCase(LootTransferFailureReason.SourceNotFound, "Contenedor no encontrado")]
        [TestCase(LootTransferFailureReason.DestinationNotFound, "Inventario no disponible")]
        [TestCase(LootTransferFailureReason.InsufficientAmount, "El stack ya no está disponible")]
        [TestCase(LootTransferFailureReason.InventoryFull, "Inventario lleno")]
        [TestCase(LootTransferFailureReason.OutOfRange, "Fuera de alcance")]
        [TestCase(LootTransferFailureReason.MissingAuthority, "Transferencia sin autoridad")]
        [TestCase(LootTransferFailureReason.ContainerUnavailable, "Contenedor no disponible")]
        [TestCase(LootTransferFailureReason.Overflow, "La cantidad excede el límite")]
        public void TransferFailureReason_MapsToContextualFeedback(
            LootTransferFailureReason reason,
            string expectedMessage)
        {
            MethodInfo method = typeof(RaidInventoryPresenter).GetMethod(
                "GetTransferFailureMessage",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);

            string message = method.Invoke(null, new object[] { reason }) as string;

            Assert.That(message, Is.EqualTo(expectedMessage));
        }

        [TestCase(LootTransferFailureReason.SourceNotFound, "Inventario no disponible")]
        [TestCase(LootTransferFailureReason.DestinationNotFound, "Contenedor no encontrado")]
        [TestCase(LootTransferFailureReason.InventoryFull, "Contenedor lleno")]
        [TestCase(LootTransferFailureReason.Uninitialized, "No se pudo depositar el loot")]
        public void DepositFailureReason_MapsToDestinationContext(
            LootTransferFailureReason reason,
            string expectedMessage)
        {
            MethodInfo method = typeof(RaidInventoryPresenter).GetMethod(
                "GetDirectionalTransferFailureMessage",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);

            string message = method.Invoke(null, new object[] { reason, true }) as string;

            Assert.That(message, Is.EqualTo(expectedMessage));
        }

        [TestCase(LootTransferTransportRejectionReason.BusyWithDifferentSequence, "Hay otra transferencia en curso")]
        [TestCase(LootTransferTransportRejectionReason.StaleSequence, "La solicitud de transferencia venció")]
        [TestCase(LootTransferTransportRejectionReason.DependenciesUnavailable, "Transferencia no disponible")]
        [TestCase(LootTransferTransportRejectionReason.Uninitialized, "No se pudo completar la transferencia")]
        public void TransportRejectionReason_MapsToContextualFeedback(
            LootTransferTransportRejectionReason reason,
            string expectedMessage)
        {
            MethodInfo method = typeof(RaidInventoryPresenter).GetMethod(
                "GetTransportRejectionMessage",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);

            string message = method.Invoke(null, new object[] { reason }) as string;

            Assert.That(message, Is.EqualTo(expectedMessage));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator RaidPhysicalRefresh_ShowsAllThirtyAddressesOriginsAndInteriorHole()
        {
            yield return BeginPhysicalUi();
            LootDefinition bone = Definition(Bone);
            yield return UiTick(() =>
            {
                GrantUiLoot(Bone, checked(bone.StackMax * 29 + 1), RaidLootOrigin.Dungeon);
                ExtractUiSlot(7, bone.StackMax);
                GrantUiLoot(Bone, 1, PlayerOrigin(2));
                ExtractUiSlot(11, bone.StackMax);
                EquipmentTestContent.SetField(_uiReceiver, "_slotCapacity", 2);
            });
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            Assert.That(_view.PlayerPanel.SlotCount, Is.EqualTo(30), "Gameplay occupancy limits cannot truncate physical addresses.");
            RaidInventorySlotView[] views = PlayerSlots();
            for (int index = 0; index < 30; index++)
            {
                Assert.That(_uiReceiver.TryGetInventorySlot(index, out LootInventorySlot source), Is.True);
                RaidInventorySlotData displayed = SlotData(views[index]);
                Assert.That(views[index].gameObject.activeSelf, Is.True);
                Assert.That(displayed.SourceInventorySlotIndex, Is.EqualTo(index));
                Assert.That(displayed.ExpectedInventoryRevision, Is.EqualTo(_uiReceiver.Revision));
                Assert.That(displayed.IsOccupied, Is.EqualTo(!source.IsEmpty), $"Physical slot {index} was repacked.");
                Assert.That(displayed.Amount, Is.EqualTo(source.Quantity));
                if (source.IsValid)
                {
                    Assert.That(_uiCatalog.TryGetByIndex(source.CatalogIndex, out LootDefinition definition), Is.True);
                    Assert.That(displayed.LootId, Is.EqualTo(definition.LootId));
                    Assert.That(displayed.Origin, Is.EqualTo(source.Origin));
                }
                else
                {
                    Assert.That(displayed.LootId.IsValid, Is.False);
                    Assert.That(displayed.Origin, Is.Null);
                }
            }
            Assert.That(views[11].IsOccupied, Is.False);
            Assert.That(SlotData(views[7]).Origin, Is.EqualTo(PlayerOrigin(2)));
            Assert.That(SlotData(views[29]).Amount, Is.EqualTo(1));
            Assert.That(_uiReceiver.TryCalculateTotalValue(out long total), Is.True);
            Assert.That(_view.PlayerPanel.TotalValueText.text, Is.EqualTo($"Valor: {total}"));
            Assert.That(((RaidInventoryDisplayOrder)GetPresenterField(_presenter, "_displayOrder")).Entries, Is.Empty);
        }

        // US-95 T8 unit 2 (D5): the backpack header shows occupied cells over the receiver's slot capacity, never a literal.
        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator RaidCounter_FollowsPickupAndDrop_AndTheReceiverSlotCapacity()
        {
            yield return BeginPhysicalUi();
            TMP_Text counter = _view.PlayerPanel.SlotCountText;
            Assert.That(counter, Is.Not.Null, "the personal inventory header authors the counter");
            int capacity = _uiReceiver.SlotCapacity;
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            Assert.That(counter.text, Is.EqualTo($"0 / {capacity}"), "empty backpack");

            LootDefinition bone = Definition(Bone);
            yield return UiTick(() => GrantUiLoot(Bone, checked(bone.StackMax * 3), RaidLootOrigin.Dungeon));
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            Assert.That(counter.text, Is.EqualTo($"3 / {capacity}"), "three full stacks after the pickup");

            yield return UiTick(() => ExtractUiSlot(1, bone.StackMax));
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            Assert.That(counter.text, Is.EqualTo($"2 / {capacity}"), "a stack left the backpack (drop or transfer)");

            yield return UiTick(() => GrantUiLoot(Bone, bone.StackMax * 28, RaidLootOrigin.Dungeon));
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            Assert.That(counter.text, Is.EqualTo($"30 / {capacity}"), "full backpack");

            yield return UiTick(() => EquipmentTestContent.SetField(_uiReceiver, "_slotCapacity", 24));
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            Assert.That(counter.text, Is.EqualTo("30 / 24"), "the denominator follows the inventory's slot capacity");
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator RaidCounter_DropsByOne_WhenABackpackItemIsEquipped()
        {
            yield return BeginPhysicalUi();
            _createdEquipmentContent = true;
            LootDefinition helmet = EquipmentTestContent.CreateArmorDefinition("physical_ui_helmet", LootCategory.Helmet);
            _uiCatalog = EquipmentTestContent.CreateCatalog(helmet);
            EquipmentTestContent.SetField(_uiReceiver, "_lootCatalog", _uiCatalog);
            var equipment = _uiReceiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            EquipmentTestContent.SetField(equipment, "_lootCatalog", _uiCatalog);
            SetPresenterField(_presenter, "_lootCatalog", _uiCatalog);
            yield return UiTick(() =>
            {
                GrantUiLoot(helmet.LootId, 1, RaidLootOrigin.Dungeon);
                GrantUiLoot(helmet.LootId, 1, PlayerOrigin(2));
            });
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            TMP_Text counter = _view.PlayerPanel.SlotCountText;
            Assert.That(counter.text, Is.EqualTo($"2 / {_uiReceiver.SlotCapacity}"));

            EquipmentOperationResult result = EquipmentOperationResult.None;
            equipment.EquipRequestResolved += observed => result = observed;
            BeginUiDrag(1);
            yield return UiTick(() => ((RaidInventorySlotView)typeof(RaidInventoryView).GetField("_helmetView",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_view))
                .OnDrop(new PointerEventData(null) { button = PointerEventData.InputButton.Left }));
            yield return WaitForUi(() => result != EquipmentOperationResult.None);
            Assert.That(result, Is.EqualTo(EquipmentOperationResult.Succeeded));
            InvokeMethod(_presenter, "RefreshPlayerPanel");

            Assert.That(counter.text, Is.EqualTo($"1 / {_uiReceiver.SlotCapacity}"), "the equipped unit left the backpack");
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalDragDeposit_ForwardsCapturedAddressRevisionAndSelectedFullStack()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, checked(Definition(Bone).StackMax + 1), RaidLootOrigin.Dungeon));
            NetworkLootContainer container = BindUiContainer();
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot first), Is.True);
            int revision = _uiReceiver.Revision;
            LootTransferConfirmation? confirmed = null;
            var controller = _uiReceiver.GetComponent<PlayerLootTransferNetworkController>();
            controller.TransferConfirmed += result => confirmed = result;
            BeginUiDrag(1);
            yield return UiTick(() =>
            {
                DropUiOnContainer();
                Assert.That(controller.DebugTryGetInFlightIdentity(out LootTransferRequestIdentity sent), Is.True);
                Assert.That(sent.SourceInventorySlotIndex, Is.EqualTo(1));
                Assert.That(sent.ExpectedInventoryRevision, Is.EqualTo(revision));
                Assert.That(sent.QuantityMode, Is.EqualTo(LootTransferQuantityMode.FullStack));
            });
            yield return WaitForUi(() => confirmed.HasValue);
            Assert.That(confirmed.Value.Result.Success, Is.True);
            Assert.That(confirmed.Value.Result.TransferredAmount, Is.EqualTo(1));
            Assert.That(container.GetLootAmount(Bone), Is.EqualTo(1));
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot remainingFirst), Is.True);
            Assert.That(remainingFirst, Is.EqualTo(first));
            Assert.That(_uiReceiver.TryGetInventorySlot(1, out LootInventorySlot selected), Is.True);
            Assert.That(selected.IsEmpty, Is.True);
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextDropAll_UsesSelectedPlayersOriginAndSlotQuantity()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() =>
            {
                GrantUiLoot(Bone, checked(Definition(Bone).StackMax + 1), RaidLootOrigin.Dungeon);
                GrantUiLoot(Bone, 1, PlayerOrigin(2));
            });
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot first), Is.True);
            Assert.That(_uiReceiver.TryGetInventorySlot(1, out LootInventorySlot second), Is.True);
            LootDropConfirmation? confirmed = null;
            _uiReceiver.GetComponent<PlayerLootDropNetworkController>().DropConfirmed += result => confirmed = result;
            OpenUiContext(2);
            LootContextActionContext context = (LootContextActionContext)GetPresenterField(_presenter, "_contextActionContext");
            Assert.That(context.SourceInventorySlotIndex, Is.EqualTo(2));
            Assert.That(context.ExpectedInventoryRevision, Is.EqualTo(_uiReceiver.Revision));
            Assert.That(context.Entry.Amount, Is.EqualTo(1));
            yield return UiTick(() => ClickUiContextAction(LootDropContextActionProvider.DropAllId));
            yield return WaitForUi(() => confirmed.HasValue);
            Assert.That(confirmed.Value.Result.Success, Is.True);
            Assert.That(confirmed.Value.Result.DroppedAmount, Is.EqualTo(1));
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot remainingFirst), Is.True);
            Assert.That(_uiReceiver.TryGetInventorySlot(1, out LootInventorySlot remainingSecond), Is.True);
            Assert.That(remainingFirst, Is.EqualTo(first));
            Assert.That(remainingSecond, Is.EqualTo(second));
            Assert.That(_uiReceiver.TryGetInventorySlot(2, out LootInventorySlot selected), Is.True);
            Assert.That(selected.IsEmpty, Is.True);
            int published = 0;
            foreach (NetworkLootPickup pickup in UnityEngine.Object.FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None))
            {
                if (pickup.Object == null || !pickup.Object.IsValid || pickup.Runner != _uiRunner) continue;
                published++;
                Assert.That(pickup.Amount, Is.EqualTo(1));
                Assert.That(pickup.TryResolveRaidOriginTransfer(out RaidLootOriginTransfer transfer), Is.True);
                Assert.That(transfer.Count, Is.EqualTo(1));
                Assert.That(transfer.Buckets[0].Origin, Is.EqualTo(PlayerOrigin(2)));
            }
            Assert.That(published, Is.EqualTo(1));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextDropAmount_ConfirmSpawnsPickupWithChosenAmountAndKeepsRemainder()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 5, RaidLootOrigin.Dungeon));
            LootDropConfirmation? confirmed = null;
            _uiReceiver.GetComponent<PlayerLootDropNetworkController>().DropConfirmed += result => confirmed = result;
            OpenUiContext(0);
            yield return UiTick(() => ClickUiContextAction(LootDropContextActionProvider.DropAmountId));
            QuantitySelectorDialogView dialog = _view.QuantityDialog;
            Assert.That(dialog, Is.Not.Null);
            Assert.That(dialog.IsOpen, Is.True);
            Assert.That(dialog.Range.Max, Is.EqualTo(4));
            Assert.That(CountRunnerPickups(), Is.Zero, "Choosing the action must not drop anything yet.");

            DialogField<TMP_InputField>(dialog, "_input").text = "2";
            Assert.That(dialog.SelectedAmount, Is.EqualTo(2));
            Assert.That(DialogField<UnityEngine.UI.Slider>(dialog, "_slider").value, Is.EqualTo(2f));
            yield return UiTick(() => DialogField<UnityEngine.UI.Button>(dialog, "_confirmButton").onClick.Invoke());
            yield return WaitForUi(() => confirmed.HasValue);

            Assert.That(confirmed.Value.Result.Success, Is.True);
            Assert.That(confirmed.Value.Result.DroppedAmount, Is.EqualTo(2));
            Assert.That(dialog.IsOpen, Is.False);
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot remaining), Is.True);
            Assert.That(remaining.Quantity, Is.EqualTo(3));
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(3));
            Assert.That(CountRunnerPickups(expectedAmount: 2), Is.EqualTo(1));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextDropAmount_CancelLeavesInventoryAndWorldUnchanged()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 5, RaidLootOrigin.Dungeon));
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot before), Is.True);
            int revision = _uiReceiver.Revision;
            OpenUiContext(0);
            yield return UiTick(() => ClickUiContextAction(LootDropContextActionProvider.DropAmountId));
            QuantitySelectorDialogView dialog = _view.QuantityDialog;
            DialogField<TMP_InputField>(dialog, "_input").text = "3";
            yield return UiTick(() => DialogField<UnityEngine.UI.Button>(dialog, "_cancelButton").onClick.Invoke());
            yield return null;

            Assert.That(dialog.IsOpen, Is.False);
            Assert.That(GetPresenterField(_presenter, "_pendingQuantityCommit"), Is.Null);
            Assert.That(_uiReceiver.GetComponent<PlayerLootDropNetworkController>().HasRequestInFlight, Is.False);
            Assert.That(_uiReceiver.Revision, Is.EqualTo(revision));
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot after), Is.True);
            Assert.That(after, Is.EqualTo(before));
            Assert.That(CountRunnerPickups(), Is.Zero);
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextDropAmount_DialogRejectsOutOfRangeAndNonDigitInput()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 5, RaidLootOrigin.Dungeon));
            OpenUiContext(0);
            yield return UiTick(() => ClickUiContextAction(LootDropContextActionProvider.DropAmountId));
            QuantitySelectorDialogView dialog = _view.QuantityDialog;
            var input = DialogField<TMP_InputField>(dialog, "_input");
            var slider = DialogField<UnityEngine.UI.Slider>(dialog, "_slider");
            var confirm = DialogField<UnityEngine.UI.Button>(dialog, "_confirmButton");
            Assert.That(slider.minValue, Is.EqualTo(1f));
            Assert.That(slider.maxValue, Is.EqualTo(4f));
            Assert.That(input.text, Is.EqualTo("1"));
            Assert.That(confirm.interactable, Is.True);

            Assert.That(input.onValidateInput("1", 1, 'a'), Is.EqualTo('\0'));
            Assert.That(input.onValidateInput("1", 1, '-'), Is.EqualTo('\0'));
            Assert.That(input.onValidateInput("", 0, '3'), Is.EqualTo('3'));

            input.text = "5";
            Assert.That(dialog.HasValidSelection, Is.False);
            Assert.That(confirm.interactable, Is.False);
            input.onEndEdit.Invoke(input.text);
            Assert.That(dialog.SelectedAmount, Is.EqualTo(1));
            Assert.That(input.text, Is.EqualTo("1"));

            input.text = "0";
            Assert.That(confirm.interactable, Is.False);
            input.text = "3a";
            Assert.That(confirm.interactable, Is.False);
            input.text = "3";
            Assert.That(confirm.interactable, Is.True);
            slider.value = 4f;
            Assert.That(dialog.SelectedAmount, Is.EqualTo(4));
            Assert.That(input.text, Is.EqualTo("4"));
            yield return UiTick(() => DialogField<UnityEngine.UI.Button>(dialog, "_cancelButton").onClick.Invoke());
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextDropAmount_SlotRevisionChangeClosesDialogWithoutDropping()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 5, RaidLootOrigin.Dungeon));
            OpenUiContext(0);
            yield return UiTick(() => ClickUiContextAction(LootDropContextActionProvider.DropAmountId));
            QuantitySelectorDialogView dialog = _view.QuantityDialog;
            Assert.That(dialog.IsOpen, Is.True);

            yield return UiTick(() => GrantUiLoot(Bone, 1, RaidLootOrigin.Dungeon));
            InvokeMethod(_presenter, "RefreshPlayerPanel");

            Assert.That(dialog.IsOpen, Is.False);
            Assert.That(GetPresenterField(_presenter, "_pendingQuantityCommit"), Is.Null);
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(6));
            Assert.That(CountRunnerPickups(), Is.Zero);
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextSplit_ConfirmUsesLowestEmptySlotAndPreservesOrigin()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 5, PlayerOrigin(2)));
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot before), Is.True);
            int revision = _uiReceiver.Revision;
            OpenUiContext(0);
            yield return UiTick(() => ClickUiContextAction(new LootContextActionId("inventory.split")));
            QuantitySelectorDialogView dialog = _view.QuantityDialog;
            Assert.That(dialog, Is.Not.Null);
            Assert.That(dialog.IsOpen, Is.True);
            DialogField<TMP_InputField>(dialog, "_input").text = "2";
            yield return UiTick(() => DialogField<UnityEngine.UI.Button>(dialog, "_confirmButton").onClick.Invoke());
            yield return WaitForUi(() => _uiReceiver.Revision != revision);
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot source), Is.True);
            Assert.That(_uiReceiver.TryGetInventorySlot(1, out LootInventorySlot destination), Is.True);
            Assert.That(source.Quantity, Is.EqualTo(3));
            Assert.That(destination.Quantity, Is.EqualTo(2));
            Assert.That(source.CatalogIndex, Is.EqualTo(before.CatalogIndex));
            Assert.That(destination.CatalogIndex, Is.EqualTo(before.CatalogIndex));
            Assert.That(source.Origin, Is.EqualTo(before.Origin));
            Assert.That(destination.Origin, Is.EqualTo(before.Origin));
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(5));
            Assert.That(_uiReceiver.Revision, Is.EqualTo(revision + 1));
            Assert.That(CountRunnerPickups(), Is.Zero);
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextSplit_DownedBeforeProcessingRejectsWithoutMutation()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 5, RaidLootOrigin.Dungeon));
            var split = _uiReceiver.GetComponent<PlayerLootSplitNetworkController>();
            Assert.That(split, Is.Not.Null);
            LootTransferFailureReason? confirmation = null;
            split.SplitConfirmed += reason => confirmation = reason;
            int revision = _uiReceiver.Revision;
            var before = ReadUiInventory();
            yield return UiTick(() =>
            {
                Assert.That(split.TryRequestSplit(0, 2, 1, revision), Is.True);
                Assert.That(_uiReceiver.GetComponent<PlayerDownedStateNetworkController>().TryEnterDowned(), Is.True);
            });
            yield return WaitForUi(() => confirmation.HasValue);
            Assert.That(confirmation.Value, Is.EqualTo(LootTransferFailureReason.PlayerUnavailable));
            Assert.That(split.HasRequestInFlight, Is.False);
            Assert.That(split.TryRequestSplit(0, 2, 1, revision), Is.False);
            Assert.That(ReadUiInventory(), Is.EqualTo(before));
            Assert.That(_uiReceiver.Revision, Is.EqualTo(revision));
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(5));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextSplit_GapBelowReducedCapacityUsesLowestEmptyAddress()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() =>
            {
                GrantUiLoot(Bone, 6, RaidLootOrigin.Dungeon);
                Assert.That(_uiReceiver.TrySplitStack(0, 1, 3, _uiReceiver.Revision), Is.EqualTo(LootTransferFailureReason.None));
                EquipmentTestContent.SetField(_uiReceiver, "_slotCapacity", 3);
            });
            int revision = _uiReceiver.Revision;
            OpenUiContext(0);
            yield return UiTick(() => ClickUiContextAction(new LootContextActionId("inventory.split")));
            QuantitySelectorDialogView dialog = _view.QuantityDialog;
            DialogField<TMP_InputField>(dialog, "_input").text = "2";
            yield return UiTick(() => DialogField<UnityEngine.UI.Button>(dialog, "_confirmButton").onClick.Invoke());
            yield return WaitForUi(() => _uiReceiver.Revision != revision);

            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot source), Is.True);
            Assert.That(_uiReceiver.TryGetInventorySlot(1, out LootInventorySlot lowestEmpty), Is.True);
            Assert.That(_uiReceiver.TryGetInventorySlot(2, out LootInventorySlot untouched), Is.True);
            Assert.That(_uiReceiver.TryGetInventorySlot(3, out LootInventorySlot existing), Is.True);
            Assert.That(source.Quantity, Is.EqualTo(3));
            Assert.That(lowestEmpty.Quantity, Is.EqualTo(2));
            Assert.That(untouched.IsEmpty, Is.True);
            Assert.That(existing.Quantity, Is.EqualTo(1));
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(6));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextSplit_NoFreeCapacityPresentsDisabledAction()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() =>
            {
                GrantUiLoot(Bone, 5, RaidLootOrigin.Dungeon);
                EquipmentTestContent.SetField(_uiReceiver, "_slotCapacity", 1);
            });
            OpenUiContext(0);
            var actions = (System.Collections.Generic.List<LootContextActionDescriptor>)GetPresenterField(_presenter, "_contextActions");
            var action = actions.Find(candidate => candidate.Id == new LootContextActionId("inventory.split"));
            Assert.That(action.Label, Is.EqualTo("Dividir"));
            Assert.That(action.IsEnabled, Is.False);
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(5));
        }

        private static T DialogField<T>(QuantitySelectorDialogView dialog, string name) where T : class =>
            (T)typeof(QuantitySelectorDialogView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(dialog);

        private int CountRunnerPickups(int? expectedAmount = null)
        {
            int published = 0;
            foreach (NetworkLootPickup pickup in UnityEngine.Object.FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None))
            {
                if (pickup.Object == null || !pickup.Object.IsValid || pickup.Runner != _uiRunner) continue;
                published++;
                if (expectedAmount.HasValue) Assert.That(pickup.Amount, Is.EqualTo(expectedAmount.Value));
            }
            return published;
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextEquip_SecondSameOriginSlotLeavesFirstUntouched() => EquipThroughUi(useContext: true);

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalCtrlClick_EquipsTheClickedSlotAndLeavesTheFirstUntouched() =>
            EquipThroughUi(useContext: false, ctrlClick: true);

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalDragEquip_SecondOriginReachesEquipmentWithoutCanonicalFallback() => EquipThroughUi(useContext: false);

        private IEnumerator EquipThroughUi(bool useContext, bool ctrlClick = false)
        {
            yield return BeginPhysicalUi();
            _createdEquipmentContent = true;
            LootDefinition helmet = EquipmentTestContent.CreateArmorDefinition("physical_ui_helmet", LootCategory.Helmet);
            _uiCatalog = EquipmentTestContent.CreateCatalog(helmet);
            EquipmentTestContent.SetField(_uiReceiver, "_lootCatalog", _uiCatalog);
            var equipment = _uiReceiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            EquipmentTestContent.SetField(equipment, "_lootCatalog", _uiCatalog);
            SetPresenterField(_presenter, "_lootCatalog", _uiCatalog);
            yield return UiTick(() =>
            {
                GrantUiLoot(helmet.LootId, 1, RaidLootOrigin.Dungeon);
                GrantUiLoot(helmet.LootId, 1, useContext ? RaidLootOrigin.Dungeon : PlayerOrigin(2));
            });
            EquipmentOperationResult result = EquipmentOperationResult.None;
            equipment.EquipRequestResolved += observed => result = observed;
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot first), Is.True);
            if (useContext) OpenUiContext(1); else if (!ctrlClick) BeginUiDrag(1);
            else InvokeMethod(_presenter, "RefreshPlayerPanel");
            if (ctrlClick) ItemGestureInput.CtrlClick(PlayerSlots()[1]);
            else yield return UiTick(() =>
            {
                if (useContext) ClickUiContextAction(new LootContextActionId("equipment.fixed-slot"));
                else ((RaidInventorySlotView)typeof(RaidInventoryView).GetField("_helmetView",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_view))
                    .OnDrop(new PointerEventData(null) { button = PointerEventData.InputButton.Left });
            });
            yield return WaitForUi(() => result != EquipmentOperationResult.None);
            Assert.That(result, Is.EqualTo(EquipmentOperationResult.Succeeded));
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot remainingFirst), Is.True);
            Assert.That(remainingFirst, Is.EqualTo(first));
            Assert.That(_uiReceiver.TryGetInventorySlot(1, out LootInventorySlot selected), Is.True);
            Assert.That(selected.IsEmpty, Is.True);
            Assert.That(equipment.TryGetSlotRaidOrigin(EquipmentSlot.Helmet, out RaidLootOrigin origin), Is.True);
            Assert.That(origin, Is.EqualTo(useContext ? RaidLootOrigin.Dungeon : PlayerOrigin(2)));
        }

        // TASK-344 T6a-2 (S7, S8): a backpack drag is addressed by slot and revision, so the unit record never leaves the
        // receiver; the drop equips that exact unit and the drag back returns it, sockets and level intact.
        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalDrag_KeepsTheFiveSocketLeveledArmorRecordIntoTheEquipmentSlotAndOnUnequip()
        {
            yield return BeginPhysicalUi();
            _createdEquipmentContent = true;
            LootDefinition chest = EquipmentTestContent.CreateArmorDefinition("physical_ui_chest", LootCategory.Armor);
            LootDefinition gem = AssetDatabase.LoadAssetAtPath<LootDefinition>(
                "Assets/Scriptable Objects/Loot/Definitions/GEM_FORTITUDE_FRAGMENT.asset");
            Assert.That(gem, Is.Not.Null);
            _uiCatalog = EquipmentTestContent.CreateCatalog(chest, gem);
            EquipmentTestContent.SetField(_uiReceiver, "_lootCatalog", _uiCatalog);
            var equipment = _uiReceiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            EquipmentTestContent.SetField(equipment, "_lootCatalog", _uiCatalog);
            SetPresenterField(_presenter, "_lootCatalog", _uiCatalog);
            Assert.That(WeaponGemSocket.TryCreateOccupied(gem.LootId, out WeaponGemSocket socket, out string error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { socket, socket, default, socket, socket },
                out GemSocketSet sockets, out error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, sockets, 3, _uiCatalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            Assert.That(record.IsEmpty, Is.False);

            yield return UiTick(() =>
            {
                Assert.That(_uiReceiver.TryReceiveEquipmentUnit(chest.LootId, PlayerOrigin(2), record,
                    out LootTransferFailureReason failure), Is.True, failure.ToString());
                Assert.That(_uiReceiver.TryReceiveEquipmentUnit(chest.LootId, RaidLootOrigin.Dungeon, default,
                    out failure), Is.True, failure.ToString());
            });
            EquipmentOperationResult result = EquipmentOperationResult.None;
            equipment.EquipRequestResolved += observed => result = observed;

            BeginUiDrag(0);
            var armorView = (RaidInventorySlotView)typeof(RaidInventoryView).GetField("_armorView",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_view);
            yield return UiTick(() =>
                armorView.OnDrop(new PointerEventData(null) { button = PointerEventData.InputButton.Left }));
            yield return WaitForUi(() => result != EquipmentOperationResult.None);

            Assert.That(result, Is.EqualTo(EquipmentOperationResult.Succeeded));
            Assert.That(equipment.TryGetSlotRecord(EquipmentSlot.Armor, out EquipmentUnitNetworkData equipped), Is.True);
            Assert.That(equipped, Is.EqualTo(record), "The dragged unit keeps every socket and its armor level.");
            Assert.That(_uiReceiver.TryGetInventorySlotRecord(0, out EquipmentUnitNetworkData vacated), Is.True);
            Assert.That(vacated.IsEmpty, Is.True);
            Assert.That(_uiReceiver.TryGetInventorySlot(1, out LootInventorySlot plain), Is.True);
            Assert.That(plain.Quantity, Is.EqualTo(1), "The plain chest stayed behind as its own unit.");

            result = EquipmentOperationResult.None;
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            equipment.EquipRequestResolved += observed => result = observed;
            yield return UiTick(() => Assert.That(equipment.TryRequestUnequip(EquipmentSlot.Armor), Is.True));
            yield return WaitForUi(() => result != EquipmentOperationResult.None);
            Assert.That(result, Is.EqualTo(EquipmentOperationResult.Succeeded));
            Assert.That(equipment.TryGetSlotRecord(EquipmentSlot.Armor, out EquipmentUnitNetworkData cleared), Is.True);
            Assert.That(cleared.IsEmpty, Is.True);
            Assert.That(_uiReceiver.TryGetInventorySlotRecord(0, out EquipmentUnitNetworkData returned), Is.True);
            Assert.That(returned, Is.EqualTo(record), "The unit returns to the backpack with the same record.");
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot slot), Is.True);
            Assert.That(slot.Origin, Is.EqualTo(PlayerOrigin(2)));
            RaidInventorySlotData cell = SlotData(PlayerSlots()[0]);
            Assert.That(cell.LootId, Is.EqualTo(chest.LootId));
            Assert.That(cell.Amount, Is.EqualTo(1));
        }

        // TASK-344 T6a-3: the container stores the two-word record, so a socketed unit deposits whole. This replaces the T6a-2
        // test that pinned the refusal of such a deposit ("a unit the container cannot carry").
        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalDragDeposit_OfASocketedUnit_CarriesItsRecordIntoTheContainer()
        {
            yield return BeginPhysicalUi();
            _createdEquipmentContent = true;
            LootDefinition chest = EquipmentTestContent.CreateArmorDefinition("physical_ui_chest", LootCategory.Armor);
            LootDefinition gem = AssetDatabase.LoadAssetAtPath<LootDefinition>(
                "Assets/Scriptable Objects/Loot/Definitions/GEM_FORTITUDE_FRAGMENT.asset");
            UseUiCatalog(EquipmentTestContent.CreateCatalog(chest, gem));
            Assert.That(WeaponGemSocket.TryCreateOccupied(gem.LootId, out WeaponGemSocket socket, out string error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { socket }, out GemSocketSet sockets, out error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, sockets, 2, _uiCatalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            yield return UiTick(() => Assert.That(_uiReceiver.TryReceiveEquipmentUnit(chest.LootId, RaidLootOrigin.Dungeon,
                record, out _), Is.True));
            NetworkLootContainer container = BindUiEquipmentContainer(Array.Empty<LootEntry>());

            BeginUiDrag(0);
            yield return UiTick(() => DropUiOnContainer());
            yield return WaitForUi(() => container.GetLootAmount(chest.LootId) == 1 &&
                !_uiReceiver.GetComponent<PlayerLootTransferNetworkController>().HasRequestInFlight);

            Assert.That(container.TryGetWeaponUnit(0, out ContainerWeaponUnit stored), Is.True);
            Assert.That(stored.Record, Is.EqualTo(record), "The container keeps every socket and the armor level.");
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot vacated), Is.True);
            Assert.That(vacated.IsEmpty, Is.True, "The unit left the backpack.");
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContainer_ShowsEveryEquipmentPieceAsItsOwnCell_AndTakeAllMovesOneTransferPerUnit()
        {
            yield return BeginPhysicalUi();
            _createdEquipmentContent = true;
            LootDefinition chest = EquipmentTestContent.CreateArmorDefinition("physical_ui_chest", LootCategory.Armor);
            LootDefinition boots = EquipmentTestContent.CreateArmorDefinition("physical_ui_boots", LootCategory.Boots);
            LootDefinition gem = AssetDatabase.LoadAssetAtPath<LootDefinition>(
                "Assets/Scriptable Objects/Loot/Definitions/GEM_FORTITUDE_FRAGMENT.asset");
            UseUiCatalog(EquipmentTestContent.CreateCatalog(chest, boots, gem));
            Assert.That(WeaponGemSocket.TryCreateOccupied(gem.LootId, out WeaponGemSocket socket, out string error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { socket, socket }, out GemSocketSet sockets,
                out error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, sockets, 3, _uiCatalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            // Three identical plain boots and one socketed chest: four units, four entries.
            NetworkLootContainer container = BindUiEquipmentContainer(new[] { new LootEntry(boots.LootId, 3) });
            yield return UiTick(() =>
            {
                var request = new LootTransferRequest(new EntityId(int.MaxValue), container.Id, chest.LootId, 1, _uiRunner.Tick);
                Assert.That(container.ValidateReceive(request), Is.EqualTo(LootTransferFailureReason.None));
                Assert.That(RaidLootOriginTransfer.TryCreate(PlayerOrigin(2), 1, out RaidLootOriginTransfer transfer), Is.True);
                transfer = transfer.WithRecord(record);
                Assert.That(container.ValidateRaidLootOriginReceive(request, transfer), Is.EqualTo(LootTransferFailureReason.None));
                container.CommitRaidLootReceive(request, transfer);
            });
            InvokeMethod(_presenter, "RefreshContainerPanel");

            RaidInventorySlotData[] bootCells = ContainerCells(boots.LootId);
            Assert.That(bootCells, Has.Length.EqualTo(3), "Three identical plain boots are three cells.");
            foreach (RaidInventorySlotData cell in bootCells)
            {
                Assert.That(cell.Amount, Is.EqualTo(1), "No cell reads as a stack.");
                Assert.That(cell.HasSourceUnitAddress, Is.True);
                Assert.That(cell.SourceUnitRecord.IsEmpty, Is.True);
            }
            RaidInventorySlotData[] chestCells = ContainerCells(chest.LootId);
            Assert.That(chestCells, Has.Length.EqualTo(1));
            Assert.That(chestCells[0].SourceUnitRecord, Is.EqualTo(record));

            var transferController = _uiReceiver.GetComponent<PlayerLootTransferNetworkController>();
            int confirmations = 0;
            void CountConfirmation(LootTransferConfirmation confirmation) { if (confirmation.Result.Success) confirmations++; }
            transferController.TransferConfirmed += CountConfirmation;
            try
            {
                InvokeMethod(_presenter, "OnTakeAllRequested");
                yield return WaitForUi(() => container.IsEmpty && !transferController.HasRequestInFlight);
            }
            finally
            {
                transferController.TransferConfirmed -= CountConfirmation;
            }

            Assert.That(confirmations, Is.EqualTo(4), "Take All performs one transfer per unit.");
            Assert.That(_uiReceiver.OccupiedSlotCount, Is.EqualTo(4), "Four units, four backpack slots.");
            int plainBoots = 0;
            int socketedChests = 0;
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
            {
                if (!_uiReceiver.TryGetInventorySlot(index, out LootInventorySlot slot) || !slot.IsValid) continue;
                Assert.That(slot.Quantity, Is.EqualTo(1));
                Assert.That(_uiReceiver.TryGetInventorySlotRecord(index, out EquipmentUnitNetworkData held), Is.True);
                Assert.That(_uiCatalog.TryGetByIndex(slot.CatalogIndex, out LootDefinition definition), Is.True);
                if (definition.LootId == boots.LootId && held.IsEmpty) plainBoots++;
                else if (definition.LootId == chest.LootId && held.Equals(record)) socketedChests++;
            }
            Assert.That(plainBoots, Is.EqualTo(3));
            Assert.That(socketedChests, Is.EqualTo(1), "The socketed chest arrived with its exact record.");
        }

        [Test]
        public void TakeAllState_CapturesOneStepPerEquipmentUnit_EachWithItsOwnRecordAndOnlyStacksAggregate()
        {
            try
            {
                LootDefinition boots = EquipmentTestContent.CreateArmorDefinition("take_all_boots", LootCategory.Boots);
                LootDefinition chest = EquipmentTestContent.CreateArmorDefinition("take_all_chest", LootCategory.Armor);
                LootDefinition bone = EquipmentTestContent.CreateNonEquippableDefinition("take_all_bone");
                LootDefinitionCatalog catalog = EquipmentTestContent.CreateCatalog(boots, chest, bone);
                Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { default(WeaponGemSocket) }, out GemSocketSet sockets,
                    out string error), Is.True, error);
                Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, sockets, 1, catalog,
                    out EquipmentUnitNetworkData record, out error), Is.True, error);
                var cells = new System.Collections.Generic.List<RaidInventorySlotData>
                {
                    RaidInventorySlotData.CreateContainerUnit(boots, null, 0, default, null, catalog),
                    RaidInventorySlotData.CreateContainerUnit(boots, null, 1, default, null, catalog),
                    RaidInventorySlotData.CreateContainerUnit(chest, null, 2, record, null, catalog),
                    RaidInventorySlotData.CreateContainerUnit(boots, null, 3, default, null, catalog),
                    RaidInventorySlotData.Create(new LootEntry(bone.LootId, 4), bone, null)
                };
                var state = new RaidLootTakeAllState();
                Assert.That(state.TryBegin(cells), Is.True);

                var steps = new System.Collections.Generic.List<(LootId Id, int Unit, EquipmentUnitNetworkData Record)>();
                while (state.IsActive)
                {
                    LootId current = state.CurrentLootId;
                    steps.Add((current, state.CurrentUnitIndex, state.CurrentUnitRecord));
                    Assert.That(state.TryMarkRequestSent(current), Is.True);
                    Assert.That(state.TryAdvance(current), Is.True);
                }

                Assert.That(steps, Is.EqualTo(new[]
                {
                    (boots.LootId, 0, default(EquipmentUnitNetworkData)), (boots.LootId, 1, default(EquipmentUnitNetworkData)),
                    (chest.LootId, 2, record), (boots.LootId, 3, default(EquipmentUnitNetworkData)),
                    (bone.LootId, -1, default(EquipmentUnitNetworkData))
                }), "Every piece is a step of its own; the bone stack is one step for its whole amount.");
            }
            finally
            {
                EquipmentTestContent.Cleanup();
            }
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContext_RevisionChangeClosesMenuAndCannotRetargetSameItem()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, checked(Definition(Bone).StackMax + 1), RaidLootOrigin.Dungeon));
            OpenUiContext(1);
            int captured = _uiReceiver.Revision;
            yield return UiTick(() => GrantUiLoot(new LootId("coins"), 1, RaidLootOrigin.Dungeon));
            yield return WaitForUi(() => (int)GetPresenterField(_presenter, "_observedPlayerLootSequence") == _uiReceiver.Revision);
            Assert.That(_uiReceiver.Revision, Is.Not.EqualTo(captured));
            Assert.That(_view.ContextMenu.IsOpen, Is.False);
            Assert.That(((LootContextActionContext)GetPresenterField(_presenter, "_contextActionContext")).IsValid, Is.False);
            int amount = _uiReceiver.GetLootAmount(Bone);
            yield return UiTick(() =>
            {
                // Invoke the real pooled button even though its menu root is now hidden.
                ClickUiContextAction(LootDropContextActionProvider.DropAllId);
                Assert.That(_uiReceiver.GetComponent<PlayerLootDropNetworkController>().HasRequestInFlight, Is.False);
            });
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(amount));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalDrag_RevisionChangeCancelsPayloadBeforeDestinationAction()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, checked(Definition(Bone).StackMax + 1), RaidLootOrigin.Dungeon));
            NetworkLootContainer container = BindUiContainer();
            BeginUiDrag(1);
            yield return UiTick(() => GrantUiLoot(new LootId("coins"), 1, RaidLootOrigin.Dungeon));
            yield return WaitForUi(() => (int)GetPresenterField(_presenter, "_observedPlayerLootSequence") == _uiReceiver.Revision);
            Assert.That(((DragPayload)GetPresenterField(_presenter, "_activeDrag")).IsValid, Is.False);
            int amount = _uiReceiver.GetLootAmount(Bone);
            yield return UiTick(() =>
            {
                DropUiOnContainer();
                Assert.That(_uiReceiver.GetComponent<PlayerLootTransferNetworkController>().HasRequestInFlight, Is.False);
            });
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(amount));
            Assert.That(container.GetLootAmount(Bone), Is.Zero);
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContext_StaleRevisionAtDispatchRejectsBeforePresentationRefresh()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, checked(Definition(Bone).StackMax + 1), RaidLootOrigin.Dungeon));
            NetworkLootContainer container = BindUiContainer();
            OpenUiContext(1);
            int captured = _uiReceiver.Revision;
            int containerRevision = container.LootChangeSequence;
            int equipmentRevision = _uiReceiver.GetComponent<PlayerWeaponEquipmentNetworkController>().EquipmentRevision;
            LootInventorySlot[] inventory = null;
            int revision = -1;
            int dropNotifications = 0;
            var drop = _uiReceiver.GetComponent<PlayerLootDropNetworkController>();
            drop.RequestInFlightChanged += _ => dropNotifications++;
            drop.DropConfirmed += _ => dropNotifications++;
            drop.TransportRejected += _ => dropNotifications++;
            yield return UiTick(() =>
            {
                GrantUiLoot(new LootId("coins"), 1, RaidLootOrigin.Dungeon);
                revision = _uiReceiver.Revision;
                inventory = ReadUiInventory();
                Assert.That(revision, Is.Not.EqualTo(captured));
                Assert.That((int)GetPresenterField(_presenter, "_observedPlayerLootSequence"), Is.EqualTo(captured));
                Assert.That(SlotData(PlayerSlots()[1]).ExpectedInventoryRevision, Is.EqualTo(captured));
                Assert.That(_view.ContextMenu.IsOpen, Is.True, "Refresh must not have dismissed this menu yet.");
                Assert.That(((LootContextActionContext)GetPresenterField(_presenter, "_contextActionContext"))
                    .ExpectedInventoryRevision, Is.EqualTo(captured));
                // No yield or refresh between the authoritative mutation and this real button click.
                ClickUiContextAction(LootDropContextActionProvider.DropAllId);
                Assert.That((int)GetPresenterField(_presenter, "_observedPlayerLootSequence"), Is.EqualTo(captured));
                Assert.That(_view.ContextMenu.IsOpen, Is.False);
                Assert.That(((LootContextActionContext)GetPresenterField(_presenter, "_contextActionContext")).IsValid, Is.False);
                AssertUiNoGameplayMutation(inventory, revision, container, containerRevision, equipmentRevision);
            });
            yield return UiTick(() => { });
            AssertUiNoGameplayMutation(inventory, revision, container, containerRevision, equipmentRevision);
            Assert.That(dropNotifications, Is.Zero, "A stale UI action must not send even an authority-rejected request.");
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalDrag_StaleRevisionAtDispatchRejectsBeforePresentationRefresh()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, checked(Definition(Bone).StackMax + 1), RaidLootOrigin.Dungeon));
            NetworkLootContainer container = BindUiContainer();
            BeginUiDrag(1);
            int captured = _uiReceiver.Revision;
            int containerRevision = container.LootChangeSequence;
            int equipmentRevision = _uiReceiver.GetComponent<PlayerWeaponEquipmentNetworkController>().EquipmentRevision;
            LootInventorySlot[] inventory = null;
            int revision = -1;
            int transferNotifications = 0;
            var transfer = _uiReceiver.GetComponent<PlayerLootTransferNetworkController>();
            transfer.RequestInFlightChanged += _ => transferNotifications++;
            transfer.TransferConfirmed += _ => transferNotifications++;
            transfer.TransportRejected += _ => transferNotifications++;
            yield return UiTick(() =>
            {
                GrantUiLoot(new LootId("coins"), 1, RaidLootOrigin.Dungeon);
                revision = _uiReceiver.Revision;
                inventory = ReadUiInventory();
                Assert.That(revision, Is.Not.EqualTo(captured));
                Assert.That((int)GetPresenterField(_presenter, "_observedPlayerLootSequence"), Is.EqualTo(captured));
                Assert.That(SlotData(PlayerSlots()[1]).ExpectedInventoryRevision, Is.EqualTo(captured));
                DragPayload payload = (DragPayload)GetPresenterField(_presenter, "_activeDrag");
                Assert.That(payload.IsValid, Is.True, "Refresh must not have canceled this drag yet.");
                Assert.That(payload.ExpectedInventoryRevision, Is.EqualTo(captured));
                // No yield or refresh between the authoritative mutation and this real destination drop.
                DropUiOnContainer();
                Assert.That((int)GetPresenterField(_presenter, "_observedPlayerLootSequence"), Is.EqualTo(captured));
                Assert.That(((DragPayload)GetPresenterField(_presenter, "_activeDrag")).IsValid, Is.False);
                Assert.That(transfer.DebugTryGetInFlightIdentity(out _), Is.False);
                AssertUiNoGameplayMutation(inventory, revision, container, containerRevision, equipmentRevision);
            });
            yield return UiTick(() => { });
            AssertUiNoGameplayMutation(inventory, revision, container, containerRevision, equipmentRevision);
            Assert.That(transferNotifications, Is.Zero, "A stale UI drop must not send even an authority-rejected request.");
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContextConsume_ClickedDungeonStillSpendsDefinitionPlayerFirst()
        {
            yield return BeginPhysicalUi();
            var potion = new LootId("CON_HEALTH_POTION");
            PlayerCharacter player = _uiReceiver.GetComponent<PlayerCharacter>();
            yield return UiTick(() =>
            {
                GrantUiLoot(potion, 1, RaidLootOrigin.Dungeon);
                GrantUiLoot(potion, 1, PlayerOrigin(2));
                player.ApplyDamage(new DamageRequest(new EntityId(123), player.Id, 20,
                    DamageType.TrueDamage, Vector2.right, Vector2.zero, _uiRunner.Tick));
            });
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot dungeon), Is.True);
            bool confirmed = false;
            _uiReceiver.GetComponent<PlayerConsumableNetworkController>().ConsumeConfirmed += _ => confirmed = true;
            OpenUiContext(0);
            yield return UiTick(() => ClickUiContextAction(LootConsumeContextActionProvider.ConsumeId));
            yield return WaitForUi(() => confirmed);
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot remainingDungeon), Is.True);
            Assert.That(remainingDungeon, Is.EqualTo(dungeon), "Usar is definition-based, not clicked-origin extraction.");
            Assert.That(_uiReceiver.TryGetInventorySlot(1, out LootInventorySlot spentPlayer), Is.True);
            Assert.That(spentPlayer.IsEmpty, Is.True);
            Assert.That(_uiReceiver.GetLootAmount(potion), Is.EqualTo(1));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContext_RepeatedBindDisableReenableRetainsOneWorkingDispatch()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 1, RaidLootOrigin.Dungeon));
            var drop = _uiReceiver.GetComponent<PlayerLootDropNetworkController>();
            int confirmations = 0;
            drop.DropConfirmed += result =>
            {
                Assert.That(result.Result.Success, Is.True);
                Assert.That(result.Result.DroppedAmount, Is.EqualTo(1));
                confirmations++;
            };
            // The view now has an active host, so real presenter enable/disable callbacks
            // are meaningful here. Personal mode needs no fabricated container watchdog state.
            _presenter.enabled = true;
            for (int cycle = 0; cycle < 2; cycle++)
            {
                _presenter.Bind(_uiReceiver, _inputReader, _uiReceiver.GetComponent<PlayerInteractionNetworkController>(),
                    _uiReceiver.GetComponent<PlayerLootTransferNetworkController>(), drop,
                    _uiReceiver.GetComponent<PlayerConsumableNetworkController>(),
                    _uiReceiver.GetComponent<PlayerWeaponEquipmentNetworkController>(), _uiRunner, _uiReceiver.transform,
                    splitController: _uiReceiver.GetComponent<PlayerLootSplitNetworkController>());
                InvokeMethod(_presenter, "OpenPersonalInventory");
                OpenUiContext(0);
                Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(1));
                _presenter.enabled = false;
                Assert.That(_presenter.IsOpen, Is.False);
                Assert.That(_view.IsOpen, Is.False);
                Assert.That(_view.ContextMenu.IsOpen, Is.False);
                Assert.That(ReadSuppressionCount(_inputReader), Is.Zero);
                _presenter.enabled = true;
                Assert.That(_presenter.IsOpen, Is.False, "Reenable must not replay the old open intention.");
                Assert.That(_view.IsOpen, Is.False);
                yield return null;
            }
            InvokeMethod(_presenter, "OpenPersonalInventory");
            OpenUiContext(0);
            Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(1));
            yield return UiTick(() => ClickUiContextAction(LootDropContextActionProvider.DropAllId));
            yield return WaitForUi(() => confirmations > 0);
            yield return UiTick(() => { });
            Assert.That(confirmations, Is.EqualTo(1));
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.Zero);
            Assert.That(drop.HasRequestInFlight, Is.False);
            _presenter.Close();
            Assert.That(ReadSuppressionCount(_inputReader), Is.Zero);
        }

        // Reuses the existing production prefab, runner composition and tick driver. The
        // fixture's disabled presenter drives an active real view and real authoritative endpoints.
        private IEnumerator BeginPhysicalUi()
        {
            var owner = new GameObject("PhysicalRaidUiTestRunner");
            _uiRunner = owner.AddComponent<NetworkRunner>();
            owner.AddComponent<EntityRegistry>();
            Assert.That(PlayModeRunnerComposition.AddLocalInputContext(_uiRunner).TryRegister(_inputReader), Is.True);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_uiRunner);
            _uiDriver = owner.AddComponent<ExtractionProgressSimulationDriver>();
            _uiRunner.ProvideInput = true;
            var start = _uiRunner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single, SessionName = $"physical-ui-{Guid.NewGuid():N}",
                SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            Assert.That(CharacterAttributeState.TryCreate(5, 5, 5, 5, 5, 5, 0, out CharacterAttributeState attributes), Is.True);
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId participantId), Is.True);
            NetworkObject participant = _uiRunner.Spawn(UiPrefab("c39d451563bae6e43934008a0dadc6d6"),
                inputAuthority: null, onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>()
                    .Initialize("physical-ui-profile", participantId, attributes, ExperienceCurve.InitialLevel, 0, "physical-ui-generation"));
            NetworkObject avatar = _uiRunner.Spawn(UiPrefab("fea3a7b256f965a4eb9b965832939741"),
                Vector3.zero, Quaternion.identity, _uiRunner.LocalPlayer,
                onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant));
            ExtractionProgressTestAssertions.AssertRegistered(_uiRunner, avatar);
            _uiReceiver = avatar.GetComponent<PlayerLootReceiver>();
            _uiCatalog = _uiReceiver.LootCatalog;
            Assert.That(_uiReceiver.HasInputAuthority, Is.True);
            SetPresenterField(_presenter, "_lootCatalog", _uiCatalog);
            _presenter.Bind(_uiReceiver, _inputReader, avatar.GetComponent<PlayerInteractionNetworkController>(),
                avatar.GetComponent<PlayerLootTransferNetworkController>(), avatar.GetComponent<PlayerLootDropNetworkController>(),
                avatar.GetComponent<PlayerConsumableNetworkController>(), avatar.GetComponent<PlayerWeaponEquipmentNetworkController>(),
                _uiRunner, avatar.transform, splitController: avatar.GetComponent<PlayerLootSplitNetworkController>());
            InvokeMethod(_presenter, "Subscribe");
            InvokeMethod(_presenter, "OpenPersonalInventory");
            Assert.That(_view.IsOpen, Is.True);
            Assert.That(_view.ScreenRootRect.gameObject.activeInHierarchy, Is.True);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator StopPhysicalUi()
        {
            if (_uiRunner == null) yield break;
            if (_presenter != null) _presenter.Unbind();
            if (_uiRunner.IsRunning)
            {
                var shutdown = _uiRunner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }
            if (_uiRunner != null) UnityEngine.Object.DestroyImmediate(_uiRunner.gameObject);
            _uiRunner = null;
            if (_createdEquipmentContent) EquipmentTestContent.Cleanup();
            _createdEquipmentContent = false;
            CleanupFixture();
        }

        private NetworkObject UiPrefab(string guid)
        {
            NetworkPrefabId id = _uiRunner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            Assert.That(id.IsValid, Is.True, guid);
            return _uiRunner.Config.PrefabTable.Load(id, true);
        }

        private LootDefinition Definition(LootId id)
        {
            Assert.That(_uiCatalog.TryGet(id.Value, out LootDefinition definition), Is.True, id.Value);
            return definition;
        }

        private void GrantUiLoot(LootId id, int amount, RaidLootOrigin origin)
        {
            var request = new LootTransferRequest(new EntityId(int.MaxValue), _uiReceiver.Id, id, amount, _uiRunner.Tick);
            Assert.That(_uiReceiver.ValidateReceive(request), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(RaidLootOriginTransfer.TryCreate(origin, amount, out RaidLootOriginTransfer transfer), Is.True);
            Assert.That(_uiReceiver.ValidateRaidLootOriginReceive(request, transfer), Is.EqualTo(LootTransferFailureReason.None));
            _uiReceiver.CommitRaidLootReceive(request, transfer);
        }

        private void ExtractUiSlot(int index, int amount)
        {
            var request = new LootTransferRequest(_uiReceiver.Id, _uiReceiver.Id, Bone, amount, _uiRunner.Tick, index, _uiReceiver.Revision);
            Assert.That(_uiReceiver.ValidateExtraction(request), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(_uiReceiver.TryResolveRaidLootOriginTransfer(request, out RaidLootOriginTransfer transfer), Is.True);
            _uiReceiver.CommitRaidLootExtraction(request, transfer);
        }

        private NetworkLootContainer BindUiContainer()
        {
            bool initialized = false;
            NetworkObject spawned = _uiRunner.Spawn(UiPrefab("2c19a78647c64b84a765ff0280706b7d"),
                Vector3.right, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (runner, instance) => initialized = instance.GetComponent<NetworkLootContainer>()
                    .TrySetInitialContentOverride(runner, instance, Array.Empty<LootEntry>()));
            Assert.That(initialized, Is.True);
            NetworkLootContainer container = spawned.GetComponent<NetworkLootContainer>();
            SetPresenterField(_presenter, "_container", container);
            SetPresenterMode(_presenter, 2);
            Physics2D.SyncTransforms();
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            // Deliberately retain the authored container pool and strict logs. Its known
            // six-versus-thirty shortage is not repaired or ignored by this player-UI test.
            InvokeMethod(_presenter, "RefreshContainerPanel");
            _view.SetContainerPanelVisible(true);
            return container;
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContainer_ShowsEachWeaponUnitInItsOwnCellWithItsGemTooltip()
        {
            yield return BeginPhysicalUi();
            NetworkLootContainer container = BindUiWeaponContainer();
            WeaponInstanceModifiersNetworkData socketed = SocketedSwordData();
            yield return UiTick(() => GrantContainerUnit(container, socketed));
            InvokeMethod(_presenter, "RefreshContainerPanel");

            RaidInventorySlotData[] swords = ContainerCells(UiSword);
            Assert.That(swords, Has.Length.EqualTo(2), "Each sword unit has its own cell.");
            Assert.That(swords[0].SourceUnitIndex, Is.EqualTo(0));
            Assert.That(swords[0].SourceUnitRecord.IsEmpty, Is.True);
            Assert.That(swords[0].Amount, Is.EqualTo(1));
            Assert.That(swords[0].Tooltip.Body, Does.Not.Contain("Bono de gemas"));
            Assert.That(swords[1].SourceUnitIndex, Is.EqualTo(1));
            Assert.That(swords[1].SourceUnitRecord, Is.EqualTo(RecordOf(socketed)));
            Assert.That(swords[1].Amount, Is.EqualTo(1));
            Assert.That(swords[1].Tooltip.Body, Does.Contain("Fragmento de Fortaleza"));
            Assert.That(swords[1].Tooltip.Body, Does.Not.Contain("Bono de gemas"));
            RaidInventorySlotData[] bones = ContainerCells(Bone);
            Assert.That(bones, Has.Length.EqualTo(1));
            Assert.That(bones[0].HasSourceUnitAddress, Is.False, "Stacks keep the aggregate request path.");
        }

        // Gem audit P1 (S4 wiring): the Raid carries a gem's catalog index only, so a loose gem shows the effect its definition (type
        // and size) gives it, from the presenter's configured GemEffectConfig, and never a secondary effect.
        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator RaidBackpack_ALooseGemTooltipShowsItsPrimaryEffectAndNoSecondary()
        {
            yield return BeginPhysicalUi();
            var perfect = new LootId("GEM_SWIFTNESS_PERFECT");
            Definition(perfect);
            yield return UiTick(() => GrantUiLoot(perfect, 1, RaidLootOrigin.Dungeon));
            InvokeMethod(_presenter, "RefreshPlayerPanel");

            RaidInventorySlotData gem = Array.Find(Array.ConvertAll(PlayerSlots(), SlotData),
                data => data.IsOccupied && data.LootId == perfect);

            Assert.That(gem.IsOccupied, Is.True, "The gem reached the backpack.");
            Assert.That(gem.Tooltip.Details.Properties, Is.EqualTo(new[]
            {
                new EquipmentTooltipProperty("Categoría", "Ofensiva"),
                new EquipmentTooltipProperty("Efecto", "+10% velocidad de ataque (máx. 40% en total)")
            }));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator RaidContainer_ALooseGemTooltipShowsItsPrimaryEffect_AndASocketedWeaponStillShowsNoGemEffectLine()
        {
            yield return BeginPhysicalUi();
            var fragment = new LootId("GEM_FORTITUDE_FRAGMENT");
            Definition(fragment);
            NetworkLootContainer container = BindUiWeaponContainer();
            WeaponInstanceModifiersNetworkData socketed = SocketedSwordData();
            yield return UiTick(() =>
            {
                GrantContainerUnit(container, socketed);
                var request = new LootTransferRequest(new EntityId(int.MaxValue), container.Id, fragment, 1, _uiRunner.Tick);
                Assert.That(container.ValidateReceive(request), Is.EqualTo(LootTransferFailureReason.None));
                Assert.That(RaidLootOriginTransfer.TryCreate(PlayerOrigin(2), 1, out RaidLootOriginTransfer transfer), Is.True);
                Assert.That(container.ValidateRaidLootOriginReceive(request, transfer), Is.EqualTo(LootTransferFailureReason.None));
                container.CommitRaidLootReceive(request, transfer);
            });
            InvokeMethod(_presenter, "RefreshContainerPanel");

            RaidInventorySlotData[] gems = ContainerCells(fragment);
            Assert.That(gems, Has.Length.EqualTo(1));
            Assert.That(gems[0].Tooltip.Details.Properties, Is.EqualTo(new[]
            {
                new EquipmentTooltipProperty("Categoría", "Defensiva"),
                new EquipmentTooltipProperty("Efecto", "+10 HP")
            }));
            RaidInventorySlotData[] swords = ContainerCells(UiSword);
            Assert.That(swords, Has.Length.EqualTo(2));
            Assert.That(swords[1].Tooltip.Body, Does.Contain("Fragmento de Fortaleza"));
            Assert.That(swords[1].Tooltip.Body, Does.Not.Contain("+10 HP"),
                "Raid equipment tooltips still list no gem effect lines (ItemInstanceArchitecture 6.6).");
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContainer_ShiftClickOnAWeaponCellWithdrawsExactlyThatUnit()
        {
            yield return BeginPhysicalUi();
            NetworkLootContainer container = BindUiWeaponContainer();
            WeaponInstanceModifiersNetworkData socketed = SocketedSwordData();
            yield return UiTick(() => GrantContainerUnit(container, socketed));
            InvokeMethod(_presenter, "RefreshContainerPanel");
            RaidInventorySlotView cell = ContainerCellView(UiSword, socketed);

            ItemGestureInput.ShiftClick(cell);
            yield return WaitForUi(() => container.GetLootAmount(UiSword) == 1 &&
                !_uiReceiver.GetComponent<PlayerLootTransferNetworkController>().HasRequestInFlight);

            Assert.That(container.TryGetWeaponUnit(0, out ContainerWeaponUnit plain), Is.True);
            Assert.That(plain.IsEmpty, Is.False, "The plain sword stays in the container.");
            Assert.That(plain.Record.IsEmpty, Is.True);
            Assert.That(CountReceiverUnits(socketed), Is.EqualTo(1), "The selected gemmed sword reached the Inventory.");
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGestures_RightClickOnAContainerUnit_OpensTheMenu_AndTomarTakesExactlyThatUnit()
        {
            yield return BeginPhysicalUi();
            NetworkLootContainer container = BindUiWeaponContainer();
            WeaponInstanceModifiersNetworkData socketed = SocketedSwordData();
            yield return UiTick(() => GrantContainerUnit(container, socketed));
            InvokeMethod(_presenter, "RefreshContainerPanel");

            ItemGestureInput.RightClick(ContainerCellView(UiSword, socketed));
            Assert.That(_view.ContextMenu.IsOpen, Is.True);
            Assert.That(_uiReceiver.GetComponent<PlayerLootTransferNetworkController>().HasRequestInFlight, Is.False,
                "A right click never transfers.");

            ClickUiContextAction(LootMoveContextActionProvider.MoveId);
            yield return WaitForUi(() => container.GetLootAmount(UiSword) == 1 &&
                !_uiReceiver.GetComponent<PlayerLootTransferNetworkController>().HasRequestInFlight);
            Assert.That(CountReceiverUnits(socketed), Is.EqualTo(1), "The menu keeps the exact unit, sockets included.");
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGestures_ShiftClickOnThePlayer_DepositsTheClickedStack()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, checked(Definition(Bone).StackMax + 1), RaidLootOrigin.Dungeon));
            NetworkLootContainer container = BindUiContainer();
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot first), Is.True);

            ItemGestureInput.ShiftClick(PlayerSlots()[1]);

            yield return WaitForUi(() => container.GetLootAmount(Bone) == 1);
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot remaining), Is.True);
            Assert.That(remaining, Is.EqualTo(first));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGestures_ThatDoNotApply_OnlyShowTheirNotice()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 1, RaidLootOrigin.Dungeon));
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            int revision = _uiReceiver.Revision;
            RaidInventorySlotView cell = PlayerSlots()[0];

            ItemGestureInput.ShiftClick(cell);
            Assert.That(_view.TransferFeedbackText.text, Is.EqualTo(ItemGestures.NotApplicableMessage(ItemGesture.MoveToOtherPanel)));
            ItemGestureInput.CtrlClick(cell);
            Assert.That(_view.TransferFeedbackText.text, Is.EqualTo(ItemGestures.NotApplicableMessage(ItemGesture.EquipOrUse)));
            ItemGestureInput.AltClick(cell);
            Assert.That(_view.TransferFeedbackText.text, Is.EqualTo(ItemGestures.NotApplicableMessage(ItemGesture.Split)));
            yield return null;

            Assert.That(_uiReceiver.Revision, Is.EqualTo(revision));
            Assert.That(_view.IsQuantityDialogOpen, Is.False);
            Assert.That(CountRunnerPickups(), Is.Zero);
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGestures_AltClickWithAnOpenContainer_SplitsTheChosenAmount()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 5, RaidLootOrigin.Dungeon));
            NetworkLootContainer container = BindUiContainer();
            int revision = _uiReceiver.Revision;

            ItemGestureInput.AltClick(PlayerSlots()[0]);
            QuantitySelectorDialogView dialog = _view.QuantityDialog;
            Assert.That(dialog.IsOpen, Is.True);
            DialogField<TMP_InputField>(dialog, "_input").text = "2";
            yield return UiTick(() => DialogField<UnityEngine.UI.Button>(dialog, "_confirmButton").onClick.Invoke());

            yield return WaitForUi(() => _uiReceiver.Revision != revision);
            Assert.That(_uiReceiver.TryGetInventorySlot(0, out LootInventorySlot source), Is.True);
            Assert.That(_uiReceiver.TryGetInventorySlot(1, out LootInventorySlot destination), Is.True);
            Assert.That((source.Quantity, destination.Quantity), Is.EqualTo((3, 2)));
            Assert.That(container.GetLootAmount(Bone), Is.Zero);
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGestures_CtrlClickOnAContainerPiece_EquipsIt()
        {
            yield return BeginPhysicalUi();
            _createdEquipmentContent = true;
            LootDefinition helmet = EquipmentTestContent.CreateArmorDefinition("gesture_helmet", LootCategory.Helmet);
            UseUiCatalog(EquipmentTestContent.CreateCatalog(helmet));
            NetworkLootContainer container = BindUiEquipmentContainer(new[] { new LootEntry(helmet.LootId, 1) });
            var equipment = _uiReceiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            EquipmentOperationResult result = EquipmentOperationResult.None;
            equipment.EquipRequestResolved += observed => result = observed;

            ItemGestureInput.CtrlClick(Array.Find(ContainerSlots(), cell => cell.IsOccupied));

            yield return WaitForUi(() => result != EquipmentOperationResult.None);
            Assert.That(result, Is.EqualTo(EquipmentOperationResult.Succeeded));
            Assert.That(equipment.IsSlotOccupied(EquipmentSlot.Helmet), Is.True);
            Assert.That(container.GetLootAmount(helmet.LootId), Is.Zero);
            Assert.That(_uiReceiver.GetLootAmount(helmet.LootId), Is.Zero);
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGestures_DragReleasedOutside_DropsTheFullStack_AndOverAPanelCancels()
        {
            yield return BeginPhysicalUi();
            yield return UiTick(() => GrantUiLoot(Bone, 5, RaidLootOrigin.Dungeon));
            LootDropConfirmation? confirmed = null;
            _uiReceiver.GetComponent<PlayerLootDropNetworkController>().DropConfirmed += result => confirmed = result;

            BeginUiDrag(0);
            EndUiDrag(0, RectTransformUtility.WorldToScreenPoint(null, _view.PlayerPanel.transform.position));
            yield return null;
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(5));
            Assert.That(CountRunnerPickups(), Is.Zero);

            BeginUiDrag(0);
            EndUiDrag(0, new Vector2(-10000f, -10000f));
            yield return WaitForUi(() => confirmed.HasValue);
            Assert.That(confirmed.Value.Result.Success, Is.True);
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.Zero);
            Assert.That(CountRunnerPickups(5), Is.EqualTo(1));
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGestures_QuickSlotKey_AssignsTheHoveredItem_WithoutUsingIt()
        {
            yield return BeginPhysicalUi();
            LootDefinition consumable = null;
            for (int index = 0; index < _uiCatalog.DefinitionCount && consumable == null; index++)
                if (_uiCatalog.TryGetByIndex(index, out LootDefinition candidate) && candidate.QuickSlotCompatible &&
                    candidate.Category == LootCategory.Consumable) consumable = candidate;
            Assert.That(consumable, Is.Not.Null);
            yield return UiTick(() => GrantUiLoot(consumable.LootId, 1, RaidLootOrigin.Dungeon));
            var profile = new ProfileId("quick-slot-key-profile");
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(profile, _uiCatalog), Is.True);
            using var quickSlots = new QuickSlotController(new LocalProfileStore(repository, profile, _uiCatalog), _uiReceiver);
            SetPresenterField(_presenter, "_quickSlots", quickSlots);
            InvokeMethod(_presenter, "RefreshPlayerPanel");

            InvokeMethod(_presenter, "OnQuickSlotKeyPressed", 2);
            Assert.That(quickSlots.Bindings.Get(2).IsValid, Is.False, "Without an item under the cursor the key does nothing.");

            PlayerSlots()[0].OnPointerEnter(new PointerEventData(null));
            InvokeMethod(_presenter, "OnQuickSlotKeyPressed", 2);
            yield return null;

            Assert.That(quickSlots.Bindings.Get(2), Is.EqualTo(consumable.LootId));
            Assert.That(_uiReceiver.GetLootAmount(consumable.LootId), Is.EqualTo(1));
            Assert.That(_uiReceiver.GetComponent<PlayerConsumableNetworkController>().HasRequestInFlight, Is.False);
            SetPresenterField(_presenter, "_quickSlots", null);
        }

        [Test]
        public void KeyPress_OfAQuickSlot_WithSuppressedGameplay_OnlyRaisesTheAssignIntention()
        {
            var used = new System.Collections.Generic.List<int>();
            var assigned = new System.Collections.Generic.List<int>();
            EnsureInputEnabled(_inputReader);
            _inputReader.QuickSlotActivated += used.Add;
            _inputReader.QuickSlotPressedWhileSuppressed += assigned.Add;

            using (_inputReader.AcquireGameplayInputSuppression())
            {
                SetKey(_keyboard, Key.Digit2, true);
                InvokeMethod(_inputReader, "ReadQuickSlots");
                SetKey(_keyboard, Key.Digit2, false);
            }

            Assert.That(assigned, Is.EqualTo(new[] { 1 }));
            Assert.That(used, Is.Empty);
            SetKey(_keyboard, Key.Digit2, true);
            InvokeMethod(_inputReader, "ReadQuickSlots");
            SetKey(_keyboard, Key.Digit2, false);
            Assert.That(used, Is.EqualTo(new[] { 1 }));
            Assert.That(assigned, Has.Count.EqualTo(1));
        }

        private void EndUiDrag(int index, Vector2 screenPoint) =>
            PlayerSlots()[index].OnEndDrag(new PointerEventData(null)
            {
                button = PointerEventData.InputButton.Left,
                position = screenPoint
            });

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalContainer_TakeAllMovesEveryWeaponUnitWithItsModifiers()
        {
            yield return BeginPhysicalUi();
            NetworkLootContainer container = BindUiWeaponContainer();
            WeaponInstanceModifiersNetworkData socketed = SocketedSwordData();
            yield return UiTick(() => GrantContainerUnit(container, socketed));
            InvokeMethod(_presenter, "RefreshContainerPanel");

            InvokeMethod(_presenter, "OnTakeAllRequested");
            yield return WaitForUi(() => container.GetLootAmount(UiSword) == 0 && container.GetLootAmount(Bone) == 0 &&
                !_uiReceiver.GetComponent<PlayerLootTransferNetworkController>().HasRequestInFlight);

            Assert.That(_uiReceiver.GetLootAmount(UiSword), Is.EqualTo(2));
            Assert.That(_uiReceiver.GetLootAmount(Bone), Is.EqualTo(1));
            Assert.That(CountReceiverUnits(socketed), Is.EqualTo(1));
        }

        private static readonly LootId UiSword = new("arming_sword");

        private NetworkLootContainer BindUiWeaponContainer()
        {
            bool initialized = false;
            NetworkObject spawned = _uiRunner.Spawn(UiPrefab("2c19a78647c64b84a765ff0280706b7d"),
                Vector3.right, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (runner, instance) =>
                {
                    var spawnedContainer = instance.GetComponent<NetworkLootContainer>();
                    typeof(NetworkLootContainer).GetField("_slotCapacity", BindingFlags.Instance | BindingFlags.NonPublic)
                        .SetValue(spawnedContainer, 6);
                    initialized = spawnedContainer.TrySetInitialContentOverride(runner, instance,
                        new[] { new LootEntry(UiSword, 1), new LootEntry(Bone, 1) });
                });
            Assert.That(initialized, Is.True);
            NetworkLootContainer container = spawned.GetComponent<NetworkLootContainer>();
            SetPresenterField(_presenter, "_container", container);
            SetPresenterMode(_presenter, 2);
            Physics2D.SyncTransforms();
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            InvokeMethod(_presenter, "RefreshContainerPanel");
            _view.SetContainerPanelVisible(true);
            return container;
        }

        private void UseUiCatalog(LootDefinitionCatalog catalog)
        {
            _uiCatalog = catalog;
            EquipmentTestContent.SetField(_uiReceiver, "_lootCatalog", _uiCatalog);
            EquipmentTestContent.SetField(_uiReceiver.GetComponent<PlayerWeaponEquipmentNetworkController>(),
                "_lootCatalog", _uiCatalog);
            EquipmentTestContent.SetField(_uiReceiver.GetComponent<PlayerLootTransferNetworkController>(),
                "_lootCatalog", _uiCatalog);
            SetPresenterField(_presenter, "_lootCatalog", _uiCatalog);
        }

        /// <summary>A world container that reads the same catalog as the test player (capacity six), bound to the presenter.</summary>
        private NetworkLootContainer BindUiEquipmentContainer(System.Collections.Generic.IReadOnlyList<LootEntry> content)
        {
            bool initialized = false;
            NetworkObject spawned = _uiRunner.Spawn(UiPrefab("2c19a78647c64b84a765ff0280706b7d"),
                Vector3.right, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (runner, instance) =>
                {
                    var spawnedContainer = instance.GetComponent<NetworkLootContainer>();
                    EquipmentTestContent.SetField(spawnedContainer, "_lootCatalog", _uiCatalog);
                    EquipmentTestContent.SetField(spawnedContainer, "_slotCapacity", 6);
                    initialized = spawnedContainer.TrySetInitialContentOverride(runner, instance, content);
                });
            Assert.That(initialized, Is.True);
            NetworkLootContainer container = spawned.GetComponent<NetworkLootContainer>();
            SetPresenterField(_presenter, "_container", container);
            SetPresenterMode(_presenter, 2);
            Physics2D.SyncTransforms();
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            InvokeMethod(_presenter, "RefreshContainerPanel");
            _view.SetContainerPanelVisible(true);
            return container;
        }

        private static EquipmentUnitNetworkData RecordOf(WeaponInstanceModifiersNetworkData word)
        {
            Assert.That(word.TryWiden(out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        // ---- socketing ceremony wiring (equipment enhancement visuals, S1-S4): State Authority's confirmed result -> the cell ----------

        private static readonly LootId SocketChest = new("heavy_armor_breastplate");
        private static readonly LootId SocketGem = new("GEM_FORTITUDE_FRAGMENT");
        private static readonly LootId ElementalGem = new("GEM_FIRE_GEM");
        private const int SocketChestSlot = 0;
        private const int SocketGemSlot = 1;
        private const int SocketElementalSlot = 2;

        // A chest with two unlocked empty sockets, a Fortitude fragment and an elemental gem, in backpack slots 0, 1 and 2, on the
        // receiver's own catalog (the presenter's socket session keeps the catalog it was bound with).
        private IEnumerator SeedSocketableBackpack()
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 2, out GemSocketSet sockets, out string error), Is.True, error);
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId participant), Is.True);
            var loadout = new System.Collections.Generic.List<LootEntry>
            {
                new(SocketChest, 1, null, true, sockets, 0), new(SocketGem, 1), new(ElementalGem, 1)
            };
            yield return UiTick(() => Assert.That(_uiReceiver.TryInitializeRaidLoadout(loadout, participant, out string e), Is.True, e));
            InvokeMethod(_presenter, "RefreshPlayerPanel");
        }

        private RaidGemSocketSession SocketSession() => (RaidGemSocketSession)GetPresenterField(_presenter, "_raidGemSession");

        private void DropGemOnTheChest(int gemSlot)
        {
            BeginUiDrag(gemSlot);
            PlayerSlots()[SocketChestSlot].OnDrop(new PointerEventData(null) { button = PointerEventData.InputButton.Left });
        }

        private static ItemEnhancementGlow ApplyGlowOf(RaidInventorySlotView cell) =>
            cell.EnhancementBadge.ApplyImage.GetComponent<ItemEnhancementGlow>();

        // The cell creates its effects on demand: a cell that never held an enhanced item or played a ceremony has played no ring.
        private static int ApplyVersionOf(RaidInventorySlotView cell) => cell.EnhancementBadge == null ? 0 : ApplyGlowOf(cell).Version;

        private void AssertNoCeremonyOnAnyCell(string because)
        {
            foreach (RaidInventorySlotView cell in PlayerSlots())
            {
                if (cell.EnhancementBadge == null) continue;
                Assert.That(cell.EnhancementBadge.IsApplyPlaying, Is.False, because);
                Assert.That(cell.EnhancementBadge.ApplyImage.gameObject.activeSelf, Is.False, because);
            }
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGemSocket_AConfirmedInstall_PlaysTheCeremonyOnceOnTheTargetCell_WithTheGemColor()
        {
            yield return BeginPhysicalUi();
            yield return SeedSocketableBackpack();
            RaidInventorySlotView target = PlayerSlots()[SocketChestSlot];
            DropGemOnTheChest(SocketGemSlot);
            Assert.That(SocketSession().IsConfirming, Is.True, SocketSession().Message);
            AssertNoCeremonyOnAnyCell("a drop and a preview play nothing");
            int before = ApplyVersionOf(target);

            InvokeMethod(_presenter, "OnRaidGemConfirm");
            yield return WaitForUi(() => target.EnhancementBadge != null && target.EnhancementBadge.IsApplyPlaying);

            Assert.That(_uiReceiver.TryGetInventorySlot(SocketGemSlot, out LootInventorySlot gemSlot), Is.True);
            Assert.That(gemSlot.IsEmpty, Is.True, "the install itself went through: the gem left its slot");
            ItemEnhancementGlow glow = ApplyGlowOf(target);
            Assert.That(glow.Version, Is.EqualTo(before + 1), "exactly once");
            Assert.That(glow.Params.Mode, Is.EqualTo(ItemEnhancementFxMode.Apply));
            Assert.That(target.EnhancementBadge.Profile.TryGetGemColor(GemType.Fortitude, out Color color), Is.True);
            Assert.That(glow.Params.Color, Is.EqualTo(color), "tinted with the color of the socketed gem");
            foreach (RaidInventorySlotView cell in PlayerSlots())
            {
                if (cell == target || cell.EnhancementBadge == null) continue;
                Assert.That(cell.EnhancementBadge.IsApplyPlaying, Is.False, "no other cell plays it");
            }
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGemSocket_ACancelledPreview_PlaysNoCeremony()
        {
            yield return BeginPhysicalUi();
            yield return SeedSocketableBackpack();
            DropGemOnTheChest(SocketGemSlot);
            Assert.That(SocketSession().IsConfirming, Is.True, SocketSession().Message);

            InvokeMethod(_presenter, "OnRaidGemCancel");
            for (int frame = 0; frame < 5; frame++) yield return null;

            Assert.That(SocketSession().IsConfirming, Is.False);
            Assert.That(_uiReceiver.SocketRequestsSent, Is.Zero);
            AssertNoCeremonyOnAnyCell("a cancelled socket plays nothing");
            Assert.That(ApplyVersionOf(PlayerSlots()[SocketChestSlot]), Is.Zero);
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGemSocket_AnElementalGemDrop_IsRejectedAndPlaysNoCeremony()
        {
            yield return BeginPhysicalUi();
            yield return SeedSocketableBackpack();

            DropGemOnTheChest(SocketElementalSlot);
            for (int frame = 0; frame < 5; frame++) yield return null;

            Assert.That(SocketSession().IsConfirming, Is.False, "an elemental gem is imbued, never socketed: nothing opens");
            Assert.That(_uiReceiver.SocketRequestsSent, Is.Zero);
            AssertNoCeremonyOnAnyCell("a rejected drop plays nothing");
        }

        [UnityTest, Category(PhysicalUiCategory)]
        public IEnumerator PhysicalGemSocket_AConfirmAfterDamage_IsRejectedAndPlaysNoCeremony()
        {
            yield return BeginPhysicalUi();
            yield return SeedSocketableBackpack();
            DropGemOnTheChest(SocketGemSlot);
            Assert.That(SocketSession().IsConfirming, Is.True, SocketSession().Message);
            var character = _uiReceiver.GetComponent<PlayerCharacter>();
            yield return UiTick(() => character.ApplyDamage(new DamageRequest(new EntityId(int.MaxValue), character.Id, 1f,
                DamageType.TrueDamage, Vector2.down, character.transform.position, _uiRunner.Tick)));
            for (int frame = 0; frame < 3; frame++) yield return null;

            InvokeMethod(_presenter, "OnRaidGemConfirm");
            for (int frame = 0; frame < 5; frame++) yield return null;

            Assert.That(SocketSession().IsConfirming, Is.False, "the damage closed the window");
            Assert.That(_uiReceiver.SocketRequestsSent, Is.Zero, "nothing was sent");
            AssertNoCeremonyOnAnyCell("a rejected socket plays nothing");
            Assert.That(_uiReceiver.TryGetInventorySlot(SocketGemSlot, out LootInventorySlot gemSlot), Is.True);
            Assert.That(gemSlot.IsEmpty, Is.False, "the gem is untouched");
        }

        private WeaponInstanceModifiersNetworkData SocketedSwordData()
        {
            CharacterAttribute natural = Definition(UiSword).WeaponDefinition.NaturalScalingAttribute;
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId("GEM_FORTITUDE_FRAGMENT"), out WeaponGemSocket socket,
                out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, natural, 1, socket, default,
                out WeaponInstanceModifiers modifiers, out error), Is.True, error);
            Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(modifiers, natural, _uiCatalog,
                out WeaponInstanceModifiersNetworkData data, out error), Is.True, error);
            return data;
        }

        private void GrantContainerUnit(NetworkLootContainer container, WeaponInstanceModifiersNetworkData modifiers)
        {
            var request = new LootTransferRequest(new EntityId(int.MaxValue), container.Id, UiSword, 1, _uiRunner.Tick);
            Assert.That(container.ValidateReceive(request), Is.EqualTo(LootTransferFailureReason.None));
            Assert.That(RaidLootOriginTransfer.TryCreate(PlayerOrigin(2), 1, out RaidLootOriginTransfer transfer), Is.True);
            transfer = transfer.WithModifiers(modifiers);
            Assert.That(container.ValidateRaidLootOriginReceive(request, transfer), Is.EqualTo(LootTransferFailureReason.None));
            container.CommitRaidLootReceive(request, transfer);
        }

        private RaidInventorySlotView[] ContainerSlots() =>
            (RaidInventorySlotView[])typeof(RaidLootPanelView).GetField("_authoredSlots",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_view.ContainerPanel);

        private RaidInventorySlotData[] ContainerCells(LootId lootId)
        {
            var cells = new System.Collections.Generic.List<RaidInventorySlotData>();
            foreach (RaidInventorySlotView view in ContainerSlots())
            {
                RaidInventorySlotData data = SlotData(view);
                if (data.IsOccupied && data.LootId == lootId) cells.Add(data);
            }
            return cells.ToArray();
        }

        private RaidInventorySlotView ContainerCellView(LootId lootId, WeaponInstanceModifiersNetworkData modifiers)
        {
            foreach (RaidInventorySlotView view in ContainerSlots())
            {
                RaidInventorySlotData data = SlotData(view);
                if (data.IsOccupied && data.LootId == lootId && data.HasSourceUnitAddress &&
                    data.SourceUnitRecord.Equals(RecordOf(modifiers))) return view;
            }
            Assert.Fail("The weapon unit cell was not presented.");
            return null;
        }

        private int CountReceiverUnits(WeaponInstanceModifiersNetworkData modifiers)
        {
            int count = 0;
            for (int index = 0; index < PlayerLootReceiver.PhysicalSlotCount; index++)
                if (_uiReceiver.TryGetInventorySlot(index, out LootInventorySlot slot) && slot.IsValid &&
                    _uiReceiver.TryGetInventorySlotModifiers(index, out WeaponInstanceModifiersNetworkData current) &&
                    current.Equals(modifiers))
                    count++;
            return count;
        }

        private void OpenUiContext(int index)
        {
            SetPresenterMode(_presenter, 1);
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            RaidInventorySlotView slot = PlayerSlots()[index];
            Assert.That(slot.IsOccupied, Is.True, $"Physical slot {index} is not projected.");
            slot.OnPointerClick(new PointerEventData(null) { button = PointerEventData.InputButton.Right });
            Assert.That(_view.ContextMenu.IsOpen, Is.True);
            Assert.That(_view.ContextMenu.gameObject.activeInHierarchy, Is.True,
                "Real pooled buttons need an active hierarchy to install their Awake listeners.");
        }

        private void BeginUiDrag(int index)
        {
            InvokeMethod(_presenter, "RefreshPlayerPanel");
            RaidInventorySlotView slot = PlayerSlots()[index];
            Assert.That(slot.IsOccupied, Is.True, $"Physical slot {index} is not projected.");
            slot.OnBeginDrag(new PointerEventData(null) { button = PointerEventData.InputButton.Left });
            DragPayload payload = (DragPayload)GetPresenterField(_presenter, "_activeDrag");
            Assert.That(payload.IsValid, Is.True);
            Assert.That(payload.SourceInventorySlotIndex, Is.EqualTo(index));
            Assert.That(payload.ExpectedInventoryRevision, Is.EqualTo(_uiReceiver.Revision));
        }

        private void ClickUiContextAction(LootContextActionId actionId)
        {
            foreach (RaidLootContextActionButton action in _view.ContextMenu.GetComponentsInChildren<RaidLootContextActionButton>(true))
            {
                var presented = (LootContextActionId)typeof(RaidLootContextActionButton).GetField("_actionId",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(action);
                if (!action.gameObject.activeSelf || presented != actionId) continue;
                var button = (UnityEngine.UI.Button)typeof(RaidLootContextActionButton).GetField("_button",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(action);
                Assert.That(button.interactable, Is.True, actionId.ToString());
                button.onClick.Invoke();
                return;
            }
            Assert.Fail($"Requested context action was not presented: {actionId}.");
        }

        private void DropUiOnContainer()
        {
            var slots = (RaidInventorySlotView[])typeof(RaidLootPanelView).GetField("_authoredSlots",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_view.ContainerPanel);
            slots[0].OnDrop(new PointerEventData(null) { button = PointerEventData.InputButton.Left });
        }

        private LootInventorySlot[] ReadUiInventory()
        {
            var slots = new LootInventorySlot[30];
            for (int index = 0; index < slots.Length; index++)
                Assert.That(_uiReceiver.TryGetInventorySlot(index, out slots[index]), Is.True);
            return slots;
        }

        private void AssertUiNoGameplayMutation(LootInventorySlot[] inventory, int revision,
            NetworkLootContainer container, int containerRevision, int equipmentRevision)
        {
            Assert.That(_uiReceiver.GetComponent<PlayerLootDropNetworkController>().HasRequestInFlight, Is.False);
            Assert.That(_uiReceiver.GetComponent<PlayerLootTransferNetworkController>().HasRequestInFlight, Is.False);
            Assert.That(_uiReceiver.GetComponent<PlayerConsumableNetworkController>().HasRequestInFlight, Is.False);
            var equipment = _uiReceiver.GetComponent<PlayerWeaponEquipmentNetworkController>();
            Assert.That(equipment.HasRequestInFlight, Is.False);
            Assert.That(equipment.EquipmentRevision, Is.EqualTo(equipmentRevision));
            Assert.That(equipment.HasAnyEquipment, Is.False);
            Assert.That(_uiReceiver.Revision, Is.EqualTo(revision));
            Assert.That(ReadUiInventory(), Is.EqualTo(inventory), "All thirty quantities, addresses and origins must be unchanged.");
            Assert.That(container.LootChangeSequence, Is.EqualTo(containerRevision));
            Assert.That(container.TryGetLootContent(out var content), Is.True);
            Assert.That(content, Is.Empty);
            foreach (NetworkLootPickup pickup in UnityEngine.Object.FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None))
            {
                Assert.That(pickup.Object == null || !pickup.Object.IsValid || pickup.Runner != _uiRunner, Is.True,
                    "A stale intention must not publish a world pickup.");
            }
        }

        private RaidInventorySlotView[] PlayerSlots() =>
            (RaidInventorySlotView[])typeof(RaidLootPanelView).GetField("_authoredSlots",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_view.PlayerPanel);

        private static RaidInventorySlotData SlotData(RaidInventorySlotView view) =>
            (RaidInventorySlotData)typeof(RaidInventorySlotView).GetField("_slotData",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);

        private static RaidLootOrigin PlayerOrigin(int value)
        {
            Assert.That(RaidParticipantId.TryCreate(value, out RaidParticipantId participant), Is.True);
            Assert.That(RaidLootOrigin.TryCreatePlayer(participant, out RaidLootOrigin origin), Is.True);
            return origin;
        }

        private IEnumerator UiTick(Action action)
        {
            _uiDriver.ClearException();
            _uiDriver.PendingAction = _ => action();
            yield return WaitForUi(() => _uiDriver.PendingAction == null);
            Assert.That(_uiDriver.LastException, Is.Null, _uiDriver.LastException?.ToString());
        }

        private static IEnumerator WaitForUi(Func<bool> ready)
        {
            float deadline = Time.realtimeSinceStartup + 10f;
            while (!ready() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(ready(), Is.True, "Expected UI/authority transition did not complete.");
        }

        private static void SetKey(Keyboard keyboard, Key key, bool pressed)
        {
            using (DeltaStateEvent.From(keyboard[key], out InputEventPtr eventPtr))
            {
                eventPtr.time = InputState.currentTime;
                keyboard[key].WriteValueIntoEvent(pressed ? 1f : 0f, eventPtr);
                InputSystem.QueueEvent(eventPtr);
            }

            InputSystem.Update();
        }

        private void SubscribeLocalInteract()
        {
            if (_localInteractHandler != null)
            {
                return;
            }

            _localInteractHandler = () => InvokeMethod(_presenter, "OnInteractPressedLocally");
            _inputReader.InteractPressedLocally += _localInteractHandler;
        }

        private void UnsubscribeLocalInteract()
        {
            if (_localInteractHandler == null || _inputReader == null)
            {
                return;
            }

            _inputReader.InteractPressedLocally -= _localInteractHandler;
            _localInteractHandler = null;
        }

        private static int GetPresenterMode(RaidInventoryPresenter presenter)
        {
            FieldInfo field = typeof(RaidInventoryPresenter).GetField("_mode", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            return Convert.ToInt32(field.GetValue(presenter));
        }

        private static void SetPresenterMode(RaidInventoryPresenter presenter, int mode)
        {
            FieldInfo field = typeof(RaidInventoryPresenter).GetField("_mode", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            object enumVal = Enum.ToObject(field.FieldType, mode);
            field.SetValue(presenter, enumVal);
        }

        private static object GetPresenterField(RaidInventoryPresenter presenter, string fieldName)
        {
            FieldInfo field = typeof(RaidInventoryPresenter).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            return field.GetValue(presenter);
        }

        private static void SetPresenterField(RaidInventoryPresenter presenter, string fieldName, object value)
        {
            FieldInfo field = typeof(RaidInventoryPresenter).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(presenter, value);
        }

        private static void SetViewScreenVisible(RaidInventoryView view, bool visible)
        {
            view.SetScreenVisible(visible);
        }

        private static void SetViewContainerVisible(RaidInventoryView view, bool visible)
        {
            view.SetContainerPanelVisible(visible);
        }

        private static object InvokeMethod(object target, string methodName, params object[] arguments)
        {
            MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(method, Is.Not.Null);
            return method.Invoke(target, arguments);
        }

        private static int ReadSuppressionCount(PlayerInputReader reader)
        {
            FieldInfo field = typeof(PlayerInputReader).GetField("_gameplaySuppressionCount", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            return (int)field.GetValue(reader);
        }

        private static PlayerInputActions ReadInputActions(PlayerInputReader reader)
        {
            FieldInfo actionsField = typeof(PlayerInputReader).GetField("_inputActions", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(actionsField, Is.Not.Null);
            return (PlayerInputActions)actionsField.GetValue(reader);
        }

        private static void EnsureInputEnabled(PlayerInputReader reader)
        {
            PlayerInputActions actions = ReadInputActions(reader);
            if (actions.Gameplay.enabled)
            {
                InvokeReaderLifecycle(reader, "OnDisable");
            }
            InvokeReaderLifecycle(reader, "OnEnable");
        }

        private static void InvokeReaderLifecycle(PlayerInputReader reader, string methodName)
        {
            MethodInfo method = typeof(PlayerInputReader).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);
            method.Invoke(reader, null);
        }
    }
}
#endif
