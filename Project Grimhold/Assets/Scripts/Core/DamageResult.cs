/// <summary>
/// Contiene el resultado tras procesar o aplicar una solicitud de daño.
/// </summary>
public readonly struct DamageResult
{
    public EntityId TargetId { get; }
    public bool IsApplied { get; }

    /// <summary>
    /// Health the hit actually took: the mitigated base part plus the elemental part (<see cref="ElementalDamage"/>), after every
    /// clamp. Combat credit, feedback and the fatal flag all read this total.
    /// </summary>
    public float AppliedDamage { get; }
    public float RemainingHealth { get; }
    public bool IsFatal { get; }
    public DamageFailureReason FailureReason { get; }

    /// <summary>
    /// The part of <see cref="AppliedDamage"/> that came from the elemental component of an imbued weapon hit (TASK-348); zero for
    /// every other hit and for a hit that applied nothing.
    /// </summary>
    public float ElementalDamage { get; }

    public DamageResult(
        EntityId targetId,
        bool isApplied,
        float appliedDamage,
        float remainingHealth,
        bool isFatal,
        DamageFailureReason failureReason,
        float elementalDamage = 0f)
    {
        TargetId = targetId;
        IsApplied = isApplied;
        AppliedDamage = appliedDamage;
        RemainingHealth = remainingHealth;
        IsFatal = isFatal;
        FailureReason = failureReason;
        ElementalDamage = elementalDamage > 0f && !float.IsInfinity(elementalDamage) ? elementalDamage : 0f;
    }

    /// <summary>The same result carrying <paramref name="elementalDamage"/> as the elemental part of its applied damage.</summary>
    public DamageResult WithElementalDamage(float elementalDamage) =>
        new DamageResult(TargetId, IsApplied, AppliedDamage, RemainingHealth, IsFatal, FailureReason, elementalDamage);
}
