using NUnit.Framework;
using UnityEngine.EventSystems;

namespace Tests.EditMode.Presentation
{
    public sealed class ItemGesturesTests
    {
        private const PointerEventData.InputButton Left = PointerEventData.InputButton.Left;
        private const PointerEventData.InputButton Right = PointerEventData.InputButton.Right;

        [TestCase(false, false, false, ItemGesture.Select)]
        [TestCase(true, false, false, ItemGesture.MoveToOtherPanel)]
        [TestCase(false, true, false, ItemGesture.EquipOrUse)]
        [TestCase(false, false, true, ItemGesture.Split)]
        [TestCase(true, true, false, ItemGesture.None)]
        [TestCase(true, false, true, ItemGesture.None)]
        [TestCase(false, true, true, ItemGesture.None)]
        [TestCase(true, true, true, ItemGesture.None)]
        public void LeftClick_HasOneMeaningPerModifier(bool shift, bool ctrl, bool alt, ItemGesture expected) =>
            Assert.That(ItemGestures.Resolve(Left, shift, ctrl, alt), Is.EqualTo(expected));

        [TestCase(false, false, false)]
        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        [TestCase(true, true, true)]
        public void RightClick_AlwaysOpensTheMenu(bool shift, bool ctrl, bool alt) =>
            Assert.That(ItemGestures.Resolve(Right, shift, ctrl, alt), Is.EqualTo(ItemGesture.OpenMenu));

        [Test]
        public void MiddleClick_MeansNothing() =>
            Assert.That(ItemGestures.Resolve(PointerEventData.InputButton.Middle, false, false, false),
                Is.EqualTo(ItemGesture.None));

        [TestCase(ItemGesture.MoveToOtherPanel)]
        [TestCase(ItemGesture.EquipOrUse)]
        [TestCase(ItemGesture.Split)]
        public void EveryModifiedClick_ExplainsWhyItDoesNotApply(ItemGesture gesture) =>
            Assert.That(ItemGestures.NotApplicableMessage(gesture), Is.Not.Empty);
    }
}
