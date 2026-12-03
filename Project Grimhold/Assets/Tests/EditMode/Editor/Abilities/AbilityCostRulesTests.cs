using NUnit.Framework;

/// <summary>TASK-345 T4 (S2 Concentración, S3): Concentración reduces the Mana cost of abilities and nothing else.</summary>
public sealed class AbilityCostRulesTests
{
    [Test]
    public void ResolveCost_ManaWithoutConcentracion_IsTheBaseCost()
    {
        Assert.That(AbilityCostRules.ResolveCost(AbilityResourceType.Mana, 15, 0f), Is.EqualTo(15f));
    }

    // The Mana pool is a float, so the reduced cost is exact: rounding up would leave the 3% Fragmento without any effect on
    // abilities that cost 30 or less.
    [TestCase(15, 0.03f, 14.55f)]
    [TestCase(30, 0.08f, 27.6f)]
    [TestCase(35, 0.4f, 21f)]
    public void ResolveCost_ManaWithConcentracion_AppliesTheReductionWithoutRounding(int cost, float reduction, float expected)
    {
        Assert.That(AbilityCostRules.ResolveCost(AbilityResourceType.Mana, cost, reduction), Is.EqualTo(expected).Within(1e-4f));
    }

    [Test]
    public void ResolveCost_ManaWithZeroBaseCost_StaysFree()
    {
        Assert.That(AbilityCostRules.ResolveCost(AbilityResourceType.Mana, 0, 0.4f), Is.Zero);
    }

    [Test]
    public void ResolveCost_Stamina_IsNeverReducedByConcentracion()
    {
        Assert.That(AbilityCostRules.ResolveCost(AbilityResourceType.Stamina, 20, 0.4f), Is.EqualTo(20f));
    }

    [Test]
    public void ResolveCost_NeverDropsBelowZeroOrAboveTheBase()
    {
        Assert.That(AbilityCostRules.ResolveCost(AbilityResourceType.Mana, 20, 5f), Is.Zero, "A reduction is held to 100%.");
        Assert.That(AbilityCostRules.ResolveCost(AbilityResourceType.Mana, 20, -1f), Is.EqualTo(20f), "A negative reduction never raises the cost.");
    }
}
