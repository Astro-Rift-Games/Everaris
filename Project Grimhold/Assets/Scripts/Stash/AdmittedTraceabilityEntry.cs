using System;
using System.Collections.Generic;
using Grimhold.Backend;

/// <summary>
/// Schema 8 per-unit traceability carried into a Raid inside the verified admission ticket.
/// Host-side only, never networked: covers stackable <see cref="Lots"/>, equipment or loose gem
/// <see cref="UnitTraceability"/>, installed socket <see cref="GemTraceabilities"/>, and
/// optional prepared-equipment slot affinity.
/// </summary>
public readonly struct AdmittedTraceabilityEntry
{
    private readonly LootTraceabilityLot[] _lots;
    private readonly LootTraceability[] _gemTraceabilities;

    public LootId LootId { get; }
    public IReadOnlyList<LootTraceabilityLot> Lots => _lots ?? Array.Empty<LootTraceabilityLot>();
    public LootTraceability? UnitTraceability { get; }
    public IReadOnlyList<LootTraceability> GemTraceabilities =>
        _gemTraceabilities ?? Array.Empty<LootTraceability>();
    public EquipmentSlot? PreparedSlot { get; }

    public bool HasLots => _lots != null && _lots.Length > 0;
    public bool IsValid => LootId.IsValid && (HasLots || UnitTraceability.HasValue || (_gemTraceabilities != null && _gemTraceabilities.Length > 0));

    public AdmittedTraceabilityEntry(
        LootId lootId,
        IReadOnlyList<LootTraceabilityLot> lots = null,
        LootTraceability? unitTraceability = null,
        IReadOnlyList<LootTraceability> gemTraceabilities = null,
        EquipmentSlot? preparedSlot = null)
    {
        LootId = lootId;
        PreparedSlot = preparedSlot;
        UnitTraceability = unitTraceability.HasValue && unitTraceability.Value.IsValidWire
            ? unitTraceability
            : null;

        if (lots != null && lots.Count > 0)
        {
            var lotCopy = new LootTraceabilityLot[lots.Count];
            for (int i = 0; i < lots.Count; i++) lotCopy[i] = lots[i];
            _lots = LootTraceabilityLotRules.Coalesce(lotCopy);
        }
        else
        {
            _lots = null;
        }

        if (gemTraceabilities != null && gemTraceabilities.Count > 0)
        {
            var gemCopy = new LootTraceability[gemTraceabilities.Count];
            for (int i = 0; i < gemTraceabilities.Count; i++) gemCopy[i] = gemTraceabilities[i];
            _gemTraceabilities = gemCopy;
        }
        else
        {
            _gemTraceabilities = null;
        }
    }

    public AdmittedTraceabilityEntry WithLootId(LootId lootId) =>
        new(lootId, _lots, UnitTraceability, _gemTraceabilities, PreparedSlot);

    public static AdmittedTraceabilityEntry[] FromReservation(
        IReadOnlyList<StashItem> items,
        in PreparedEquipmentLoadout preparedEquipment)
    {
        var list = new List<AdmittedTraceabilityEntry>();
        if (items != null)
        {
            var ordered = new List<StashItem>(items);
            ordered.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            for (int i = 0; i < ordered.Count; i++)
            {
                StashItem item = ordered[i];
                if (!item.IsValid) continue;

                if (item.Instance != null)
                {
                    LootTraceability[] gemTraces = ExtractGemTraceabilities(item.Instance);
                    if (item.Instance.Traceability.IsPresent || gemTraces != null)
                    {
                        list.Add(new AdmittedTraceabilityEntry(
                            item.LootId,
                            unitTraceability: item.Instance.Traceability.IsValidWire ? item.Instance.Traceability : null,
                            gemTraceabilities: gemTraces));
                    }
                    continue;
                }

                if (item.GemInstance.IsPresent)
                {
                    LootTraceability gemTrace = item.GemInstance.Traceability.IsValidWire
                        ? item.GemInstance.Traceability
                        : LootTraceability.CreateTown(string.Empty).MarkFirstExtraction(string.Empty, string.Empty);
                    list.Add(new AdmittedTraceabilityEntry(item.LootId, unitTraceability: gemTrace));
                    continue;
                }

                IReadOnlyList<LootTraceabilityLot> effectiveLots = item.GetEffectiveLots();
                if (effectiveLots != null && effectiveLots.Count > 0)
                {
                    list.Add(new AdmittedTraceabilityEntry(item.LootId, lots: effectiveLots));
                }
            }
        }

        foreach (EquipmentSlot slot in EquipmentSlotRules.AllSlots)
        {
            LootId eqId = preparedEquipment.Get(slot);
            EquipmentInstance eqInstance = preparedEquipment.GetInstance(slot);
            if (!eqId.IsValid || eqInstance == null) continue;
            LootTraceability[] gemTraces = ExtractGemTraceabilities(eqInstance);
            if (!eqInstance.Traceability.IsPresent && gemTraces == null) continue;
            list.Add(new AdmittedTraceabilityEntry(
                eqId,
                unitTraceability: eqInstance.Traceability.IsValidWire ? eqInstance.Traceability : null,
                gemTraceabilities: gemTraces,
                preparedSlot: slot));
        }

        return list.ToArray();
    }

    internal static LootTraceability[] ExtractGemTraceabilities(EquipmentInstance instance)
    {
        if (instance == null) return null;
        int socketCount = instance.Modifiers.HasValue
            ? instance.Modifiers.Value.GemSocketCount
            : instance.GemSockets.Count;
        if (socketCount <= 0) return null;

        LootTraceability[] result = null;
        for (int i = 0; i < socketCount; i++)
        {
            if (!instance.TryGetGemSocket(i, out WeaponGemSocket socket) || !socket.IsOccupied) continue;
            LootTraceability trace = socket.Instance.IsPresent && socket.Instance.Traceability.IsValidWire
                ? socket.Instance.Traceability
                : socket.TryGetTraceability(out LootTraceability idFree) ? idFree : default;
            if (!trace.IsValidWire) continue;
            result ??= new LootTraceability[socketCount];
            result[i] = trace;
        }
        return result;
    }
}
