using System;

/// <summary>
/// Immutable, ordinal-comparable identifier for a narrative mission chain.
/// </summary>
public readonly struct NarrativeChainId : IEquatable<NarrativeChainId>
{
    public string Value { get; }

    public bool IsValid => !string.IsNullOrWhiteSpace(Value);

    public NarrativeChainId(string value)
    {
        Value = value?.Trim();
    }

    public bool Equals(NarrativeChainId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object obj) => obj is NarrativeChainId other && Equals(other);

    public override int GetHashCode() => Value != null ? StringComparer.Ordinal.GetHashCode(Value) : 0;

    public override string ToString() => Value ?? string.Empty;

    public static bool operator ==(NarrativeChainId left, NarrativeChainId right) => left.Equals(right);

    public static bool operator !=(NarrativeChainId left, NarrativeChainId right) => !left.Equals(right);
}
