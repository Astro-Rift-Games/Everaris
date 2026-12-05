/// <summary>A gem operation of the Gemas tab (Doc 25 sections 5 and 11, TASK-347): Arcanist fusion and extraction, Blacksmith removal.</summary>
public enum MerchantGemOperation
{
    /// <summary>Arcanist: three gems of one type and size become one of the next size.</summary>
    Fusion = 0,
    /// <summary>Arcanist: recovers every installed gem and destroys the piece.</summary>
    Extraction = 1,
    /// <summary>Blacksmith: destroys every installed gem and keeps the piece.</summary>
    Removal = 2
}
