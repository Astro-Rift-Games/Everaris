/// <summary>How a Dungeon socket Altar unlock is paid (Doc 25 section 7).</summary>
public enum SocketAltarPaymentKind
{
    /// <summary>Rune Fragments and Attunement Gems taken from the backpack.</summary>
    Materials = 0,
    /// <summary>One backpack equipment piece, destroyed whole, worth at least the threshold of the ordinal.</summary>
    Sacrifice = 1
}
