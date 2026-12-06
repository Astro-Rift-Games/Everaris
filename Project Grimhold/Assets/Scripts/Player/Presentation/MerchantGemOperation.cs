/// <summary>
/// A gem operation of the Gemas tab (Doc 25 sections 5, 10 and 11): Arcanist fusion and extraction, Blacksmith removal (TASK-347)
/// and Blacksmith elemental imbuing (TASK-348). Values are append-only.
/// </summary>
public enum MerchantGemOperation
{
    /// <summary>Arcanist: three gems of one type and size become one of the next size.</summary>
    Fusion = 0,
    /// <summary>Arcanist: recovers every installed gem and destroys the piece.</summary>
    Extraction = 1,
    /// <summary>Blacksmith: destroys every installed gem and keeps the piece.</summary>
    Removal = 2,
    /// <summary>Blacksmith: consumes one elemental gem and Gold to imbue a weapon, shield or armor piece; the piece is kept.</summary>
    Imbuing = 3
}
