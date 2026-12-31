using NUnit.Framework;
using UnityEngine;

public sealed class AbilityDefinitionTests
{
    private AbilityDefinition _definition;

    [TearDown]
    public void TearDown()
    {
        if (_definition != null)
        {
            Object.DestroyImmediate(_definition);
        }
    }

    [Test]
    public void ValidStaticConfiguration_PassesValidationAndExposesIdentity()
    {
        _definition = AbilityTestFactory.CreateDefinition(
            "purification",
            AbilityResourceType.Mana,
            30,
            20f,
            new CharacterAttributeRequirement(CharacterAttribute.Vitality, 7),
            new CharacterAttributeRequirement(CharacterAttribute.Resistance, 7));

        Assert.That(_definition.TryValidate(out string error), Is.True, error);
        Assert.That(_definition.AbilityId, Is.EqualTo(new AbilityId("purification")));
        Assert.That(_definition.Resource, Is.EqualTo(AbilityResourceType.Mana));
        Assert.That(_definition.Cost, Is.EqualTo(30));
        Assert.That(_definition.CooldownSeconds, Is.EqualTo(20f));
    }

    [Test]
    public void DisplayMetadata_ExposesAuthoredValues()
    {
        _definition = AbilityTestFactory.CreateDefinition("charge");
        AbilityTestFactory.SetPrivateField(_definition, "_displayName", "Charge");
        AbilityTestFactory.SetPrivateField(_definition, "_description", "Dash forward.");

        Assert.That(_definition.DisplayName, Is.EqualTo("Charge"));
        Assert.That(_definition.Description, Is.EqualTo("Dash forward."));
        Assert.That(_definition.Icon, Is.Null);
    }

    [Test]
    public void DisplayName_FallsBackToIdWhenNotAuthored()
    {
        _definition = AbilityTestFactory.CreateDefinition("seismic_strike");

        Assert.That(_definition.DisplayName, Is.EqualTo("seismic_strike"));
        Assert.That(_definition.Description, Is.Empty);
    }

    [Test]
    public void DisplayMetadata_IsNotRequiredForValidation()
    {
        _definition = AbilityTestFactory.CreateDefinition("charge");

        Assert.That(_definition.TryValidate(out string error), Is.True, error);
    }

    [TestCase("Invalid", AbilityResourceType.Mana, 10, 5f)]
    [TestCase("invalid_resource", AbilityResourceType.None, 10, 5f)]
    [TestCase("invalid_cost", AbilityResourceType.Mana, 0, 5f)]
    [TestCase("invalid_cooldown", AbilityResourceType.Mana, 10, 0f)]
    public void InvalidStaticConfiguration_FailsValidation(
        string id,
        AbilityResourceType resource,
        int cost,
        float cooldownSeconds)
    {
        _definition = AbilityTestFactory.CreateDefinition(id, resource, cost, cooldownSeconds);

        Assert.That(_definition.TryValidate(out string error), Is.False);
        Assert.That(error, Is.Not.Empty);
    }

    [Test]
    public void ContinuousConfiguration_IsValidAndExposesItsPeriodicCostAndTolerance()
    {
        _definition = CreateContinuous(costPerSecond: 5, toleratesStun: true, toleratesKnockback: false);

        Assert.That(_definition.TryValidate(out string error), Is.True, error);
        Assert.That(_definition.IsContinuous, Is.True);
        Assert.That(_definition.CostPerSecond, Is.EqualTo(5));
        Assert.That(_definition.ToleratesInterruption(AbilityExecutionStopReason.Stun), Is.True);
        Assert.That(_definition.ToleratesInterruption(AbilityExecutionStopReason.Knockback), Is.False);
    }

    [TestCase(AbilityExecutionStopReason.Downed)]
    [TestCase(AbilityExecutionStopReason.Fall)]
    [TestCase(AbilityExecutionStopReason.ParticipationEnded)]
    [TestCase(AbilityExecutionStopReason.ConfigurationUnavailable)]
    [TestCase(AbilityExecutionStopReason.ResourceDepleted)]
    public void ContinuousTolerance_NeverCoversMandatoryStops(AbilityExecutionStopReason reason)
    {
        _definition = CreateContinuous(costPerSecond: 5, toleratesStun: true, toleratesKnockback: true);

        Assert.That(_definition.ToleratesInterruption(reason), Is.False);
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void ContinuousWithoutAPeriodicCost_FailsValidation(int costPerSecond)
    {
        _definition = CreateContinuous(costPerSecond, false, false);

        Assert.That(_definition.TryValidate(out string error), Is.False);
        Assert.That(error, Does.Contain("cost per second"));
    }

    [TestCase("_costPerSecond", 5)]
    [TestCase("_toleratesStun", true)]
    [TestCase("_toleratesKnockback", true)]
    public void ContinuousDataOnAnOrdinaryAbility_FailsValidation(string field, object value)
    {
        _definition = AbilityTestFactory.CreateDefinition("charge");
        AbilityTestFactory.SetPrivateField(_definition, field, value);

        Assert.That(_definition.TryValidate(out string error), Is.False);
        Assert.That(error, Does.Contain("continuous"));
    }

    private static AbilityDefinition CreateContinuous(int costPerSecond, bool toleratesStun, bool toleratesKnockback)
    {
        AbilityDefinition definition = AbilityTestFactory.CreateDefinition("charge");
        AbilityTestFactory.SetPrivateField(definition, "_isContinuous", true);
        AbilityTestFactory.SetPrivateField(definition, "_costPerSecond", costPerSecond);
        AbilityTestFactory.SetPrivateField(definition, "_toleratesStun", toleratesStun);
        AbilityTestFactory.SetPrivateField(definition, "_toleratesKnockback", toleratesKnockback);
        return definition;
    }

    [Test]
    public void AttributeRequirements_UseConfirmedCharacterState()
    {
        _definition = AbilityTestFactory.CreateDefinition(
            "restoration",
            AbilityResourceType.Mana,
            25,
            15f,
            new CharacterAttributeRequirement(CharacterAttribute.Vitality, 10));

        Assert.That(
            _definition.AreAttributeRequirementsSatisfiedBy(
                AbilityTestFactory.CreateAttributes(vitality: 10)),
            Is.True);
        Assert.That(
            _definition.AreAttributeRequirementsSatisfiedBy(
                AbilityTestFactory.CreateAttributes(vitality: 9)),
            Is.False);
    }
}
