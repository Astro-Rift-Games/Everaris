#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem.UI;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4), end to end in a real single-peer Raid: the Raid inventory screen draws the badges of
    /// the unit record the equipment controller replicates for each equipped piece, and of the backpack cell holding a record.
    /// </summary>
    public sealed class RaidPaperdollBadgePlayModeTests
    {
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string FortitudeGemPath = "Assets/Scriptable Objects/Loot/Definitions/GEM_FORTITUDE_FRAGMENT.asset";

        private GameObject _playerInstance;
        private GameObject _inventoryCanvas;
        private GameObject _inputReaderHolder;
        private PlayerInputReader _inputReader;
        private RaidInventoryPresenter _presenter;
        private RaidInventoryView _view;
        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private PlayerLootReceiver _receiver;
        private PlayerWeaponEquipmentNetworkController _equipment;
        private LootDefinitionCatalog _catalog;

        [SetUp]
        public void SetUp()
        {
            LogAssert.ignoreFailingMessages = false;
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.That(prefab, Is.Not.Null);
            _playerInstance = InstantiateWithoutUiInputModules(prefab);
            _playerInstance.SetActive(false);
            _inputReaderHolder = new GameObject("BadgePlayerInputReaderHolder");
            _inputReader = _inputReaderHolder.AddComponent<PlayerInputReader>();
            _presenter = _playerInstance.GetComponentInChildren<RaidInventoryPresenter>(true);
            _view = _playerInstance.GetComponentInChildren<RaidInventoryView>(true);
            Assert.That(_presenter, Is.Not.Null);
            Assert.That(_view, Is.Not.Null);
            _presenter.enabled = false;
            _view.SetScreenVisible(false);
            _inventoryCanvas = new GameObject("BadgeInventoryCanvas", typeof(RectTransform), typeof(Canvas));
            _inventoryCanvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            _view.transform.SetParent(_inventoryCanvas.transform, false);
            _view.gameObject.SetActive(true);
            SetField(_presenter, "_inputReader", _inputReader);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_presenter != null) _presenter.Unbind();
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) UnityEngine.Object.DestroyImmediate(_runner.gameObject);
            if (_playerInstance != null) UnityEngine.Object.DestroyImmediate(_playerInstance);
            if (_inventoryCanvas != null) UnityEngine.Object.DestroyImmediate(_inventoryCanvas);
            if (_inputReaderHolder != null) UnityEngine.Object.DestroyImmediate(_inputReaderHolder);
            EquipmentTestContent.Cleanup();
        }

        [UnityTest]
        public IEnumerator EquippedArmor_ShowsItsLevelImbueAndSockets_OnThePaperdoll_AndOnItsBackpackCellBeforeEquipping()
        {
            yield return BeginRaid();
            LootDefinition chest = EquipmentTestContent.CreateArmorDefinition("badge_ui_chest", LootCategory.Armor);
            LootDefinition gem = AssetDatabase.LoadAssetAtPath<LootDefinition>(FortitudeGemPath);
            Assert.That(gem, Is.Not.Null);
            _catalog = EquipmentTestContent.CreateCatalog(chest, gem);
            EquipmentTestContent.SetField(_receiver, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            SetField(_presenter, "_lootCatalog", _catalog);
            Assert.That(WeaponGemSocket.TryCreateOccupied(gem.LootId, out WeaponGemSocket socket, out string error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { socket, default }, out GemSocketSet sockets, out error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Chest, sockets, 2, new EquipmentImbue(ImbueElement.Ice), _catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            Assert.That(RaidParticipantId.TryCreate(2, out RaidParticipantId owner), Is.True);
            Assert.That(RaidLootOrigin.TryCreatePlayer(owner, out RaidLootOrigin origin), Is.True);

            yield return Tick(() => Assert.That(_receiver.TryReceiveEquipmentUnit(chest.LootId, origin, record,
                out LootTransferFailureReason failure), Is.True, failure.ToString()));
            Invoke(_presenter, "RefreshPlayerPanel");

            RaidInventorySlotView backpackCell = FirstOccupiedBackpackCell();
            Assert.That(backpackCell.EnhancementBadge.IsShowing, Is.True, "the backpack cell keeps the record it was built from");
            ItemEnhancementFxParams cellFx = backpackCell.EnhancementBadge.FxImage.GetComponent<ItemEnhancementGlow>().Params;
            Assert.That(cellFx.ArmorLevel, Is.EqualTo(2));
            Assert.That(cellFx.Element, Is.EqualTo(ImbueElement.Ice));
            Assert.That(cellFx.GemCount, Is.EqualTo(1), "one socketed gem; the empty socket adds nothing");

            EquipmentOperationResult result = EquipmentOperationResult.None;
            _equipment.EquipRequestResolved += observed => result = observed;
            yield return Tick(() => Assert.That(_equipment.TryRequestEquip(chest.LootId, EquipmentSlot.Armor, 0, _receiver.Revision), Is.True));
            yield return WaitFor(() => result != EquipmentOperationResult.None);
            Assert.That(result, Is.EqualTo(EquipmentOperationResult.Succeeded));
            Invoke(_presenter, "RefreshEquipmentSlots");

            var armorView = (RaidInventorySlotView)GetField(_view, "_armorView");
            ItemEnhancementBadgeView badge = armorView.EnhancementBadge;
            Assert.That(badge.IsShowing, Is.True, "the paperdoll armor slot draws the equipped piece's badges");
            ItemEnhancementFxParams fx = badge.FxImage.GetComponent<ItemEnhancementGlow>().Params;
            Assert.That(fx.ArmorLevel, Is.EqualTo(2));
            Assert.That(fx.Element, Is.EqualTo(ImbueElement.Ice));
            Assert.That(badge.GetCornerImage(0).color, Is.EqualTo(ColorOf(ImbueElement.Ice)), "the frame wears the element color");
            Assert.That(badge.FxImage.GetComponent<ItemEnhancementGlow>().IsGlowing, Is.True);
            Assert.That(fx.GemCount, Is.EqualTo(1));

            var helmetView = (RaidInventorySlotView)GetField(_view, "_helmetView");
            Assert.That(helmetView.EnhancementBadge, Is.Null, "an empty slot never created anything");
        }

        // US-95 T8 (S15): the necklace cell is a paperdoll cell like the others: equipping the necklace from the backpack shows its icon in
        // the necklace cell, with the same socket, gem and imbue badges, and no other cell reacts.
        [UnityTest]
        public IEnumerator EquippedNecklace_ShowsItsImbueAndSocket_InTheNecklaceCell_AndInNoOtherCell()
        {
            yield return BeginRaid();
            LootDefinition necklace = AssetDatabase.LoadAssetAtPath<LootDefinition>("Assets/Scriptable Objects/Loot/Definitions/VitalityNecklace.asset");
            LootDefinition gem = AssetDatabase.LoadAssetAtPath<LootDefinition>(FortitudeGemPath);
            Assert.That(necklace, Is.Not.Null);
            Assert.That(gem, Is.Not.Null);
            _catalog = EquipmentTestContent.CreateCatalog(necklace, gem);
            EquipmentTestContent.SetField(_receiver, "_lootCatalog", _catalog);
            EquipmentTestContent.SetField(_equipment, "_lootCatalog", _catalog);
            SetField(_presenter, "_lootCatalog", _catalog);
            Assert.That(WeaponGemSocket.TryCreateOccupied(gem.LootId, out WeaponGemSocket socket, out string error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Necklace, new[] { socket }, out GemSocketSet sockets, out error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Necklace, sockets, 0, new EquipmentImbue(ImbueElement.Ice), _catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            Assert.That(RaidParticipantId.TryCreate(2, out RaidParticipantId owner), Is.True);
            Assert.That(RaidLootOrigin.TryCreatePlayer(owner, out RaidLootOrigin origin), Is.True);
            yield return Tick(() => Assert.That(_receiver.TryReceiveEquipmentUnit(necklace.LootId, origin, record,
                out LootTransferFailureReason failure), Is.True, failure.ToString()));
            Invoke(_presenter, "RefreshPlayerPanel");

            EquipmentOperationResult result = EquipmentOperationResult.None;
            _equipment.EquipRequestResolved += observed => result = observed;
            yield return Tick(() => Assert.That(_equipment.TryRequestEquip(necklace.LootId, EquipmentSlot.Necklace, 0, _receiver.Revision), Is.True));
            yield return WaitFor(() => result != EquipmentOperationResult.None);
            Assert.That(result, Is.EqualTo(EquipmentOperationResult.Succeeded));
            Invoke(_presenter, "RefreshEquipmentSlots");

            var necklaceView = (RaidInventorySlotView)GetField(_view, "_necklaceView");
            Assert.That(necklaceView, Is.Not.Null);
            Assert.That(necklaceView.IsOccupied, Is.True);
            Assert.That(necklaceView.LootId, Is.EqualTo(necklace.LootId));
            ItemEnhancementBadgeView badge = necklaceView.EnhancementBadge;
            Assert.That(badge, Is.Not.Null);
            Assert.That(badge.IsShowing, Is.True, "the necklace cell draws the equipped piece's badges");
            ItemEnhancementFxParams fx = badge.FxImage.GetComponent<ItemEnhancementGlow>().Params;
            Assert.That(fx.Element, Is.EqualTo(ImbueElement.Ice));
            Assert.That(fx.GemCount, Is.EqualTo(1));
            Assert.That(badge.GetCornerImage(0).color, Is.EqualTo(ColorOf(ImbueElement.Ice)));
            Assert.That(badge.transform.parent, Is.SameAs(necklaceView.transform), "the layers follow the rectangular cell, not the square grid cell");
            foreach (string field in new[] { "_helmetView", "_armorView", "_glovesView", "_bootsView" })
                Assert.That(((RaidInventorySlotView)GetField(_view, field)).IsOccupied, Is.False, field);
        }

        private Color ColorOf(ImbueElement element)
        {
            Assert.That(_view.GetComponentInChildren<ItemEnhancementBadgeView>(true).Profile.TryGetImbueColor(element, out Color color), Is.True);
            return color;
        }

        private RaidInventorySlotView FirstOccupiedBackpackCell()
        {
            foreach (RaidInventorySlotView cell in _view.GetComponentsInChildren<RaidInventorySlotView>(false))
                if (cell.IsOccupied && cell.SourceInventorySlotIndex == 0) return cell;
            Assert.Fail("The received equipment unit is not projected in backpack cell 0.");
            return null;
        }

        private IEnumerator BeginRaid()
        {
            var owner = new GameObject("BadgeRaidUiRunner");
            _runner = owner.AddComponent<NetworkRunner>();
            owner.AddComponent<EntityRegistry>();
            Assert.That(PlayModeRunnerComposition.AddLocalInputContext(_runner).TryRegister(_inputReader), Is.True);
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = owner.AddComponent<ExtractionProgressSimulationDriver>();
            _runner.ProvideInput = true;
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single, SessionName = $"badge-ui-{Guid.NewGuid():N}",
                SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.IsFaulted, Is.False, start.Exception?.ToString());
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            Assert.That(CharacterAttributeState.TryCreate(5, 5, 5, 5, 5, 5, 0, out CharacterAttributeState attributes), Is.True);
            Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId participantId), Is.True);
            NetworkObject participant = _runner.Spawn(Prefab("c39d451563bae6e43934008a0dadc6d6"),
                inputAuthority: null, onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkRaidParticipant>()
                    .Initialize("badge-ui-profile", participantId, attributes, ExperienceCurve.InitialLevel, 0, "badge-ui-generation"));
            NetworkObject avatar = _runner.Spawn(Prefab("fea3a7b256f965a4eb9b965832939741"),
                Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant));
            _receiver = avatar.GetComponent<PlayerLootReceiver>();
            _equipment = avatar.GetComponent<PlayerWeaponEquipmentNetworkController>();
            _presenter.Bind(_receiver, _inputReader, avatar.GetComponent<PlayerInteractionNetworkController>(),
                avatar.GetComponent<PlayerLootTransferNetworkController>(), avatar.GetComponent<PlayerLootDropNetworkController>(),
                avatar.GetComponent<PlayerConsumableNetworkController>(), _equipment,
                _runner, avatar.transform, splitController: avatar.GetComponent<PlayerLootSplitNetworkController>());
            Invoke(_presenter, "Subscribe");
            Invoke(_presenter, "OpenPersonalInventory");
            Assert.That(_view.IsOpen, Is.True);
            yield return null;
        }

        private NetworkObject Prefab(string guid)
        {
            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            Assert.That(id.IsValid, Is.True, guid);
            return _runner.Config.PrefabTable.Load(id, true);
        }

        private IEnumerator Tick(Action action)
        {
            _driver.ClearException();
            _driver.PendingAction = _ => action();
            yield return WaitFor(() => _driver.PendingAction == null);
            Assert.That(_driver.LastException, Is.Null, _driver.LastException?.ToString());
        }

        private static IEnumerator WaitFor(Func<bool> ready)
        {
            float deadline = Time.realtimeSinceStartup + 10f;
            while (!ready() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(ready(), Is.True, "Expected UI/authority transition did not complete.");
        }

        private static GameObject InstantiateWithoutUiInputModules(GameObject prefab)
        {
            var staging = new GameObject("BadgeInactivePlayerStaging");
            staging.SetActive(false);
            try
            {
                GameObject instance = UnityEngine.Object.Instantiate(prefab, staging.transform);
                foreach (InputSystemUIInputModule module in instance.GetComponentsInChildren<InputSystemUIInputModule>(true))
                    module.enabled = false;
                instance.transform.SetParent(null, false);
                return instance;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(staging);
            }
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }

        private static object GetField(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            return field.GetValue(target);
        }

        private static void Invoke(object target, string name)
        {
            MethodInfo method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"{target.GetType().Name}.{name}");
            method.Invoke(target, null);
        }
    }
}
#endif
