using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fusion;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Spawning;
using Assert = NUnit.Framework.Assert;

public sealed class SessionCompositionConfigurationTests
{
    private const int ContainerInventoryAuthoredSlotCount = 30;
    private const int PlayerInventoryAuthoredSlotCount = 30;
    // 9 equipment slots (the necklace included) plus the 4 Quick Slots wired into the Inventory screen.
    private const int EquipmentAndQuickSlotCount = 13;
    private const string SocialPlayerPath = "Assets/Prefabs/SocialPlayer.prefab";
    private const string SystemsPath = "Assets/Prefabs/Systems.prefab";
    private const string TownRaidNpcPath = "Assets/Prefabs/TownRaidNpc.prefab";
    private const string TownRaidPreparationPath = "Assets/Prefabs/TownRaidPreparation.prefab";
    private const string TownRaidPreparationGuid = "a4c85a62e2f24d0ba0fcdb7dca91ce44";
    private const string TownRaidPreparationViewPath = "Assets/Prefabs/TownRaidPreparationView.prefab";
    private const string TownProgressionViewPath = "Assets/Prefabs/TownProgressionView.prefab";
    private const string TownAttributeAssignmentViewPath = "Assets/Prefabs/TownAttributeAssignmentView.prefab";
    private const string RaidParticipantPath = "Assets/Prefabs/NetworkRaidParticipant.prefab";
    private const string BaseRaidAvatarPath = "Assets/Prefabs/NetworkPlayer.prefab";
    private const string SharedInventoryPath = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";
    private const string MainMenuPath = "Assets/Prefabs/UI/MainMenu.prefab";
    private const string TownScenePath = "Assets/Scenes/Lobby-Town.unity";
    private const string GameplayScenePath = "Assets/Scenes/Gameplay.unity";

