/// <summary>
/// The elemental resistances of one character, one per element (TASK-348 S4, TASK-363 S4). The default value has none. Each imbued
/// defensive piece stacks <see cref="GemImbuingRules.DefensiveImbueResistance"/> on the resistance of its element with
/// <see cref="ElementalResistanceRules"/>, so n pieces of one element give 1 - 0.85^n; the cap applies when a value is read, so
/// adding a piece never loses what the cap hid.
/// </summary>
public struct ElementalResistanceSet
{
    private float _fire;
    private float _ice;
    private float _lightning;
    private float _toxic;

    /// <summary>Stacks <paramref name="fraction"/> on the resistance of <paramref name="element"/>; no element ignores it.</summary>
    public void Add(ImbueElement element, float fraction)
    {
        switch (element)
        {
            case ImbueElement.Fire: _fire = ElementalResistanceRules.Stack(_fire, fraction); break;
            case ImbueElement.Ice: _ice = ElementalResistanceRules.Stack(_ice, fraction); break;
            case ImbueElement.Lightning: _lightning = ElementalResistanceRules.Stack(_lightning, fraction); break;
            case ImbueElement.Toxic: _toxic = ElementalResistanceRules.Stack(_toxic, fraction); break;
        }
    }

    /// <summary>Stacks the fixed resistance of an imbued defensive piece (a shield or an armor piece); an absent or invalid imbuing adds nothing.</summary>
    public void Add(in EquipmentImbue imbue)
    {
        if (imbue.IsPresent && imbue.TryValidate(out _))
        {
            Add(imbue.Element, GemImbuingRules.DefensiveImbueResistance);
        }
    }

    /// <summary>The capped resistance to <paramref name="element"/>; zero for no element.</summary>
    public readonly float Get(ImbueElement element) => ElementalResistanceRules.Cap(element switch
    {
        ImbueElement.Fire => _fire,
        ImbueElement.Ice => _ice,
        ImbueElement.Lightning => _lightning,
        ImbueElement.Toxic => _toxic,
        _ => 0f
    });
}
