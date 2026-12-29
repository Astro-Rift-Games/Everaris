/// <summary>
/// Immutable authoritative contribution to one player's individual extraction quota.
/// The simulation tick is metadata and is never used as a deduplication key.
/// </summary>
public readonly struct ExtractionProgressContribution
{
    public const long DecimalScale = 10000L;

    public ExtractionProgressSourceType SourceType { get; }
    public EntityId SourceId { get; }
    public long Amount { get; }
    public long AmountTenThousandths { get; }
    public int SimulationTick { get; }

    public ExtractionProgressContribution(
        ExtractionProgressSourceType sourceType,
        EntityId sourceId,
        long amount,
        int simulationTick)
        : this(sourceType, sourceId, amount, ToScaledTenThousandthsSaturating(amount), simulationTick)
    {
    }

    public static long ToScaledTenThousandthsSaturating(long wholeAmount)
    {
        if (wholeAmount <= 0L)
        {
            return 0L;
        }

        return wholeAmount > long.MaxValue / DecimalScale
            ? long.MaxValue
            : wholeAmount * DecimalScale;
    }

    private ExtractionProgressContribution(
        ExtractionProgressSourceType sourceType,
        EntityId sourceId,
        long amount,
        long amountTenThousandths,
        int simulationTick)
    {
        SourceType = sourceType;
        SourceId = sourceId;
        Amount = amount;
        AmountTenThousandths = amountTenThousandths;
        SimulationTick = simulationTick;
    }

    public static ExtractionProgressContribution FromExact(
        ExtractionProgressSourceType sourceType,
        EntityId sourceId,
        float exactAmount,
        int simulationTick)
    {
        if (!float.IsFinite(exactAmount) || exactAmount <= 0f)
        {
            return new ExtractionProgressContribution(sourceType, sourceId, 0L, 0L, simulationTick);
        }

        long scaled = (long)System.Math.Round((double)exactAmount * DecimalScale, System.MidpointRounding.AwayFromZero);
        long whole = scaled / DecimalScale;
        return new ExtractionProgressContribution(sourceType, sourceId, whole, scaled, simulationTick);
    }
}
