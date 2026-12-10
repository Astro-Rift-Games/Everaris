/// <summary>
/// What a socketing rejection needs to explain itself: the piece kind and how many sockets it has unlocked, whether it is a magic weapon
/// (who unlocks it) and the effect category of the gem (which pieces it fits). Plain values read from the rules; the default has no
/// piece, so the message falls back to its generic words.
/// </summary>
public readonly struct GemInstallFailureContext
{
    public bool HasPiece { get; }
    public GemSocketPieceKind Kind { get; }
    public bool IsMagicalWeapon { get; }
    public int UnlockedSockets { get; }
    public GemEffectCategory? Category { get; }

    /// <summary>The same piece without the gem category: a rejection that the local rules did not predict is not explained by the matrix.</summary>
    public GemInstallFailureContext WithoutCategory() => HasPiece ? new GemInstallFailureContext(Kind, IsMagicalWeapon, UnlockedSockets, null) : this;

    public GemInstallFailureContext(GemSocketPieceKind kind, bool isMagicalWeapon, int unlockedSockets, GemEffectCategory? category)
    {
        HasPiece = true;
        Kind = kind;
        IsMagicalWeapon = isMagicalWeapon;
        UnlockedSockets = unlockedSockets;
        Category = category;
    }
}
