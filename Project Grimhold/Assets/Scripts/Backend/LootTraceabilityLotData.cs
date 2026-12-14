using System;
using System.Collections.Generic;

namespace Grimhold.Backend
{
    /// <summary>Wire representation of one stackable lot (<c>amount</c> + 6 traceability fields, schema 8).</summary>
    [Serializable]
    public sealed class LootTraceabilityLotData
    {
        public int amount;
        public string origin = ItemProvenance.WireTown;
        public string acquisitionRunId = string.Empty;
        public string acquiredByPlayerId = string.Empty;
        public bool hasBeenExtracted;
        public string firstExtractionRunId = string.Empty;
        public string firstExtractedByPlayerId = string.Empty;

        public bool TryToLot(out LootTraceabilityLot lot, out string error)
        {
            lot = default;
            if (amount < 1)
            {
                error = "A traceability lot must have a positive amount.";
                return false;
            }
            var trace = new LootTraceability(
                origin,
                acquisitionRunId,
                acquiredByPlayerId,
                hasBeenExtracted,
                firstExtractionRunId,
                firstExtractedByPlayerId);
            if (!trace.IsValidWire)
            {
                error = "Traceability lot contains invalid fields.";
                return false;
            }
            lot = new LootTraceabilityLot(amount, trace);
            error = null;
            return true;
        }

        public static LootTraceabilityLotData FromLot(in LootTraceabilityLot lot) => new()
        {
            amount = lot.Amount,
            origin = lot.Traceability.Origin,
            acquisitionRunId = lot.Traceability.AcquisitionRunId,
            acquiredByPlayerId = lot.Traceability.AcquiredByPlayerId,
            hasBeenExtracted = lot.Traceability.HasBeenExtracted,
            firstExtractionRunId = lot.Traceability.FirstExtractionRunId,
            firstExtractedByPlayerId = lot.Traceability.FirstExtractedByPlayerId
        };

        public static LootTraceabilityLotData[] FromLots(IReadOnlyList<LootTraceabilityLot> lots)
        {
            if (lots == null || lots.Count == 0) return null;
            var array = new LootTraceabilityLotData[lots.Count];
            for (int i = 0; i < lots.Count; i++) array[i] = FromLot(lots[i]);
            return array;
        }

        public static bool TryToLots(LootTraceabilityLotData[] data, int expectedAmount, out LootTraceabilityLot[] lots, out string error)
        {
            lots = null;
            error = null;
            if (data == null || data.Length == 0)
            {
                error = "Stackable item requires at least one traceability lot.";
                return false;
            }
            var parsed = new LootTraceabilityLot[data.Length];
            long total = 0;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == null)
                {
                    error = "Null traceability lot.";
                    return false;
                }
                if (!data[i].TryToLot(out parsed[i], out error))
                {
                    return false;
                }
                total += parsed[i].Amount;
                if (total > int.MaxValue)
                {
                    error = "Traceability lot quantity overflow.";
                    return false;
                }
            }
            if (total != expectedAmount)
            {
                error = "Traceability lots total must match item amount.";
                return false;
            }
            lots = parsed;
            error = null;
            return true;
        }
    }
}
