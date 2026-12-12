#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Presentation
{
    public sealed class CorpseMirroredUiPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ChestPrefabGuid = "2c19a78647c64b84a765ff0280706b7d";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";

        private static readonly LootId SwordLootId = new("arming_sword");
        private static readonly LootId NecklaceLootId = new("arcane_necklace");
        private static readonly LootId ArmorLootId = new("heavy_armor_breastplate");
        private static readonly LootId HelmetLootId = new("heavy_armor_helmet");
        private static readonly LootId BoneLootId = new("RES_WITHERED_BONE");

        private NetworkRunner _runner;
        private EntityRegistry _registry;
        private PlayerCorpseGenerationSimulationDriver _defeatDriver;
        private PlayerInputReader _inputReader;
        private GameObject _inputReaderObject;
        private GameObject _canvasObject;
        private PlayModeLocalProfile _localProfile;
        private NetworkObject _defeatedPlayerObject;
        private NetworkObject _looterObject;
        private RaidInventoryPresenter _looterPresenter;
        private RaidInventoryView _looterView;
        private LootDefinitionCatalog _catalog;
        private int _interactionSequence;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                _runner.Shutdown();
                while (_runner.IsRunning) yield return null;
            }

            if (_runner != null) UnityEngine.Object.DestroyImmediate(_runner.gameObject);
            if (_inputReaderObject != null) UnityEngine.Object.DestroyImmediate(_inputReaderObject);
            if (_canvasObject != null) UnityEngine.Object.DestroyImmediate(_canvasObject);
            _localProfile?.Dispose();
            _localProfile = null;
        }

        [UnityTest]
        public IEnumerator CorpseOpensWithEquipmentInMirroredGrid_AndBackpackItemsInThirtySlotGrid()
        {
            yield return StartAndDefeatCorpseWithEquippedGear();
            RaidInventoryPresenter presenter = LooterPresenter();
            RaidInventoryView view = LooterView();
            OpenContainer(presenter, _defeatedPlayerObject.GetComponent<PlayerCharacter>().Id);
            yield return null;

            Assert.That(view.CorpseEquipmentPanelRoot, Is.Not.Null);
            Assert.That(view.CorpseEquipmentPanelRoot.activeSelf, Is.True);
            Assert.That(view.ContainerPanel.AuthoredSlotCount, Is.GreaterThanOrEqualTo(30));

            RaidInventorySlotView weaponCell = CorpseCell(view, "_corpseWeaponSetAMainHandView");
            RaidInventorySlotView necklaceCell = CorpseCell(view, "_corpseNecklaceView");
            RaidInventorySlotView helmetCell = CorpseCell(view, "_corpseHelmetView");
            Assert.That(weaponCell.IsOccupied, Is.True);
            Assert.That(weaponCell.LootId, Is.EqualTo(SwordLootId));
            Assert.That(necklaceCell.IsOccupied, Is.True);
            Assert.That(necklaceCell.LootId, Is.EqualTo(NecklaceLootId));
            Assert.That(helmetCell.IsOccupied, Is.False);

            List<RaidInventorySlotView> backpackOccupied = OccupiedCells(view.ContainerPanel);
            Assert.That(backpackOccupied.Count, Is.EqualTo(2), "Only backpack armor + bones stay in the 30-slot backpack.");
            Assert.That(backpackOccupied.Any(c => c.LootId == ArmorLootId), Is.True);
            Assert.That(backpackOccupied.Any(c => c.LootId == BoneLootId), Is.True);
            Assert.That(backpackOccupied.Any(c => c.LootId == SwordLootId), Is.False, "Equipped sword must not duplicate in backpack.");
            Assert.That(backpackOccupied.Any(c => c.LootId == NecklaceLootId), Is.False, "Equipped necklace must not duplicate in backpack.");
        }

        [UnityTest]
        public IEnumerator RightClickOnCorpseEquippedUnit_WithdrawsIntoPlayerBackpack()
        {
            yield return StartAndDefeatCorpseWithEquippedGear();
            RaidInventoryPresenter presenter = LooterPresenter();
            RaidInventoryView view = LooterView();
            PlayerLootReceiver looterReceiver = _looterObject.GetComponent<PlayerLootReceiver>();
            PlayerLootTransferNetworkController transfers = _looterObject.GetComponent<PlayerLootTransferNetworkController>();
            NetworkLootContainer corpse = _defeatedPlayerObject.GetComponent<NetworkLootContainer>();

            OpenContainer(presenter, _defeatedPlayerObject.GetComponent<PlayerCharacter>().Id);
            yield return null;

            RaidInventorySlotView necklaceCell = CorpseCell(view, "_corpseNecklaceView");
            Assert.That(necklaceCell.IsOccupied, Is.True);

            necklaceCell.OnPointerClick(new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Right });
            yield return WaitUntil(() => !transfers.HasRequestInFlight && looterReceiver.GetLootAmount(NecklaceLootId) == 1,
                "Right-clicking corpse necklace did not withdraw it into player backpack.");

            Assert.That(corpse.GetLootAmount(NecklaceLootId), Is.Zero);
            Assert.That(CorpseCell(view, "_corpseNecklaceView").IsOccupied, Is.False);
        }

        [UnityTest]
        public IEnumerator DragCorpseEquippedUnitToPlayerEquipment_DirectlyEquipsPiece()
        {
            yield return StartAndDefeatCorpseWithEquippedGear();
            RaidInventoryPresenter presenter = LooterPresenter();
            RaidInventoryView view = LooterView();
            PlayerWeaponEquipmentNetworkController looterEquip = _looterObject.GetComponent<PlayerWeaponEquipmentNetworkController>();
            NetworkLootContainer corpse = _defeatedPlayerObject.GetComponent<NetworkLootContainer>();

            OpenContainer(presenter, _defeatedPlayerObject.GetComponent<PlayerCharacter>().Id);
            yield return null;

            RaidInventorySlotView corpseNecklace = CorpseCell(view, "_corpseNecklaceView");
            RaidInventorySlotView playerNecklace = CorpseCell(view, "_necklaceView");
            corpseNecklace.OnBeginDrag(new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left });
            playerNecklace.OnDrop(new PointerEventData(EventSystem.current));
            corpseNecklace.OnEndDrag(new PointerEventData(EventSystem.current));

            yield return WaitUntil(() => !looterEquip.HasRequestInFlight && looterEquip.IsSlotOccupied(EquipmentSlot.Necklace),
                "Dragging corpse necklace to player equipment did not equip it.");

            Assert.That(looterEquip.TryGetSlotLoot(EquipmentSlot.Necklace, out LootEntry worn), Is.True);
            Assert.That(worn.LootId, Is.EqualTo(NecklaceLootId));
            Assert.That(corpse.GetLootAmount(NecklaceLootId), Is.Zero);
            Assert.That(CorpseCell(view, "_corpseNecklaceView").IsOccupied, Is.False);
        }

        [UnityTest]
        public IEnumerator DepositEquipmentFromPlayerBackpackIntoCorpse_LandsInCorpseBackpackWithNoneSlot()
        {
            yield return StartAndDefeatCorpseWithEquippedGear();
            RaidInventoryPresenter presenter = LooterPresenter();
            RaidInventoryView view = LooterView();
            PlayerLootReceiver looterReceiver = _looterObject.GetComponent<PlayerLootReceiver>();
            PlayerLootTransferNetworkController transfers = _looterObject.GetComponent<PlayerLootTransferNetworkController>();
            NetworkLootContainer corpse = _defeatedPlayerObject.GetComponent<NetworkLootContainer>();

            looterReceiver.TryReceiveEquipmentUnit(HelmetLootId, RaidLootOrigin.Dungeon, default, out _);
            yield return null;

            OpenContainer(presenter, _defeatedPlayerObject.GetComponent<PlayerCharacter>().Id);
            yield return null;

            RaidInventorySlotView playerHelmet = FindOccupiedCell(view.PlayerPanel, HelmetLootId);
            playerHelmet.OnPointerClick(new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Right });
            yield return WaitUntil(() => !transfers.HasRequestInFlight && corpse.GetLootAmount(HelmetLootId) == 1,
                "Depositing helmet into corpse failed.");

            Assert.That(_catalog.TryGetIndex(HelmetLootId, out int helmetCatalogIndex), Is.True);
            bool foundDepositedUnit = false;
            for (int i = 0; i < corpse.WeaponUnitCapacity; i++)
            {
                if (corpse.TryGetWeaponUnit(i, out ContainerWeaponUnit unit) && !unit.IsEmpty && unit.CatalogIndex == helmetCatalogIndex)
                {
                    Assert.That(unit.EquippedSlot, Is.EqualTo(EquipmentSlot.None), "Deposited gear goes to corpse backpack, never corpse equipment.");
                    foundDepositedUnit = true;
                }
            }

            Assert.That(foundDepositedUnit, Is.True);
            Assert.That(CorpseCell(view, "_corpseHelmetView").IsOccupied, Is.False);
            Assert.That(OccupiedCells(view.ContainerPanel).Any(c => c.LootId == HelmetLootId), Is.True);
        }

        [UnityTest]
        public IEnumerator TakeAllOnCorpse_WithdrawsBothEquippedAndBackpackItems()
        {
            yield return StartAndDefeatCorpseWithEquippedGear();
            RaidInventoryPresenter presenter = LooterPresenter();
            RaidInventoryView view = LooterView();
            PlayerLootReceiver looterReceiver = _looterObject.GetComponent<PlayerLootReceiver>();
            NetworkLootContainer corpse = _defeatedPlayerObject.GetComponent<NetworkLootContainer>();

            OpenContainer(presenter, _defeatedPlayerObject.GetComponent<PlayerCharacter>().Id);
            yield return null;

            view.TakeAllButton.onClick.Invoke();
            yield return WaitUntil(() => corpse.IsEmpty, "Take All did not empty both corpse equipment and corpse backpack.");

            Assert.That(looterReceiver.GetLootAmount(SwordLootId), Is.EqualTo(1));
            Assert.That(looterReceiver.GetLootAmount(NecklaceLootId), Is.EqualTo(1));
            Assert.That(looterReceiver.GetLootAmount(ArmorLootId), Is.EqualTo(1));
            Assert.That(looterReceiver.GetLootAmount(BoneLootId), Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator OpeningChestAfterCorpse_HidesCorpseEquipment_AndShrinksContainerToOneRow()
        {
            yield return StartAndDefeatCorpseWithEquippedGear();
            RaidInventoryPresenter presenter = LooterPresenter();
            RaidInventoryView view = LooterView();

            OpenContainer(presenter, _defeatedPlayerObject.GetComponent<PlayerCharacter>().Id);
            yield return null;
            Assert.That(view.CorpseEquipmentPanelRoot.activeSelf, Is.True);

            NetworkObject chestPrefab = LoadPrefab(ChestPrefabGuid);
            bool callbackApplied = false;
            NetworkObject chestObj = _runner.Spawn(chestPrefab, new Vector3(1.1f, 0f, 0f), Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (r, instance) => callbackApplied = instance.GetComponent<NetworkLootContainer>()
                    .TrySetInitialContentOverride(r, instance, new[] { new LootEntry(BoneLootId, 1) }));
            Assert.That(callbackApplied, Is.True);
            NetworkLootContainer chestContainer = chestObj.GetComponent<NetworkLootContainer>();
            ChestOpeningPresenter opening = chestObj.GetComponent<ChestOpeningPresenter>();
            if (opening != null) opening.enabled = false;
            Physics2D.SyncTransforms();
            yield return null;

            Assert.That((bool)chestContainer.IsAvailable, Is.True);
            Assert.That((bool)chestContainer.IsLocked, Is.False);
            presenter.Close();
            OpenContainer(presenter, chestContainer.Id);
            yield return null;
            Canvas.ForceUpdateCanvases();

            Assert.That(view.IsOpen, Is.True, "Chest should open immediately when ChestOpeningPresenter is disabled.");
            Assert.That(view.CorpseEquipmentPanelRoot.activeSelf, Is.False);
            Assert.That(OccupiedCells(view.ContainerPanel), Has.Count.EqualTo(1));
            Assert.That(((RectTransform)view.ContainerPanel.transform).rect.height, Is.InRange(220f, 280f));
        }

        private IEnumerator StartAndDefeatCorpseWithEquippedGear()
        {
            _interactionSequence = 0;
            var runnerObject = new GameObject("CorpseMirroredUiRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            _registry = runnerObject.AddComponent<EntityRegistry>();
            _defeatDriver = runnerObject.AddComponent<PlayerCorpseGenerationSimulationDriver>();
            LocalInputContext inputContext = runnerObject.AddComponent<LocalInputContext>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            PlayModeRunnerComposition.AddRaidSceneMinimap(_runner);
            LocalPlayerJoinContext joinContext = runnerObject.AddComponent<LocalPlayerJoinContext>();
            _localProfile = PlayModeLocalProfile.Create();
            _localProfile.BindTo(joinContext);

            _inputReaderObject = new GameObject("CorpseMirroredUiInputReader");
            _inputReader = _inputReaderObject.AddComponent<PlayerInputReader>();
            Assert.That(inputContext.TryRegister(_inputReader), Is.True);

            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"corpse-mirrored-ui-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!startTask.IsCompleted) yield return null;
            Assert.That(startTask.Result.Ok, Is.True);

            NetworkPrefabId playerId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PlayerPrefabGuid));
            NetworkObject playerPrefab = _runner.Config.PrefabTable.Load(playerId, true);
            _defeatedPlayerObject = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity, inputAuthority: null);
            _looterObject = _runner.Spawn(playerPrefab, new Vector3(1f, 0f, 0f), Quaternion.identity, _runner.LocalPlayer);
            yield return null;

            NetworkObject participantPrefab = LoadPrefab(ParticipantPrefabGuid);
            NetworkObject localParticipantObject = _runner.Spawn(
                participantPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        "corpse-ui-local-profile",
                        CreateParticipantId(3),
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel,
                        0,
                        "corpse-ui-test-generation"));
            localParticipantObject.GetComponent<NetworkRaidParticipant>().TrySetCurrentAvatar(_looterObject);
            _looterObject.GetComponent<RaidAvatarParticipantLink>().SetRestoredParticipant(localParticipantObject.Id);
            foreach (Camera cam in _looterObject.GetComponentsInChildren<Camera>(true)) cam.enabled = false;
            _looterObject.GetComponent<LocalPlayerHudBinder>().TryBindAsLocalPlayer();
            yield return null;

            // Stretch the bound HUD inside a 1920x1080 canvas so RectTransform heights match runtime layout.
            _looterPresenter = _looterObject.GetComponentInChildren<RaidInventoryPresenter>(true);
            _looterView = _looterObject.GetComponentInChildren<RaidInventoryView>(true);
            Assert.That(_looterPresenter, Is.Not.Null);
            Assert.That(_looterView, Is.Not.Null);
            _canvasObject = new GameObject("CorpseUiCanvas", typeof(RectTransform), typeof(Canvas));
            _canvasObject.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var canvasRt = (RectTransform)_canvasObject.transform;
            canvasRt.sizeDelta = new Vector2(1920f, 1080f);
            RectTransform hudRoot = (RectTransform)_looterView.transform.parent;
            hudRoot.SetParent(canvasRt, false);
            hudRoot.localScale = Vector3.one;
            hudRoot.anchorMin = Vector2.zero;
            hudRoot.anchorMax = Vector2.one;
            hudRoot.offsetMin = hudRoot.offsetMax = Vector2.zero;

            PlayerLootReceiver defeatedReceiver = _defeatedPlayerObject.GetComponent<PlayerLootReceiver>();
            PlayerWeaponEquipmentNetworkController defeatedEquipment = _defeatedPlayerObject.GetComponent<PlayerWeaponEquipmentNetworkController>();
            PlayerRaidLootOriginState defeatedOrigins = _defeatedPlayerObject.GetComponent<PlayerRaidLootOriginState>();
            _catalog = defeatedReceiver.LootCatalog;
            Assert.That(_catalog, Is.Not.Null);

            // Equip sword (SetAMainHand) + necklace on the player before defeat; stage armor + bones in backpack.
            MethodInfo setCatalog = typeof(PlayerWeaponEquipmentNetworkController).GetMethod(
                "SetCatalogIndexPlusOne", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(_catalog.TryGetIndex(SwordLootId, out int swordIndex), Is.True);
            Assert.That(_catalog.TryGetIndex(NecklaceLootId, out int necklaceIndex), Is.True);
            setCatalog.Invoke(defeatedEquipment, new object[] { EquipmentSlot.WeaponSetAMainHand, swordIndex + 1 });
            setCatalog.Invoke(defeatedEquipment, new object[] { EquipmentSlot.Necklace, necklaceIndex + 1 });
            Assert.That(defeatedOrigins.TrySetEquipmentOrigin(EquipmentSlot.WeaponSetAMainHand, RaidLootOrigin.Dungeon), Is.True);
            Assert.That(defeatedOrigins.TrySetEquipmentOrigin(EquipmentSlot.Necklace, RaidLootOrigin.Dungeon), Is.True);

            _defeatDriver.Target = _defeatedPlayerObject.GetComponent<PlayerCharacter>();
            _defeatDriver.Receiver = defeatedReceiver;
            _defeatDriver.GrantDungeonOrigin = true;
            _defeatDriver.SetEntries(new[] { new LootEntry(ArmorLootId, 1), new LootEntry(BoneLootId, 2) });
            _defeatDriver.IsRequested = true;

            NetworkLootContainer corpse = _defeatedPlayerObject.GetComponent<NetworkLootContainer>();
            yield return WaitUntil(() => !_defeatDriver.Target.IsAlive && corpse.IsAvailable,
                "Defeated player corpse did not become available.");
            Physics2D.SyncTransforms();
        }

        private RaidInventoryPresenter LooterPresenter() => _looterPresenter;
        private RaidInventoryView LooterView() => _looterView;

        private void OpenContainer(RaidInventoryPresenter presenter, EntityId containerId)
        {
            PlayerLootReceiver looterReceiver = _looterObject.GetComponent<PlayerLootReceiver>();
            PlayerInteractionNetworkController interactionController =
                _looterObject.GetComponent<PlayerInteractionNetworkController>();
            _interactionSequence = Mathf.Max(++_interactionSequence, interactionController.CurrentInteractionSequence + 1);
            var interactionEvent = new InteractionPresentationEvent(
                _interactionSequence,
                looterReceiver.Id,
                containerId,
                _runner.Tick,
                true,
                false,
                InteractionFailureReason.None);

            typeof(RaidInventoryPresenter)
                .GetMethod("OnInteractionResolved", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(presenter, new object[] { interactionEvent });
        }

        private static RaidInventorySlotView CorpseCell(RaidInventoryView view, string field) =>
            (RaidInventorySlotView)typeof(RaidInventoryView)
                .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(view);

        private static List<RaidInventorySlotView> OccupiedCells(RaidLootPanelView panel) =>
            Enumerable.Range(0, panel.SlotCount).Select(i => panel.GetAuthoredSlot(i))
                .Where(c => c != null && c.IsOccupied).ToList();

        private static RaidInventorySlotView FindOccupiedCell(RaidLootPanelView panel, LootId id) =>
            OccupiedCells(panel).First(c => c.LootId == id);

        private static NetworkObject LoadPrefab(string guid)
        {
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
            return UnityEditor.AssetDatabase.LoadAssetAtPath<NetworkObject>(path);
        }

        private static RaidParticipantId CreateParticipantId(int value)
        {
            Assert.That(RaidParticipantId.TryCreate(value, out RaidParticipantId id), Is.True);
            return id;
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, string failureMessage)
        {
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!predicate())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail(failureMessage);
                yield return null;
            }
        }
    }
}
#endif
