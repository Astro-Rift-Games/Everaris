/// <summary>
/// Pure impact-resolution rules distinguishing integral impact rejections from valid impacts
/// whose effective damage is zero (Doc 18 §4.2, Doc 19 §7.1, US-98 / TASK-374).
/// </summary>
public static class DamageImpactRules
{
    /// <summary>
    /// Zero base damage is valid for impacts that carry secondary effects such as Knockback or
    /// Stun; negative or non-finite damage requests are always invalid.
    /// </summary>
    public static bool IsValidDamageAmount(float amount) =>
        !float.IsNaN(amount) && !float.IsInfinity(amount) && amount >= 0f;

    /// <summary>
    /// True when <paramref name="result"/> represents a valid, non-blocked impact eligible to
    /// trigger individually permitted secondary effects (such as Knockback or Stun), including when
    /// effective damage is zero because base damage was zero or mitigated/absorbed to zero.
    /// Integral rejections (Friendly Fire off, dead/unavailable target, self-damage, missing
    /// authority, invalid target, or negative/non-finite requested amount) always return false.
    /// </summary>
    public static bool IsValidImpactForSecondaryEffects(float requestedAmount, in DamageResult result)
    {
        if (result.TargetId.Value == 0 || !IsValidDamageAmount(requestedAmount))
        {
            return false;
        }

        if (result.IsApplied)
        {
            return true;
        }

        return requestedAmount == 0f && result.FailureReason == DamageFailureReason.InvalidAmount;
    }
}
