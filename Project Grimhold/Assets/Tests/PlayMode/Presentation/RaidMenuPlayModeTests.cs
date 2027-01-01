#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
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
    public sealed class RaidMenuPlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";

        private NetworkRunner _runner;
        private GameObject _inputReaderObject;
        private PlayerInputReader _inputReader;
        private NetworkObject _playerObject;
        private PlayerCorpseGenerationSimulationDriver _defeatDriver;
        private PlayModeLocalProfile _localProfile;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            _localProfile?.Dispose();
            _localProfile = null;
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
        }

        [UnityTest]
        public IEnumerator RaidMenu_OpenCloseAndAbandon_OperatesCleanlyAndShutsDown()
        {
            yield return StartRunnerAndSpawnPlayer();

            RaidMenuPresenter menuPresenter = _playerObject.GetComponentInChildren<RaidMenuPresenter>(true);
            RaidMenuView menuView = _playerObject.GetComponentInChildren<RaidMenuView>(true);

            Assert.That(menuPresenter, Is.Not.Null, "RaidMenuPresenter missing on player hierarchy.");
            Assert.That(menuView, Is.Not.Null, "RaidMenuView missing on player hierarchy.");

            Assert.That(menuPresenter.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.Zero);

            menuPresenter.OpenMenu();
            yield return null;

            Assert.That(menuPresenter.IsOpen, Is.True);
            Assert.That(menuView.IsOpen, Is.True);
            Assert.That(menuView.TitleText.text, Is.EqualTo("Menú de Incursión"));
            Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(1));

            menuPresenter.CloseMenu();
            yield return null;

            Assert.That(menuPresenter.IsOpen, Is.False);
            Assert.That(menuView.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.Zero);

            menuPresenter.OpenMenu();
            menuView.AbandonButton.onClick.Invoke();
            Assert.That(menuView.AbandonButtonText.text, Is.EqualTo("Confirmar abandono"));
            Assert.That(_runner.IsRunning, Is.True);
            menuView.AbandonButton.onClick.Invoke();
            yield return null;

            // Abandon is only a participant lifecycle request, never an immediate runner shutdown.
            Assert.That(_runner.IsRunning, Is.True);
        }

        [UnityTest]
        public IEnumerator RaidMenu_DefeatedPlayer_DisplaysDefeatAndPreservesInputSuppressionOnClose()
        {
            yield return StartRunnerAndSpawnPlayer();

            PlayerCharacter character = _playerObject.GetComponent<PlayerCharacter>();
            PlayerLootReceiver receiver = _playerObject.GetComponent<PlayerLootReceiver>();
            RaidMenuPresenter menuPresenter = _playerObject.GetComponentInChildren<RaidMenuPresenter>(true);
            RaidMenuView menuView = _playerObject.GetComponentInChildren<RaidMenuView>(true);

            _defeatDriver.Target = character;
            _defeatDriver.Receiver = receiver;
            _defeatDriver.IsRequested = true;

            NetworkRaidParticipant participant = _playerObject
                .GetComponent<RaidAvatarParticipantLink>()
                .TryResolveParticipant(out NetworkRaidParticipant resolved) ? resolved : null;
            Assert.That(participant, Is.Not.Null);

            yield return WaitUntil(
                () => !character.IsAlive &&
                    participant.State == RaidParticipantState.Defeated &&
                    menuView.SpectatorBarRoot.activeSelf,
                "Character defeat simulation failed to trigger.");

            yield return null;
            // A defeated participant enters spectator presentation automatically instead of opening the menu (5cbb2bded).
            Assert.That(menuPresenter.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.GreaterThan(0));

            menuPresenter.OpenMenu();
            yield return null;

            Assert.That(menuPresenter.IsOpen, Is.True);
            Assert.That(menuView.TitleText.text, Is.EqualTo("DERROTA"));
            Assert.That(menuView.ResumeButton.gameObject.activeSelf, Is.True);
            Assert.That(ReadSuppressionCount(_inputReader), Is.GreaterThan(0));

            menuPresenter.CloseMenu();
            yield return null;

            Assert.That(menuPresenter.IsOpen, Is.False);
            Assert.That(ReadSuppressionCount(_inputReader), Is.GreaterThan(0));
        }

        // TASK-327 S6: a player defeated while disconnected binds its Raid presentation to an already
        // Defeated participant after reconnecting. Binding late must reach the same defeated presentation
        // the connected defeated player reached, exactly once, without relying on observing the transition.
        [UnityTest]
        public IEnumerator RaidMenu_BindingToAnAlreadyDefeatedParticipant_EntersTheDefeatedPresentationOnce()
        {
            yield return StartRunnerAndSpawnPlayer();

            PlayerCharacter character = _playerObject.GetComponent<PlayerCharacter>();
            RaidMenuPresenter menuPresenter = _playerObject.GetComponentInChildren<RaidMenuPresenter>(true);
            RaidMenuView menuView = _playerObject.GetComponentInChildren<RaidMenuView>(true);
            RaidInventoryPresenter inventoryPresenter =
                _playerObject.GetComponentInChildren<RaidInventoryPresenter>(true);

            _defeatDriver.Target = character;
            _defeatDriver.Receiver = _playerObject.GetComponent<PlayerLootReceiver>();
            _defeatDriver.IsRequested = true;

            NetworkRaidParticipant participant = _playerObject
                .GetComponent<RaidAvatarParticipantLink>()
                .TryResolveParticipant(out NetworkRaidParticipant resolved) ? resolved : null;
            Assert.That(participant, Is.Not.Null);

            yield return WaitUntil(
                () => participant.State == RaidParticipantState.Defeated && menuView.SpectatorBarRoot.activeSelf,
                "Character defeat simulation failed to trigger.");
            yield return null;

            int suppressionWhenConnected = ReadSuppressionCount(_inputReader);
            bool menuOpenWhenConnected = menuPresenter.IsOpen;
            Assert.That(suppressionWhenConnected, Is.GreaterThan(0));

            // The reconnected client never observes the Raiding -> Defeated transition: it binds to the
            // already Defeated participant.
            menuPresenter.Unbind();
            Assert.That(ReadSuppressionCount(_inputReader), Is.Zero);
            Assert.That(menuView.SpectatorBarRoot.activeSelf, Is.False);

            menuPresenter.Bind(character, _inputReader, inventoryPresenter, _runner);
            yield return null;

            Assert.That(menuView.SpectatorBarRoot.activeSelf, Is.True,
                "The defeated presentation must be entered at bind, as for a connected defeated player.");
            Assert.That(menuPresenter.IsOpen, Is.EqualTo(menuOpenWhenConnected));
            Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(suppressionWhenConnected));

            // Later frames observe a participant that is already Defeated: the presentation is not entered again.
            for (int frame = 0; frame < 10; frame++)
            {
                yield return null;
            }

            Assert.That(menuView.SpectatorBarRoot.activeSelf, Is.True);
            Assert.That(menuPresenter.IsOpen, Is.EqualTo(menuOpenWhenConnected));
            Assert.That(ReadSuppressionCount(_inputReader), Is.EqualTo(suppressionWhenConnected));
        }

        [UnityTest]
        public IEnumerator RaidMenu_ResultsLootAndLevelUp_ArePresentedFromTheSerializedPrefab()
        {
            yield return StartRunnerAndSpawnPlayer();

            RaidMenuView menuView = _playerObject.GetComponentInChildren<RaidMenuView>(true);
            LootDefinitionCatalog catalog = _playerObject.GetComponent<PlayerLootReceiver>().LootCatalog;
            Assert.That(catalog.TryGetByIndex(0, out LootDefinition first), Is.True);
            Assert.That(catalog.TryGetByIndex(1, out LootDefinition second), Is.True);

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new[] { new LootEntry(first.LootId, 2), new LootEntry(second.LootId, 1) },
                    out RaidResultsLootSummary lost,
                    out string error),
                Is.True,
                error);

            menuView.PresentResultsLoot(lost, catalog);
            Transform grid = FindChild(menuView.transform, "LootGrid");
            Assert.That(CountActiveChildren(grid), Is.EqualTo(2));
            Assert.That(
                FindChild(menuView.transform, "LootHeaderText").GetComponent<TMPro.TMP_Text>().text,
                Is.EqualTo("BOTÍN PERDIDO"));
            Assert.That(FindChild(menuView.transform, "LootValueText").gameObject.activeSelf, Is.False);

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new LootEntry[0], out RaidResultsLootSummary empty, out error),
                Is.True,
                error);
            menuView.PresentResultsLoot(empty, catalog);
            Assert.That(CountActiveChildren(grid), Is.Zero);
            Assert.That(FindChild(menuView.transform, "LootEmptyText").gameObject.activeSelf, Is.True);

            menuView.ClearResultsLoot();
            Assert.That(FindChild(menuView.transform, "ResultLootPanel").gameObject.activeSelf, Is.False);

            menuView.PresentLevelUp(5, animate: true);
            Transform banner = FindChild(menuView.transform, "LevelUpBanner");
            Assert.That(banner.gameObject.activeSelf, Is.True);
            Assert.That(banner.GetComponentInChildren<TMPro.TMP_Text>().text, Is.EqualTo("¡NIVEL 5!"));
            menuView.HideLevelUp();
            Assert.That(banner.gameObject.activeSelf, Is.False);
        }

        [UnityTest]
        public IEnumerator RaidMenu_ResultsLoot_ListsEquipmentPieceByPiece_ThroughTheReplicatedCarrier_AndKeepsResourceAmounts()
        {
            // TASK-344 T6a-5b (S13, user: "Sí, pieza por pieza"): three identical boots are three slots with no "x" label,
            // while a resource still shows its amount. The summary goes through the real NetworkDictionary carrier.
            yield return StartRunnerAndSpawnPlayer();

            RaidMenuView menuView = _playerObject.GetComponentInChildren<RaidMenuView>(true);
            LootDefinitionCatalog catalog = _playerObject.GetComponent<PlayerLootReceiver>().LootCatalog;
            Assert.That(
                _playerObject.GetComponent<RaidAvatarParticipantLink>().TryResolveParticipant(out NetworkRaidParticipant participant),
                Is.True);
            LootDefinition boots = null;
            LootDefinition resource = null;
            for (int index = 0; index < catalog.DefinitionCount && (boots == null || resource == null); index++)
            {
                if (!catalog.TryGetByIndex(index, out LootDefinition candidate))
                {
                    continue;
                }

                if (boots == null && candidate.Category == LootCategory.Boots)
                {
                    boots = candidate;
                }
                else if (resource == null && !EquipmentInstance.IsEquipment(candidate) && !candidate.IsTrainingWeapon)
                {
                    resource = candidate;
                }
            }

            Assert.That(boots, Is.Not.Null, "the catalog must hold a Boots template");
            Assert.That(resource, Is.Not.Null, "the catalog must hold a non-equipment template");

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new[] { new LootEntry(resource.LootId, 2), new LootEntry(boots.LootId, 3) },
                    static _ => false,
                    RaidResultsLootSummaryBuilder.CreateEquipmentPredicate(null, catalog),
                    out RaidResultsLootSummary lost,
                    out string error),
                Is.True,
                error);
            Assert.That(lost.Entries.Count, Is.EqualTo(4));
            Assert.That(participant.TryStoreResultsLoot(lost, catalog), Is.True);
            Assert.That(participant.TryGetResultsLoot(catalog, out RaidResultsLootSummary stored), Is.True);
            Assert.That(stored.Entries, Is.EquivalentTo(lost.Entries));

            menuView.PresentResultsLoot(stored, catalog);

            RaidResultLootSlotView[] slots = FindChild(menuView.transform, "LootGrid").GetComponentsInChildren<RaidResultLootSlotView>();
            Assert.That(slots.Length, Is.EqualTo(4));
            FieldInfo amountField = typeof(RaidResultLootSlotView).GetField("_amountText", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo nameField = typeof(RaidResultLootSlotView).GetField("_nameText", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(amountField, Is.Not.Null);
            Assert.That(nameField, Is.Not.Null);
            int bootSlots = 0;
            int resourceSlots = 0;
            foreach (RaidResultLootSlotView slot in slots)
            {
                string name = ((TMPro.TMP_Text)nameField.GetValue(slot)).text;
                string amount = ((TMPro.TMP_Text)amountField.GetValue(slot)).text;
                if (name == boots.DisplayName)
                {
                    bootSlots++;
                    Assert.That(amount, Is.Empty, "an equipment piece never carries an amount label");
                }
                else if (name == resource.DisplayName)
                {
                    resourceSlots++;
                    Assert.That(amount, Is.EqualTo("x2"));
                }
            }

            Assert.That(bootSlots, Is.EqualTo(3));
            Assert.That(resourceSlots, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator RaidMenu_SettingsOpensWithoutPausingAndMenuCloseClosesSettings()
        {
            yield return StartRunnerAndSpawnPlayer();

            RaidMenuView view = _playerObject.GetComponentInChildren<RaidMenuView>(true);
            SettingsPanelView settings = view.GetComponentInChildren<SettingsPanelView>(true);
            Assert.That(settings, Is.Not.Null, "Raid menu must contain the nested SettingsPanel.");
            settings.Bind(new FakeAudioVolumeControl());
            Assert.That(view.SettingsPanel, Is.SameAs(settings));
            Assert.That(view.SettingsButton, Is.Not.Null);
            // Drive the view directly: every presenter close path converges on SetMenuVisible(false).
            view.PresentAliveState();
            view.SetMenuVisible(true);
            Assert.That(view.SettingsButton.gameObject.activeSelf, Is.True);
            Assert.That(view.SettingsButton.interactable, Is.True);
            float timeScale = Time.timeScale;

            view.SettingsButton.onClick.Invoke();

            Assert.That(settings.IsOpen, Is.True);
            Assert.That(Time.timeScale, Is.EqualTo(timeScale));
            Assert.That(_playerObject.GetComponent<PlayerCharacter>().IsAlive, Is.True);
            view.SetMenuVisible(false);

            Assert.That(settings.IsOpen, Is.False);
            Assert.That(Time.timeScale, Is.EqualTo(timeScale));
        }

        [UnityTest]
        public IEnumerator RaidMenu_SettingsAvailability_FollowsPresentedState()
        {
            yield return StartRunnerAndSpawnPlayer();

            RaidMenuView view = _playerObject.GetComponentInChildren<RaidMenuView>(true);
            Assert.That(view.SettingsButton, Is.Not.Null);
            view.PresentDefeatedState(canReturn: false, isSpectating: true);
            Assert.That(view.SettingsButton.gameObject.activeSelf, Is.True);
            Assert.That(view.SettingsButton.interactable, Is.True);
            view.PresentAbandonConfirmation();
            Assert.That(view.SettingsButton.gameObject.activeSelf, Is.False);
            view.PresentAliveState();
            Assert.That(view.SettingsButton.gameObject.activeSelf, Is.True);
            view.PresentExtractedState(true);
            Assert.That(view.SettingsButton.gameObject.activeSelf, Is.False);
            view.PresentAliveState();
            view.PresentExtractedState(ExtractionLootSaveStatus.Committed);
            Assert.That(view.SettingsButton.gameObject.activeSelf, Is.False);
            view.PresentAliveState();
            view.PresentProgressionResultsPending("Results", "Pending", false, false, false);
            Assert.That(view.SettingsButton.gameObject.activeSelf, Is.False);
        }

        [UnityTest]
        public IEnumerator RaidMenu_ControlsOpenWithoutPausingAndMenuCloseClosesThem()
        {
            yield return StartRunnerAndSpawnPlayer();

            RaidMenuView view = _playerObject.GetComponentInChildren<RaidMenuView>(true);
            ControlsPanelView controls = view.GetComponentInChildren<ControlsPanelView>(true);
            Assert.That(controls, Is.Not.Null, "Raid menu must contain the nested ControlsPanel.");
            Assert.That(view.ControlsPanel, Is.SameAs(controls));
            view.PresentAliveState();
            view.SetMenuVisible(true);
            Assert.That(view.ControlsButton.gameObject.activeSelf, Is.True);
            Assert.That(view.ControlsText.text, Is.Empty, "The controls screen replaces the fixed list.");
            float timeScale = Time.timeScale;

            view.ControlsButton.onClick.Invoke();

            Assert.That(controls.IsOpen, Is.True);
            Assert.That(Time.timeScale, Is.EqualTo(timeScale));
            view.SetMenuVisible(false);
            Assert.That(controls.IsOpen, Is.False);
        }

        [UnityTest]
        public IEnumerator RaidMenu_ControlsAvailability_FollowsSettings()
        {
            yield return StartRunnerAndSpawnPlayer();

            RaidMenuView view = _playerObject.GetComponentInChildren<RaidMenuView>(true);
            Assert.That(view.ControlsButton, Is.Not.Null);
            view.PresentDefeatedState(canReturn: false, isSpectating: true);
            Assert.That(view.ControlsButton.gameObject.activeSelf, Is.True);
            view.PresentAbandonConfirmation();
            Assert.That(view.ControlsButton.gameObject.activeSelf, Is.False);
            view.PresentAliveState();
            Assert.That(view.ControlsButton.gameObject.activeSelf, Is.True);
            view.PresentExtractedState(true);
            Assert.That(view.ControlsButton.gameObject.activeSelf, Is.False);
        }

        private sealed class FakeAudioVolumeControl : IAudioVolumeControl
        {
            public float MasterVolume => 1f;
            public float MusicVolume => 1f;
            public float SfxVolume => 1f;
            public void SetMasterVolume(float normalizedVolume) { }
            public void SetMusicVolume(float normalizedVolume) { }
            public void SetSfxVolume(float normalizedVolume) { }
        }

        private static Transform FindChild(Transform root, string name)
        {
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == name)
                {
                    return child;
                }
            }

            Assert.Fail($"'{name}' was not found under the raid menu view.");
            return null;
        }

        private static int CountActiveChildren(Transform parent)
        {
            int count = 0;
            foreach (Transform child in parent)
            {
                if (child.gameObject.activeSelf)
                {
                    count++;
                }
            }

            return count;
        }

        private IEnumerator StartRunnerAndSpawnPlayer()
        {
            var runnerObject = new GameObject("RaidMenuPlayModeRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddRaidSceneMinimap(_runner);
            _defeatDriver = runnerObject.AddComponent<PlayerCorpseGenerationSimulationDriver>();
            LocalInputContext inputContext = runnerObject.AddComponent<LocalInputContext>();
            LocalPlayerJoinContext joinContext = runnerObject.AddComponent<LocalPlayerJoinContext>();
            _localProfile = PlayModeLocalProfile.Create();
            _localProfile.BindTo(joinContext);

            _inputReaderObject = new GameObject("RaidMenuPlayModeInputReader");
            _inputReader = _inputReaderObject.AddComponent<PlayerInputReader>();
            Assert.That(inputContext.TryRegister(_inputReader), Is.True);

            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"raid-menu-test-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!startTask.IsCompleted)
            {
                yield return null;
            }

            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ShutdownReason.ToString());

            NetworkPrefabId playerId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(PlayerPrefabGuid));
            NetworkObject playerPrefab = _runner.Config.PrefabTable.Load(playerId, true);

            NetworkPrefabId participantId =
                _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(ParticipantPrefabGuid));
            NetworkObject participantPrefab = _runner.Config.PrefabTable.Load(participantId, true);
            RaidParticipantId.TryCreate(1, out RaidParticipantId raidParticipantId);
            NetworkObject participantObject = _runner.Spawn(
                participantPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (runner, spawnedObject) => spawnedObject.GetComponent<NetworkRaidParticipant>()
                    .Initialize("local-profile", raidParticipantId,
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel, 0, "raid-generation"));
            _playerObject = _runner.Spawn(
                playerPrefab,
                Vector3.zero,
                Quaternion.identity,
                _runner.LocalPlayer,
                (runner, spawnedObject) => spawnedObject.GetComponent<RaidAvatarParticipantLink>()
                    .Initialize(participantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, _playerObject);
            Assert.That(participantObject.GetComponent<NetworkRaidParticipant>().TrySetCurrentAvatar(_playerObject), Is.True);
            _runner.SetPlayerObject(_runner.LocalPlayer, participantObject);

            yield return null;
            Assert.That(_playerObject, Is.Not.Null);
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, string failureMessage)
        {
            int framesRemaining = 180;
            while (!predicate() && framesRemaining-- > 0)
            {
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage);
        }

        private static int ReadSuppressionCount(PlayerInputReader reader)
        {
            FieldInfo field = typeof(PlayerInputReader).GetField(
                "_gameplaySuppressionCount",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            return (int)field.GetValue(reader);
        }
    }
}
#endif
