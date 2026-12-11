#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using static Tests.PlayMode.Presentation.Enhancement.EnhancementItemFixture;

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the real Town stash screen draws the state of the Town equipment instances in its
    /// stash cells, loadout cells and paperdoll slots, built exactly as the stash presenter builds them (one slot datum per
    /// <see cref="EquipmentInstance"/>).
    /// </summary>
    public sealed class TownStashBadgePlayModeTests
    {
        private GameObject _canvas;
        private LobbyStashUI _view;
        private EnhancementItemFixture _fixture;

        [SetUp]
        public void SetUp()
        {
            _fixture = new EnhancementItemFixture();
            _canvas = new GameObject("TownBadgeCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            _canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            GameObject instance = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/UI/StashInventory.prefab"),
                _canvas.transform, false);
            var root = (RectTransform)instance.transform;
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.sizeDelta = Vector2.zero;
            instance.SetActive(true);
            _view = instance.GetComponent<LobbyStashUI>();
            Assert.That(_view, Is.Not.Null);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_canvas);
            _fixture.Dispose();
        }

        private static ItemEnhancementFxParams FxOf(RaidInventorySlotView cell) => cell.EnhancementBadge.FxImage.GetComponent<ItemEnhancementGlow>().Params;

        private RaidInventorySlotData Town(LootDefinition definition, EquipmentInstance instance) =>
            RaidInventorySlotData.Create(new LootEntry(definition.LootId, 1), definition, _fixture.Icon, instance, null, _fixture.Catalog);

        [UnityTest]
        public IEnumerator StashLoadoutAndPaperdollCells_ShowTheirTownInstanceBadges()
        {
            EquipmentInstance chest = _fixture.TownPiece("town-chest", GemSocketPieceKind.Chest, 3, ImbueElement.Toxic, Gem(GemType.Guardian), default);
            var sword = new EquipmentInstance("town-sword",
                _fixture.Modifiers(WeaponScalingGrade.S, ImbueElement.Fire, Gem(GemType.Mana), Gem(GemType.Fortitude)));
            RaidInventorySlotData chestCell = Town(_fixture.Chest, chest);
            RaidInventorySlotData swordCell = Town(_fixture.Sword, sword);
            RaidInventorySlotData plain = Town(_fixture.Helmet, new EquipmentInstance("plain-helmet"));

            _view.DisplayStash(new[] { chestCell, plain });
            _view.DisplayLoadout(new[] { swordCell });
            var paperdoll = new RaidInventorySlotData[EquipmentSlotRules.AllSlots.Length];
            paperdoll[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Armor)] = chestCell;
            paperdoll[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = swordCell;
            _view.DisplayPreparedEquipment(paperdoll);
            yield return null;

            RaidInventorySlotView[] stash = _view.StashPanel.GetComponentsInChildren<RaidInventorySlotView>(true);
            Assert.That(stash[0].EnhancementBadge.IsShowing, Is.True);
            Assert.That(FxOf(stash[0]).ArmorLevel, Is.EqualTo(3));
            Assert.That(FxOf(stash[0]).Element, Is.EqualTo(ImbueElement.Toxic));
            Assert.That(FxOf(stash[0]).GemCount, Is.EqualTo(1), "the empty socket adds nothing");
            Assert.That(stash[1].EnhancementBadge, Is.Null, "a plain helmet never created anything");
            Assert.That(stash[2].EnhancementBadge, Is.Null, "an empty stash cell never created anything");

            RaidInventorySlotView loadout = _view.LoadoutPanel.GetComponentsInChildren<RaidInventorySlotView>(true)[0];
            Assert.That(FxOf(loadout).Grade, Is.EqualTo(6));
            Assert.That(FxOf(loadout).Element, Is.EqualTo(ImbueElement.Fire));
            Assert.That(FxOf(loadout).GemCount, Is.EqualTo(2));

            var equipmentViews = (RaidInventorySlotView[])typeof(LobbyStashUI)
                .GetField("_equipmentSlotViews", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_view);
            RaidInventorySlotView armor = equipmentViews[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Armor)];
            RaidInventorySlotView mainHand = equipmentViews[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)];
            RaidInventorySlotView helmet = equipmentViews[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Helmet)];
            Assert.That(FxOf(armor).ArmorLevel, Is.EqualTo(3));
            Assert.That(FxOf(armor).Element, Is.EqualTo(ImbueElement.Toxic));
            Assert.That(FxOf(mainHand).Grade, Is.EqualTo(6));
            Assert.That(FxOf(mainHand).GemCount, Is.EqualTo(2));
            Assert.That(helmet.EnhancementBadge, Is.Null, "an empty paperdoll slot never created anything");

            // Unequipping clears the cell: nothing stays behind.
            paperdoll[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Armor)] = RaidInventorySlotData.Empty;
            _view.DisplayPreparedEquipment(paperdoll);
            Assert.That(armor.EnhancementBadge.IsShowing, Is.False);
        }

        [UnityTest]
        public IEnumerator TheApplyCeremony_PlaysOnTheStashCellOfTheTarget_AndOnTheLoadoutCell_OnlyThere()
        {
            EquipmentInstance chest = _fixture.TownPiece("town-chest", GemSocketPieceKind.Chest, 1, ImbueElement.None, Gem(GemType.Guardian));
            var sword = new EquipmentInstance("town-sword", _fixture.Modifiers(WeaponScalingGrade.C, ImbueElement.Fire, Gem(GemType.Mana)));
            _view.DisplayStash(new[] { Town(_fixture.Chest, chest), Town(_fixture.Helmet, new EquipmentInstance("plain-helmet")) });
            _view.DisplayLoadout(new[] { Town(_fixture.Sword, sword) });
            yield return null;
            RaidInventorySlotView[] stash = _view.StashPanel.GetComponentsInChildren<RaidInventorySlotView>(true);
            RaidInventorySlotView loadout = _view.LoadoutPanel.GetComponentsInChildren<RaidInventorySlotView>(true)[0];

            _view.PlayGemApplyEffect(InventoryList.Stash, 0, GemType.Fortitude);

            Assert.That(stash[0].EnhancementBadge.IsApplyPlaying, Is.True, "the stash cell of the target piece");
            Assert.That(stash[1].EnhancementBadge, Is.Null, "the plain helmet plays no ceremony and created nothing");
            Assert.That(loadout.EnhancementBadge.IsApplyPlaying, Is.False);

            _view.PlayGemApplyEffect(InventoryList.Loadout, 0, GemType.Mana);

            Assert.That(loadout.EnhancementBadge.IsApplyPlaying, Is.True, "the loadout cell of the target piece");
            Assert.DoesNotThrow(() => _view.PlayGemApplyEffect(InventoryList.Stash, 7, GemType.Mana), "an empty cell plays nothing");
        }
    }
}
#endif
