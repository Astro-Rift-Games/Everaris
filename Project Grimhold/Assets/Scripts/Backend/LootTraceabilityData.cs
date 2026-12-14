using System;

namespace Grimhold.Backend
{
    /// <summary>
    /// Wire representation of the 6 per-unit traceability fields (schema 8).
    /// Always serializes all 6 keys on the wire so strict backend validation accepts them verbatim.
    /// </summary>
    [Serializable]
    public sealed class LootTraceabilityData
    {
        public string origin = ItemProvenance.WireTown;
        public string acquisitionRunId = string.Empty;
        public string acquiredByPlayerId = string.Empty;
        public bool hasBeenExtracted;
        public string firstExtractionRunId = string.Empty;
        public string firstExtractedByPlayerId = string.Empty;

        public bool TryToTraceability(out LootTraceability traceability, out string error)
        {
            traceability = new LootTraceability(
                origin,
                acquisitionRunId,
                acquiredByPlayerId,
                hasBeenExtracted,
                firstExtractionRunId,
                firstExtractedByPlayerId);
            if (!traceability.IsValidWire)
            {
                traceability = default;
                error = "Invalid loot traceability block.";
                return false;
            }
            error = null;
            return true;
        }

        public static LootTraceabilityData FromTraceability(in LootTraceability traceability) => new()
        {
            origin = traceability.Origin,
            acquisitionRunId = traceability.AcquisitionRunId,
            acquiredByPlayerId = traceability.AcquiredByPlayerId,
            hasBeenExtracted = traceability.HasBeenExtracted,
            firstExtractionRunId = traceability.FirstExtractionRunId,
            firstExtractedByPlayerId = traceability.FirstExtractedByPlayerId
        };

        public static LootTraceabilityData FromTraceabilityOrNull(in LootTraceability traceability) =>
            traceability.IsPresent ? FromTraceability(traceability) : null;
    }
}
