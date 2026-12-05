#if UNITY_EDITOR || DEVELOPMENT_BUILD
/// <summary>
/// Pure damage accumulator for the training dummy. Holds no Unity or Fusion state.
/// </summary>
public sealed class DummyDamageLog
{
    /// <summary>Total of the last hit, elemental part included.</summary>
    public float LastDamage { get; private set; }
    public float TotalDamage { get; private set; }

    /// <summary>The elemental part of the last hit (part of <see cref="LastDamage"/>, not added to it); zero for a hit without one.</summary>
    public float LastElementalDamage { get; private set; }
    public float TotalElementalDamage { get; private set; }
    public int HitCount { get; private set; }

    /// <summary>
    /// Records one hit of <paramref name="amount"/> in total, of which <paramref name="elementalPart"/> came from an imbued weapon
    /// (never more than the amount). Non-positive and non-finite amounts are ignored.
    /// </summary>
    public void Record(float amount, float elementalPart = 0f)
    {
        if (!(amount > 0f) || float.IsInfinity(amount))
        {
            return;
        }

        float elemental = elementalPart > 0f && !float.IsInfinity(elementalPart) ? System.Math.Min(elementalPart, amount) : 0f;
        LastDamage = amount;
        TotalDamage += amount;
        LastElementalDamage = elemental;
        TotalElementalDamage += elemental;
        HitCount++;
    }

    public void Reset()
    {
        LastDamage = 0f;
        TotalDamage = 0f;
        LastElementalDamage = 0f;
        TotalElementalDamage = 0f;
        HitCount = 0;
    }
}
#endif
