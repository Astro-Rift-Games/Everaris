/// <summary>
/// Contiene el resultado tras procesar o aplicar una solicitud de daño.
/// </summary>
public readonly struct DamageResult
{
    public EntityId TargetId { get; }
    public bool IsApplied { get; }

    /// <summary>
    /// Health the hit actually took, after every mitigation and clamp. For an imbued weapon hit this is the whole adjusted hit
    /// (TASK-367): there is no separate elemental part. Combat credit, feedback and the fatal flag all read this value.
    /// </summary>
    public float AppliedDamage { get; }
    public float RemainingHealth { get; }
    public bool IsFatal { get; }
    public DamageFailureReason FailureReason { get; }

    public DamageResult(
        EntityId targetId,
        bool isApplied,
        float appliedDamage,
        float remainingHealth,
        bool isFatal,
        DamageFailureReason failureReason)
    {
        TargetId = targetId;
        IsApplied = isApplied;
        AppliedDamage = appliedDamage;
        RemainingHealth = remainingHealth;
        IsFatal = isFatal;
        FailureReason = failureReason;
    }
}
