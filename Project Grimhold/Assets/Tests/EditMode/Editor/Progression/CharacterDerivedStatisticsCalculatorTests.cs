using NUnit.Framework;

namespace Tests.EditMode.Progression
{
    public sealed class CharacterDerivedStatisticsCalculatorTests
    {
        [TestCase(0, 0, 0, 75, 75, 100, 0)]
        [TestCase(5, 5, 5, 100, 100, 100, 500)]
        [TestCase(25, 25, 25, 200, 200, 100, 2_500)]
        [TestCase(30, 30, 30, 225, 225, 100, 3_000)]
        public void Calculate_UsesDocumentedInitialFormulas(
            int vitality,
            int resistance,
            int luck,
            int expectedMaximumHealth,
            int expectedMaximumStamina,
            int expectedMaximumMana,
            int expectedAdditionalLootChanceBasisPoints)
        {
            CharacterAttributeState attributes = CreateAttributes(vitality, resistance, 0, 0, 0, luck, 0);

            Assert.That(TryCalculate(
                attributes,
                ProgressionBalanceDefaults.InitialCharacterDerivedStatisticsConfiguration,
                out CharacterDerivedStatistics statistics,
                out CharacterDerivedStatisticsCalculationFailure failure), Is.True);
            Assert.That(failure, Is.EqualTo(CharacterDerivedStatisticsCalculationFailure.None));
            Assert.That(statistics.MaximumHealth, Is.EqualTo(expectedMaximumHealth));
            Assert.That(statistics.MaximumStamina, Is.EqualTo(expectedMaximumStamina));
            Assert.That(statistics.MaximumMana, Is.EqualTo(expectedMaximumMana));
            Assert.That(statistics.AdditionalLootChanceBasisPoints,
                Is.EqualTo(expectedAdditionalLootChanceBasisPoints));
        }

        [Test]
        public void Calculate_LuckBelowBalanceMaximumIsNotCapped()
        {
            CharacterAttributeState attributes = CreateAttributes(0, 0, 0, 0, 0, 26, 0);

            Assert.That(TryCalculate(
                attributes,
                ProgressionBalanceDefaults.InitialCharacterDerivedStatisticsConfiguration,
                out CharacterDerivedStatistics statistics,
                out _), Is.True);
            Assert.That(statistics.AdditionalLootChanceBasisPoints, Is.EqualTo(2_600));
        }

        [Test]
        public void Calculate_UsesAlternativeValidConfiguration()
        {
            Assert.That(CharacterDerivedStatisticsConfiguration.TryCreate(
                10, 2, 20, 3, 30, 25, 1_000,
                out CharacterDerivedStatisticsConfiguration configuration), Is.True);
            CharacterAttributeState attributes = CreateAttributes(4, 5, 0, 0, 0, 6, 0);

            Assert.That(TryCalculate(attributes, configuration, out CharacterDerivedStatistics statistics, out _),
                Is.True);
            Assert.That(statistics.MaximumHealth, Is.EqualTo(18));
            Assert.That(statistics.MaximumStamina, Is.EqualTo(35));
            Assert.That(statistics.MaximumMana, Is.EqualTo(30));
            Assert.That(statistics.AdditionalLootChanceBasisPoints, Is.EqualTo(150));
        }

        [Test]
        public void Calculate_IgnoresCompetenciesAndAvailablePoints()
        {
            CharacterAttributeState first = CreateAttributes(5, 6, 0, 0, 0, 7, 0);
            CharacterAttributeState second = CreateAttributes(5, 6, 20, 21, 22, 7, 99);

            Assert.That(TryCalculate(first, InitialConfiguration, out CharacterDerivedStatistics expected, out _),
                Is.True);
            Assert.That(TryCalculate(second, InitialConfiguration, out CharacterDerivedStatistics actual, out _),
                Is.True);
            Assert.That(actual, Is.EqualTo(expected));
        }

