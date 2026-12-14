using System;
using System.Collections.Generic;

/// <summary>
/// Pure FIFO lot coalescing, merging, Doc 07 §6 priority selection, and Option A legacy helpers.
/// Matches <c>backend/src/services/LootTraceability.js</c> 1-for-1.
/// </summary>
public static class LootTraceabilityLotRules
{
    /// <summary>Doc 07 §6 tier: 0 = already extracted, 1 = Town unextracted, 2 = Dungeon unextracted.</summary>
    public static int PriorityTier(in LootTraceability trace)
    {
        if (trace.HasBeenExtracted) return 0;
        return string.Equals(trace.Origin, ItemProvenance.WireTown, StringComparison.Ordinal) ? 1 : 2;
    }

    public static bool IsValidLots(IReadOnlyList<LootTraceabilityLot> lots, int expectedAmount)
    {
        if (lots == null || lots.Count == 0) return false;
        long total = 0;
        for (int i = 0; i < lots.Count; i++)
        {
            if (!lots[i].IsValid) return false;
            total += lots[i].Amount;
            if (total > int.MaxValue) return false;
        }
        return total == expectedAmount;
    }

    public static int TotalAmount(IReadOnlyList<LootTraceabilityLot> lots)
    {
        if (lots == null) return 0;
        long total = 0;
        for (int i = 0; i < lots.Count; i++)
        {
            if (lots[i].Amount > 0) total += lots[i].Amount;
        }
        return total > int.MaxValue ? int.MaxValue : (int)total;
    }

    public static bool LotsEqual(IReadOnlyList<LootTraceabilityLot> a, IReadOnlyList<LootTraceabilityLot> b)
    {
        int countA = a?.Count ?? 0;
        int countB = b?.Count ?? 0;
        if (countA != countB) return false;
        for (int i = 0; i < countA; i++)
        {
            if (!a[i].Equals(b[i])) return false;
        }
        return true;
    }

    /// <summary>Coalesces lots sharing identical 6-field traceability in first-seen FIFO order.</summary>
    public static LootTraceabilityLot[] Coalesce(IReadOnlyList<LootTraceabilityLot> lots)
    {
        if (lots == null || lots.Count == 0) return Array.Empty<LootTraceabilityLot>();

        var result = new List<LootTraceabilityLot>(lots.Count);
        var indexByTrace = new Dictionary<LootTraceability, int>(lots.Count);

        for (int i = 0; i < lots.Count; i++)
        {
            LootTraceabilityLot lot = lots[i];
            if (lot.Amount <= 0) continue;
            if (indexByTrace.TryGetValue(lot.Traceability, out int existingIndex))
            {
                LootTraceabilityLot existing = result[existingIndex];
                if (existing.Amount > int.MaxValue - lot.Amount)
                {
                    throw new OverflowException("Traceability lot quantity overflow.");
                }
                result[existingIndex] = existing.WithAmount(existing.Amount + lot.Amount);
            }
            else
            {
                indexByTrace.Add(lot.Traceability, result.Count);
                result.Add(lot);
            }
        }

        return result.ToArray();
    }

    public static LootTraceabilityLot[] Merge(IReadOnlyList<LootTraceabilityLot> targetLots, IReadOnlyList<LootTraceabilityLot> incomingLots)
    {
        int count = (targetLots?.Count ?? 0) + (incomingLots?.Count ?? 0);
        if (count == 0) return Array.Empty<LootTraceabilityLot>();

        var combined = new List<LootTraceabilityLot>(count);
        if (targetLots != null)
        {
            for (int i = 0; i < targetLots.Count; i++) combined.Add(targetLots[i]);
        }
        if (incomingLots != null)
        {
            for (int i = 0; i < incomingLots.Count; i++) combined.Add(incomingLots[i]);
        }
        return Coalesce(combined);
    }

    public static bool TryTakeByPriority(
        IReadOnlyList<LootTraceabilityLot> lots,
        int amount,
        out LootTraceabilityLot[] taken,
        out LootTraceabilityLot[] remaining)
    {
        taken = Array.Empty<LootTraceabilityLot>();
        remaining = Array.Empty<LootTraceabilityLot>();
        if (amount < 0) return false;
        if (amount == 0)
        {
            remaining = CoalesceCopyPositive(lots);
            return true;
        }
        if (lots == null || TotalAmount(lots) < amount) return false;

        var working = new LootTraceabilityLot[lots.Count];
        for (int i = 0; i < lots.Count; i++) working[i] = lots[i];

        var takenList = new List<LootTraceabilityLot>(lots.Count);
        int remainingToTake = amount;

        for (int tier = 0; tier <= 2 && remainingToTake > 0; tier++)
        {
            for (int i = 0; i < working.Length && remainingToTake > 0; i++)
            {
                if (working[i].Amount <= 0 || PriorityTier(working[i].Traceability) != tier) continue;
                int take = Math.Min(working[i].Amount, remainingToTake);
                working[i] = working[i].WithAmount(working[i].Amount - take);
                remainingToTake -= take;
                takenList.Add(new LootTraceabilityLot(take, working[i].Traceability));
            }
        }

        taken = Coalesce(takenList);
        remaining = CoalesceCopyPositive(working);
        return remainingToTake == 0;
    }

    public static bool TryTakeMatching(
        IReadOnlyList<LootTraceabilityLot> lots,
        Func<LootTraceabilityLot, bool> predicate,
        int amount,
        out LootTraceabilityLot[] taken,
        out LootTraceabilityLot[] remaining)
    {
        taken = Array.Empty<LootTraceabilityLot>();
        remaining = CoalesceCopyPositive(lots);
        if (amount < 0 || predicate == null) return false;
        if (amount == 0) return true;
        if (lots == null || lots.Count == 0) return false;

        var working = new LootTraceabilityLot[lots.Count];
        for (int i = 0; i < lots.Count; i++) working[i] = lots[i];

        var takenList = new List<LootTraceabilityLot>(lots.Count);
        int remainingToTake = amount;

        for (int i = 0; i < working.Length && remainingToTake > 0; i++)
        {
            if (working[i].Amount <= 0 || !predicate(working[i])) continue;
            int take = Math.Min(working[i].Amount, remainingToTake);
            working[i] = working[i].WithAmount(working[i].Amount - take);
            remainingToTake -= take;
            takenList.Add(new LootTraceabilityLot(take, working[i].Traceability));
        }

        taken = Coalesce(takenList);
        remaining = CoalesceCopyPositive(working);
        return remainingToTake == 0;
    }

    public static LootTraceabilityLot[] LegacyFromV7Provenance(int amount, string origin, string expeditionId)
    {
        if (amount <= 0) return Array.Empty<LootTraceabilityLot>();
        return new[] { new LootTraceabilityLot(amount, LootTraceability.LegacyFromV7(origin, expeditionId)) };
    }

    private static LootTraceabilityLot[] CoalesceCopyPositive(IReadOnlyList<LootTraceabilityLot> lots)
    {
        if (lots == null || lots.Count == 0) return Array.Empty<LootTraceabilityLot>();
        var list = new List<LootTraceabilityLot>(lots.Count);
        for (int i = 0; i < lots.Count; i++)
        {
            if (lots[i].Amount > 0) list.Add(lots[i]);
        }
        return list.ToArray();
    }
}
