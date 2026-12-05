/// <summary>
/// Element of an equipment imbuing (Doc 25 section 10). Values are persisted by token, never by number, but they reuse the elemental
/// <see cref="GemType"/> values so that the element of a consumed gem maps without a table; <see cref="None"/> is the absent value.
/// The wire tokens are the elemental gem type tokens (<c>FIRE</c>, <c>ICE</c>, <c>LIGHTNING</c>, <c>TOXIC</c>), see <see cref="GemImbuingRules"/>.
/// </summary>
public enum ImbueElement
{
    None = 0,
    Fire = (int)GemType.Fire,
    Ice = (int)GemType.Ice,
    Lightning = (int)GemType.Lightning,
    Toxic = (int)GemType.Toxic
}
