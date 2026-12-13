/// <summary>
/// Pure decision rules for the Charge (Embestida) Stun. Secondary effects follow any impact that passed the
/// resolver's integral checks: zero base damage or damage mitigated to zero still stuns when valid, whereas
/// negative requests or resolver rejections (friendly fire, immune or unavailable target, dead target, invalid
/// target) never stun (Doc 11 §14.1, Doc 18 §4.2).
/// </summary>
internal static class ChargeStunRules
{
    /// <summary>True when the resolver committed a positive amount of damage on the target.</summary>
    public static bool IsEffectiveDamage(in DamageResult result) => result.IsApplied && result.AppliedDamage > 0f;

    /// <summary>
    /// True when a configured Stun must be applied to the target after <paramref name="impact"/>: the duration is
    /// enabled and finite, the target survived, and the impact was not rejected by integral checks.
    /// </summary>
    public static bool ShouldApplyStun(float stunSeconds, in DamageResult impact, bool targetIsAlive) =>
        ShouldApplyStun(stunSeconds, impact.IsApplied ? impact.AppliedDamage : -1f, in impact, targetIsAlive);

    /// <summary>
    /// Overload taking <paramref name="requestedDamage"/> so zero-damage push/stun impacts
    /// (<see cref="DamageFailureReason.InvalidAmount"/> when <paramref name="requestedDamage"/> is 0) authorize
    /// Stun while negative requests and integral resolver rejections remain blocked.
    /// </summary>
    public static bool ShouldApplyStun(float stunSeconds, float requestedDamage, in DamageResult impact, bool targetIsAlive) =>
        stunSeconds > 0f && !float.IsInfinity(stunSeconds) && targetIsAlive &&
        DamageImpactRules.IsValidImpactForSecondaryEffects(requestedDamage, in impact);
}
