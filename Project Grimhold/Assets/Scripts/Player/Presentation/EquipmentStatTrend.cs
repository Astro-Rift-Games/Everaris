public enum EquipmentStatTrend : byte
{
    /// <summary>Only one piece has the statistic and its absence does not mean zero.</summary>
    NotComparable = 0,
    Equal = 1,
    Better = 2,
    Worse = 3,
    /// <summary>The number changes but the pieces deal different damage types.</summary>
    Different = 4
}
