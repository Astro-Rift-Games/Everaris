using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Assert = NUnit.Framework.Assert;

/// <summary>The merchant shell hosts one authored rejection popup, drawn over every tab and blocking the panel behind it.</summary>
public class MerchantRejectionPopupPrefabTests
{
    private const string MerchantShopPrefabPath = "Assets/Prefabs/UI/MerchantShopUI.prefab";

    private GameObject _prefab;
    private MerchantShopUI _shop;
    private MerchantRejectionPopupView _popup;

    [SetUp]
    public void SetUp()
    {
        _prefab = AssetDatabase.LoadAssetAtPath<GameObject>(MerchantShopPrefabPath);
        Assert.That(_prefab, Is.Not.Null, MerchantShopPrefabPath);
        _shop = _prefab.GetComponent<MerchantShopUI>();
        _popup = _shop.RejectionPopup;
    }

    [Test]
    public void TheShellHoldsExactlyOnePopup_WiredIntoTheShop()
    {
        Assert.That(_prefab.GetComponentsInChildren<MerchantRejectionPopupView>(true), Has.Length.EqualTo(1));
        Assert.That(_popup, Is.Not.Null, "MerchantShopUI._rejectionPopup is assigned in the prefab.");
    }

    [Test]
    public void ThePopupIsTheLastChildOfTheShellRoot_OutsideTheHeader()
    {
        Transform root = _prefab.transform;
        Assert.That(_popup.transform.parent, Is.SameAs(root), "A direct child of the shell, not of the header.");
        Assert.That(_popup.transform.GetSiblingIndex(), Is.EqualTo(root.childCount - 1), "Last sibling: it draws over every tab.");
    }

    [Test]
    public void EverySerializedReferenceOfThePopupIsAssigned()
    {
        var serialized = new SerializedObject(_popup);
        foreach (string field in new[] { "_root", "_titleText", "_bodyText", "_acknowledgeButton", "_acknowledgeLabel" })
            Assert.That(serialized.FindProperty(field).objectReferenceValue, Is.Not.Null, field);
    }

    [Test]
    public void ThePopupStartsClosed_AndItsRootBlocksTheShellBehindIt()
    {
        var serialized = new SerializedObject(_popup);
        var root = (GameObject)serialized.FindProperty("_root").objectReferenceValue;
        Assert.That(root.activeSelf, Is.False, "Authored closed.");
        Assert.That(_popup.IsOpen, Is.False);

        var blocker = root.GetComponent<Image>();
        Assert.That(blocker, Is.Not.Null, "A full-screen raycast target keeps Confirm and Close behind it unclickable.");
        Assert.That(blocker.raycastTarget, Is.True);
        var rect = (RectTransform)root.transform;
        Assert.That(rect.anchorMin, Is.EqualTo(Vector2.zero));
        Assert.That(rect.anchorMax, Is.EqualTo(Vector2.one));
    }

    [Test]
    public void ThePopupHasOneButton_LabelledEntendido_WithTheSharedButtonFeedback()
    {
        Button[] buttons = _popup.GetComponentsInChildren<Button>(true);
        Assert.That(buttons, Has.Length.EqualTo(1));
        Assert.That(buttons[0].GetComponent<UiButtonFeedback>(), Is.Not.Null);
        var label = (TMP_Text)new SerializedObject(_popup).FindProperty("_acknowledgeLabel").objectReferenceValue;
        Assert.That(label.text, Is.EqualTo("Entendido"));
        Assert.That(label.text, Is.EqualTo(MerchantRejectionPopupView.AcknowledgeLabelText));
    }
}
