/// <summary>
/// What the Altar panel reads of the local player's equipped pieces (TASK-349 T4): the existing equipped-unit reader plus a revision
/// that changes whenever an equipped piece or its record changes (the Altar bumps it when it rewrites an equipped record).
/// </summary>
public interface ISocketAltarEquipment : IEquippedUnitSource
{
    int Revision { get; }
}
