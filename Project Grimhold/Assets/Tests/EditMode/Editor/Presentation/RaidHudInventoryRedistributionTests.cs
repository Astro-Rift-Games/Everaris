#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Verifies the Raid HUD redistribution: render order above gameplay HUD blocks,
    /// centered RaidQuickSlotHud above RaidMainHud without overlaps, and
    /// RaidHudInventoryVisibilityCoordinator hiding/restoring peripheral HUD blocks via CanvasGroup.
    /// </summary>
    public sealed class RaidHudInventoryRedistributionTests
    {
        private const string HudPrefabPath = "Assets/Prefabs/UI/PlayerUI/LocalGameplayHud.prefab";
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const float Tolerance = 0.01f;

        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _owned.Count - 1; i >= 0; i--)
            {
                if (_owned[i] != null)
                {
                    Object.DestroyImmediate(_owned[i]);
                }
            }

            _owned.Clear();
        }

        [TestCase(HudPrefabPath, false)]
        [TestCase(PlayerPrefabPath, true)]
        public void RaidInventoryUI_RendersInFrontOfGameplayHudBlocks(string prefabPath, bool underLocalHudChild)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null);

            Transform hudRoot = underLocalHudChild ? prefab.transform.Find("LocalGameplayHud") : prefab.transform;
            Assert.That(hudRoot, Is.Not.Null);

            Transform inventoryUi = hudRoot.Find("RaidInventoryUI");
            Assert.That(inventoryUi, Is.Not.Null);

            int inventoryIndex = inventoryUi.GetSiblingIndex();
            foreach (string blockName in new[]
            {
                "DungeonPressureHUD",
                "AttackText",
                "PlayerStatusFeedback",
                "RaidAbilityHud",
                "RaidQuickSlotHud",
                "RaidDownedHud"
            })
            {
                Transform block = hudRoot.Find(blockName);
                Assert.That(block, Is.Not.Null, blockName);
                Assert.That(
                    inventoryIndex,
                    Is.GreaterThan(block.GetSiblingIndex()),
                    $"RaidInventoryUI must render after {blockName}");
            }
        }

        [TestCase(1920f, 1080f)]
        [TestCase(1440f, 1080f)]
        public void RaidQuickSlotHud_IsCenteredAboveMainHudAndClearOfInventoryAndPrompts(float width, float height)
        {
            GameObject hud = AssetDatabase.LoadAssetAtPath<GameObject>(HudPrefabPath);
            Assert.That(hud, Is.Not.Null);

            RectTransform root = (RectTransform)hud.transform;
            CanvasScaler scaler = hud.GetComponent<CanvasScaler>();
            Assert.That(scaler, Is.Not.Null, "LocalGameplayHud CanvasScaler");
            float logWidth = Mathf.Log(width / scaler.referenceResolution.x, 2f);
            float logHeight = Mathf.Log(height / scaler.referenceResolution.y, 2f);
            float scale = Mathf.Pow(2f, Mathf.Lerp(logWidth, logHeight, scaler.matchWidthOrHeight));
            Vector2 canvasSize = new Vector2(width / scale, height / scale);

            RectTransform quickSlotHud = (RectTransform)root.Find("RaidQuickSlotHud");
            Assert.That(quickSlotHud, Is.Not.Null);
            Assert.That(quickSlotHud.anchorMin, Is.EqualTo(new Vector2(0.5f, 0f)), "anchorMin bottom-center");
            Assert.That(quickSlotHud.anchorMax, Is.EqualTo(new Vector2(0.5f, 0f)), "anchorMax bottom-center");
            Assert.That(quickSlotHud.pivot, Is.EqualTo(new Vector2(0.5f, 0f)), "pivot bottom-center");
            Assert.That(quickSlotHud.anchoredPosition.x, Is.EqualTo(0f).Within(Tolerance), "centered horizontally");

            RectTransform quickSlotMessage = (RectTransform)quickSlotHud.Find("Message");
            Assert.That(quickSlotMessage, Is.Not.Null);
            Assert.That(quickSlotMessage.anchorMin, Is.EqualTo(new Vector2(0.5f, 1f)), "message anchorMin top-center");
            Assert.That(quickSlotMessage.anchorMax, Is.EqualTo(new Vector2(0.5f, 1f)), "message anchorMax top-center");
            Assert.That(quickSlotMessage.pivot, Is.EqualTo(new Vector2(0.5f, 0f)), "message pivot bottom-center");

            Rect quickSlotRect = ResolveRect(quickSlotHud, root, canvasSize);
            Rect mainHudRect = ResolveRect((RectTransform)root.Find("RaidMainHud"), root, canvasSize);
            Rect playerPanelRect = ResolveRect(
                (RectTransform)root.Find("RaidInventoryUI/RaidInventoryScreen/PanelsRow/PlayerInventoryPanel"),
                root,
                canvasSize);
            Rect containerPanelRect = ResolveRect(
                (RectTransform)root.Find("RaidInventoryUI/RaidInventoryScreen/PanelsRow/ContainerLootPanel"),
                root,
                canvasSize);
            Rect promptRect = ResolveRect((RectTransform)root.Find("InteractionPrompt"), root, canvasSize);
            Rect feedbackRect = ResolveRect((RectTransform)root.Find("InteractionFeedback"), root, canvasSize);
            Rect downedRect = ResolveRect((RectTransform)root.Find("RaidDownedHud"), root, canvasSize);

            Assert.That(quickSlotRect.yMin, Is.GreaterThanOrEqualTo(mainHudRect.yMax - Tolerance), "sits above RaidMainHud");
            Assert.That(quickSlotRect.Overlaps(playerPanelRect), Is.False, "must not overlap PlayerInventoryPanel");
            Assert.That(quickSlotRect.Overlaps(containerPanelRect), Is.False, "must not overlap ContainerLootPanel");
            Assert.That(quickSlotRect.Overlaps(promptRect), Is.False, "must not overlap InteractionPrompt");
            Assert.That(quickSlotRect.Overlaps(feedbackRect), Is.False, "must not overlap InteractionFeedback");
            Assert.That(quickSlotRect.Overlaps(downedRect), Is.False, "must not overlap RaidDownedHud");
        }

        [Test]
        public void LocalGameplayHud_HasWiredVisibilityCoordinator()
        {
            GameObject hud = AssetDatabase.LoadAssetAtPath<GameObject>(HudPrefabPath);
            Assert.That(hud, Is.Not.Null);

            RaidHudInventoryVisibilityCoordinator coordinator = hud.GetComponent<RaidHudInventoryVisibilityCoordinator>();
            Assert.That(coordinator, Is.Not.Null);

            SerializedObject so = new SerializedObject(coordinator);
            RaidInventoryView inventoryView = (RaidInventoryView)so.FindProperty("_inventoryView").objectReferenceValue;
            CanvasGroup rightGroup = (CanvasGroup)so.FindProperty("_rightPanelCanvasGroup").objectReferenceValue;
            CanvasGroup duoGroup = (CanvasGroup)so.FindProperty("_duoHudCanvasGroup").objectReferenceValue;

            Assert.That(inventoryView, Is.Not.Null, "_inventoryView");
            Assert.That(rightGroup, Is.Not.Null, "_rightPanelCanvasGroup");
            Assert.That(rightGroup.gameObject.name, Is.EqualTo("RaidRightPanel"));
            Assert.That(duoGroup, Is.Not.Null, "_duoHudCanvasGroup");
            Assert.That(duoGroup.gameObject.name, Is.EqualTo("RaidDuoHud"));
        }

        [Test]
        public void Coordinator_HidesRightPanelOnInventoryOpen_AndKeepsDuoHudVisibleUntilContainerOpens()
        {
            var harness = CreateCoordinatorHarness(duoInitiallyActive: true);

            harness.View.SetScreenVisible(true);

            AssertHidden(harness.RightGroup, "right panel hidden when inventory opens");
            AssertVisible(harness.DuoGroup, "duo HUD stays visible when only personal inventory is open");
            Assert.That(harness.RightPanel.activeSelf, Is.True, "does not mutate activeSelf");
            Assert.That(harness.DuoHud.activeSelf, Is.True, "does not mutate activeSelf");

            harness.View.SetContainerPanelVisible(true);

            AssertHidden(harness.RightGroup, "right panel stays hidden when container opens");
            AssertHidden(harness.DuoGroup, "duo HUD hides when container opens");
            Assert.That(harness.RightPanel.activeSelf, Is.True, "does not mutate activeSelf");
            Assert.That(harness.DuoHud.activeSelf, Is.True, "does not mutate activeSelf");

            harness.View.SetContainerPanelVisible(false);

            AssertHidden(harness.RightGroup, "right panel stays hidden while inventory remains open");
            AssertVisible(harness.DuoGroup, "duo HUD restores when container closes");

            harness.View.SetScreenVisible(false);

            AssertVisible(harness.RightGroup, "right panel restores when inventory closes");
            AssertVisible(harness.DuoGroup, "duo HUD remains visible when inventory closes");
        }

        [Test]
        public void Coordinator_RestoresBothOnScreenCloseAndOnDisable_WithoutActivatingSoloDisabledDuoHud()
        {
            var harness = CreateCoordinatorHarness(duoInitiallyActive: false);

            harness.View.SetScreenVisible(true);
            harness.View.SetContainerPanelVisible(true);

            AssertHidden(harness.RightGroup, "right panel hidden");
            AssertHidden(harness.DuoGroup, "duo HUD group hidden");
            Assert.That(harness.DuoHud.activeSelf, Is.False, "solo-disabled duo HUD stays inactive while open");

            // Closing screen directly without resetting container first must still restore both groups.
            harness.View.SetScreenVisible(false);

            AssertVisible(harness.RightGroup, "right panel restored on screen close");
            AssertVisible(harness.DuoGroup, "duo HUD group restored on screen close");
            Assert.That(harness.DuoHud.activeSelf, Is.False, "solo-disabled duo HUD must remain inactive");

            // Disabling the coordinator while hidden must also restore both groups.
            harness.View.SetScreenVisible(true);
            harness.View.SetContainerPanelVisible(true);
            harness.Coordinator.enabled = false;
            typeof(RaidHudInventoryVisibilityCoordinator)
                .GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(harness.Coordinator, null);

            AssertVisible(harness.RightGroup, "right panel restored on disable");
            AssertVisible(harness.DuoGroup, "duo HUD restored on disable");
            Assert.That(harness.DuoHud.activeSelf, Is.False, "solo-disabled duo HUD stays inactive on disable");
        }

        private (RaidInventoryView View, RaidHudInventoryVisibilityCoordinator Coordinator, GameObject RightPanel, CanvasGroup RightGroup, GameObject DuoHud, CanvasGroup DuoGroup)
            CreateCoordinatorHarness(bool duoInitiallyActive)
        {
            var root = new GameObject("HudRoot");
            _owned.Add(root);

            var screenRoot = new GameObject("ScreenRoot");
            screenRoot.transform.SetParent(root.transform, false);
            screenRoot.SetActive(false);

            var containerGo = new GameObject("ContainerPanel", typeof(RectTransform), typeof(RaidLootPanelView));
            containerGo.transform.SetParent(root.transform, false);
            containerGo.SetActive(false);

            var viewGo = new GameObject("InventoryView");
            viewGo.transform.SetParent(root.transform, false);
            var view = viewGo.AddComponent<RaidInventoryView>();

            typeof(RaidInventoryView).GetField("_screenRoot", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(view, screenRoot);
            typeof(RaidInventoryView).GetField("_containerPanel", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(view, containerGo.GetComponent<RaidLootPanelView>());

            var rightPanel = new GameObject("RaidRightPanel");
            rightPanel.transform.SetParent(root.transform, false);
            var rightGroup = rightPanel.AddComponent<CanvasGroup>();

            var duoHud = new GameObject("RaidDuoHud");
            duoHud.transform.SetParent(root.transform, false);
            duoHud.SetActive(duoInitiallyActive);
            var duoGroup = duoHud.AddComponent<CanvasGroup>();

            var coordinator = root.AddComponent<RaidHudInventoryVisibilityCoordinator>();
            coordinator.Configure(view, rightGroup, duoGroup);

            return (view, coordinator, rightPanel, rightGroup, duoHud, duoGroup);
        }

        private static void AssertHidden(CanvasGroup group, string message)
        {
            Assert.That(group.alpha, Is.EqualTo(0f), message + " (alpha)");
            Assert.That(group.blocksRaycasts, Is.False, message + " (blocksRaycasts)");
            Assert.That(group.interactable, Is.False, message + " (interactable)");
        }

        private static void AssertVisible(CanvasGroup group, string message)
        {
            Assert.That(group.alpha, Is.EqualTo(1f), message + " (alpha)");
            Assert.That(group.blocksRaycasts, Is.True, message + " (blocksRaycasts)");
            Assert.That(group.interactable, Is.True, message + " (interactable)");
        }

        private static Rect ResolveRect(RectTransform target, RectTransform root, Vector2 rootSize)
        {
            Rect parent = target.parent == root || target.parent == null
                ? new Rect(Vector2.zero, rootSize)
                : ResolveRect((RectTransform)target.parent, root, rootSize);

            Vector2 anchorMin = parent.min + Vector2.Scale(target.anchorMin, parent.size);
            Vector2 anchorMax = parent.min + Vector2.Scale(target.anchorMax, parent.size);
            Vector2 size = (anchorMax - anchorMin) + target.sizeDelta;
            Vector2 pivotPoint = anchorMin + Vector2.Scale(anchorMax - anchorMin, target.pivot) + target.anchoredPosition;
            Vector2 min = pivotPoint - Vector2.Scale(size, target.pivot);
            return new Rect(min, size);
        }
    }
}
#endif
