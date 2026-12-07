#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    public sealed class LootPickupPromptTextTests
    {
        [TestCase("Poción de vida", 1, "Poción de vida")]
        [TestCase("Poción de vida", 0, "Poción de vida")]
        [TestCase("Poción de vida", -3, "Poción de vida")]
        [TestCase("Fragmento de maná", 2, "Fragmento de maná x2")]
        [TestCase("Fragmento de maná", 3, "Fragmento de maná x3")]
        public void Format_ShowsTheNameAndTheQuantityOnlyAboveOne(string name, int amount, string expected)
        {
            Assert.That(LootPickupPromptText.Format(name, amount), Is.EqualTo(expected));
        }

        [TestCase(null, 1)]
        [TestCase("", 1)]
        [TestCase("   ", 5)]
        public void Format_WithoutAName_ReturnsNullSoTheDefaultActionApplies(string name, int amount)
        {
            Assert.That(LootPickupPromptText.Format(name, amount), Is.Null);
        }

        [Test]
        public void Format_ComposesWithTheHudPrefixWithoutChangingIt()
        {
            Assert.That(
                InteractionPromptText.Format(LootPickupPromptText.Format("Fragmento de maná", 3)),
                Is.EqualTo("[F] Fragmento de maná x3"));
            Assert.That(
                InteractionPromptText.Format(LootPickupPromptText.Format("Poción de vida", 1)),
                Is.EqualTo("[F] Poción de vida"));
            Assert.That(
                InteractionPromptText.Format(LootPickupPromptText.Format(null, 4)),
                Is.EqualTo("[F] Interactuar"));
        }
    }
}
#endif
