#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>TASK-303 T5 (S1, L2): the Mejoras tab lives inside MerchantShopUI, outside the header and footer.</summary>
public sealed class MerchantShopUpgradeTabPrefabTests
{
    private const string PrefabPath = "Assets/Prefabs/UI/MerchantShopUI.prefab";

    private static T Field<T>(object owner, string name) where T : class =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner) as T;

    private static MerchantShopUI Load()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        Assert.That(prefab, Is.Not.Null);
        return prefab.GetComponent<MerchantShopUI>();
    }

    [Test]
    public void TabBar_HasTradeAndUpgradeButtons_OutsideHeaderAndFooter_HiddenByDefault()
    {
        var ui = Load();
        var tabBar = Field<GameObject>(ui, "_tabBar");
        var trade = Field<Button>(ui, "_tradeTabButton");
        var upgrades = Field<Button>(ui, "_upgradesTabButton");
        Assert.That(tabBar, Is.Not.Null);
        Assert.That(tabBar.transform.parent, Is.EqualTo(ui.transform), "direct child of the shop root");
        Assert.That(tabBar.activeSelf, Is.False, "only the Blacksmith and Arcanist show the tabs");
        Assert.That(trade.transform.IsChildOf(tabBar.transform) && upgrades.transform.IsChildOf(tabBar.transform), Is.True);
        Assert.That(trade.GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Comerciar"));
        Assert.That(upgrades.GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Mejoras"));
        var header = Field<Button>(ui, "_closeButton").transform.parent;
        Assert.That(tabBar.transform.IsChildOf(header), Is.False);
        Assert.That(tabBar.transform.IsChildOf(ui.transform.Find("Footer")), Is.False);
    }

    [Test]
    public void TradeContent_IsTheThreeColumnsAndFooter()
    {
        var ui = Load();
        var content = Field<GameObject[]>(ui, "_tradeContent");
        Assert.That(content.Select(c => c.name), Is.EquivalentTo(new[] { "Player's Inventory", "MiddlePanel", "Merchant's Stock", "Footer" }));
    }

    [Test]
    public void UpgradePanel_IsWiredAndHiddenByDefault()
    {
        var ui = Load();
        var panel = Field<MerchantUpgradePanel>(ui, "_upgradePanel");
        Assert.That(panel, Is.Not.Null);
        Assert.That(panel.transform.parent, Is.EqualTo(ui.transform));
        Assert.That(panel.gameObject.activeSelf, Is.False);
        foreach (string name in new[] { "_rowContainer", "_rowTemplate", "_selectedTitleText", "_previewText", "_messageText", "_confirmButton", "_cancelButton" })
            Assert.That(panel.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(panel), Is.Not.Null, name);
        var operations = Field<Button[]>(panel, "_operationButtons");
        var labels = Field<TMP_Text[]>(panel, "_operationLabels");
        Assert.That(operations, Has.Length.EqualTo(2).And.All.Not.Null);
        Assert.That(labels, Has.Length.EqualTo(2).And.All.Not.Null);
        Assert.That(Field<Button>(panel, "_confirmButton").GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Confirmar mejora"));
        Assert.That(Field<Button>(panel, "_cancelButton").GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Cancelar"));
        Assert.That(Field<MerchantUpgradeRowView>(panel, "_rowTemplate").transform.IsChildOf(Field<Transform>(panel, "_rowContainer")), Is.True);
    }

    [Test]
    public void UpgradePanel_NewFeedbackAndHierarchyReferences_AreWired()
    {
        var panel = Field<MerchantUpgradePanel>(Load(), "_upgradePanel");
        foreach (string name in new[]
                 {
                     "_selectionContent", "_selectedSubtitleText", "_equippedTag", "_costsSection", "_costsText", "_blockReasonBox",
                     "_blockReasonText", "_messageBackground", "_confirmLabel"
                 })
            Assert.That(panel.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(panel), Is.Not.Null, name);
        Assert.That(Field<TMP_Text[]>(panel, "_operationBadges"), Has.Length.EqualTo(2).And.All.Not.Null);
        Assert.That(Field<Image[]>(panel, "_operationHighlights"), Has.Length.EqualTo(2).And.All.Not.Null);

        var confirm = Field<Button>(panel, "_confirmButton");
        Assert.That(Field<TMP_Text>(panel, "_confirmLabel").transform.IsChildOf(confirm.transform), Is.True);
        var content = Field<GameObject>(panel, "_selectionContent");
        Assert.That(Field<TMP_Text>(panel, "_selectedTitleText").transform.IsChildOf(content.transform), Is.True);
        Assert.That(Field<TMP_Text>(panel, "_previewText").transform.IsChildOf(content.transform), Is.True);
        Assert.That(Field<TMP_Text>(panel, "_costsText").transform.IsChildOf(Field<GameObject>(panel, "_costsSection").transform), Is.True);
        Assert.That(Field<GameObject>(panel, "_costsSection").transform.IsChildOf(content.transform), Is.True);
        Assert.That(Field<TMP_Text>(panel, "_messageText").transform.IsChildOf(content.transform), Is.False,
            "feedback stays visible when nothing is selected");
        Assert.That(Field<TMP_Text>(panel, "_messageText").transform.IsChildOf(Field<Image>(panel, "_messageBackground").transform), Is.True);
        Assert.That(Field<GameObject>(panel, "_blockReasonBox").transform.IsChildOf(content.transform), Is.True);
        Assert.That(Field<GameObject>(panel, "_equippedTag").transform.IsChildOf(content.transform), Is.True);
    }

    [Test]
    public void UpgradePanel_ItemList_IsAnInventoryStyleGridOfIconSlots()
    {
        var panel = Field<MerchantUpgradePanel>(Load(), "_upgradePanel");
        var container = Field<Transform>(panel, "_rowContainer");
        Assert.That(container.GetComponent<GridLayoutGroup>(), Is.Not.Null, "slots lay out as a grid like the Inventory");
        Assert.That(container.GetComponent<VerticalLayoutGroup>(), Is.Null);

        var template = Field<MerchantUpgradeRowView>(panel, "_rowTemplate");
        foreach (string name in new[] { "_button", "_icon", "_selectedHighlight", "_availabilityMarker", "_equippedBadge" })
        {
            var value = template.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(template) as Object;
            Assert.That(value, Is.Not.Null, name);
            Transform transform = value is GameObject go ? go.transform : ((Component)value).transform;
            Assert.That(transform.IsChildOf(template.transform), Is.True, name);
        }
        var icon = Field<Image>(template, "_icon");
        Assert.That(icon.preserveAspect, Is.True);
        Assert.That(icon.raycastTarget, Is.False, "clicks and hover reach the slot button");
        Assert.That(template.Button, Is.Not.Null);
        Assert.That(template.Button.GetComponentInParent<MerchantUpgradeRowView>(true), Is.SameAs(template));

        var equipped = Field<GameObject>(template, "_equippedBadge");
        Assert.That(template.GetComponentsInChildren<TMP_Text>(true).All(text => text.transform.IsChildOf(equipped.transform)), Is.True,
            "a slot carries no text beyond the equipped badge letter");
    }

    [Test]
    public void UpgradePanel_Slot_ReusesTheStoreItemSlotLook()
    {
        var panel = Field<MerchantUpgradePanel>(Load(), "_upgradePanel");
        var template = Field<MerchantUpgradeRowView>(panel, "_rowTemplate");
        var storeItem = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/UI/StoreItem.prefab");
        var storeBackground = storeItem.transform.Find("Background").GetComponent<Image>();
        var storeButton = storeBackground.GetComponent<Button>();

        var graphic = template.Button.targetGraphic as Image;
        Assert.That(graphic, Is.Not.Null);
        Assert.That(graphic.sprite, Is.SameAs(storeBackground.sprite));
        Assert.That(template.Button.transition, Is.EqualTo(storeButton.transition));
        Assert.That(template.Button.spriteState.highlightedSprite, Is.SameAs(storeButton.spriteState.highlightedSprite));
        Assert.That(template.Button.spriteState.pressedSprite, Is.SameAs(storeButton.spriteState.pressedSprite));
        Assert.That(template.Button.spriteState.disabledSprite, Is.SameAs(storeButton.spriteState.disabledSprite));
        Assert.That(Field<Image>(template, "_selectedHighlight").sprite, Is.SameAs(storeItem.transform.Find("Highlight").GetComponent<Image>().sprite));
        Assert.That(template.Button.navigation.mode, Is.Not.EqualTo(Navigation.Mode.None), "slots stay reachable by keyboard and gamepad");
    }

    [Test]
    public void UpgradePanel_TooltipHook_IsTheSharedEquipmentTooltipAuthoredInThePrefab()
    {
        var ui = Load();
        var panel = Field<MerchantUpgradePanel>(ui, "_upgradePanel");
        var tooltip = Field<EquipmentTooltipView>(panel, "_tooltipView");
        Assert.That(tooltip, Is.Not.Null);
        Assert.That(tooltip.transform.IsChildOf(ui.transform), Is.True);
        Assert.That(tooltip.transform.IsChildOf(panel.transform), Is.False, "outside the panel so it is not clipped by it");
        var root = Field<RectTransform>(tooltip, "_tooltipRoot");
        var content = Field<TMP_Text>(tooltip, "_contentText");
        Assert.That(root, Is.Not.Null);
        Assert.That(content, Is.Not.Null);
        Assert.That(content.transform.IsChildOf(root), Is.True);
        Assert.That(Field<RectTransform>(tooltip, "_canvasRoot"), Is.SameAs(ui.transform), "positions within the shop canvas");
        Assert.That(root.gameObject.activeSelf, Is.False, "hidden until a slot is hovered");
        Assert.That(root.GetComponent<Image>().raycastTarget, Is.False, "the tooltip never steals hover from the slot");
        Assert.That(tooltip.transform.GetSiblingIndex(), Is.EqualTo(ui.transform.childCount - 2), "drawn above every panel; only the rejection popup, the last sibling, is above it");
    }
}
#endif