        [Test]
        public void Calculate_RepeatedInputIsDeterministic()
        {
            CharacterAttributeState attributes = CreateAttributes(8, 9, 10, 11, 12, 13, 14);

            Assert.That(TryCalculate(attributes, InitialConfiguration, out CharacterDerivedStatistics first, out _),
                Is.True);
            Assert.That(TryCalculate(attributes, InitialConfiguration, out CharacterDerivedStatistics second, out _),
                Is.True);
            Assert.That(second, Is.EqualTo(first));
            Assert.That(second.GetHashCode(), Is.EqualTo(first.GetHashCode()));
        }

        [Test]
        public void Calculate_MissingConfigurationIsRejectedWithoutPartialResult()
        {
            CharacterAttributeState attributes = CreateAttributes(5, 5, 5, 5, 5, 5, 10);

            AssertFailure(
                attributes,
                null,
                CharacterDerivedStatisticsCalculationFailure.MissingConfiguration);
        }

        [Test]
        public void Calculate_MaximumHealthOverflowIsRejectedWithoutPartialResult()
        {
            CharacterDerivedStatisticsConfiguration configuration = CreateConfiguration(
                0, int.MaxValue, 0, 0, 0, 0, 0);
            CharacterAttributeState attributes = CreateAttributes(int.MaxValue, 0, 0, 0, 0, 0, 0);

            AssertFailure(
                attributes,
                configuration,
                CharacterDerivedStatisticsCalculationFailure.MaximumHealthOverflow);
        }

        [Test]
        public void Calculate_MaximumStaminaOverflowIsRejectedWithoutPartialResult()
        {
            CharacterDerivedStatisticsConfiguration configuration = CreateConfiguration(
                0, 0, 0, int.MaxValue, 0, 0, 0);
            CharacterAttributeState attributes = CreateAttributes(0, int.MaxValue, 0, 0, 0, 0, 0);

            AssertFailure(
                attributes,
                configuration,
                CharacterDerivedStatisticsCalculationFailure.MaximumStaminaOverflow);
        }

