#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Tests.EditMode.Presentation
{
    /// <summary>The component that keeps a disabled preparation button quieter than an enabled one (S4g).</summary>
    public sealed class TownRaidPreparationButtonStyleTests
    {
        private GameObject _root;

        [TearDown]
        public void TearDown()
        {
            if (_root != null) Object.DestroyImmediate(_root);
        }

        private (TownRaidPreparationButtonStyle style, Button button, Image frame, TMP_Text label) Create(
            TownRaidPreparationButtonRole role)
        {
            _root = new GameObject("Button", typeof(RectTransform), typeof(Image), typeof(Button));
            var labelObject = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            labelObject.transform.SetParent(_root.transform, false);
            var button = _root.GetComponent<Button>();
            var frame = _root.GetComponent<Image>();
            button.targetGraphic = frame;
            var style = _root.AddComponent<TownRaidPreparationButtonStyle>();
            typeof(TownRaidPreparationButtonStyle).GetField("_role", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(style, role);
            return (style, button, frame, labelObject.GetComponent<TMP_Text>());
        }

        [TestCase(TownRaidPreparationButtonRole.Normal)]
        [TestCase(TownRaidPreparationButtonRole.Primary)]
        [TestCase(TownRaidPreparationButtonRole.Destructive)]
        public void Refresh_TintsLabelAndFrameByInteractableState(TownRaidPreparationButtonRole role)
        {
            var (style, button, frame, label) = Create(role);

            style.Refresh();
            Assert.That(label.color, Is.EqualTo(TownRaidPreparationButtonStyle.LabelColor(role, true)));
            Assert.That(frame.color, Is.EqualTo(TownRaidPreparationButtonStyle.FrameTint(true)));

            button.interactable = false;
            style.Refresh();
            Assert.That(label.color, Is.EqualTo(TownRaidPreparationButtonStyle.LabelColor(role, false)));
            Assert.That(frame.color, Is.EqualTo(TownRaidPreparationButtonStyle.FrameTint(false)));

            button.interactable = true;
            style.Refresh();
            Assert.That(label.color, Is.EqualTo(TownRaidPreparationButtonStyle.LabelColor(role, true)));
            Assert.That(frame.color, Is.EqualTo(Color.white));
        }
    }
}
#endif
