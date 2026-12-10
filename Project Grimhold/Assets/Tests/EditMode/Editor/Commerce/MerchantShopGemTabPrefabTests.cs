#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>TASK-347 T3 (S8): the Gemas tab lives inside MerchantShopUI beside the Mejoras tab, wired in the prefab and hidden by default.</summary>
public sealed class MerchantShopGemTabPrefabTests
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
    public void TabBar_HasAGemasButtonAfterMejoras_AndFitsThreeTabs()
    {
        var ui = Load();
        var tabBar = Field<GameObject>(ui, "_tabBar");
        var gems = Field<Button>(ui, "_gemsTabButton");
        var upgrades = Field<Button>(ui, "_upgradesTabButton");
        Assert.That(gems, Is.Not.Null);
        Assert.That(gems.transform.parent, Is.EqualTo(tabBar.transform), "a direct child of the tab bar");
        Assert.That(gems.transform.GetSiblingIndex(), Is.EqualTo(upgrades.transform.GetSiblingIndex() + 1));
        Assert.That(gems.GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Gemas"));
        Assert.That(gems.onClick.GetPersistentEventCount(), Is.Zero, "the click is wired at runtime");
        Assert.That(gems.GetComponent<Image>(), Is.Not.Null);
        Assert.That(tabBar.activeSelf, Is.False, "only the Blacksmith and Arcanist show the tabs");
        Assert.That(((RectTransform)tabBar.transform).sizeDelta.x, Is.GreaterThan(420f), "wider than the two-tab bar");
        Assert.That(Field<Button>(ui, "_tradeTabButton").GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Comerciar"));
        Assert.That(upgrades.GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Mejoras"));
    }

    [Test]
    public void TheCostColumnHeaders_ReadCosto_NotCoste_InTheGemAndUpgradePanels()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        string[] texts = prefab.GetComponentsInChildren<TMP_Text>(true).Select(t => t.text).ToArray();

        Assert.That(texts, Has.None.EqualTo("Coste"));
        Assert.That(texts.Count(t => t == "Costo"), Is.EqualTo(2), "one header per panel (Mejoras and Gemas)");
    }

    [Test]
    public void TheGemAndUpgradePanels_LabelTheirTooltipValueAsObjectValue_BesideTheirGoldPrices()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        GameObject instance = Object.Instantiate(prefab);
        try
        {
            var ui = instance.GetComponent<MerchantShopUI>();
            foreach (string panelField in new[] { "_gemPanel", "_upgradePanel" })
            {
                var panel = Field<MonoBehaviour>(ui, panelField);
                Assert.That(panel, Is.Not.Null, panelField);
                var tooltip = Field<EquipmentTooltipView>(panel, "_tooltipView");
                panel.GetType().GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(panel, null);
                Assert.That(tooltip.ValueLabel, Is.EqualTo("Valor de objeto"), panelField);
            }
        }
        finally { Object.DestroyImmediate(instance); }
    }

    [Test]
    public void TradeContent_StaysTheFourTradeObjects_WithoutTheGemPanel()
    {
        var ui = Load();
        var content = Field<GameObject[]>(ui, "_tradeContent");
        Assert.That(content.Select(c => c.name), Is.EquivalentTo(new[] { "Player's Inventory", "MiddlePanel", "Merchant's Stock", "Footer" }));
    }

    [Test]
    public void GemPanel_IsWiredHiddenByDefault_AndDrawnBelowTheSharedTooltip()
    {
        var ui = Load();
        var panel = Field<MerchantGemPanel>(ui, "_gemPanel");
        var upgrades = Field<MerchantUpgradePanel>(ui, "_upgradePanel");
        Assert.That(panel, Is.Not.Null);
        Assert.That(panel.transform.parent, Is.EqualTo(ui.transform));
        Assert.That(panel.gameObject.activeSelf, Is.False);
        Assert.That(panel.gameObject, Is.Not.SameAs(upgrades.gameObject), "the gem tab has its own panel");
        Assert.That(panel.transform.GetSiblingIndex(), Is.EqualTo(upgrades.transform.GetSiblingIndex() + 1));

        foreach (string name in new[]
                 {
                     "_rowContainer", "_rowTemplate", "_tooltipView", "_selectionContent", "_selectedTitleText", "_selectedSubtitleText",
                     "_equippedTag", "_previewText", "_costsSection", "_costsText", "_blockReasonBox", "_blockReasonText", "_messageText",
                     "_messageBackground", "_confirmButton", "_confirmLabel", "_cancelButton"
                 })
            Assert.That(panel.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(panel), Is.Not.Null, name);
        Assert.That(Field<Button[]>(panel, "_operationButtons"), Has.Length.EqualTo(2).And.All.Not.Null);
        Assert.That(Field<TMP_Text[]>(panel, "_operationLabels"), Has.Length.EqualTo(2).And.All.Not.Null);
        Assert.That(Field<Image[]>(panel, "_operationHighlights"), Has.Length.EqualTo(2).And.All.Not.Null);

        var tooltip = Field<EquipmentTooltipView>(panel, "_tooltipView");
        Assert.That(tooltip, Is.SameAs(Field<EquipmentTooltipView>(upgrades, "_tooltipView")), "both tabs share the authored tooltip");
        Assert.That(tooltip.transform.GetSiblingIndex(), Is.EqualTo(ui.transform.childCount - 2), "the tooltip stays drawn above every panel; only the rejection popup, the last sibling, is above it");
    }

    [Test]
    public void GemPanel_OwnsItsHierarchy_NotTheMejorasPanelOnes()
    {
        var ui = Load();
        var panel = Field<MerchantGemPanel>(ui, "_gemPanel");
        var upgrades = Field<MerchantUpgradePanel>(ui, "_upgradePanel");
        foreach (string name in new[]
                 {
                     "_rowContainer", "_rowTemplate", "_selectionContent", "_selectedTitleText", "_previewText", "_costsText",
                     "_blockReasonText", "_messageText", "_confirmButton", "_cancelButton"
                 })
        {
            var value = panel.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(panel) as Object;
            Transform transform = value is GameObject go ? go.transform : ((Component)value).transform;
            Assert.That(transform.IsChildOf(panel.transform), Is.True, name + " belongs to the gem panel");
            Assert.That(transform.IsChildOf(upgrades.transform), Is.False, name + " is not the Mejoras one");
        }
        var content = Field<GameObject>(panel, "_selectionContent");
        Assert.That(Field<TMP_Text>(panel, "_previewText").transform.IsChildOf(content.transform), Is.True);
        Assert.That(Field<TMP_Text>(panel, "_messageText").transform.IsChildOf(content.transform), Is.False,
            "feedback stays visible when nothing is selected");
        Assert.That(Field<TMP_Text>(panel, "_costsText").transform.IsChildOf(Field<GameObject>(panel, "_costsSection").transform), Is.True);
        Assert.That(Field<TMP_Text>(panel, "_confirmLabel").transform.IsChildOf(Field<Button>(panel, "_confirmButton").transform), Is.True);
        Assert.That(Field<MerchantUpgradeRowView>(panel, "_rowTemplate").transform.IsChildOf(Field<Transform>(panel, "_rowContainer")), Is.True);
        Assert.That(Field<Transform>(panel, "_rowContainer").GetComponent<GridLayoutGroup>(), Is.Not.Null, "slots lay out as a grid like the Inventory");
    }

    [Test]
    public void GemPanel_CarriesGemCopy_AndNoLeftoverMejorasText()
    {
        var panel = Field<MerchantGemPanel>(Load(), "_gemPanel");
        Assert.That(Field<Button>(panel, "_confirmButton").GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Confirmar"));
        Assert.That(Field<Button>(panel, "_cancelButton").GetComponentInChildren<TMP_Text>(true).text, Is.EqualTo("Cancelar"));
        Assert.That(Field<TMP_Text[]>(panel, "_operationLabels").Select(l => l.text), Is.EqualTo(new[] { "Fusión", "Extracción" }));

        string[] texts = panel.GetComponentsInChildren<TMP_Text>(true).Select(t => t.text).ToArray();
        Assert.That(texts, Has.None.Contains("mejora"), "the copied Mejoras wording is rewritten");
        Assert.That(texts, Has.None.EqualTo("Cambios"));
        Assert.That(texts, Has.None.EqualTo("Operación"));
        Assert.That(panel.GetComponentsInChildren<TMP_Text>(true).Any(t => t.name == "Badge"), Is.False, "gem modes carry no status badge");
    }
}
#endif
