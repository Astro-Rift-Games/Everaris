using System;

/// <summary>
/// One contiguous quantity of identical-traceability units inside a stackable item (schema 8).
/// </summary>
public readonly struct LootTraceabilityLot : IEquatable<LootTraceabilityLot>
{
    public int Amount { get; }
    public LootTraceability Traceability { get; }

    public bool IsValid => Amount > 0 && Traceability.IsValidWire;

    public LootTraceabilityLot(int amount, LootTraceability traceability)
    {
        Amount = amount;
        Traceability = traceability;
    }

    public LootTraceabilityLot WithAmount(int amount) => new(amount, Traceability);

    public bool Equals(LootTraceabilityLot other) =>
        Amount == other.Amount && Traceability.Equals(other.Traceability);

    public override bool Equals(object obj) => obj is LootTraceabilityLot other && Equals(other);

    public override int GetHashCode() => (Amount * 397) ^ Traceability.GetHashCode();

    public static bool operator ==(LootTraceabilityLot left, LootTraceabilityLot right) => left.Equals(right);
    public static bool operator !=(LootTraceabilityLot left, LootTraceabilityLot right) => !left.Equals(right);
}
