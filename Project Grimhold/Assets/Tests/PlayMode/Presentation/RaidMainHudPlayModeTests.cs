#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Presentation
{
    public sealed class RaidMainHudPlayModeTests
    {
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string EnemyPrefabPath = "Assets/Prefabs/Enemies/NetworkEnemy.prefab";
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string SwordDefinitionPath = "Assets/Scriptable Objects/Loot/Definitions/ArmingSword.asset";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";

        private NetworkRunner _runner;
        private GameObject _inputReaderObject;
        private PlayerInputReader _inputReader;
        private NetworkObject _localPlayer;
        private NetworkObject _proxyPlayer;
        private NetworkRaidParticipant _localParticipant;
        private NetworkRaidParticipant _proxyParticipant;
        private LocalPlayerJoinContext _joinContext;
        private PlayModeLocalProfile _localProfile;
        private PrimaryAttackStatusSimulationDriver _cooldownDriver;
        private PlayerCorpseGenerationSimulationDriver _defeatDriver;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                _runner.Shutdown();
                while (_runner.IsRunning)
                {
                    yield return null;
                }
            }

            if (_runner != null)
            {
                Object.DestroyImmediate(_runner.gameObject);
            }

            if (_inputReaderObject != null)
            {
                Object.DestroyImmediate(_inputReaderObject);
            }

            _localProfile?.Dispose();
            _localProfile = null;
        }

        [Test]
        public void NetworkPlayerPrefabHasOneCompleteRaidHudOnExistingCanvas()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.That(prefab, Is.Not.Null);
            // The Raid HUD canvas plus the dedicated Settings canvas added with the Raid menu Settings entry (fce29a1d0).
            Canvas[] canvases = prefab.GetComponentsInChildren<Canvas>(true);
            Assert.That(canvases, Has.Length.EqualTo(2));
            Assert.That(canvases.Count(canvas => canvas.GetComponent<SettingsPanelView>() != null), Is.EqualTo(1));
            Assert.That(canvases.Count(canvas => canvas.GetComponent<SettingsPanelView>() == null), Is.EqualTo(1));
            Assert.That(prefab.GetComponentsInChildren<RaidHudPresenter>(true), Has.Length.EqualTo(1));
            Assert.That(prefab.GetComponentsInChildren<RaidHudView>(true), Has.Length.EqualTo(1));
            Assert.That(prefab.GetComponentsInChildren<RaidTeammateHudPresenter>(true), Has.Length.EqualTo(1));
            Assert.That(prefab.GetComponentsInChildren<RaidTeammateHudView>(true), Has.Length.EqualTo(1));

            RaidHudPresenter presenter = prefab.GetComponentInChildren<RaidHudPresenter>(true);
            RaidHudView view = prefab.GetComponentInChildren<RaidHudView>(true);
            var serializedPresenter = new SerializedObject(presenter);
            Assert.That(
                serializedPresenter.FindProperty("_view").objectReferenceValue,
                Is.SameAs(view));
            Assert.That(view.MainHudRoot, Is.Not.Null);
            Assert.That(view.MainHudRoot.name, Is.EqualTo("RaidMainHud"));
            Assert.That(view.CooldownRoot, Is.Not.Null);
            Assert.That(view.CooldownRoot.name, Is.EqualTo("RaidCooldownHud"));
            Assert.That(view.CooldownRoot.IsChildOf(view.MainHudRoot.transform), Is.False);
            Assert.That(presenter.transform.IsChildOf(view.MainHudRoot.transform), Is.False);
            AssertViewReferences(view);

            RaidTeammateHudPresenter teammatePresenter =
                prefab.GetComponentInChildren<RaidTeammateHudPresenter>(true);
            RaidTeammateHudView teammateView =
                prefab.GetComponentInChildren<RaidTeammateHudView>(true);
            var serializedTeammatePresenter = new SerializedObject(teammatePresenter);
            Assert.That(
                serializedTeammatePresenter.FindProperty("_view").objectReferenceValue,
                Is.SameAs(teammateView));
            Assert.That(teammateView.Root, Is.Not.Null);
            Assert.That(teammateView.Root.name, Is.EqualTo("RaidDuoHud"));
            Assert.That(teammateView.Root.activeSelf, Is.False);
            Assert.That(teammateView.HealthText, Is.Not.Null);
            Assert.That(teammateView.HealthFill, Is.Not.Null);

            RaidInventoryView inventoryView = prefab.GetComponentInChildren<RaidInventoryView>(true);
            Assert.That(inventoryView.PlayerPanel.TotalValueText, Is.Not.Null);
            Assert.That(inventoryView.TransferFeedbackText, Is.Not.Null);
            Assert.That(inventoryView.TransferFeedbackText.name, Is.EqualTo("TransferFeedback"));
            Assert.That(
                inventoryView.PlayerPanel.TotalValueText.transform.IsChildOf(
                    inventoryView.PlayerPanel.transform),
                Is.True);

            LocalPlayerHudBinder binder = prefab.GetComponent<LocalPlayerHudBinder>();
            Assert.That(binder, Is.Not.Null);
            var serializedBinder = new SerializedObject(binder);
            AssertObjectReference(serializedBinder, "_raidHudPresenter");
            AssertObjectReference(serializedBinder, "_teammateHudPresenter");
            AssertObjectReference(serializedBinder, "_menuPresenter");
            AssertObjectReference(serializedBinder, "_playerCharacter");
            AssertObjectReference(serializedBinder, "_staminaController");
            AssertObjectReference(serializedBinder, "_combatController");
            AssertObjectReference(serializedBinder, "_abilityHudPresenter");
            AssertObjectReference(serializedBinder, "_abilityController");
            AssertObjectReference(serializedBinder, "_manaController");
            Assert.That(prefab.GetComponentsInChildren<RaidAbilityHudPresenter>(true), Has.Length.EqualTo(1));
            RaidAbilityHudView abilityView = prefab.GetComponentInChildren<RaidAbilityHudView>(true);
            Assert.That(abilityView.Slot1.Icon, Is.Not.Null);
            Assert.That(abilityView.Slot2.CooldownFill, Is.Not.Null);
            Assert.That(abilityView.Slot1.KeyLabel, Is.Not.Null);
            Assert.That(abilityView.Slot2.MessageText, Is.Not.Null);
            AssertObjectReference(serializedBinder, "_combatFeedbackPresenter");
            Assert.That(prefab.GetComponentsInChildren<CombatFeedbackPresenter>(true), Has.Length.EqualTo(1));

            Assert.That(prefab.GetComponentsInChildren<RaidMenuPresenter>(true), Has.Length.EqualTo(1));
            RaidMenuView menuView = prefab.GetComponentInChildren<RaidMenuView>(true);
            Assert.That(menuView, Is.Not.Null);
            Assert.That(menuView.MenuRoot, Is.Not.Null);
            Assert.That(menuView.TitleText, Is.Not.Null);
            Assert.That(menuView.StatusText, Is.Not.Null);
            Assert.That(menuView.ControlsText, Is.Not.Null);
            Assert.That(menuView.ResumeButton, Is.Not.Null);
            Assert.That(menuView.AbandonButton, Is.Not.Null);
            Assert.That(menuView.ProgressionResultsRoot, Is.Not.Null);
            Assert.That(menuView.ProgressionResultsRoot.activeSelf, Is.False);
            Assert.That(menuView.ProgressionActivityText, Is.Not.Null);
            Assert.That(menuView.ProgressionExperienceText, Is.Not.Null);
            Assert.That(menuView.ProgressionLevelText, Is.Not.Null);
            Assert.That(menuView.ProgressionLevelStatusText, Is.Not.Null);

            MonoBehaviour[] behaviours = prefab.GetComponentsInChildren<MonoBehaviour>(true);
            for (int index = 0; index < behaviours.Length; index++)
            {
                Assert.That(behaviours[index], Is.Not.Null, "NetworkPlayer.prefab contains a Missing Script.");
            }
        }

        [Test]
        public void EnemyKeepsItsSerializedMaximumHealthConfiguration()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnemyPrefabPath);
            Assert.That(prefab, Is.Not.Null);

            CharacterBase character = prefab.GetComponent<CharacterBase>();
            Assert.That(character, Is.Not.Null);
            Assert.That(character.MaxHealth, Is.EqualTo(100f));
        }

        [Test]
        public void BinderWithUnresolvedParticipantLinkDoesNotUseAvatarAuthorityFallback()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            GameObject instance = Object.Instantiate(prefab);
            try
            {
                LocalPlayerHudBinder binder = instance.GetComponent<LocalPlayerHudBinder>();
                MethodInfo ownershipMethod = typeof(LocalPlayerHudBinder).GetMethod(
                    "ShouldOwnLocalHud",
                    BindingFlags.Instance | BindingFlags.NonPublic);

                Assert.That(ownershipMethod, Is.Not.Null);
                Assert.That(ownershipMethod.Invoke(binder, null), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        [Test]
        public void ClearAndPresentationOperationsKeepSafeValuesAndDefeatVisible()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            GameObject instance = Object.Instantiate(prefab);
            try
            {
                RaidHudView view = instance.GetComponentInChildren<RaidHudView>(true);
                view.Clear();
                Assert.That(view.HealthText.text, Is.EqualTo("— / —"));
                Assert.That(view.StaminaText.text, Is.EqualTo("— / —"));
                Assert.That(view.AttackText.text, Is.Empty);
                Assert.That(view.CooldownSecondsText.text, Is.Empty);
                Assert.That(view.ExtractionText.text, Is.EqualTo("Extracción: no disponible"));
                Assert.That(view.HealthFill.fillAmount, Is.Zero);
                Assert.That(view.StaminaFill.fillAmount, Is.Zero);
                Assert.That(view.CooldownFill.fillAmount, Is.Zero);
                Assert.That(view.HealthFill.rectTransform.localScale, Is.EqualTo(Vector3.one));
                Assert.That(view.StaminaFill.rectTransform.localScale, Is.EqualTo(Vector3.one));
                Assert.That(view.CooldownRoot.gameObject.activeSelf, Is.False);
                Assert.That(view.DefeatedRoot.activeSelf, Is.False);

                view.PresentHealth(25f, 100f);
                view.PresentStamina(25.4f, 100.4f, isExhausted: true);
                view.PresentAttack(false, 1.2f, 0.6f);
                view.PresentDefeated(true);

                Assert.That(view.HealthText.text, Is.EqualTo("25 / 100"));
                Assert.That(view.HealthFill.fillAmount, Is.EqualTo(0.25f).Within(0.0001f));
                Assert.That(view.HealthFill.rectTransform.localScale, Is.EqualTo(Vector3.one));
                Assert.That(view.StaminaText.text, Is.EqualTo("25 / 100 (Agotado)"));
                Assert.That(view.StaminaFill.fillAmount, Is.EqualTo(25.4f / 100.4f).Within(0.0001f));
                Assert.That(view.StaminaFill.rectTransform.localScale, Is.EqualTo(Vector3.one));
                Assert.That(view.AttackText.text, Is.Empty);
                Assert.That(view.CooldownSecondsText.text, Is.EqualTo("1.2"));
                Assert.That(view.CooldownFill.fillAmount, Is.EqualTo(0.6f).Within(0.0001f));
                Assert.That(view.CooldownFill.rectTransform.localScale, Is.EqualTo(Vector3.one));
                Assert.That(view.CooldownRoot.gameObject.activeSelf, Is.True);
                Assert.That(view.DefeatedRoot.activeSelf, Is.True);
                Assert.That(view.MainHudRoot.activeSelf, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        [UnityTest]
        public IEnumerator VitalityDefinesFreshHealthHealingLimitAndHudMaximum()
        {
            yield return StartRunner();

            Assert.That(
                CharacterAttributeState.TryCreate(
                    vitality: 10,
                    resistance: 5,
                    strength: 5,
                    dexterity: 5,
                    intelligence: 5,
                    luck: 5,
                    availablePoints: 5,
                    out CharacterAttributeState attributes),
                Is.True);

            NetworkObject participantPrefab = LoadPrefab(ParticipantPrefabGuid);
            NetworkObject playerPrefab = LoadPrefab(PlayerPrefabGuid);
            NetworkObject participantObject = _runner.Spawn(
                participantPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (_, spawnedObject) => spawnedObject.GetComponent<NetworkRaidParticipant>()
                    .Initialize(
                        "vitality-profile",
                        CreateParticipantId(1),
                        attributes,
                        ExperienceCurve.InitialLevel,
                        0,
                        "vitality-raid"));
            _localParticipant = participantObject.GetComponent<NetworkRaidParticipant>();

            _localPlayer = _runner.Spawn(
                playerPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (_, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>()
                    .Initialize(participantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, _localPlayer);
            Assert.That(_localParticipant.TrySetCurrentAvatar(_localPlayer), Is.True);
            _runner.SetPlayerObject(_runner.LocalPlayer, participantObject);

            PlayerCharacter character = _localPlayer.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = _localPlayer.GetComponent<PlayerLootReceiver>();
            RaidHudView view = _localPlayer.GetComponentInChildren<RaidHudView>(true);

            Assert.That(character.MaxHealth, Is.EqualTo(125f));
            Assert.That(character.Health, Is.EqualTo(125f));

            _defeatDriver.Target = character;
            _defeatDriver.Receiver = receiver;
            _defeatDriver.RequestedDamageAmount = 50f;
            _defeatDriver.RequestedHealingAmount = 100f;
            _defeatDriver.IsRequested = true;
            yield return WaitUntil(
                () => !_defeatDriver.IsRequested,
                "The authoritative damage and healing request did not execute.");
            yield return WaitUntil(
                () => view.HealthText.text == "125 / 125",
                "The Raid HUD did not present the Vitality-derived maximum Health.");
            yield return WaitUntil(
                () => view.StaminaText.text == "100 / 100",
                "The Raid HUD did not present the Resistance-derived maximum Stamina.");

            Assert.That(_defeatDriver.FirstResult.IsApplied, Is.True);
            Assert.That(_defeatDriver.FirstResult.AppliedDamage, Is.EqualTo(50f));
            Assert.That(_defeatDriver.HealingResult.Success, Is.True);
            Assert.That(_defeatDriver.HealingResult.AmountHealed, Is.EqualTo(50f));
            Assert.That(_defeatDriver.HealingResult.NewHealth, Is.EqualTo(125f));
            Assert.That(character.Health, Is.EqualTo(125f));
            Assert.That(character.MaxHealth, Is.EqualTo(125f));
            Assert.That(view.HealthText.text, Is.EqualTo("125 / 125"));
            Assert.That(view.StaminaText.text, Is.EqualTo("100 / 100"));
        }

        [UnityTest]
        public IEnumerator DefeatedHostFailClosed_EntersSpectatorAndPreservesPlayerObjectAuthority()
        {
            yield return StartRunner();

            NetworkObject playerPrefab = _runner.Config.PrefabTable.Load(
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PlayerPrefabGuid)),
                true);
            NetworkObject participantPrefab = _runner.Config.PrefabTable.Load(
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(ParticipantPrefabGuid)),
                true);

            NetworkObject localParticipantObject = _runner.Spawn(
                participantPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (runner, spawnedObject) => spawnedObject.GetComponent<NetworkRaidParticipant>()
                    .Initialize("host-profile", CreateParticipantId(1),
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel, 0, "raid-generation"));
            _localParticipant = localParticipantObject.GetComponent<NetworkRaidParticipant>();
            _localPlayer = _runner.Spawn(
                playerPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (runner, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>()
                    .Initialize(localParticipantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, _localPlayer);
            Assert.That(_localParticipant.TrySetCurrentAvatar(_localPlayer), Is.True);
            _runner.SetPlayerObject(_runner.LocalPlayer, localParticipantObject);

            NetworkObject proxyParticipantObject = _runner.Spawn(
                participantPrefab,
                new Vector3(3f, 0f, 0f),
                Quaternion.identity,
                inputAuthority: null,
                (runner, spawnedObject) => spawnedObject.GetComponent<NetworkRaidParticipant>()
                    .Initialize("client-profile", CreateParticipantId(2),
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel, 0, "raid-generation"));
            _proxyParticipant = proxyParticipantObject.GetComponent<NetworkRaidParticipant>();
            _proxyPlayer = _runner.Spawn(
                playerPrefab,
                new Vector3(3f, 0f, 0f),
                Quaternion.identity,
                inputAuthority: null,
                (runner, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>()
                    .Initialize(proxyParticipantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, _proxyPlayer);
            Assert.That(_proxyParticipant.TrySetCurrentAvatar(_proxyPlayer), Is.True);

            RaidMenuPresenter menuPresenter =
                _localPlayer.GetComponentInChildren<RaidMenuPresenter>(true);
            RaidMenuView menuView = _localPlayer.GetComponentInChildren<RaidMenuView>(true);
            RaidInventoryPresenter inventoryPresenter =
                _localPlayer.GetComponentInChildren<RaidInventoryPresenter>(true);
            PlayerCharacter localCharacter = _localPlayer.GetComponent<PlayerCharacter>();
            PlayerLootReceiver localReceiver = _localPlayer.GetComponent<PlayerLootReceiver>();
            GameObject localHud = menuView.GetComponentInParent<Canvas>(true).gameObject;

            yield return WaitUntil(
                () => localHud.activeSelf && !menuPresenter.IsOpen,
                "Local raid menu did not bind before defeat.");

            _defeatDriver.Target = localCharacter;
            _defeatDriver.Receiver = localReceiver;
            _defeatDriver.IsRequested = true;

            yield return WaitUntil(
                () => _localParticipant.State == RaidParticipantState.Defeated &&
                    !_localParticipant.CurrentAvatarId.IsValid &&
                    menuView.SpectatorBarRoot.activeSelf,
                "Defeated local Host did not enter spectator presentation.");

            Assert.That(menuPresenter.IsOpen, Is.False);
            menuPresenter.OpenMenu();
            yield return null;
            Assert.That(menuPresenter.IsOpen, Is.True);
            Assert.That(menuView.ResumeButtonText.text, Is.EqualTo("Continuar observando"));
            // Results keep the return action visible but disabled while the raid is active (cefb86809).
            Assert.That(menuView.AbandonButton.gameObject.activeSelf, Is.True);
            Assert.That(menuView.AbandonButton.interactable, Is.False);
            Assert.That(menuView.AbandonButtonText.text, Is.EqualTo("Volver al pueblo"));
            Assert.That(menuView.SpectatorTargetText.text, Does.Contain("client-profile"));
            Assert.That(_runner.GetPlayerObject(_runner.LocalPlayer), Is.SameAs(localParticipantObject));
            Assert.That(_localParticipant.HasInputAuthority, Is.True);
            Assert.That((bool)_localParticipant.IsReturnAuthorized, Is.False);
            Assert.That(_proxyParticipant.State, Is.EqualTo(RaidParticipantState.Raiding));
            Assert.That(_proxyParticipant.HasInputAuthority, Is.False);
            Assert.That(_proxyPlayer.InputAuthority.IsNone, Is.True);
            Assert.That(inventoryPresenter.GameplayMutationsBlocked, Is.True);
            Assert.That(inventoryPresenter.IsOpen, Is.False);
        }

        [UnityTest]
        public IEnumerator AGemSocketRejection_ShowsTheHudNotice_WhileTheInventoryIsClosed()
        {
            yield return StartRunner();
            NetworkObject playerPrefab = LoadPrefab(PlayerPrefabGuid);
            NetworkObject participantPrefab = LoadPrefab(ParticipantPrefabGuid);
            NetworkObject participantObject = _runner.Spawn(
                participantPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (_, spawnedObject) => spawnedObject.GetComponent<NetworkRaidParticipant>()
                    .Initialize("local-profile", CreateParticipantId(1),
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel, 0, "raid-generation"));
            _localPlayer = _runner.Spawn(
                playerPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (_, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObject));
            Assert.That(participantObject.GetComponent<NetworkRaidParticipant>().TrySetCurrentAvatar(_localPlayer), Is.True);
            _runner.SetPlayerObject(_runner.LocalPlayer, participantObject);
            RaidInventoryPresenter inventory = _localPlayer.GetComponentInChildren<RaidInventoryPresenter>(true);
            RaidStatusFeedbackView feedback = _localPlayer.GetComponentInChildren<RaidStatusFeedbackView>(true);
            FieldInfo sessionField = typeof(RaidInventoryPresenter).GetField("_raidGemSession", BindingFlags.Instance | BindingFlags.NonPublic);
            yield return WaitUntil(() => sessionField.GetValue(inventory) != null, "The Raid inventory never bound its gem socketing session.");
            Assert.That(inventory.IsOpen, Is.False, "The inventory modal is closed: only the HUD can tell the player.");
            var session = (RaidGemSocketSession)sessionField.GetValue(inventory);
            // The session's own Rejected event, raised the way its rejection paths raise it (they are covered by RaidGemSocketingPlayModeTests).
            var rejected = (Action<string>)typeof(RaidGemSocketSession).GetField("Rejected", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(session);
            Assert.That(rejected, Is.Not.Null, "The inventory presenter listens to the session's rejections.");

            rejected("El daño canceló el engarce");

            var noticeRoot = (GameObject)typeof(RaidStatusFeedbackView).GetField("_noticeRoot", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(feedback);
            var noticeText = (TMPro.TMP_Text)typeof(RaidStatusFeedbackView).GetField("_noticeText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(feedback);
            Assert.That(noticeRoot.activeSelf, Is.True, "the non-blocking HUD notice is on screen");
            Assert.That(noticeText.text, Is.EqualTo("El daño canceló el engarce"));
            Assert.That(noticeText.color, Is.EqualTo(UpgradeUiPalette.Negative), "a rejection is told in the Negative role, paired with the words");
        }

        [UnityTest]
        public IEnumerator SingleRunnerResolvesDuoPlaceholderAvatarChangesAndDefeat()
        {
            yield return StartRunner();

            NetworkObject playerPrefab = LoadPrefab(PlayerPrefabGuid);
            NetworkObject participantPrefab = LoadPrefab(ParticipantPrefabGuid);
            NetworkObject localParticipantObject = _runner.Spawn(
                participantPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (_, spawnedObject) => spawnedObject.GetComponent<NetworkRaidParticipant>()
                    .Initialize("local-profile", CreateParticipantId(1),
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel, 0, "raid-generation"));
            _localParticipant = localParticipantObject.GetComponent<NetworkRaidParticipant>();

            _localPlayer = _runner.Spawn(
                playerPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (_, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>()
                    .Initialize(localParticipantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, _localPlayer);
            Assert.That(_localParticipant.TrySetCurrentAvatar(_localPlayer), Is.True);
            _runner.SetPlayerObject(_runner.LocalPlayer, localParticipantObject);

            LocalPlayerHudBinder binder = _localPlayer.GetComponent<LocalPlayerHudBinder>();
            RaidTeammateHudPresenter teammatePresenter =
                _localPlayer.GetComponentInChildren<RaidTeammateHudPresenter>(true);
            RaidTeammateHudView teammateView =
                _localPlayer.GetComponentInChildren<RaidTeammateHudView>(true);
            GameObject localHud = teammateView.GetComponentInParent<Canvas>(true).gameObject;
            yield return WaitUntil(
                () => localHud.activeSelf,
                "The local HUD did not bind after CurrentAvatarId was assigned.");

            RaidTeamId.TryCreate(9, out RaidTeamId duoTeam);
            Assert.That(
                RaidInitialAffiliationSnapshot.TryCreate(
                    new[]
                    {
                        new RaidLaunchParticipant(new ProfileId("local-profile"), duoTeam),
                        new RaidLaunchParticipant(new ProfileId("remote-profile"), duoTeam)
                    },
                    out RaidInitialAffiliationSnapshot affiliations),
                Is.True);
            teammatePresenter.Bind(_runner, _localParticipant, affiliations);
            yield return WaitUntil(
                () => teammateView.Root.activeSelf &&
                    teammateView.HealthText.text == "Compañero: — / —",
                "The absent frozen teammate did not keep the visible placeholder.");

            NetworkObject proxyParticipantObject = _runner.Spawn(
                participantPrefab,
                new Vector3(3f, 0f, 0f),
                Quaternion.identity,
                inputAuthority: null,
                (_, spawnedObject) => spawnedObject.GetComponent<NetworkRaidParticipant>()
                    .Initialize("remote-profile", CreateParticipantId(2),
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel, 0, "raid-generation"));
            _proxyParticipant = proxyParticipantObject.GetComponent<NetworkRaidParticipant>();

            _proxyPlayer = _runner.Spawn(
                playerPrefab,
                new Vector3(3f, 0f, 0f),
                Quaternion.identity,
                inputAuthority: null,
                (_, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>()
                    .Initialize(proxyParticipantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, _proxyPlayer);
            Assert.That(_proxyParticipant.TrySetCurrentAvatar(_proxyPlayer), Is.True);
            yield return WaitUntil(
                () => teammateView.HealthText.text == "Compañero: 100 / 100",
                "The teammate HUD did not resolve the materialized frozen profile.");

            NetworkObject replacementAvatar = _runner.Spawn(
                playerPrefab,
                new Vector3(4f, 0f, 0f),
                Quaternion.identity,
                inputAuthority: null,
                (_, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>()
                    .Initialize(proxyParticipantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, replacementAvatar);
            _proxyParticipant.SetRestoredCurrentAvatar(replacementAvatar.Id);
            _proxyPlayer = replacementAvatar;

            PlayerCharacter replacementCharacter = replacementAvatar.GetComponent<PlayerCharacter>();
            _defeatDriver.Target = replacementCharacter;
            _defeatDriver.Receiver = replacementAvatar.GetComponent<PlayerLootReceiver>();
            _defeatDriver.RequestedDamageAmount = 25f;
            _defeatDriver.IsRequested = true;
            yield return WaitUntil(
                () => !_defeatDriver.IsRequested &&
                    teammateView.HealthText.text == "Compañero: 75 / 100",
                "The teammate HUD retained the stale avatar after CurrentAvatarId changed.");

            _defeatDriver.RequestedDamageAmount = 1000f;
            _defeatDriver.IsRequested = true;
            yield return WaitUntil(
                () => _proxyParticipant.State == RaidParticipantState.Defeated &&
                    !_proxyParticipant.CurrentAvatarId.IsValid &&
                    teammateView.HealthText.text == "Compañero: 0 / 100" &&
                    teammateView.HealthFill.fillAmount == 0f,
                "The teammate HUD did not project terminal defeat from the participant.");

            binder.enabled = false;
            yield return null;
            Assert.That(teammateView.Root.activeSelf, Is.False);
            binder.enabled = true;
            yield return null;
            Assert.That(teammateView.Root.activeSelf, Is.False);
        }

        [UnityTest]
        public IEnumerator SingleRunnerExercisesBindingCooldownRecoveryAndDefeat()
        {
            yield return StartRunner();

            NetworkPrefabId playerId =
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PlayerPrefabGuid));
            NetworkObject playerPrefab = _runner.Config.PrefabTable.Load(playerId, true);
            NetworkPrefabId participantId =
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(ParticipantPrefabGuid));
            NetworkObject participantPrefab = _runner.Config.PrefabTable.Load(participantId, true);

            NetworkObject localParticipantObject = _runner.Spawn(
                participantPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (runner, spawnedObject) => spawnedObject.GetComponent<NetworkRaidParticipant>()
                    .Initialize("local-profile", CreateParticipantId(1),
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel, 0, "raid-generation"));
            _localParticipant = localParticipantObject.GetComponent<NetworkRaidParticipant>();
            _localPlayer = _runner.Spawn(
                playerPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (runner, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>()
                    .Initialize(localParticipantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, _localPlayer);

            RaidHudView localViewBeforeAvatarAssignment =
                _localPlayer.GetComponentInChildren<RaidHudView>(true);
            GameObject localHudBeforeAvatarAssignment = localViewBeforeAvatarAssignment
                .GetComponentInParent<Canvas>(true)
                .gameObject;
            Assert.That(
                localHudBeforeAvatarAssignment.activeSelf,
                Is.False,
                "The HUD must wait while the participant has no CurrentAvatarId.");
            Assert.That(_localParticipant.TrySetCurrentAvatar(_localPlayer), Is.True);
            _runner.SetPlayerObject(_runner.LocalPlayer, localParticipantObject);

            NetworkObject proxyParticipantObject = _runner.Spawn(
                participantPrefab,
                new Vector3(3f, 0f, 0f),
                Quaternion.identity,
                inputAuthority: null,
                (runner, spawnedObject) => spawnedObject.GetComponent<NetworkRaidParticipant>()
                    .Initialize("remote-profile", CreateParticipantId(2),
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel, 0, "raid-generation"));
            _proxyParticipant = proxyParticipantObject.GetComponent<NetworkRaidParticipant>();
            _proxyPlayer = _runner.Spawn(
                playerPrefab,
                new Vector3(3f, 0f, 0f),
                Quaternion.identity,
                inputAuthority: null,
                (runner, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>()
                    .Initialize(proxyParticipantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, _proxyPlayer);
            Assert.That(_proxyParticipant.TrySetCurrentAvatar(_proxyPlayer), Is.True);

            yield return WaitUntil(
                () => localHudBeforeAvatarAssignment.activeSelf,
                "The local HUD did not bind after CurrentAvatarId was assigned.");

            LocalPlayerHudBinder binder = _localPlayer.GetComponent<LocalPlayerHudBinder>();
            RaidHudPresenter presenter = _localPlayer.GetComponentInChildren<RaidHudPresenter>(true);
            RaidHudView view = _localPlayer.GetComponentInChildren<RaidHudView>(true);
            RaidInventoryPresenter inventoryPresenter =
                _localPlayer.GetComponentInChildren<RaidInventoryPresenter>(true);
            RaidInventoryView inventoryView =
                _localPlayer.GetComponentInChildren<RaidInventoryView>(true);
            GameObject localHud = view.GetComponentInParent<Canvas>(true).gameObject;
            GameObject proxyHud = _proxyPlayer
                .GetComponentInChildren<RaidHudView>(true)
                .GetComponentInParent<Canvas>(true)
                .gameObject;

            Assert.That(localHud.activeSelf, Is.True);
            Assert.That(proxyHud.activeSelf, Is.False);
            Assert.That(_localParticipant.HasInputAuthority, Is.True);
            Assert.That(_proxyParticipant.HasInputAuthority, Is.False);
            Assert.That(ReadPresenterFlag(presenter, "_isBound"), Is.True);
            PlayerCharacter initialCharacter = _localPlayer.GetComponent<PlayerCharacter>();
            Assert.That(initialCharacter.MaxHealth, Is.EqualTo(100f));
            Assert.That(initialCharacter.Health, Is.EqualTo(100f));
            Assert.That(view.HealthText.text, Is.EqualTo("100 / 100"));
            Assert.That(inventoryView.PlayerPanel.TotalValueText.text, Is.EqualTo("Valor: 0"));
            Assert.That(view.ExtractionText.text, Is.EqualTo("Extracción: no disponible"));

            yield return EquipStartingSword(_localPlayer);
            PlayerCombatNetworkController combat =
                _localPlayer.GetComponent<PlayerCombatNetworkController>();
            Assert.That(combat.TryGetPrimaryAttackStatus(out PrimaryAttackStatus readyStatus), Is.True);
            Assert.That(readyStatus.IsAvailable, Is.True);

            _cooldownDriver.Target = combat;
            _cooldownDriver.RequestedCooldownSeconds = 0.2f;
            _cooldownDriver.IsRequested = true;
            yield return WaitUntil(
                () => combat.TryGetPrimaryAttackStatus(out PrimaryAttackStatus status) &&
                    !status.IsAvailable &&
                    status.CooldownRemainingSeconds > 0f,
                "The controller never reported the staged cooldown.");

            PropertyInfo cooldownProperty = typeof(PlayerCombatNetworkController).GetProperty(
                "AttackCooldown",
                BindingFlags.Instance | BindingFlags.NonPublic);
            PropertyInfo sequenceProperty = typeof(PlayerCombatNetworkController).GetProperty(
                "AttackSequence",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(cooldownProperty, Is.Not.Null);
            Assert.That(sequenceProperty, Is.Not.Null);
            TickTimer timerBefore = (TickTimer)cooldownProperty.GetValue(combat);
            int sequenceBefore = (int)sequenceProperty.GetValue(combat);

            Assert.That(combat.TryGetPrimaryAttackStatus(out PrimaryAttackStatus coolingStatus), Is.True);

            Assert.That(coolingStatus.IsAvailable, Is.False);
            Assert.That((TickTimer)cooldownProperty.GetValue(combat), Is.EqualTo(timerBefore));
            Assert.That((int)sequenceProperty.GetValue(combat), Is.EqualTo(sequenceBefore));
            Assert.That(view.CooldownFill.fillAmount, Is.InRange(0f, 1f));

            yield return WaitUntil(
                () => combat.TryGetPrimaryAttackStatus(out PrimaryAttackStatus status) &&
                    status.IsAvailable,
                "The primary attack did not become available when its cooldown expired.");

            PlayerLootReceiver receiver = _localPlayer.GetComponent<PlayerLootReceiver>();
            FieldInfo catalogField = typeof(PlayerLootReceiver).GetField(
                "_lootCatalog",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(catalogField, Is.Not.Null);
            object catalog = catalogField.GetValue(receiver);
            catalogField.SetValue(receiver, null);
            LogAssert.Expect(
                UnityEngine.LogType.Error,
                "RaidInventoryPresenter could not read a complete loot value. The inventory will retry without showing a subtotal.");
            inventoryPresenter.enabled = false;
            inventoryPresenter.enabled = true;
            Assert.That(inventoryView.PlayerPanel.TotalValueText.text, Is.EqualTo("Valor: —"));
            Assert.That(ReadFlag(inventoryPresenter, "_playerValueRefreshPending"), Is.True);
            yield return null;
            yield return null;
            Assert.That(inventoryView.PlayerPanel.TotalValueText.text, Is.EqualTo("Valor: —"));

            catalogField.SetValue(receiver, catalog);
            yield return WaitUntil(
                () => inventoryView.PlayerPanel.TotalValueText.text == "Valor: 0" &&
                    !ReadFlag(inventoryPresenter, "_playerValueRefreshPending"),
                "The inventory did not recover its pending loot value read.");
            inventoryView.PlayerPanel.TotalValueText.havePropertiesChanged = false;
            yield return null;
            yield return null;
            Assert.That(inventoryView.PlayerPanel.TotalValueText.havePropertiesChanged, Is.False);

            int listenerCountBefore = CountReaderChangedListeners(
                _runner.GetComponent<LocalInputContext>());
            binder.enabled = false;
            yield return null;
            Assert.That(localHud.activeSelf, Is.False);
            binder.enabled = true;
            yield return WaitUntil(
                () => localHud.activeSelf,
                "The local HUD did not rebind after re-enable.");
            Assert.That(
                CountReaderChangedListeners(_runner.GetComponent<LocalInputContext>()),
                Is.EqualTo(listenerCountBefore));

            PlayerCharacter character = _localPlayer.GetComponent<PlayerCharacter>();
            _defeatDriver.Target = character;
            _defeatDriver.Receiver = receiver;
            _defeatDriver.IsRequested = true;
            yield return WaitUntil(
                () => !character.IsAlive &&
                    _localParticipant.State == RaidParticipantState.Defeated &&
                    !_localParticipant.CurrentAvatarId.IsValid &&
                    view.DefeatedRoot.activeSelf,
                "Defeat was not presented by the raid HUD.");
            // Single mode keeps the local player as input authority; the release on defeat is observable on proxies only.
            Assert.That(localHud.activeSelf, Is.True);
            Assert.That(view.MainHudRoot.activeSelf, Is.True);

            RaidMenuPresenter menuPresenter =
                _localPlayer.GetComponentInChildren<RaidMenuPresenter>(true);
            RaidMenuView menuView = _localPlayer.GetComponentInChildren<RaidMenuView>(true);
            yield return WaitUntil(
                () => !menuPresenter.IsOpen && menuView.SpectatorBarRoot.activeSelf,
                "The defeated Host did not enter spectator presentation automatically.");
            menuPresenter.OpenMenu();
            yield return null;
            // Results keep the return action visible but disabled while the raid is active (cefb86809).
            Assert.That(menuView.AbandonButton.gameObject.activeSelf, Is.True);
            Assert.That(menuView.AbandonButton.interactable, Is.False);
            Assert.That(menuView.AbandonButtonText.text, Is.EqualTo("Volver al pueblo"));
            menuPresenter.CloseMenu();
            yield return null;
            Assert.That((bool)_localParticipant.IsReturnAuthorized, Is.False);
            Assert.That(_runner.GetPlayerObject(_runner.LocalPlayer), Is.SameAs(localParticipantObject));
            Assert.That(_localParticipant.HasInputAuthority, Is.True);
            Assert.That(_proxyParticipant.HasInputAuthority, Is.False);
            Assert.That(_proxyPlayer.InputAuthority.IsNone, Is.True);
            Assert.That(menuView.SpectatorTargetText.text, Does.Contain("remote-profile"));
            Assert.That(inventoryPresenter.GameplayMutationsBlocked, Is.True);
            Assert.That(inventoryPresenter.IsOpen, Is.False);

            PlayerCharacter proxyCharacter = _proxyPlayer.GetComponent<PlayerCharacter>();
            _defeatDriver.Target = proxyCharacter;
            _defeatDriver.Receiver = _proxyPlayer.GetComponent<PlayerLootReceiver>();
            _defeatDriver.IsRequested = true;
            yield return WaitUntil(
                () => !proxyCharacter.IsAlive &&
                    _proxyParticipant.State == RaidParticipantState.Defeated &&
                    _proxyPlayer.InputAuthority.IsNone,
                "Remote participant defeat did not complete.");
            yield return WaitUntil(
                () => menuView.SpectatorTargetText.text == "No hay jugadores para observar",
                "Spectator did not clear the invalidated target when no raiding targets remained.");
            Assert.That(proxyHud.activeSelf, Is.False, "A remote defeated body must not own local HUD.");

            _runner.GetComponent<LocalInputContext>().Clear();
            yield return null;
            Assert.That(menuPresenter.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.Zero);
        }

        private IEnumerator StartRunner()
        {
            var runnerObject = new GameObject("RaidMainHudSingleRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddRaidSceneMinimap(_runner);
            LocalInputContext inputContext = runnerObject.AddComponent<LocalInputContext>();
            _joinContext = runnerObject.AddComponent<LocalPlayerJoinContext>();
            _cooldownDriver = runnerObject.AddComponent<PrimaryAttackStatusSimulationDriver>();
            _defeatDriver = runnerObject.AddComponent<PlayerCorpseGenerationSimulationDriver>();
            _localProfile = PlayModeLocalProfile.Create();
            _localProfile.BindTo(_joinContext);

            _inputReaderObject = new GameObject("RaidMainHudInputReader");
            _inputReader = _inputReaderObject.AddComponent<PlayerInputReader>();
            Assert.That(inputContext.TryRegister(_inputReader), Is.True);

            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"raid-main-hud-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!startTask.IsCompleted)
            {
                yield return null;
            }

            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ShutdownReason.ToString());
        }

        private NetworkObject LoadPrefab(string prefabGuid)
        {
            NetworkPrefabId prefabId =
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(prefabGuid));
            return _runner.Config.PrefabTable.Load(prefabId, true);
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, string failureMessage)
        {
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!predicate() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage);
        }

        private static int CountReaderChangedListeners(LocalInputContext context)
        {
            FieldInfo field = typeof(LocalInputContext).GetField(
                "ReaderChanged",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            var callbacks = field.GetValue(context) as Delegate;
            return callbacks?.GetInvocationList().Length ?? 0;
        }

        private static int ReadSuppressionCount(PlayerInputReader reader)
        {
            FieldInfo field = typeof(PlayerInputReader).GetField(
                "_gameplaySuppressionCount",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            return (int)field.GetValue(reader);
        }

        private static bool ReadPresenterFlag(RaidHudPresenter presenter, string fieldName)
        {
            return ReadFlag(presenter, fieldName);
        }

        private static bool ReadFlag(object owner, string fieldName)
        {
            FieldInfo field = owner.GetType().GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            return (bool)field.GetValue(owner);
        }

        private static void AssertViewReferences(RaidHudView view)
        {
            Assert.That(view.HealthText, Is.Not.Null);
            Assert.That(view.HealthFill, Is.Not.Null);
            Assert.That(view.StaminaText, Is.Not.Null);
            Assert.That(view.StaminaFill, Is.Not.Null);
            Assert.That(view.ManaText, Is.Not.Null);
            Assert.That(view.ManaFill, Is.Not.Null);
            Assert.That(view.AttackText, Is.Not.Null);
            Assert.That(view.CooldownRoot, Is.Not.Null);
            Assert.That(view.CooldownIcon, Is.Not.Null);
            Assert.That(view.CooldownFill, Is.Not.Null);
            Assert.That(view.CooldownSecondsText, Is.Not.Null);
            Assert.That(view.ExtractionText, Is.Not.Null);
            Assert.That(view.DefeatedRoot, Is.Not.Null);
        }

        private static void AssertObjectReference(SerializedObject owner, string propertyName)
        {
            SerializedProperty property = owner.FindProperty(propertyName);
            Assert.That(property, Is.Not.Null);
            Assert.That(property.objectReferenceValue, Is.Not.Null);
        }

        /// <summary>
        /// The unified player starts neutral, so a primary attack status exists only after a real Equipment
        /// request assigns a weapon through the Raid inventory.
        /// </summary>
        private IEnumerator EquipStartingSword(NetworkObject player)
        {
            var sword = AssetDatabase.LoadAssetAtPath<LootDefinition>(SwordDefinitionPath);
            Assert.That(sword, Is.Not.Null, SwordDefinitionPath);
            var equipment = player.GetComponent<PlayerWeaponEquipmentNetworkController>();
            var inventoryDriver = _runner.gameObject.AddComponent<PlayerEquipmentSimulationDriver>();
            _runner.AddGlobal(inventoryDriver);
            int setup = inventoryDriver.CompletionSequence;
            inventoryDriver.RequestInitializeLoadout(
                player.GetComponent<PlayerLootReceiver>(),
                new[] { new LootEntry(sword.LootId, 1) });
            yield return WaitUntil(
                () => inventoryDriver.CompletionSequence != setup,
                "Raid inventory setup did not run in simulation.");
            Assert.That(inventoryDriver.LastResult, Is.True, inventoryDriver.LastError);

            EquipmentOperationResult result = EquipmentOperationResult.None;
            void OnResolved(EquipmentOperationResult resolved) => result = resolved;
            equipment.EquipRequestResolved += OnResolved;
            try
            {
                Assert.That(equipment.TryRequestEquip(sword.LootId, EquipmentSlot.WeaponSetAMainHand), Is.True);
                yield return WaitUntil(
                    () => result != EquipmentOperationResult.None,
                    "Equipment request was not confirmed.");
                Assert.That(result, Is.EqualTo(EquipmentOperationResult.Succeeded));
            }
            finally
            {
                equipment.EquipRequestResolved -= OnResolved;
            }
        }

        private static RaidParticipantId CreateParticipantId(int value)
        {
            RaidParticipantId.TryCreate(value, out RaidParticipantId participantId);
            return participantId;
        }
    }
}
#endif
