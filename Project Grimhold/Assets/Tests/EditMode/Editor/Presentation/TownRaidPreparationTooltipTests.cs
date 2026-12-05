#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// S3 "como en el inventario": the preparation panel shows the same structured tooltip (title, subtitle, divider,
    /// properties, requirements, description, value) as the inventory and the stash, not the legacy flat text block.
    /// </summary>
    public sealed class TownRaidPreparationTooltipTests
    {
        private const string ViewPrefab = "Assets/Prefabs/TownRaidPreparationView.prefab";
        private const string StashPrefab = "Assets/Prefabs/UI/StashInventory.prefab";
        private const string GreatHammer = "Assets/Scriptable Objects/Loot/Definitions/GreatHammer.asset";

        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object item in _owned) if (item != null) Object.DestroyImmediate(item);
            _owned.Clear();
        }

        [Test]
        public void PreparationTooltip_IsAuthoredLikeTheStashTooltip()
        {
            EquipmentTooltipView preparation = Tooltip(ViewPrefab);
            EquipmentTooltipView stash = Tooltip(StashPrefab);
            var serializedPreparation = new SerializedObject(preparation);
            var serializedStash = new SerializedObject(stash);

            Assert.That(serializedPreparation.FindProperty("_maxWidth").floatValue, Is.GreaterThan(0f), "a positive max width makes it hierarchical");
            Assert.That(serializedPreparation.FindProperty("_maxWidth").floatValue,
                Is.EqualTo(serializedStash.FindProperty("_maxWidth").floatValue));
            Assert.That(serializedPreparation.FindProperty("_padding").vector2Value,
                Is.EqualTo(serializedStash.FindProperty("_padding").vector2Value));
            Assert.That(serializedPreparation.FindProperty("_primaryColor").colorValue,
                Is.EqualTo(serializedStash.FindProperty("_primaryColor").colorValue));
            foreach (string field in new[]
            {
                "_tooltipRoot", "_canvasRoot", "_contentText", "_titleText", "_subtitleText", "_divider",
                "_requirementsText", "_descriptionText", "_footerText"
            })
            {
                Assert.That(serializedPreparation.FindProperty(field).objectReferenceValue, Is.Not.Null, field);
            }

            Assert.That(ChildNames(preparation), Is.EqualTo(ChildNames(stash)), "the same section hierarchy as the stash tooltip");
            var canvas = (RectTransform)serializedPreparation.FindProperty("_canvasRoot").objectReferenceValue;
            Assert.That(preparation.transform.IsChildOf(canvas), Is.True, "clamped to this prefab's own canvas, not the stash's");
        }

        [Test]
        public void PreparationTooltip_ShowsTheStructuredSectionsOfADefinition()
        {
            EquipmentTooltipView view = Tooltip(ViewPrefab);
            var canvas = (RectTransform)new SerializedObject(view).FindProperty("_canvasRoot").objectReferenceValue;
            var anchor = (RectTransform)new GameObject("Anchor", typeof(RectTransform)).transform;
            _owned.Add(anchor.gameObject);
            anchor.SetParent(canvas, false);
            anchor.sizeDelta = new Vector2(48f, 48f);
            var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>(GreatHammer);
            Assert.That(definition, Is.Not.Null, GreatHammer);
            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(definition);
            Assert.That(presentation.Details, Is.Not.Null, "the shared builder produces structured details");

            Assert.That(view.Show(presentation, anchor), Is.True);

            Assert.That(view.TitleText.text, Is.EqualTo(presentation.Title));
            Assert.That(view.TitleText.fontSize, Is.EqualTo(32f), "the title is twice the native body size, like the inventory");
            Assert.That(view.SubtitleText.text, Is.EqualTo(presentation.Details.Subtitle));
            Assert.That(view.SubtitleText.gameObject.activeSelf, Is.True);
            Assert.That(view.Divider.gameObject.activeSelf, Is.True);
            Assert.That(view.PropertiesText.fontSize, Is.EqualTo(16f));
            Assert.That(view.PropertiesText.text, Does.Not.StartWith("<b>"), "not the legacy single bold block");
            Assert.That(view.FooterText.text, Does.StartWith("Valor"));
        }

        private EquipmentTooltipView Tooltip(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            GameObject instance = Object.Instantiate(prefab);
            _owned.Add(instance);
            var view = instance.GetComponentInChildren<EquipmentTooltipView>(true);
            Assert.That(view, Is.Not.Null, path);
            return view;
        }

        private static string[] ChildNames(EquipmentTooltipView view)
        {
            var root = (RectTransform)new SerializedObject(view).FindProperty("_tooltipRoot").objectReferenceValue;
            return root.Cast<Transform>().Select(child => child.name).ToArray();
        }
    }
}
#endif
