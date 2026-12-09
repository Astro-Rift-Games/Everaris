/// <summary>One provenance group of the units of a single loot id in an extraction result (local tokens, <see cref="ItemProvenance"/>).</summary>
internal readonly struct ProvenanceStack
{
    internal ProvenanceStack(string origin, string expeditionId, int amount)
    {
        Origin = origin;
        ExpeditionId = expeditionId ?? string.Empty;
        Amount = amount;
    }

    internal string Origin { get; }
    internal string ExpeditionId { get; }
    internal int Amount { get; }
}
