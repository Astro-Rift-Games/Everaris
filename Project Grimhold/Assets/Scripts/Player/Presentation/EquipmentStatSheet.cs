/// <summary>The effective numeric statistics of one piece, already resolved for its instance.</summary>
public sealed class EquipmentStatSheet
{
    private const int StatCount = (int)EquipmentStatId.Sockets + 1;
    private readonly float?[] _values = new float?[StatCount];

    public string Name { get; set; } = string.Empty;
    public LootCategory Category { get; set; }
    public bool IsTwoHanded { get; set; }
    public DamageType? DamageType { get; set; }

    public void Set(EquipmentStatId id, float value) => _values[(int)id] = value;
    public float? Get(EquipmentStatId id) => _values[(int)id];
}
