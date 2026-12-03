/// <summary>
/// Effect category of a socketable gem (Doc 25 sections 6 and 9): Ofensivo, Defensivo or Utilidad. It decides
/// which equipment pieces accept the gem, see <see cref="GemSocketCompatibilityRules"/>. Elemental gems have none.
/// </summary>
public enum GemEffectCategory
{
    Offensive = 0,
    Defensive = 1,
    Utility = 2
}
