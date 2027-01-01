using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    public sealed class UiPanelBoundsTests
    {
        private readonly List<GameObject> _created = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject created in _created) Object.DestroyImmediate(created);
            _created.Clear();
        }

        [TestCase(0f, 0f, true)]
        [TestCase(49f, 49f, true)]
        [TestCase(60f, 0f, true, Description = "The border margin still belongs to the panel.")]
        [TestCase(80f, 0f, false)]
        [TestCase(0f, -80f, false)]
        public void Point_IsInsideThePanelOrItsMargin(float x, float y, bool expected) =>
            Assert.That(Contains(x, y, Panel(Vector2.zero)), Is.EqualTo(expected));

        [Test]
        public void GapBetweenTwoPanels_BelongsToThePanels() =>
            Assert.That(Contains(70f, 0f, Panel(Vector2.zero), Panel(new Vector2(140f, 0f))), Is.True);

        [Test]
        public void HiddenOrMissingPanels_AreIgnored()
        {
            RectTransform hidden = Panel(Vector2.zero);
            hidden.gameObject.SetActive(false);
            Assert.That(Contains(0f, 0f, hidden, null), Is.False);
        }

        private static bool Contains(float x, float y, params RectTransform[] panels) =>
            UiPanelBounds.ContainsAny(panels, new Vector2(x, y), null, 24f);

        private RectTransform Panel(Vector2 center)
        {
            var panel = new GameObject("Panel", typeof(RectTransform));
            _created.Add(panel);
            var rect = (RectTransform)panel.transform;
            rect.sizeDelta = new Vector2(100f, 100f);
            rect.position = center;
            return rect;
        }
    }
}
