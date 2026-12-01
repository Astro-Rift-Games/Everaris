/// <summary>
/// Gem type (Doc 25 section 2). Values are serialized into GemDefinition assets and must stay stable;
/// the family of a type is derived by <see cref="GemCatalogRules.GetFamily"/>, never stored.
/// </summary>
public enum GemType
{
    None = 0,

    // Conventional (9)
    Swiftness = 1,
    Fortitude = 2,
    PhysicalProtection = 3,
    MagicProtection = 4,
    Guardian = 5,
    Energy = 6,
    Mana = 7,
    Agility = 8,
    Focus = 9,

    // Elemental (4): consumed for imbuement, never socketed.
    Fire = 20,
    Ice = 21,
    Lightning = 22,
    Toxic = 23,

    // Special (3): only the Gem size exists.
    Stability = 30,
    Healing = 31,
    Recovery = 32
}
