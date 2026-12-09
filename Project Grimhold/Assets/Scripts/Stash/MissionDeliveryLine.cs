/// <summary>
/// One line of the units a mission claim delivers (FIX-104 I3): exactly the units the mission engine selects from the Loadout, with
/// their exact provenance key (<see cref="ItemProvenance"/> local tokens). The backend consumes them in the same write as the claim.
/// </summary>
public readonly struct MissionDeliveryLine
{
    public LootId LootId { get; }
    public int Amount { get; }
    public string Origin { get; }
    public string ExpeditionId { get; }

    public MissionDeliveryLine(LootId lootId, int amount, string origin, string expeditionId)
    {
        LootId = lootId;
        Amount = amount;
        Origin = origin ?? string.Empty;
        ExpeditionId = expeditionId ?? string.Empty;
    }

    /// <summary>Stable text of the line; identical deliveries have identical signatures (the transaction id is keyed by it).</summary>
    public override string ToString() => $"{LootId.Value}:{Amount}:{Origin}:{ExpeditionId}";
}
