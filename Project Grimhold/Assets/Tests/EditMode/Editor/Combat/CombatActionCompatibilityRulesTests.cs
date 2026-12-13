#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Combat
{
    public sealed class CombatActionCompatibilityRulesTests
    {
        [Test]
        public void CanStartAbility_WhenIdle_ReturnsTrue()
        {
            Assert.That(CombatActionCompatibilityRules.CanStartAbility(false, false, false), Is.True);
        }

        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        [TestCase(false, false, true)]
        [TestCase(true, true, true)]
        public void CanStartAbility_WhenConsumableOrChanneledInteractionActive_ReturnsFalse(
            bool isConsuming, bool isLockpicking, bool hasActiveAltarRitual)
        {
            Assert.That(
                CombatActionCompatibilityRules.CanStartAbility(isConsuming, isLockpicking, hasActiveAltarRitual),
                Is.False);
        }

        [Test]
        public void CanStartConsumable_WhenIdle_ReturnsTrue()
        {
            Assert.That(CombatActionCompatibilityRules.CanStartConsumable(false, false, false, false), Is.True);
        }

        [TestCase(true, false, false, false)]
        [TestCase(false, true, false, false)]
        [TestCase(false, false, true, false)]
        [TestCase(false, false, false, true)]
        public void CanStartConsumable_WhenIncompatibleActionActive_ReturnsFalse(
            bool hasActiveAbility, bool isConsuming, bool isLockpicking, bool hasActiveAltarRitual)
        {
            Assert.That(
                CombatActionCompatibilityRules.CanStartConsumable(
                    hasActiveAbility, isConsuming, isLockpicking, hasActiveAltarRitual),
                Is.False);
        }

        [Test]
        public void CanStartWorldInteraction_RequiresNoAbilityOrConsumable()
        {
            Assert.That(CombatActionCompatibilityRules.CanStartWorldInteraction(false, false), Is.True);
            Assert.That(CombatActionCompatibilityRules.CanStartWorldInteraction(true, false), Is.False);
            Assert.That(CombatActionCompatibilityRules.CanStartWorldInteraction(false, true), Is.False);
        }

        [Test]
        public void CanStartLootOperation_RequiresNoAbilityConsumableOrLockpicking()
        {
            Assert.That(CombatActionCompatibilityRules.CanStartLootOperation(false, false, false), Is.True);
            Assert.That(CombatActionCompatibilityRules.CanStartLootOperation(true, false, false), Is.False);
            Assert.That(CombatActionCompatibilityRules.CanStartLootOperation(false, true, false), Is.False);
            Assert.That(CombatActionCompatibilityRules.CanStartLootOperation(false, false, true), Is.False);
        }

        [Test]
        public void CanStartAltarRitual_RequiresNoAbilityConsumableOrLockpicking()
        {
            Assert.That(CombatActionCompatibilityRules.CanStartAltarRitual(false, false, false), Is.True);
            Assert.That(CombatActionCompatibilityRules.CanStartAltarRitual(true, false, false), Is.False);
            Assert.That(CombatActionCompatibilityRules.CanStartAltarRitual(false, true, false), Is.False);
            Assert.That(CombatActionCompatibilityRules.CanStartAltarRitual(false, false, true), Is.False);
        }
    }
}
#endif