        [Test]
        public void Calculate_AppliesExternalResourceModifiersWithoutChangingDefensesOrLuck()
        {
            CharacterAttributeState attributes = CreateAttributes(5, 5, 30, 30, 30, 5, 0);
            Assert.That(EquipmentStatisticsModifiers.TryCreate(
                40, 50, 20, 30, 40, out EquipmentStatisticsModifiers equipment), Is.True);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes,
                InitialConfiguration,
                equipment,
                out CharacterDerivedStatistics statistics,
                out CharacterDerivedStatisticsCalculationFailure failure), Is.True);
            Assert.That(failure, Is.EqualTo(CharacterDerivedStatisticsCalculationFailure.None));
            Assert.That(statistics.MaximumHealth, Is.EqualTo(120));
            Assert.That(statistics.MaximumStamina, Is.EqualTo(130));
            Assert.That(statistics.MaximumMana, Is.EqualTo(140));
            Assert.That(statistics.AdditionalLootChanceBasisPoints, Is.EqualTo(500));
        }

        [Test]
        public void Calculate_ExternalHealthModifierOverflowIsRejected()
        {
            CharacterDerivedStatisticsConfiguration configuration = CreateConfiguration(
                int.MaxValue, 0, 0, 0, 0, 0, 0);
            CharacterAttributeState attributes = CreateAttributes(0, 0, 0, 0, 0, 0, 0);
            Assert.That(EquipmentStatisticsModifiers.TryCreate(
                0, 0, 1, 0, 0, out EquipmentStatisticsModifiers equipment), Is.True);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes,
                configuration,
                equipment,
                out CharacterDerivedStatistics statistics,
                out CharacterDerivedStatisticsCalculationFailure failure), Is.False);
            Assert.That(failure, Is.EqualTo(CharacterDerivedStatisticsCalculationFailure.MaximumHealthOverflow));
            Assert.That(statistics, Is.EqualTo(default(CharacterDerivedStatistics)));
        }

        [Test]
        public void Calculate_MaximumManaOverflowIsRejectedWithoutPartialResult()
        {
            CharacterDerivedStatisticsConfiguration configuration = CreateConfiguration(
                0, 0, 0, 0, int.MaxValue, 0, 0);
            CharacterAttributeState attributes = CreateAttributes(0, 0, 0, 0, int.MaxValue, 0, 0);
            Assert.That(EquipmentStatisticsModifiers.TryCreate(
                0, 0, 0, 0, 1, out EquipmentStatisticsModifiers equipment), Is.True);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes,
                configuration,
                equipment,
                out CharacterDerivedStatistics statistics,
                out CharacterDerivedStatisticsCalculationFailure failure), Is.False);
            Assert.That(failure, Is.EqualTo(CharacterDerivedStatisticsCalculationFailure.MaximumManaOverflow));
            Assert.That(statistics, Is.EqualTo(default(CharacterDerivedStatistics)));
        }

        // ---- TASK-345 T2 (S2 Fortaleza/Energía/Maná, S3): flat gem bonuses join the flat step, the final maximum is floored ----

        [Test]
        public void Calculate_GemFlatBonusesAddToEachMaximum_WithoutChangingLuck()
        {
            CharacterAttributeState attributes = CreateAttributes(5, 5, 30, 30, 30, 5, 0);
            GemEffectTotals gems = Gems(health: 40f, stamina: 43f, mana: 80f);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes, InitialConfiguration, default, gems,
                out CharacterDerivedStatistics statistics, out CharacterDerivedStatisticsCalculationFailure failure), Is.True);

            Assert.That(failure, Is.EqualTo(CharacterDerivedStatisticsCalculationFailure.None));
            Assert.That(statistics.MaximumHealth, Is.EqualTo(100 + 40));
            Assert.That(statistics.MaximumStamina, Is.EqualTo(100 + 43));
            Assert.That(statistics.MaximumMana, Is.EqualTo(100 + 80));
            Assert.That(statistics.AdditionalLootChanceBasisPoints, Is.EqualTo(500));
        }

        [Test]
        public void Calculate_GemFlatBonusesStackWithEquipmentAndAttributeDerivedBase()
        {
            CharacterAttributeState attributes = CreateAttributes(9, 7, 0, 0, 0, 0, 0);
            Assert.That(EquipmentStatisticsModifiers.TryCreate(
                0, 0, 20, 30, 40, out EquipmentStatisticsModifiers equipment), Is.True);
            GemEffectTotals gems = Gems(health: 25f, stamina: 18f, mana: 60f);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes, InitialConfiguration, equipment, gems,
                out CharacterDerivedStatistics statistics, out _), Is.True);

            Assert.That(statistics.MaximumHealth, Is.EqualTo(120 + 20 + 25), "Vitality 9 derives 120, plus armor, plus Fortaleza.");
            Assert.That(statistics.MaximumStamina, Is.EqualTo(110 + 30 + 18), "Resistance 7 derives 110, plus armor, plus Energía.");
            Assert.That(statistics.MaximumMana, Is.EqualTo(100 + 40 + 60), "Mana has no attribute, plus armor, plus Maná.");
        }

        [Test]
        public void Calculate_FinalMaximumIsFlooredAfterTheFlatBonuses()
        {
            CharacterAttributeState attributes = CreateAttributes(5, 5, 0, 0, 0, 0, 0);
            GemEffectTotals gems = Gems(health: 12.9f, stamina: 0.99f, mana: 7.5f);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes, InitialConfiguration, default, gems,
                out CharacterDerivedStatistics statistics, out _), Is.True);

            Assert.That(statistics.MaximumHealth, Is.EqualTo(112));
            Assert.That(statistics.MaximumStamina, Is.EqualTo(100));
            Assert.That(statistics.MaximumMana, Is.EqualTo(107));
        }

        [Test]
        public void Calculate_WithoutGemEffects_MatchesTheOverloadsThatDoNotKnowGems()
        {
            CharacterAttributeState attributes = CreateAttributes(8, 9, 10, 11, 12, 13, 14);
            Assert.That(EquipmentStatisticsModifiers.TryCreate(
                3, 4, 20, 30, 40, out EquipmentStatisticsModifiers equipment), Is.True);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes, InitialConfiguration, equipment, out CharacterDerivedStatistics withoutGems, out _), Is.True);
            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes, InitialConfiguration, equipment, GemEffectTotals.None, out CharacterDerivedStatistics none, out _), Is.True);

            Assert.That(none, Is.EqualTo(withoutGems));
        }

        [TestCase(1, 0, 0, CharacterDerivedStatisticsCalculationFailure.MaximumHealthOverflow)]
        [TestCase(0, 1, 0, CharacterDerivedStatisticsCalculationFailure.MaximumStaminaOverflow)]
        [TestCase(0, 0, 1, CharacterDerivedStatisticsCalculationFailure.MaximumManaOverflow)]
        public void Calculate_GemBonusOverflowIsRejectedWithoutPartialResult(
            float health, float stamina, float mana, CharacterDerivedStatisticsCalculationFailure expected)
        {
            CharacterDerivedStatisticsConfiguration configuration = CreateConfiguration(
                int.MaxValue, 0, int.MaxValue, 0, int.MaxValue, 0, 0);
            CharacterAttributeState attributes = CreateAttributes(0, 0, 0, 0, 0, 0, 0);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes, configuration, default, Gems(health, stamina, mana),
                out CharacterDerivedStatistics statistics, out CharacterDerivedStatisticsCalculationFailure failure), Is.False);

            Assert.That(failure, Is.EqualTo(expected));
            Assert.That(statistics, Is.EqualTo(default(CharacterDerivedStatistics)));
        }

        [Test]
        public void RuntimeStatistics_CarryTheGemMaximaAndLeaveDefensesUntouched()
        {
            CharacterAttributeState attributes = CreateAttributes(5, 5, 0, 0, 0, 0, 0);
            Assert.That(EquipmentStatisticsModifiers.TryCreate(
                10, 1, 20, 0, 0, out EquipmentStatisticsModifiers equipment), Is.True);

            Assert.That(PlayerRuntimeStatisticsCalculator.TryCalculate(
                attributes, InitialConfiguration, equipment, Gems(30f, 25f, 48f),
                out PlayerRuntimeStatistics statistics, out _), Is.True);

            Assert.That(statistics.MaximumHealth, Is.EqualTo(150));
            Assert.That(statistics.MaximumStamina, Is.EqualTo(125));
            Assert.That(statistics.MaximumMana, Is.EqualTo(148));
            Assert.That(statistics.PhysicalDefense, Is.EqualTo(10));
            Assert.That(statistics.MagicalDefense, Is.EqualTo(1));
        }

        // The Chaos Coin (-20% maximum Health) is a percentage term of "1 + sum of percentage bonuses": it multiplies the derived
        // maximum that already holds the flat bonuses, and the floor comes last.
        [TestCase(125, 0.8f, 100f)]
        [TestCase(117, 0.8f, 93f)]
        [TestCase(105, 0.8f, 84f)]
        [TestCase(146, 1f, 146f)]
        [TestCase(100, 0.7f, 70f)]
        public void ApplyMaximumMultiplier_MultipliesTheFlatMaximumAndFloorsLast(int maximum, float multiplier, float expected) =>
            Assert.That(CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier(maximum, multiplier), Is.EqualTo(expected));

        [Test]
        public void ApplyMaximumMultiplier_ANegativeOrNonNumericMultiplierYieldsZero()
        {
            Assert.That(CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier(100, -0.5f), Is.Zero);
            Assert.That(CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier(100, float.NaN), Is.Zero);
        }

        // Single rounding at the end (Doc 25 section 8): base + flat bonuses stay unrounded until the multiplier has been applied.
        // 75 base + 1 equipment + 10.5 gems = 86.5; flooring the flat sum first (86 * 0.8 = 68.8) would lose a point.
        [Test]
        public void MaximumHealth_FractionalGemFlatBonusIsFlooredOnlyAfterTheChaosCoinMultiplier()
        {
            const float chaosCoinMultiplier = 0.8f;
            CharacterAttributeState attributes = CreateAttributes(0, 0, 0, 0, 0, 0, 0);
            Assert.That(EquipmentStatisticsModifiers.TryCreate(
                0, 0, 1, 0, 0, out EquipmentStatisticsModifiers equipment), Is.True);
            GemEffectTotals gems = Gems(health: 10.5f);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes, InitialConfiguration, equipment, gems,
                out CharacterDerivedStatistics statistics, out _), Is.True);
            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculateMaximumHealthBeforeRounding(
                attributes, InitialConfiguration, equipment, gems, out float beforeRounding), Is.True);

            Assert.That(statistics.MaximumHealth, Is.EqualTo(86), "without a percentage term the final value is the floor of the flat sum");
            Assert.That(beforeRounding, Is.EqualTo(86.5f));
            float expected = (float)System.Math.Floor((75 + 1 + 10.5f) * chaosCoinMultiplier);
            Assert.That(expected, Is.EqualTo(69f));
            Assert.That(
                CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier(beforeRounding, chaosCoinMultiplier),
                Is.EqualTo(expected));
        }

        [Test]
        public void MaximumHealth_IntegerFlatBonusesGiveTheSameResultAsFlooringBeforeTheMultiplier()
        {
            CharacterAttributeState attributes = CreateAttributes(0, 0, 0, 0, 0, 0, 0);
            Assert.That(EquipmentStatisticsModifiers.TryCreate(
                0, 0, 1, 0, 0, out EquipmentStatisticsModifiers equipment), Is.True);
            GemEffectTotals gems = Gems(health: 10f);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes, InitialConfiguration, equipment, gems,
                out CharacterDerivedStatistics statistics, out _), Is.True);
            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculateMaximumHealthBeforeRounding(
                attributes, InitialConfiguration, equipment, gems, out float beforeRounding), Is.True);

            Assert.That(statistics.MaximumHealth, Is.EqualTo(86));
            Assert.That(beforeRounding, Is.EqualTo(86f));
            Assert.That(
                CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier(beforeRounding, 0.8f),
                Is.EqualTo(CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier(statistics.MaximumHealth, 0.8f)));
            Assert.That(CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier(beforeRounding, 0.8f), Is.EqualTo(68f));
        }

        [Test]
        public void TryCalculateMaximumHealthBeforeRounding_MissingConfigurationOrOverflowIsRejected()
        {
            CharacterAttributeState attributes = CreateAttributes(0, 0, 0, 0, 0, 0, 0);

            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculateMaximumHealthBeforeRounding(
                attributes, null, default, GemEffectTotals.None, out float missing), Is.False);
            Assert.That(missing, Is.Zero);
            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculateMaximumHealthBeforeRounding(
                attributes, CreateConfiguration(int.MaxValue, 0, 0, 0, 0, 0, 0), default, Gems(health: 1f),
                out float overflow), Is.False);
            Assert.That(overflow, Is.Zero);
        }

        [Test]
        public void MaximumStaminaAndMana_FractionalGemBonusesStayFlooredAtTheEnd()
        {
            Assert.That(CharacterDerivedStatisticsCalculator.TryCalculate(
                CreateAttributes(0, 0, 0, 0, 0, 0, 0), InitialConfiguration, default, Gems(stamina: 10.5f, mana: 20.5f),
                out CharacterDerivedStatistics statistics, out _), Is.True);

            Assert.That(statistics.MaximumStamina, Is.EqualTo(85));
            Assert.That(statistics.MaximumMana, Is.EqualTo(120));
        }

        private static GemEffectTotals Gems(float health = 0f, float stamina = 0f, float mana = 0f) =>
            new(health, stamina, mana, 0f, 0f, 0f, 0f, 0f, 0f);

        [TestCase(-1, 0, 0, 0, 0, 0, 0)]
        [TestCase(0, -1, 0, 0, 0, 0, 0)]
        [TestCase(0, 0, -1, 0, 0, 0, 0)]
        [TestCase(0, 0, 0, -1, 0, 0, 0)]
        [TestCase(0, 0, 0, 0, -1, 0, 0)]
        [TestCase(0, 0, 0, 0, 0, -1, 0)]
        [TestCase(0, 0, 0, 0, 0, 0, -1)]
        [TestCase(0, 0, 0, 0, 0, 0, 10_001)]
        public void Configuration_InvalidValueIsRejected(
            int baseMaximumHealth,
            int maximumHealthPerVitality,
            int baseMaximumStamina,
            int maximumStaminaPerResistance,
            int baseMaximumMana,
            int additionalLootChanceBasisPointsPerLuck,
            int maximumAdditionalLootChanceBasisPoints)
        {
            Assert.That(CharacterDerivedStatisticsConfiguration.TryCreate(
                baseMaximumHealth,
                maximumHealthPerVitality,
                baseMaximumStamina,
                maximumStaminaPerResistance,
                baseMaximumMana,
                additionalLootChanceBasisPointsPerLuck,
                maximumAdditionalLootChanceBasisPoints,
                out CharacterDerivedStatisticsConfiguration configuration), Is.False);
            Assert.That(configuration, Is.Null);
        }

        private static CharacterDerivedStatisticsConfiguration InitialConfiguration =>
            ProgressionBalanceDefaults.InitialCharacterDerivedStatisticsConfiguration;

        private static bool TryCalculate(
            in CharacterAttributeState attributes,
            CharacterDerivedStatisticsConfiguration configuration,
            out CharacterDerivedStatistics statistics,
            out CharacterDerivedStatisticsCalculationFailure failure) =>
            CharacterDerivedStatisticsCalculator.TryCalculate(
                attributes,
                configuration,
                out statistics,
                out failure);

        private static CharacterAttributeState CreateAttributes(
            int vitality,
            int resistance,
            int strength,
            int dexterity,
            int intelligence,
            int luck,
            int availablePoints)
        {
            Assert.That(CharacterAttributeState.TryCreate(
                vitality,
                resistance,
                strength,
                dexterity,
                intelligence,
                luck,
                availablePoints,
                out CharacterAttributeState attributes), Is.True);
            return attributes;
        }

        private static CharacterDerivedStatisticsConfiguration CreateConfiguration(
            int baseMaximumHealth,
            int maximumHealthPerVitality,
            int baseMaximumStamina,
            int maximumStaminaPerResistance,
            int baseMaximumMana,
            int additionalLootChanceBasisPointsPerLuck,
            int maximumAdditionalLootChanceBasisPoints)
        {
            Assert.That(CharacterDerivedStatisticsConfiguration.TryCreate(
                baseMaximumHealth,
                maximumHealthPerVitality,
                baseMaximumStamina,
                maximumStaminaPerResistance,
                baseMaximumMana,
                additionalLootChanceBasisPointsPerLuck,
                maximumAdditionalLootChanceBasisPoints,
                out CharacterDerivedStatisticsConfiguration configuration), Is.True);
            return configuration;
        }

        private static void AssertFailure(
            in CharacterAttributeState attributes,
            CharacterDerivedStatisticsConfiguration configuration,
            CharacterDerivedStatisticsCalculationFailure expectedFailure)
        {
            Assert.That(TryCalculate(
                attributes,
                configuration,
                out CharacterDerivedStatistics statistics,
                out CharacterDerivedStatisticsCalculationFailure failure), Is.False);
            Assert.That(failure, Is.EqualTo(expectedFailure));
            Assert.That(statistics, Is.EqualTo(default(CharacterDerivedStatistics)));
        }
    }
}
