using System;

/// <summary>Pure deterministic conversion from character attributes to their derived statistics.</summary>
public static class CharacterDerivedStatisticsCalculator
{
    public const int BasisPointsDenominator = 10_000;

    public static bool TryCalculate(
        in CharacterAttributeState attributes,
        CharacterDerivedStatisticsConfiguration configuration,
        out CharacterDerivedStatistics statistics,
        out CharacterDerivedStatisticsCalculationFailure failure) =>
        TryCalculate(attributes, configuration, default, out statistics, out failure);

    public static bool TryCalculate(
        in CharacterAttributeState attributes,
        CharacterDerivedStatisticsConfiguration configuration,
        in EquipmentStatisticsModifiers externalModifiers,
        out CharacterDerivedStatistics statistics,
        out CharacterDerivedStatisticsCalculationFailure failure) =>
        TryCalculate(attributes, configuration, externalModifiers, default, out statistics, out failure);

    public static bool TryCalculate(
        in CharacterAttributeState attributes,
        CharacterDerivedStatisticsConfiguration configuration,
        in EquipmentStatisticsModifiers externalModifiers,
        in GemEffectTotals gemEffects,
        out CharacterDerivedStatistics statistics,
        out CharacterDerivedStatisticsCalculationFailure failure)
    {
        statistics = default;
        failure = CharacterDerivedStatisticsCalculationFailure.None;
        if (configuration == null)
        {
            failure = CharacterDerivedStatisticsCalculationFailure.MissingConfiguration;
            return false;
        }

        if (!TryCalculateMaximum(
                configuration.BaseMaximumHealth,
                configuration.MaximumHealthPerVitality,
                attributes.Vitality,
                externalModifiers.MaximumHealthModifier,
                gemEffects.MaxHealthBonus,
                out int maximumHealth))
        {
            failure = CharacterDerivedStatisticsCalculationFailure.MaximumHealthOverflow;
            return false;
        }

        if (!TryCalculateMaximum(
                configuration.BaseMaximumStamina,
                configuration.MaximumStaminaPerResistance,
                attributes.Resistance,
                externalModifiers.MaximumStaminaModifier,
                gemEffects.MaxStaminaBonus,
                out int maximumStamina))
        {
            failure = CharacterDerivedStatisticsCalculationFailure.MaximumStaminaOverflow;
            return false;
        }

        if (!TryCalculateMaximum(
                configuration.BaseMaximumMana,
                0,
                0,
                externalModifiers.MaximumManaModifier,
                gemEffects.MaxManaBonus,
                out int maximumMana))
        {
            failure = CharacterDerivedStatisticsCalculationFailure.MaximumManaOverflow;
            return false;
        }

        long uncappedAdditionalLootChance =
            (long)attributes.Luck * configuration.AdditionalLootChanceBasisPointsPerLuck;
        int additionalLootChanceBasisPoints = (int)Math.Min(
            uncappedAdditionalLootChance,
            configuration.MaximumAdditionalLootChanceBasisPoints);

        statistics = new CharacterDerivedStatistics(
            maximumHealth,
            maximumStamina,
            maximumMana,
            additionalLootChanceBasisPoints);
        return true;
    }

    /// <summary>
    /// Applies a percentage term to a maximum that holds every flat bonus and is still unrounded
    /// (see <see cref="CalculateMaximumHealthBeforeRounding"/>), then floors, so the single rounding comes last
    /// (Doc 25 section 8, 08 sections 5 to 7: base plus flat, times <c>1 + sum of percentage bonuses</c>, floor). The only
    /// percentage term today is the Chaos Coin (-20% maximum Health, <paramref name="multiplier"/> 0.8), which the avatar
    /// applies on top of the cached derived maximum because that passive changes without any revision. A negative or
    /// non-numeric multiplier yields zero.
    /// </summary>
    public static float ApplyMaximumMultiplier(float maximum, float multiplier)
    {
        if (float.IsNaN(multiplier) || multiplier < 0f)
        {
            return 0f;
        }

        return MathF.Floor(maximum * multiplier);
    }

    /// <summary>
    /// Maximum Health with the base derived from Vitality plus every flat bonus (equipment and gems) and no rounding yet:
    /// the value <see cref="ApplyMaximumMultiplier"/> multiplies. Its floor is <see cref="CharacterDerivedStatistics.MaximumHealth"/>.
    /// Returns false when the configuration is missing or the sum is not representable.
    /// </summary>
    public static bool TryCalculateMaximumHealthBeforeRounding(
        in CharacterAttributeState attributes,
        CharacterDerivedStatisticsConfiguration configuration,
        in EquipmentStatisticsModifiers externalModifiers,
        in GemEffectTotals gemEffects,
        out float maximumHealthBeforeRounding)
    {
        maximumHealthBeforeRounding = 0f;
        if (configuration == null)
        {
            return false;
        }

        double sum = SumFlat(
            configuration.BaseMaximumHealth,
            configuration.MaximumHealthPerVitality,
            attributes.Vitality,
            externalModifiers.MaximumHealthModifier,
            gemEffects.MaxHealthBonus);
        if (double.IsNaN(sum) || sum > int.MaxValue)
        {
            return false;
        }

        maximumHealthBeforeRounding = (float)sum;
        return true;
    }

    /// <summary>
    /// Base derived from the attribute, plus every flat bonus (equipment and gems), floored. The percentage step between the
    /// flat sum and the floor has no source at this layer (see <see cref="ApplyMaximumMultiplier"/>), so it is the identity.
    /// </summary>
    private static bool TryCalculateMaximum(
        int baseValue,
        int valuePerAttribute,
        int attribute,
        int externalModifier,
        float gemFlatBonus,
        out int result)
    {
        double candidate = Math.Floor(SumFlat(baseValue, valuePerAttribute, attribute, externalModifier, gemFlatBonus));
        if (double.IsNaN(candidate) || candidate > int.MaxValue)
        {
            result = 0;
            return false;
        }

        result = (int)candidate;
        return true;
    }

    private static double SumFlat(
        int baseValue,
        int valuePerAttribute,
        int attribute,
        int externalModifier,
        float gemFlatBonus) =>
        baseValue + (double)valuePerAttribute * attribute + externalModifier + gemFlatBonus;
}
