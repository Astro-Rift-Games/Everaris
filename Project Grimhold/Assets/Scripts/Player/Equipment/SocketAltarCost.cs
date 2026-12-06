/// <summary>
/// The cost row of one socket ordinal (Doc 25 section 7): the materials, or the minimum instance value of a sacrificed piece.
/// <see cref="IsResolved"/> is false for the default value, which stands for "no row" (the unlock was rejected before a row applied).
/// </summary>
public readonly struct SocketAltarCost
{
    /// <summary>1-based ordinal of the socket being unlocked: the current socket count plus one. Zero when unresolved.</summary>
    public readonly int Ordinal;
    public readonly int FragmentQuantity;
    public readonly int AttunementGemQuantity;
    public readonly int MinimumSacrificeValue;

    public bool IsResolved => Ordinal > 0;

    public SocketAltarCost(int ordinal, int fragmentQuantity, int attunementGemQuantity, int minimumSacrificeValue)
    {
        Ordinal = ordinal;
        FragmentQuantity = fragmentQuantity;
        AttunementGemQuantity = attunementGemQuantity;
        MinimumSacrificeValue = minimumSacrificeValue;
    }
}