    [Test]
    public void SocialPlayer_HasPreauthorizedDirectPartyInvitationComposition()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPath);
        Assert.That(prefab, Is.Not.Null);

        NetworkObject networkObject = prefab.GetComponent<NetworkObject>();
        SocialPlayerInteractable interactable = prefab.GetComponent<SocialPlayerInteractable>();
        TownPartyInvitationPresenter presenter = prefab.GetComponent<TownPartyInvitationPresenter>();
        TownPartyHudPresenter partyHudPresenter = prefab.GetComponent<TownPartyHudPresenter>();
        SocialPlayerIdentity identity = prefab.GetComponent<SocialPlayerIdentity>();
        Transform trigger = FindChild(prefab.transform, "PartyInteractionTrigger");

        Assert.That(interactable, Is.Not.Null);
        Assert.That(presenter, Is.Not.Null);
        Assert.That(partyHudPresenter, Is.Not.Null);
        Assert.That(identity, Is.Not.Null);
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(interactable));
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(presenter));
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(partyHudPresenter));
        Assert.That(trigger, Is.Not.Null);
        Assert.That(trigger.gameObject.layer, Is.EqualTo(8));
        Assert.That(trigger.GetComponent<Collider2D>().isTrigger, Is.True);
        Assert.That(prefab.GetComponentsInChildren<InteractionHudPresenter>(true), Has.Length.EqualTo(1));
        Assert.That(prefab.GetComponentsInChildren<TownPartyInvitationView>(true), Has.Length.EqualTo(1));
        Assert.That(prefab.GetComponentsInChildren<TownPartyHudView>(true), Has.Length.EqualTo(1));
        Assert.That(prefab.GetComponentInChildren<TownPartyInvitationView>(true).GetComponentInParent<Canvas>(true), Is.Not.Null);
    }

    [Test]
    public void NetworkScenes_AreEnabledAndResolvableByConfiguredName()
    {
        Assert.That(NetworkSceneBuildIndexResolver.Resolve("Lobby-Town"), Is.GreaterThanOrEqualTo(0));
        Assert.That(NetworkSceneBuildIndexResolver.Resolve("Gameplay"), Is.GreaterThanOrEqualTo(0));
        Assert.That(NetworkSceneBuildIndexResolver.Resolve("Missing-TASK-57-Scene"), Is.EqualTo(-1));
    }

    [Test]
    public void SystemsPrefab_OwnsBothLaunchersAndOneCoordinator()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SystemsPath);

        Assert.That(prefab, Is.Not.Null);
        Assert.That(prefab.GetComponentsInChildren<SessionConnectionCoordinator>(true), Has.Length.EqualTo(1));
        Assert.That(prefab.GetComponentsInChildren<HubSessionLauncher>(true), Has.Length.EqualTo(1));
        Assert.That(prefab.GetComponentsInChildren<FusionSessionLauncher>(true), Has.Length.EqualTo(1));
        Assert.That(prefab.GetComponentsInChildren<DirectRaidDevelopmentStarter>(true), Has.Length.EqualTo(1));
        string participantGuid = AssetDatabase.AssetPathToGUID(RaidParticipantPath);
        Assert.That(File.ReadAllText(SystemsPath), Does.Contain($"RawGuidValue: {participantGuid}"));
        Assert.That(File.ReadAllText(SystemsPath), Does.Not.Contain("_maxPlayers:"));
        Assert.That(RaidSessionRules.MaxParticipants, Is.EqualTo(16));
        Assert.That(TownRaidPreparationRules.MaxMembers, Is.EqualTo(16));
    }

    [Test]
    public void RaidParticipantAndAvatars_HaveSeparatedNetworkComposition()
    {
        GameObject participantPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RaidParticipantPath);

        Assert.That(participantPrefab, Is.Not.Null);
        NetworkObject participantObject = participantPrefab.GetComponent<NetworkObject>();
        NetworkRaidParticipant participant = participantPrefab.GetComponent<NetworkRaidParticipant>();
        PlayerExpeditionExperienceLedger[] ledgers =
            participantPrefab.GetComponents<PlayerExpeditionExperienceLedger>();
        PlayerExpeditionProgressionResolver[] resolvers =
            participantPrefab.GetComponents<PlayerExpeditionProgressionResolver>();
        RuntimeAttributeOverrideNetworkController[] overrides =
            participantPrefab.GetComponents<RuntimeAttributeOverrideNetworkController>();
        RuntimeAttributeOverrideDeveloperPanel[] developerPanels =
            participantPrefab.GetComponents<RuntimeAttributeOverrideDeveloperPanel>();
        Assert.That(participantObject, Is.Not.Null);
        Assert.That(participant, Is.Not.Null);
        Assert.That(ledgers, Has.Length.EqualTo(1));
        Assert.That(resolvers, Has.Length.EqualTo(1));
        Assert.That(overrides, Has.Length.EqualTo(1));
        Assert.That(developerPanels, Has.Length.EqualTo(1));
        Assert.That(participantPrefab.GetComponent<PlayerCharacter>(), Is.Null);
        Assert.That(participantObject.NetworkedBehaviours, Does.Contain(participant));
        Assert.That(participantObject.NetworkedBehaviours, Does.Contain(ledgers[0]));
        Assert.That(participantObject.NetworkedBehaviours, Does.Contain(resolvers[0]));
        Assert.That(participantObject.NetworkedBehaviours, Does.Contain(overrides[0]));

        GameObject socialPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPath);
        Assert.That(socialPrefab.GetComponent<PlayerExpeditionExperienceLedger>(), Is.Null);

        AssertRaidAvatarComposition(BaseRaidAvatarPath);
    }

    [Test]
    public void ExpeditionExperienceLedger_ExistsOnlyOnRaidParticipantPrefab()
    {
        string[] prefabGuids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" });
        int ledgerCount = 0;

        for (int index = 0; index < prefabGuids.Length; index++)
        {
            string prefabPath = AssetDatabase.GUIDToAssetPath(prefabGuids[index]);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            PlayerExpeditionExperienceLedger[] ledgers =
                prefab.GetComponentsInChildren<PlayerExpeditionExperienceLedger>(true);

            if (ledgers.Length == 0)
            {
                continue;
            }

            Assert.That(prefabPath, Is.EqualTo(RaidParticipantPath));
            ledgerCount += ledgers.Length;
        }

        Assert.That(ledgerCount, Is.EqualTo(1));
    }

    [Test]
    public void RaidParticipantAttributeSnapshot_IsUnavailableUntilInitializationAndThenExact()
    {
        Assert.That(
            NetworkRaidParticipant.TryBuildCharacterAttributeState(
                false, 1, 2, 3, 4, 5, 6, 7, out CharacterAttributeState unavailable),
            Is.False);
        Assert.That(unavailable, Is.EqualTo(default(CharacterAttributeState)));

        Assert.That(
            CharacterAttributeState.TryCreate(
                1, 2, 3, 4, 5, 6, 7, out CharacterAttributeState expected),
            Is.True);
        Assert.That(
            NetworkRaidParticipant.TryBuildCharacterAttributeState(
                true, 1, 2, 3, 4, 5, 6, 7, out CharacterAttributeState actual),
            Is.True);
        Assert.That(actual, Is.EqualTo(expected));
    }

    [Test]
    public void RaidParticipantPreparedAbilitySnapshot_IsReadOnlyAndRequiresCompleteInitialization()
    {
        Assert.That(
            NetworkRaidParticipant.TryBuildPreparedAbilityLoadout(
                false, "charge", "trap", out PreparedAbilityLoadout unavailable),
            Is.False);
        Assert.That(unavailable, Is.EqualTo(default(PreparedAbilityLoadout)));

        Assert.That(
            NetworkRaidParticipant.TryBuildPreparedAbilityLoadout(
                true, string.Empty, "trap", out PreparedAbilityLoadout oneAbility),
            Is.True);
        Assert.That(oneAbility.Slot1.IsValid, Is.False);
        Assert.That(oneAbility.Slot2, Is.EqualTo(new AbilityId("trap")));

        Assert.That(
            NetworkRaidParticipant.TryBuildPreparedAbilityLoadout(
                true, "charge", "trap", out PreparedAbilityLoadout twoAbilities),
            Is.True);
        Assert.That(twoAbilities.Slot1, Is.EqualTo(new AbilityId("charge")));
        Assert.That(twoAbilities.Slot2, Is.EqualTo(new AbilityId("trap")));
        Assert.That(
            NetworkRaidParticipant.TryBuildPreparedAbilityLoadout(
                true, "charge", "charge", out _),
            Is.False);
    }

    [Test]
    public void RaidAvatarParticipantLink_DelegatesAttributeSnapshotWithoutOwningACopy()
    {
        System.Reflection.FieldInfo[] fields = typeof(RaidAvatarParticipantLink).GetFields(
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.DeclaredOnly);
        for (int index = 0; index < fields.Length; index++)
        {
            Assert.That(fields[index].FieldType, Is.Not.EqualTo(typeof(CharacterAttributeState)));
        }

        string linkSource = File.ReadAllText(
            "Assets/Scripts/Networking/RaidAvatarParticipantLink.cs");
        Assert.That(
            linkSource,
            Does.Contain("participant.TryGetCharacterAttributeState(out state)"));
    }

    [Test]
    public void RaidAvatar_HasSerializedDefeatAndSpectatorControls()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(BaseRaidAvatarPath);
        RaidMenuView view = prefab.GetComponentInChildren<RaidMenuView>(true);

        Assert.That(view, Is.Not.Null);
        Assert.That(view.SpectatorBarRoot, Is.Not.Null);
        Assert.That(view.SpectatorTargetText, Is.Not.Null);
        Assert.That(view.PreviousTargetButton, Is.Not.Null);
        Assert.That(view.NextTargetButton, Is.Not.Null);
        Assert.That(view.SpectatorBarRoot.activeSelf, Is.False);

        string presenterSource = File.ReadAllText(
            "Assets/Scripts/Player/Presentation/RaidMenuPresenter.cs");
        Assert.That(presenterSource, Does.Not.Contain("Instantiate("));
        Assert.That(presenterSource, Does.Not.Contain("AddComponent<"));
    }

    [Test]
    public void SocialPlayer_ContainsSocialCapabilitiesAndNoRaidCapabilities()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPath);

        Assert.That(prefab, Is.Not.Null);
        Assert.That(prefab.GetComponent<NetworkObject>(), Is.Not.Null);
        Assert.That(prefab.GetComponent<NetworkTransform>(), Is.Not.Null);
        Assert.That(prefab.GetComponent<SocialPlayerCharacter>(), Is.Not.Null);
        Assert.That(prefab.GetComponent<PlayerMovementNetworkController>(), Is.Not.Null);
        Assert.That(prefab.GetComponent<PlayerInteractionNetworkController>(), Is.Not.Null);
        Assert.That(prefab.GetComponent<LocalInteractionCandidateSource>(), Is.Not.Null);
        Assert.That(prefab.GetComponent<SocialPlayerIdentity>(), Is.Not.Null);
        SocialPlayerArmorEquipmentNetworkSource armorSource =
            prefab.GetComponent<SocialPlayerArmorEquipmentNetworkSource>();
        Assert.That(armorSource, Is.Not.Null);
        PlayerArmorPresenter armorPresenter =
            prefab.GetComponentInChildren<PlayerArmorPresenter>(true);
        Assert.That(armorPresenter, Is.Not.Null);
        Assert.That(SerializedReference(armorPresenter, "_equipmentSource"), Is.SameAs(armorSource));
        Assert.That(prefab.GetComponent<TownRaidPreparationPresenter>(), Is.Not.Null);
        Assert.That(prefab.GetComponent<LocalPlayerCameraBinder>(), Is.Not.Null);
        Assert.That(prefab.GetComponent<PlayerLootReceiver>(), Is.Null);
        Assert.That(prefab.GetComponentInChildren<PlayerAnimatorView>(true), Is.Not.Null);

        var forbiddenTypes = new HashSet<System.Type>
        {
            typeof(PlayerCharacter),
            typeof(PlayerCombatNetworkController),
            typeof(PlayerWeaponEquipmentNetworkController),
            typeof(PlayerWeaponPresenter),
            typeof(MeleeAttack),
            typeof(RangedAttack),
            typeof(FusionProjectileSpawner),
            typeof(DamageResolver),
            typeof(PlayerLootTransferNetworkController),
            typeof(PlayerLootDropNetworkController),
            typeof(PlayerLootSplitNetworkController),
            typeof(PlayerCorpseGenerationController),
            typeof(PlayerExtractionController),
            typeof(PlayerExtractionProgressController),
            typeof(PlayerExtractionLootSaver),
            typeof(RaidHudPresenter),
            typeof(RaidHudView)
        };

        MonoBehaviour[] behaviours = prefab.GetComponentsInChildren<MonoBehaviour>(true);
        for (int index = 0; index < behaviours.Length; index++)
        {
            Assert.That(
                forbiddenTypes.Contains(behaviours[index].GetType()),
                Is.False,
                $"SocialPlayer contains raid-only component {behaviours[index].GetType().Name}.");
        }

        Assert.That(FindChild(prefab.transform, "LocalGameplayHud"), Is.Null);
        Assert.That(FindChild(prefab.transform, "CombatVisuals"), Is.Null);
        Assert.That(FindChild(prefab.transform, "DamageHitbox"), Is.Null);
        Assert.That(FindChild(prefab.transform, "CorpseLootInteraction"), Is.Null);
        Assert.That(prefab.GetComponentInChildren<LocalVisionSource>(true), Is.Null);

        NetworkObject networkObject = prefab.GetComponent<NetworkObject>();
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(prefab.GetComponent<TownRaidPreparationPresenter>()));
        Assert.That(prefab.GetComponents<TownInventoryBinder>(), Has.Length.EqualTo(1));
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(prefab.GetComponent<TownInventoryBinder>()));
        Assert.That(prefab.GetComponents<RuntimeAttributeOverrideDeveloperPanel>(), Has.Length.EqualTo(1));
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(armorSource));

        Assert.That(FindChild(prefab.transform, "HelmetVisual"), Is.Not.Null);
        Assert.That(FindChild(prefab.transform, "ArmorVisual"), Is.Not.Null);
        Assert.That(FindChild(prefab.transform, "LeftGloveVisual"), Is.Not.Null);
        Assert.That(FindChild(prefab.transform, "RightGloveVisual"), Is.Not.Null);
        Assert.That(FindChild(prefab.transform, "BootsVisual"), Is.Not.Null);
    }

    [Test]
    public void TownAndRaid_UseIndependentInstancesOfTheSharedInventoryPrefab()
    {
        GameObject sharedPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SharedInventoryPath);
        GameObject networkPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(BaseRaidAvatarPath);
        GameObject socialPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPath);

        Assert.That(sharedPrefab, Is.Not.Null);
        RaidInventoryPresenter sharedPresenter = sharedPrefab.GetComponent<RaidInventoryPresenter>();
        RaidInventoryPresenter networkPresenter = networkPrefab.GetComponentInChildren<RaidInventoryPresenter>(true);
        RaidInventoryPresenter socialPresenter = socialPrefab.GetComponentInChildren<RaidInventoryPresenter>(true);
        Assert.That(sharedPresenter, Is.Not.Null);
        Assert.That(networkPresenter, Is.Not.Null);
        Assert.That(socialPresenter, Is.Not.Null);
        Assert.That(networkPresenter, Is.Not.SameAs(socialPresenter));
        Assert.That(PrefabUtility.GetCorrespondingObjectFromOriginalSource(networkPresenter), Is.SameAs(sharedPresenter));
        Assert.That(PrefabUtility.GetCorrespondingObjectFromOriginalSource(socialPresenter), Is.SameAs(sharedPresenter));
        Assert.That(sharedPrefab.GetComponentsInChildren<Canvas>(true), Is.Empty);
        // The Raid HUD canvas plus the dedicated Settings canvas (sorting order 100) added with the Raid menu Settings entry.
        Canvas[] networkCanvases = networkPrefab.GetComponentsInChildren<Canvas>(true);
        Assert.That(networkCanvases, Has.Length.EqualTo(2));
        Assert.That(networkCanvases.Count(canvas => canvas.GetComponent<SettingsPanelView>() != null), Is.EqualTo(1));
        Assert.That(networkCanvases.Count(canvas => canvas.GetComponent<SettingsPanelView>() == null), Is.EqualTo(1));
        // Town inventory, dialogue and the timed-action status feedback (TASK-220) canvases.
        Assert.That(
            socialPrefab.GetComponentsInChildren<Canvas>(true).Select(canvas => canvas.name),
            Is.EquivalentTo(new[] { "TownInventoryCanvas", "DialogueUI", "TownStatusFeedbackCanvas" }));

        Assert.That(networkPrefab.GetComponent<PlayerLootReceiver>(), Is.Not.Null);
        Assert.That(networkPrefab.GetComponent<LocalPlayerHudBinder>(), Is.Not.Null);
        Assert.That(networkPrefab.GetComponent<TownInventoryBinder>(), Is.Null);
        Assert.That(socialPrefab.GetComponent<PlayerLootReceiver>(), Is.Null);
        Assert.That(socialPrefab.GetComponent<TownInventoryBinder>(), Is.Not.Null);
    }

    [Test]
    public void SharedInventoryPrefab_PreservesCompleteSerializedUiContract()
    {
        GameObject sharedPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SharedInventoryPath);
        Assert.That(sharedPrefab, Is.Not.Null);

        RaidInventoryPresenter presenter = sharedPrefab.GetComponent<RaidInventoryPresenter>();
        RaidInventoryView view = sharedPrefab.GetComponent<RaidInventoryView>();
        Assert.That(presenter, Is.Not.Null);
        Assert.That(view, Is.Not.Null);
        Assert.That(SerializedReference(presenter, "_view"), Is.SameAs(view));
        Assert.That(SerializedReference(presenter, "_lootCatalog"), Is.Not.Null);
        Assert.That(SerializedReference(presenter, "_interactionConfig"), Is.Not.Null);

        Assert.That(SerializedReference(view, "_screenRoot"), Is.Not.Null);
        Assert.That(view.PlayerPanel, Is.Not.Null);
        Assert.That(view.ContainerPanel, Is.Not.Null);
        Assert.That(view.TransferFeedbackText, Is.Not.Null);
        Assert.That(view.TakeAllButton, Is.Not.Null);
        Assert.That(view.ContextMenu, Is.Not.Null);
        Assert.That(SerializedReference(view, "_equipmentPanelRoot"), Is.Not.Null);
        // The screen root is authored active so UiPanelTransition can animate it; the presenter owns the closed state.
        Assert.That(view.ScreenRootRect.GetComponent<UiPanelTransition>(), Is.Not.Null);
        Assert.That(presenter.IsOpen, Is.False);

        string[] equipmentViewFields =
        {
            "_weaponSetAMainHandView", "_weaponSetBMainHandView", "_helmetView",
            "_armorView", "_glovesView", "_bootsView",
            "_weaponSetAOffHandView", "_weaponSetBOffHandView", "_necklaceView"
        };
        for (int index = 0; index < equipmentViewFields.Length; index++)
        {
            Assert.That(SerializedReference(view, equipmentViewFields[index]), Is.Not.Null);
        }

        RaidLootContextMenuView contextMenu = view.ContextMenu;
        Assert.That(SerializedReference(contextMenu, "_menuRoot"), Is.Not.Null);
        Assert.That(SerializedReference(contextMenu, "_buttonContainer"), Is.Not.Null);
        RaidLootContextActionButton actionButton =
            SerializedReference(contextMenu, "_buttonPrefab") as RaidLootContextActionButton;
        Assert.That(actionButton, Is.Not.Null);
        Assert.That(SerializedReference(actionButton, "_button"), Is.Not.Null);
        Assert.That(SerializedReference(actionButton, "_label"), Is.Not.Null);
        Assert.That(
            SerializedReference(contextMenu, "_canvasRoot"),
            Is.SameAs(sharedPrefab.transform as RectTransform));
        Assert.That(contextMenu.IsOpen, Is.False);

        AssertLootPanelContract(
            view.PlayerPanel,
            expectsTotalValue: true,
            expectsEmptyState: false,
            expectedAuthoredSlotCount: PlayerInventoryAuthoredSlotCount);
        AssertLootPanelContract(
            view.ContainerPanel,
            expectsTotalValue: false,
            expectsEmptyState: true,
            expectedAuthoredSlotCount: ContainerInventoryAuthoredSlotCount);

        RaidInventorySlotView[] slots =
            sharedPrefab.GetComponentsInChildren<RaidInventorySlotView>(true);
        Assert.That(
            slots,
            Has.Length.EqualTo(PlayerInventoryAuthoredSlotCount + ContainerInventoryAuthoredSlotCount + EquipmentAndQuickSlotCount));
        for (int index = 0; index < slots.Length; index++)
        {
            Assert.That(SerializedReference(slots[index], "_icon"), Is.Not.Null);
            Assert.That(SerializedReference(slots[index], "_nameText"), Is.Not.Null);
            Assert.That(SerializedReference(slots[index], "_button"), Is.Not.Null);
            Assert.That(SerializedReference(slots[index], "_background"), Is.Not.Null);
        }

        RaidInventorySlotView[] playerSlots =
            view.PlayerPanel.GetComponentsInChildren<RaidInventorySlotView>(true);
        for (int index = 0; index < playerSlots.Length; index++)
        {
            Assert.That(SerializedReference(playerSlots[index], "_amountText"), Is.Not.Null);
        }

        RaidInventorySlotView[] containerSlots =
            view.ContainerPanel.GetComponentsInChildren<RaidInventorySlotView>(true);
        for (int index = 0; index < containerSlots.Length; index++)
        {
            Assert.That(SerializedReference(containerSlots[index], "_amountText"), Is.Not.Null);
        }
    }

    [Test]
    public void PlayerPrefabs_KeepContextLocalCanvasAndPresenterBindings()
    {
        GameObject networkPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(BaseRaidAvatarPath);
        GameObject socialPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPath);
        RaidInventoryPresenter networkPresenter =
            networkPrefab.GetComponentInChildren<RaidInventoryPresenter>(true);
        RaidInventoryPresenter socialPresenter =
            socialPrefab.GetComponentInChildren<RaidInventoryPresenter>(true);

        LocalPlayerHudBinder hudBinder = networkPrefab.GetComponent<LocalPlayerHudBinder>();
        TownInventoryBinder townBinder = socialPrefab.GetComponent<TownInventoryBinder>();
        Assert.That(SerializedReference(hudBinder, "_inventoryPresenter"), Is.SameAs(networkPresenter));
        Assert.That(SerializedReference(townBinder, "_inventoryPresenter"), Is.SameAs(socialPresenter));
        Assert.That(SerializedReference(townBinder, "_lootCatalog"), Is.Not.Null);
        Assert.That(networkPresenter, Is.Not.SameAs(socialPresenter));

        string[] hudDependencyFields =
        {
            "_hudRoot", "_interactionPresenter", "_lootPresenter", "_raidHudPresenter",
            "_raidMinimapPresenter", "_combatFeedbackPresenter", "_menuPresenter",
            "_candidateSource", "_interactionController", "_lootReceiver", "_playerCharacter",
            "_staminaController", "_combatController", "_extractionController",
            "_extractionProgressController", "_lootTransferController", "_lootDropController",
            "_consumableController", "_weaponEquipmentController", "_cameraShakeBinder",
            "_cameraShakeConfig", "_abilityHudPresenter", "_abilityController", "_manaController"
        };
        for (int index = 0; index < hudDependencyFields.Length; index++)
        {
            Assert.That(SerializedReference(hudBinder, hudDependencyFields[index]), Is.Not.Null);
        }

        AssertInventoryInstanceLayout(networkPresenter, networkPrefab.transform);
        AssertInventoryInstanceLayout(socialPresenter, socialPrefab.transform);

        Canvas townCanvas = socialPrefab.GetComponentInChildren<Canvas>(true);
        Assert.That(townCanvas, Is.Not.Null);
        Assert.That(townCanvas.transform.localScale, Is.EqualTo(Vector3.one).Or.EqualTo(Vector3.zero));
        Assert.That(townCanvas.GetComponent<CanvasScaler>(), Is.Not.Null);
        Assert.That(townCanvas.GetComponent<GraphicRaycaster>(), Is.Not.Null);

        Assert.That(networkPrefab.GetComponent<PlayerLootReceiver>(), Is.Not.Null);
        Assert.That(networkPrefab.GetComponent<PlayerInteractionNetworkController>(), Is.Not.Null);
        Assert.That(networkPrefab.GetComponent<PlayerLootTransferNetworkController>(), Is.Not.Null);
        Assert.That(networkPrefab.GetComponent<PlayerLootDropNetworkController>(), Is.Not.Null);
        Assert.That(networkPrefab.GetComponents<PlayerLootSplitNetworkController>(), Has.Length.EqualTo(1));
        Assert.That(networkPrefab.GetComponent<PlayerConsumableNetworkController>(), Is.Not.Null);
        Assert.That(networkPrefab.GetComponent<PlayerWeaponEquipmentNetworkController>(), Is.Not.Null);

        NetworkObject networkObject = networkPrefab.GetComponent<NetworkObject>();
        NetworkBehaviour[] rootBehaviours = networkPrefab.GetComponents<NetworkBehaviour>();
        for (int index = 0; index < rootBehaviours.Length; index++)
        {
            Assert.That(
                networkObject.NetworkedBehaviours,
                Does.Contain(rootBehaviours[index]),
                $"NetworkPlayer is missing {rootBehaviours[index].GetType().Name} in NetworkedBehaviours.");
        }
    }

    [Test]
    public void SocialPlayer_ContainsModularLocomotionPresentation()
    {
        GameObject socialPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPath);
        Assert.That(socialPrefab, Is.Not.Null);

        Transform visualRoot = FindChild(socialPrefab.transform, "VisualRoot");
        Assert.That(visualRoot, Is.Not.Null, "SocialPlayer missing VisualRoot");

        Animator animator = visualRoot.GetComponent<Animator>();
        Assert.That(animator, Is.Not.Null, "VisualRoot missing Animator");

        GameObject networkPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/NetworkPlayer.prefab");
        Animator networkAnimator = FindChild(networkPrefab.transform, "VisualRoot").GetComponent<Animator>();
        Assert.That(animator.runtimeAnimatorController, Is.EqualTo(networkAnimator.runtimeAnimatorController), "SocialPlayer must use the same AnimatorController as NetworkPlayer");

        PlayerAnimatorView animatorView = visualRoot.GetComponent<PlayerAnimatorView>();
        Assert.That(animatorView, Is.Not.Null, "VisualRoot missing PlayerAnimatorView");
        
        string[] requiredSlots = { "Legs", "Body", "Head", "LeftHand", "RightHand" };
        foreach (string slotName in requiredSlots)
        {
            Transform slot = FindChild(visualRoot, slotName);
            Assert.That(slot, Is.Not.Null, $"VisualRoot missing {slotName} slot");
            Assert.That(slot.parent, Is.EqualTo(visualRoot), $"{slotName} must be a direct child of VisualRoot");

            SpriteRenderer renderer = slot.GetComponent<SpriteRenderer>();
            Assert.That(renderer, Is.Not.Null, $"{slotName} missing SpriteRenderer");

            Transform networkSlot = FindChild(networkPrefab.transform.Find("VisualRoot"), slotName);
            SpriteRenderer networkRenderer = networkSlot.GetComponent<SpriteRenderer>();

            Assert.That(renderer.sharedMaterial, Is.EqualTo(networkRenderer.sharedMaterial), $"{slotName} material mismatch");
            Assert.That(renderer.sortingLayerID, Is.EqualTo(networkRenderer.sortingLayerID), $"{slotName} sortingLayerID mismatch");
            Assert.That(slot.gameObject.layer, Is.EqualTo(networkSlot.gameObject.layer), $"{slotName} layer mismatch");
        }

        Assert.That(FindChild(visualRoot, "HandOrbitAnchor"), Is.Null, "Obsolete HandOrbitAnchor found");
        Assert.That(visualRoot.GetComponent<SpriteRenderer>(), Is.Null, "Obsolete monolithic SpriteRenderer found on VisualRoot");
    }

    [Test]
    public void TownRaidNpc_HasAuthoritativePreparationDirectoryAndInteractionComposition()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TownRaidNpcPath);

        Assert.That(prefab, Is.Not.Null);
        NetworkObject networkObject = prefab.GetComponent<NetworkObject>();
        TownRaidPreparationDirectory directory = prefab.GetComponent<TownRaidPreparationDirectory>();
        TownPartyDirectory partyDirectory = prefab.GetComponent<TownPartyDirectory>();
        TownRaidNpcInteractable interactable = prefab.GetComponent<TownRaidNpcInteractable>();
        Assert.That(networkObject, Is.Not.Null);
        Assert.That(directory, Is.Not.Null);
        Assert.That(partyDirectory, Is.Not.Null);
        Assert.That(interactable, Is.Not.Null);
        Assert.That(prefab.GetComponent<InteractionPromptMetadata>(), Is.Not.Null);
        Assert.That(prefab.GetComponent<Collider2D>(), Is.Not.Null);
        Assert.That(networkObject.Flags.HasFlag(NetworkObjectFlags.MasterClientObject), Is.True);
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(directory));
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(partyDirectory));
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(interactable));
        Assert.That(interactable.PreparationDirectory, Is.SameAs(directory));
    }

    [Test]
    public void TownRaidPreparation_IsAUiFreeRegisteredNetworkPrefab()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TownRaidPreparationPath);

        Assert.That(prefab, Is.Not.Null);
        NetworkObject networkObject = prefab.GetComponent<NetworkObject>();
        TownRaidPreparationNetworkController preparation =
            prefab.GetComponent<TownRaidPreparationNetworkController>();
        Assert.That(networkObject, Is.Not.Null);
        Assert.That(preparation, Is.Not.Null);
        Assert.That(networkObject.Flags.HasFlag(NetworkObjectFlags.MasterClientObject), Is.True);
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(preparation));
        Assert.That(prefab.GetComponentInChildren<Canvas>(true), Is.Null);
        NetworkPrefabId prefabId = NetworkProjectConfig.Global.PrefabTable.GetId(
            NetworkObjectGuid.Parse(TownRaidPreparationGuid));
        Assert.That(prefabId.IsValid, Is.True);
    }

    [Test]
    public void TownRaidPreparationView_HasSerializedLeaveAndCapacityPresentation()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TownRaidPreparationViewPath);

        Assert.That(prefab, Is.Not.Null);
        var view = prefab.GetComponent<TownRaidPreparationView>();
        Assert.That(view, Is.Not.Null);
        var serializedView = new SerializedObject(view);

        // Every region and control the view drives is a serialized reference, not a transform path.
        foreach (string field in new[]
        {
            "_promptRoot", "_promptText", "_panelRoot", "_noPreparationPanel", "_noPreparationView", "_preparationPanel",
            "_waitingPanel", "_statusText", "_codeInput", "_createButton", "_joinButton", "_reconnectButton",
            "_discardReconnectButton", "_closeButton"
        })
        {
            Assert.That(serializedView.FindProperty(field)?.objectReferenceValue, Is.Not.Null, field);
        }

        // The no-preparation panel: every serialized reference authored, the notice line is the view's status text,
        // and the six-cell code input is wired to the view's input field.
        var noPreparation = serializedView.FindProperty("_noPreparationView").objectReferenceValue as TownRaidPreparationNoPreparationPanelView;
        Assert.That(noPreparation.gameObject, Is.SameAs(serializedView.FindProperty("_noPreparationPanel").objectReferenceValue));
        SerializedProperty noPreparationReference = new SerializedObject(noPreparation).GetIterator();
        while (noPreparationReference.NextVisible(true))
        {
            if (noPreparationReference.propertyType == SerializedPropertyType.ObjectReference &&
                noPreparationReference.name.StartsWith("_"))
            {
                Assert.That(noPreparationReference.objectReferenceValue, Is.Not.Null, noPreparationReference.name);
            }
        }
        Assert.That(new SerializedObject(noPreparation).FindProperty("_noticeText").objectReferenceValue,
            Is.SameAs(serializedView.FindProperty("_statusText").objectReferenceValue));
        var codeCells = noPreparation.GetComponentInChildren<TownRaidPreparationCodeCellsView>(true);
        Assert.That(codeCells, Is.Not.Null);
        Assert.That(new SerializedObject(codeCells).FindProperty("_input").objectReferenceValue,
            Is.SameAs(serializedView.FindProperty("_codeInput").objectReferenceValue));
        Assert.That(new SerializedObject(codeCells).FindProperty("_cells").arraySize, Is.EqualTo(RaidCode.Length));

        // The waiting panel: every serialized reference authored, a four-row checklist with matching icons,
        // a scrollable other-teams area and the footer actions.
        var panel = serializedView.FindProperty("_waitingPanel").objectReferenceValue as TownRaidPreparationWaitingPanelView;
        var serializedPanel = new SerializedObject(panel);
        SerializedProperty reference = serializedPanel.GetIterator();
        while (reference.NextVisible(true))
        {
            if (reference.propertyType == SerializedPropertyType.ObjectReference && reference.name.StartsWith("_"))
            {
                Assert.That(reference.objectReferenceValue, Is.Not.Null, reference.name);
            }
        }
        Assert.That(serializedPanel.FindProperty("_checklistTexts").arraySize, Is.EqualTo(4));
        Assert.That(serializedPanel.FindProperty("_checklistIcons").arraySize, Is.EqualTo(4));
        var scroll = serializedPanel.FindProperty("_otherTeamsScroll").objectReferenceValue as ScrollRect;
        Assert.That(scroll.vertical, Is.True);
        Assert.That(scroll.content.GetComponent<GridLayoutGroup>(), Is.Not.Null);
        Assert.That(scroll.content.GetComponent<ContentSizeFitter>().verticalFit,
            Is.EqualTo(ContentSizeFitter.FitMode.PreferredSize));
        Assert.That(serializedPanel.FindProperty("_otherTeamsContainer").objectReferenceValue, Is.SameAs(scroll.content));

        // The pooled card and team box prefabs are completely wired (every serialized reference set).
        foreach (string field in new[] { "_localCardPrefab", "_compactCardPrefab", "_teamBoxPrefab" })
        {
            var pooled = serializedPanel.FindProperty(field).objectReferenceValue as Component;
            Assert.That(pooled, Is.Not.Null, field);
            SerializedProperty pooledReference = new SerializedObject(pooled).GetIterator();
            while (pooledReference.NextVisible(true))
            {
                if (pooledReference.propertyType == SerializedPropertyType.ObjectReference &&
                    pooledReference.name.StartsWith("_"))
                {
                    Assert.That(pooledReference.objectReferenceValue, Is.Not.Null, field + "." + pooledReference.name);
                }
            }
        }

        // The tooltip is the one shared EquipmentTooltipView of the view prefab; the inspection panel is gone.
        Assert.That(serializedPanel.FindProperty("_tooltip").objectReferenceValue,
            Is.SameAs(prefab.GetComponentInChildren<EquipmentTooltipView>(true)));
        Assert.That(prefab.transform.Find("MemberInspection"), Is.Null);
    }

    [Test]
    public void SocialPlayer_HasSerializedTownUiPrefabsWithCompleteInternalReferences()
    {
        GameObject socialPlayer = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPath);
        GameObject raidViewPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(TownRaidPreparationViewPath);
        GameObject progressionViewPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(TownProgressionViewPath);
        GameObject attributeViewPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(TownAttributeAssignmentViewPath);

        Assert.That(socialPlayer, Is.Not.Null);
        Assert.That(raidViewPrefab, Is.Not.Null);
        Assert.That(progressionViewPrefab, Is.Not.Null);
        Assert.That(attributeViewPrefab, Is.Not.Null);
        TownRaidPreparationView raidView = raidViewPrefab.GetComponent<TownRaidPreparationView>();
        TownProgressionView progressionView = progressionViewPrefab.GetComponent<TownProgressionView>();
        TownAttributeAssignmentView attributeView = attributeViewPrefab.GetComponent<TownAttributeAssignmentView>();
        Assert.That(raidView, Is.Not.Null);
        Assert.That(progressionView, Is.Not.Null);
        Assert.That(attributeView, Is.Not.Null);
        Assert.That(
            SerializedReference(socialPlayer.GetComponent<TownRaidPreparationPresenter>(), "_viewPrefab"),
            Is.SameAs(raidView));
        Assert.That(
            SerializedReference(socialPlayer.GetComponent<TownProgressionPresenter>(), "_viewPrefab"),
            Is.SameAs(progressionView));
        Assert.That(
            SerializedReference(socialPlayer.GetComponent<TownAttributeAssignmentPresenter>(), "_viewPrefab"),
            Is.SameAs(attributeView));

        Assert.That(progressionView.LevelText, Is.Not.Null);
        Assert.That(progressionView.StatusText, Is.Not.Null);
        Assert.That(progressionView.ProgressFill, Is.Not.Null);
        Assert.That(attributeView.AvailablePointsText, Is.Not.Null);
        Assert.That(attributeView.CloseButton, Is.Not.Null);
        Assert.That(attributeView.Rows.Count, Is.EqualTo(6));
        var serializedRaidView = new SerializedObject(raidView);
        Assert.That(serializedRaidView.FindProperty("_codeInput").objectReferenceValue, Is.InstanceOf<TMP_InputField>());
        Assert.That(serializedRaidView.FindProperty("_statusText").objectReferenceValue, Is.InstanceOf<TMP_Text>());
    }

    [Test]
    public void MainMenu_NormalFlowShowsTownEntryAndHidesDirectJoin()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(MainMenuPath);
        MainMenuController controller = prefab.GetComponentInChildren<MainMenuController>(true);
        SerializedObject serializedController = new SerializedObject(controller);
        Button createButton = serializedController.FindProperty("createRoomButton").objectReferenceValue as Button;
        Button joinButton = serializedController.FindProperty("joinRoomButton").objectReferenceValue as Button;
        TMP_InputField roomInput = serializedController.FindProperty("roomCodeInput").objectReferenceValue as TMP_InputField;

        Assert.That(createButton, Is.Not.Null);
        Assert.That(createButton.GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Jugar"));
        Assert.That(joinButton.gameObject.activeSelf, Is.False);
        Assert.That(roomInput.gameObject.activeSelf, Is.False);
    }

    [Test]
    public void TownScene_HasOneSpawnConfigurationCameraAndExplicitInput()
    {
        Scene scene = SceneManager.GetSceneByPath(TownScenePath);
        bool openedForTest = !scene.IsValid() || !scene.isLoaded;
        if (openedForTest)
        {
            scene = EditorSceneManager.OpenScene(TownScenePath, OpenSceneMode.Additive);
        }

        try
        {
            List<HubSpawnSceneConfiguration> configurations = FindInScene<HubSpawnSceneConfiguration>(scene);
            Assert.That(configurations, Has.Count.EqualTo(1));
            Assert.That(configurations[0].SpawnPointCount, Is.EqualTo(RaidSessionRules.MaxParticipants));
            Assert.That(configurations[0].Validate(out _), Is.True);
            Assert.That(FindInScene<HubSessionLauncher>(scene), Is.Empty);
            Assert.That(FindInScene<LocalCameraController>(scene), Has.Count.EqualTo(1));
            Assert.That(FindInScene<PlayerInputReader>(scene), Has.Count.EqualTo(1));
            Assert.That(FindInScene<FusionInputProvider>(scene), Has.Count.EqualTo(1));
        }
        finally
        {
            if (openedForTest)
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }
    }

    [Test]
    public void TownScene_HostsTheRaidLossNoticePresenterBoundToItsView()
    {
        Scene scene = SceneManager.GetSceneByPath(TownScenePath);
        bool openedForTest = !scene.IsValid() || !scene.isLoaded;
        if (openedForTest)
        {
            scene = EditorSceneManager.OpenScene(TownScenePath, OpenSceneMode.Additive);
        }

        try
        {
            List<TownRaidLossNoticePresenter> presenters = FindInScene<TownRaidLossNoticePresenter>(scene);
            Assert.That(presenters, Has.Count.EqualTo(1));
            var view = SerializedReference(presenters[0], "_view") as TownRaidLossNoticeView;
            Assert.That(view, Is.Not.Null);
            Assert.That(view.gameObject.scene, Is.EqualTo(scene));
            foreach (string field in new[] { "_root", "_titleText", "_bodyText", "_itemsText", "_continueButton", "_continueLabel" })
            {
                Assert.That(SerializedReference(view, field), Is.Not.Null, field);
            }
        }
        finally
        {
            if (openedForTest)
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }
    }

    [Test]
    public void TownScene_AllSocialSpawnPointsClearActualWorldCollisionAndEachOther()
    {
        Scene scene = SceneManager.GetSceneByPath(TownScenePath);
        bool openedForTest = !scene.IsValid() || !scene.isLoaded;
        if (openedForTest)
        {
            scene = EditorSceneManager.OpenScene(TownScenePath, OpenSceneMode.Additive);
        }

        GameObject probe = null;
        try
        {
            HubSpawnSceneConfiguration configuration = FindInScene<HubSpawnSceneConfiguration>(scene)[0];
            CompositeCollider2D worldCollision = FindInScene<CompositeCollider2D>(scene)[0];
            GameObject socialPlayerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SocialPlayerPath);
            BoxCollider2D sourceCollider = socialPlayerPrefab.GetComponent<BoxCollider2D>();
            Kinematic2DMovementMotor movementMotor = socialPlayerPrefab.GetComponent<Kinematic2DMovementMotor>();
            var serializedMotor = new SerializedObject(movementMotor);
            int collisionMask = serializedMotor.FindProperty("_collisionMask").intValue;

            Assert.That(sourceCollider, Is.Not.Null);
            Assert.That(worldCollision, Is.Not.Null);
            Assert.That(collisionMask & (1 << worldCollision.gameObject.layer), Is.Not.Zero);

            var serializedConfiguration = new SerializedObject(configuration);
            SerializedProperty spawnPoints = serializedConfiguration.FindProperty("_spawnPoints");
            var spawnBounds = new List<Bounds>(spawnPoints.arraySize);

            probe = new GameObject("Town social spawn collision probe");
            BoxCollider2D probeCollider = probe.AddComponent<BoxCollider2D>();
            probeCollider.size = sourceCollider.size;
            probeCollider.offset = sourceCollider.offset;

            for (int index = 0; index < spawnPoints.arraySize; index++)
            {
                Transform spawnPoint = spawnPoints.GetArrayElementAtIndex(index).objectReferenceValue as Transform;
                Assert.That(spawnPoint, Is.Not.Null, $"Town social spawn point {index} is missing.");

                probe.transform.SetPositionAndRotation(spawnPoint.position, spawnPoint.rotation);
                Physics2D.SyncTransforms();
                ColliderDistance2D distance = probeCollider.Distance(worldCollision);
                Assert.That(distance.isOverlapped, Is.False, $"Town social spawn point {index} overlaps WorldCollision.");
                Assert.That(distance.distance, Is.GreaterThanOrEqualTo(0.25f),
                    $"Town social spawn point {index} is too close to WorldCollision.");

                int clearDirections = 0;
                Vector2[] directions = { Vector2.left, Vector2.right, Vector2.up, Vector2.down };
                for (int directionIndex = 0; directionIndex < directions.Length; directionIndex++)
                {
                    probe.transform.position = spawnPoint.position + (Vector3)(directions[directionIndex] * 0.25f);
                    Physics2D.SyncTransforms();
                    if (!probeCollider.Distance(worldCollision).isOverlapped)
                    {
                        clearDirections++;
                    }
                }

                Assert.That(clearDirections, Is.GreaterThanOrEqualTo(2),
                    $"Town social spawn point {index} cannot begin moving in at least two directions.");

                Vector3 center = spawnPoint.position + (Vector3)sourceCollider.offset;
                spawnBounds.Add(new Bounds(center, sourceCollider.size));
            }

            for (int index = 0; index < spawnBounds.Count; index++)
            {
                for (int other = index + 1; other < spawnBounds.Count; other++)
                {
                    Assert.That(spawnBounds[index].Intersects(spawnBounds[other]), Is.False,
                        $"Town social spawn points {index} and {other} overlap using the SocialPlayer collider.");
                }
            }
        }
        finally
        {
            if (probe != null)
            {
                Object.DestroyImmediate(probe);
            }

            if (openedForTest)
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }
    }

    [Test]
    public void GameplayScene_HasFourValidUniquePlayerSpawnAreasAndNoGenericPlayerGroup()
    {
        Scene scene = SceneManager.GetSceneByPath(GameplayScenePath);
        bool openedForTest = !scene.IsValid() || !scene.isLoaded;
        if (openedForTest)
        {
            scene = EditorSceneManager.OpenScene(GameplayScenePath, OpenSceneMode.Additive);
        }

        try
        {
            List<NetworkSpawnSceneConfiguration> configurations =
                FindInScene<NetworkSpawnSceneConfiguration>(scene);
            Assert.That(configurations, Has.Count.EqualTo(1));
            Assert.That(configurations[0].Validate(out string failure), Is.True, failure);
            List<NetworkSpawnManager> spawnManagers = FindInScene<NetworkSpawnManager>(scene);
            Assert.That(spawnManagers, Has.Count.EqualTo(1));
            Assert.That(
                SerializedReference(spawnManagers[0], "_abilityCatalog"),
                Is.TypeOf<AbilityDefinitionCatalog>());
            SpawnGroupDefinition players = System.Array.Find(
                configurations[0].SpawnGroups,
                group => group.Group == SpawnGroupType.Players);
            Assert.That(players, Is.Null);
            Assert.That(configurations[0].PlayerSpawnAreas.Count, Is.EqualTo(4));

            var transforms = new HashSet<Transform>();
            var positions = new HashSet<Vector3>();
            int spawnPointCount = 0;
            for (int areaIndex = 0; areaIndex < configurations[0].PlayerSpawnAreas.Count; areaIndex++)
            {
                PlayerSpawnAreaDefinition area = configurations[0].PlayerSpawnAreas[areaIndex];
                Assert.That(area, Is.Not.Null);
                Assert.That(area.SpawnPoints.Count, Is.EqualTo(4));
                for (int pointIndex = 0; pointIndex < area.SpawnPoints.Count; pointIndex++)
                {
                    Transform spawnPoint = area.SpawnPoints[pointIndex];
                    Assert.That(spawnPoint, Is.Not.Null);
                    Assert.That(transforms.Add(spawnPoint), Is.True,
                        $"Player spawn transform repeated at {areaIndex}:{pointIndex}.");
                    Assert.That(positions.Add(spawnPoint.position), Is.True,
                        $"Player spawn position repeated at {areaIndex}:{pointIndex}.");
                    spawnPointCount++;
                }
            }

            Assert.That(spawnPointCount, Is.EqualTo(RaidSessionRules.MaxParticipants));
        }
        finally
        {
            if (openedForTest)
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }
    }

    private static List<T> FindInScene<T>(Scene scene) where T : Component
    {
        var found = new List<T>();
        GameObject[] roots = scene.GetRootGameObjects();
        for (int index = 0; index < roots.Length; index++)
        {
            found.AddRange(roots[index].GetComponentsInChildren<T>(true));
        }

        return found;
    }

    private static void AssertRaidAvatarComposition(string prefabPath)
    {
        GameObject avatarPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);

        Assert.That(avatarPrefab, Is.Not.Null, prefabPath);
        NetworkObject networkObject = avatarPrefab.GetComponent<NetworkObject>();
        RaidAvatarParticipantLink participantLink = avatarPrefab.GetComponent<RaidAvatarParticipantLink>();
        LocalPlayerVisibilityBinder visibilityBinder = avatarPrefab.GetComponent<LocalPlayerVisibilityBinder>();
        Assert.That(networkObject, Is.Not.Null, prefabPath);
        Assert.That(avatarPrefab.GetComponent<PlayerCharacter>(), Is.Not.Null, prefabPath);
        Assert.That(participantLink, Is.Not.Null, prefabPath);
        Assert.That(visibilityBinder, Is.Not.Null, prefabPath);
        Assert.That(avatarPrefab.GetComponent<PlayerLoadoutInjector>(), Is.Null, prefabPath);
        Assert.That(avatarPrefab.GetComponent<PlayerExpeditionExperienceLedger>(), Is.Null, prefabPath);
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(participantLink), prefabPath);
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(visibilityBinder), prefabPath);
        Assert.That(FindChild(avatarPrefab.transform, "VisibilityMesh"), Is.Null, prefabPath);
        LocalVisionSource visionSource = avatarPrefab.GetComponent<LocalVisionSource>();
        Assert.That(visionSource, Is.Not.Null, prefabPath);
        Assert.That(SerializedReference(visibilityBinder, "_visionSource"), Is.SameAs(visionSource), prefabPath);
        Assert.That(SerializedReference(visionSource, "_settings"), Is.Not.Null, prefabPath);
        Assert.That(
            SerializedReference(visionSource, "_movement"),
            Is.SameAs(avatarPrefab.GetComponent<PlayerMovementNetworkController>()),
            prefabPath);
        AssertVisibilityCoversEveryRenderer(avatarPrefab, prefabPath);
    }

    private static void AssertVisibilityCoversEveryRenderer(GameObject prefab, string prefabPath)
    {
        var presenter = prefab.GetComponent<ProjectGrimhold.Gameplay.Visibility.EntityVisibilityPresenter>();
        Assert.That(presenter, Is.Not.Null, prefabPath);
        SerializedProperty renderers = new SerializedObject(presenter).FindProperty("_renderers");
        var listed = new HashSet<UnityEngine.Object>();
        for (int index = 0; index < renderers.arraySize; index++)
        {
            listed.Add(renderers.GetArrayElementAtIndex(index).objectReferenceValue);
        }

        foreach (Renderer renderer in prefab.GetComponentsInChildren<Renderer>(true))
        {
            Assert.That(listed.Contains(renderer), Is.True, $"{prefabPath}: {renderer.name} is not hidden by vision.");
        }
    }

    private static void AssertLootPanelContract(
        RaidLootPanelView panel,
        bool expectsTotalValue,
        bool expectsEmptyState,
        int expectedAuthoredSlotCount)
    {
        Assert.That(SerializedReference(panel, "_panelRoot"), Is.Not.Null);
        Assert.That(SerializedReference(panel, "_slotContainer"), Is.Not.Null);
        Assert.That(SerializedReference(panel, "_unavailableRoot"), Is.Not.Null);
        Assert.That(SerializedReference(panel, "_placeholderIcon"), Is.Not.Null);
        Assert.That(SerializedReference(panel, "_capacityFeedbackRoot"), Is.Not.Null);
        Assert.That(SerializedReference(panel, "_capacityFeedbackText"), Is.Not.Null);
        Assert.That(panel.TotalValueText != null, Is.EqualTo(expectsTotalValue));
        Assert.That(SerializedReference(panel, "_emptyRoot") != null, Is.EqualTo(expectsEmptyState));

        var serializedPanel = new SerializedObject(panel);
        SerializedProperty authoredSlots = serializedPanel.FindProperty("_authoredSlots");
        Assert.That(authoredSlots, Is.Not.Null);
        Assert.That(authoredSlots.arraySize, Is.EqualTo(expectedAuthoredSlotCount));
        for (int index = 0; index < authoredSlots.arraySize; index++)
        {
            Assert.That(authoredSlots.GetArrayElementAtIndex(index).objectReferenceValue, Is.Not.Null);
        }
    }

    private static void AssertInventoryInstanceLayout(
        RaidInventoryPresenter presenter,
        Transform playerRoot)
    {
        Assert.That(presenter, Is.Not.Null);
        Assert.That(presenter.transform.IsChildOf(playerRoot), Is.True);
        RectTransform inventoryRoot = presenter.transform as RectTransform;
        Assert.That(inventoryRoot, Is.Not.Null);
        Assert.That(inventoryRoot.anchorMin, Is.EqualTo(Vector2.zero));
        Assert.That(inventoryRoot.anchorMax, Is.EqualTo(Vector2.one));
        Assert.That(inventoryRoot.anchoredPosition, Is.EqualTo(Vector2.zero));
        Assert.That(inventoryRoot.sizeDelta, Is.EqualTo(Vector2.zero));
        Assert.That(inventoryRoot.localScale, Is.EqualTo(Vector3.one));
        Canvas canvas = playerRoot.GetComponentInChildren<Canvas>(true);
        Assert.That(canvas, Is.Not.Null);
        Assert.That(presenter.transform.IsChildOf(canvas.transform), Is.True);
        Assert.That(canvas.GetComponent<GraphicRaycaster>(), Is.Not.Null);
    }

    private static UnityEngine.Object SerializedReference(UnityEngine.Object owner, string fieldName)
    {
        Assert.That(owner, Is.Not.Null, fieldName);
        var serializedObject = new SerializedObject(owner);
        SerializedProperty property = serializedObject.FindProperty(fieldName);
        Assert.That(property, Is.Not.Null, $"{owner.name}.{fieldName}");
        Assert.That(property.propertyType, Is.EqualTo(SerializedPropertyType.ObjectReference));
        return property.objectReferenceValue;
    }

    private static Transform FindChild(Transform root, string childName)
    {
        Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
        for (int index = 0; index < transforms.Length; index++)
        {
            if (transforms[index] != root && transforms[index].name == childName)
            {
                return transforms[index];
            }
        }

        return null;
    }
}
