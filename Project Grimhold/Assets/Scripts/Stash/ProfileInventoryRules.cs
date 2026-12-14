using System;
using System.Collections.Generic;

/// <summary>Physical Town slots. Aggregate inputs receive a location only on placement.</summary>
public static class ProfileInventoryRules
{
    /// <summary>
    /// Checks whether two non-equipment stash items can merge into one stack. US-102 (Doc 07 §6, schema 8) reverses the
    /// FIX-104 non-merge rule so compatible stackables merge and track per-unit traceability via ordered <c>TraceabilityLots</c>.
    /// </summary>
    public static bool CanMerge(StashItem a, StashItem b)
    {
        if (a.LootId != b.LootId) return false;
        if (a.IsUniqueInstance || b.IsUniqueInstance) return false;
        return true;
    }

    private static StashItem MergeStackItems(in StashItem existing, in StashItem incoming)
    {
        int total = existing.Amount + incoming.Amount;
        if (existing.HasTraceabilityLots || incoming.HasTraceabilityLots || !ItemProvenance.SameProvenance(existing, incoming))
        {
            LootTraceabilityLot[] merged = LootTraceabilityLotRules.Merge(existing.GetEffectiveLots(), incoming.GetEffectiveLots());
            return new StashItem(existing.LootId, total, existing.Slot, traceabilityLots: merged);
        }

        return new StashItem(existing.LootId, total, existing.Slot, existing.Instance, existing.ExpeditionId,
            existing.Origin, existing.GemInstance);
    }

    /// <summary>
    /// Places the units of one extraction into an empty Loadout exactly as the backend commit does (FIX-104 I2:
    /// <c>InventoryEntries.receiveItem</c> with <c>foldSplit</c> and the emission order of <c>ItemProvenance.reconcileResultProvenance</c>),
    /// so the local result and the authoritative one agree and the 30-slot invariant holds.
    /// Order: every equipment unit and the first stack of each loot id in publication order, then the further stacks of each loot id in
    /// the same order; the stacks of a loot id are ordered Town, carried Dungeon (publication order), then the units acquired in
    /// <paramref name="acquiredExpeditionId"/> (a Dungeon stack with that expedition or with none). Each takes the lowest free slot; a
    /// stack of the same loot id and provenance merges. A split that finds no free slot folds into the Town stack of its loot id;
    /// with none, the smallest stack of that loot id (lowest slot on a tie) becomes Town and receives it. Units only ever lose
    /// eligibility. Returns false for a genuine overflow (no slot and no stack of that loot id to fold into);
    /// <paramref name="folded"/> is null then. On success it lists the placed stacks in slot order.
    /// </summary>
    public static bool TryFoldProvenanceSplits(IReadOnlyList<StashItem> items, int capacity, out List<StashItem> folded, string acquiredExpeditionId = null,
        Func<LootId, bool> isGem = null)
    {
        folded = null;
        if (items == null || capacity <= 0) return false;

        // Publication order with equal stacks coalesced, as the published result has it.
        var entries = new List<StashItem>(items.Count);
        foreach (StashItem item in items)
        {
            if (!item.IsValid) return false;
            int index = -1;
            if (!item.IsUniqueInstance)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    if (CanMerge(entries[i], item) && ItemProvenance.SameProvenance(entries[i], item)) { index = i; break; }
                }
            }

            if (index < 0) { entries.Add(item); continue; }
            StashItem existing = entries[index];
            if (existing.Amount > int.MaxValue - item.Amount) return false;
            entries[index] = new StashItem(existing.LootId, existing.Amount + item.Amount, existing.Slot, existing.Instance,
                existing.ExpeditionId, existing.Origin);
        }

        var groups = new Dictionary<LootId, List<StashItem>>();
        var main = new List<StashItem>(entries.Count);
        var mainGroupOrder = new List<LootId>();
        foreach (StashItem entry in entries)
        {
            if (entry.IsUniqueInstance) { main.Add(entry); continue; }
            if (!groups.TryGetValue(entry.LootId, out List<StashItem> group))
            {
                group = new List<StashItem>();
                groups.Add(entry.LootId, group);
                mainGroupOrder.Add(entry.LootId);
                main.Add(default);
            }

            group.Add(entry);
        }

        var sequence = new List<StashItem>(entries.Count);
        var splits = new List<StashItem>();
        int groupCursor = 0;
        foreach (StashItem slotItem in main)
        {
            if (slotItem.IsValid && slotItem.IsUniqueInstance) { sequence.Add(slotItem); continue; }
            List<StashItem> group = groups[mainGroupOrder[groupCursor++]];
            StableSortByRank(group, acquiredExpeditionId);
            sequence.Add(group[0]);
            for (int i = 1; i < group.Count; i++) splits.Add(group[i]);
        }

        sequence.AddRange(splits);

        // The backend creates one instance per gem unit, so a gem aggregate costs one slot per unit there; Unity keeps it in one entry
        // but counts the slots the same way, so both sides take the same fold decisions (FIX-104 I2).
        int SlotCost(in StashItem item) => !item.IsUniqueInstance && isGem != null && isGem(item.LootId) ? item.Amount : 1;

        var placed = new List<StashItem>(Math.Min(sequence.Count, capacity));
        int usedSlots = 0;
        foreach (StashItem arriving in sequence)
        {
            if (!arriving.IsUniqueInstance)
            {
                int merge = -1;
                for (int i = 0; i < placed.Count; i++)
                {
                    if (CanMerge(placed[i], arriving) && ItemProvenance.SameProvenance(placed[i], arriving)) { merge = i; break; }
                }

                if (merge >= 0)
                {
                    int extraSlots = SlotCost(arriving) - 1;
                    if (placed[merge].Amount > int.MaxValue - arriving.Amount || usedSlots + extraSlots > capacity) return false;
                    placed[merge] = WithAmount(placed[merge], placed[merge].Amount + arriving.Amount);
                    usedSlots += extraSlots;
                    continue;
                }
            }

            int cost = SlotCost(arriving);
            if (usedSlots + cost <= capacity) { placed.Add(arriving); usedSlots += cost; continue; }

            // No free slot: only a stack of an already placed loot id can fold (a first stack, a gem unit and every instance obey the capacity).
            int target = arriving.IsUniqueInstance || (isGem != null && isGem(arriving.LootId)) ? -1 : FoldTarget(placed, arriving.LootId);
            if (target < 0) return false;
            StashItem receiving = placed[target];
            if (receiving.Amount > int.MaxValue - arriving.Amount) return false;
            placed[target] = new StashItem(receiving.LootId, receiving.Amount + arriving.Amount, receiving.Slot, null,
                string.Empty, ItemProvenance.TownToken);
        }

        folded = placed;
        return true;
    }

    /// <summary>Insertion sort: equal ranks keep their publication order (List.Sort is not stable).</summary>
    private static void StableSortByRank(List<StashItem> group, string acquiredExpeditionId)
    {
        for (int i = 1; i < group.Count; i++)
        {
            StashItem current = group[i];
            int rank = StackRank(current, acquiredExpeditionId);
            int j = i - 1;
            while (j >= 0 && StackRank(group[j], acquiredExpeditionId) > rank)
            {
                group[j + 1] = group[j];
                j--;
            }

            group[j + 1] = current;
        }
    }

    private static int StackRank(in StashItem item, string acquiredExpeditionId)
    {
        if (!ItemProvenance.IsDungeon(item.Origin)) return 0;
        bool acquired = string.IsNullOrEmpty(item.ExpeditionId) ||
            string.Equals(item.ExpeditionId, acquiredExpeditionId, StringComparison.Ordinal);
        return acquired ? 2 : 1;
    }

    private static StashItem WithAmount(in StashItem item, int amount) =>
        new(item.LootId, amount, item.Slot, item.Instance, item.ExpeditionId, item.Origin);

    /// <summary>The Town stack of the loot id, else its smallest stack (lowest position on a tie); -1 when none is placed.</summary>
    private static int FoldTarget(IReadOnlyList<StashItem> placed, LootId lootId)
    {
        int town = -1, smallest = -1;
        for (int i = 0; i < placed.Count; i++)
        {
            if (placed[i].LootId != lootId || placed[i].IsUniqueInstance) continue;
            if (!ItemProvenance.IsDungeon(placed[i].Origin) && town < 0) town = i;
            if (smallest < 0 || placed[i].Amount < placed[smallest].Amount) smallest = i;
        }

        return town >= 0 ? town : smallest;
    }

    /// <summary>Atomic receive: lowest matching slot, otherwise lowest free slot inside capacity.</summary>
    public static bool TryMerge(List<StashItem> destination, IReadOnlyList<StashItem> incoming,
        int slotCapacity = int.MaxValue)
    {
        if (!HasValidSlots(destination) || incoming == null || slotCapacity <= 0) return false;
        var next = new List<StashItem>(destination);
        foreach (StashItem item in incoming)
        {
            if (!item.IsValid) return false;
            int index = -1;
            if (!item.IsUniqueInstance)
            {
                for (int i = 0; i < next.Count; i++)
                {
                    if (CanMerge(next[i], item))
                    {
                        if (index < 0 || next[i].Slot < next[index].Slot)
                        {
                            index = i;
                        }
                    }
                }
            }
            if (index >= 0)
            {
                StashItem existing = next[index];
                if (existing.Slot >= slotCapacity || existing.Amount > int.MaxValue - item.Amount) return false;
                next[index] = MergeStackItems(existing, item);
            }
            else
            {
                if (next.Count >= slotCapacity) return false;
                int slot = LowestFreeSlot(next);
                if (slot >= slotCapacity) return false;
                next.Add(item.AtSlot(slot));
            }
        }
        next.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        destination.Clear();
        destination.AddRange(next);
        return true;
    }

    /// <summary>Definition-wide consumption drains stacks in ascending slot order, atomically.</summary>
    public static bool TryRemove(List<StashItem> items, LootId lootId, int amount, string expeditionId = null, string origin = null)
    {
        if (!HasValidSlots(items) || amount <= 0 || FindAmount(items, lootId, expeditionId, origin) < amount) return false;
        bool filtered = expeditionId != null || origin != null;
        while (amount > 0)
        {
            int index = -1;
            int matchingInSlot = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].LootId != lootId) continue;
                int slotMatches = CountMatchingUnits(items[i], expeditionId, origin);
                if (slotMatches <= 0) continue;
                if (index < 0 || items[i].Slot < items[index].Slot)
                {
                    index = i;
                    matchingInSlot = slotMatches;
                }
            }
            if (index < 0) return false;
            int removed = Math.Min(amount, matchingInSlot);
            StashItem slotItem = items[index];
            if (filtered && slotItem.HasTraceabilityLots)
            {
                if (!LootTraceabilityLotRules.TryTakeMatching(slotItem.TraceabilityLots,
                        lot => MatchesCompatFilter(lot.Traceability, expeditionId, origin),
                        removed, out _, out LootTraceabilityLot[] remaining))
                {
                    return false;
                }
                if (remaining.Length == 0) items.RemoveAt(index);
                else items[index] = new StashItem(lootId, slotItem.Amount - removed, slotItem.Slot, traceabilityLots: remaining);
            }
            else
            {
                if (!TryRemoveAt(items, slotItem.Slot, lootId, removed)) return false;
            }
            amount -= removed;
        }
        return true;
    }

    public static bool TryRemoveAt(List<StashItem> items, int slot, LootId lootId, int amount) =>
        TryRemoveAt(items, slot, lootId, amount, out _);

    public static bool TryRemoveAt(List<StashItem> items, int slot, LootId lootId, int amount, out StashItem removed)
    {
        removed = default;
        if (!HasValidSlots(items)) return false;
        int index = FindSlotIndex(items, slot);
        if (slot < 0 || index < 0 || amount <= 0 || items[index].LootId != lootId || items[index].Amount < amount) return false;
        StashItem item = items[index];
        if (item.HasTraceabilityLots)
        {
            if (!LootTraceabilityLotRules.TryTakeByPriority(item.TraceabilityLots, amount,
                    out LootTraceabilityLot[] taken, out LootTraceabilityLot[] remaining))
            {
                return false;
            }
            if (amount == item.Amount) items.RemoveAt(index);
            else items[index] = new StashItem(lootId, item.Amount - amount, item.Slot, traceabilityLots: remaining);
            removed = new StashItem(lootId, amount, -1, traceabilityLots: taken);
            return true;
        }

        if (amount == item.Amount) items.RemoveAt(index);
        else items[index] = new StashItem(lootId, item.Amount - amount, item.Slot, item.Instance, item.ExpeditionId, item.Origin, item.GemInstance);
        removed = new StashItem(lootId, amount, -1, item.Instance, item.ExpeditionId, item.Origin, item.GemInstance);
        return true;
    }

    public static bool HasValidSlots(IReadOnlyList<StashItem> items)
    {
        if (items == null) return false;
        var slots = new HashSet<int>();
        foreach (StashItem item in items)
            if (!item.IsValid || item.Slot < 0 || !slots.Add(item.Slot)) return false;
        return true;
    }

    public static int FindSlotIndex(IReadOnlyList<StashItem> items, int slot)
    {
        for (int i = 0; i < items.Count; i++) if (items[i].Slot == slot) return i;
        return -1;
    }

    public static int FindIndex(IReadOnlyList<StashItem> items, LootId lootId)
    {
        int result = -1;
        for (int i = 0; i < items.Count; i++)
            if (items[i].LootId == lootId && (result < 0 || items[i].Slot < items[result].Slot)) result = i;
        return result;
    }

    /// <summary>Saturates only the display count; removal still drains the requested exact quantity.</summary>
    public static int FindAmount(IReadOnlyList<StashItem> items, LootId lootId, string expeditionId = null, string origin = null)
    {
        long total = 0;
        foreach (StashItem item in items)
        {
            if (item.LootId != lootId) continue;
            int matching = CountMatchingUnits(item, expeditionId, origin);
            if (matching > 0)
            {
                total += matching;
                if (total >= int.MaxValue) return int.MaxValue;
            }
        }
        return (int)total;
    }

    private static int CountMatchingUnits(in StashItem item, string expeditionId, string origin)
    {
        if (expeditionId == null && origin == null) return item.Amount;
        if (item.HasTraceabilityLots)
        {
            long sum = 0;
            IReadOnlyList<LootTraceabilityLot> lots = item.TraceabilityLots;
            for (int i = 0; i < lots.Count; i++)
            {
                if (MatchesCompatFilter(lots[i].Traceability, expeditionId, origin)) sum += lots[i].Amount;
            }
            return sum > int.MaxValue ? int.MaxValue : (int)sum;
        }

        return (expeditionId == null || string.Equals(item.ExpeditionId, expeditionId, StringComparison.Ordinal)) &&
               (origin == null || string.Equals(item.Origin, origin, StringComparison.Ordinal))
            ? item.Amount
            : 0;
    }

    private static bool MatchesCompatFilter(in LootTraceability trace, string expeditionId, string origin)
    {
        if (origin != null && !string.Equals(trace.ToCompatOrigin(), origin, StringComparison.Ordinal)) return false;
        if (expeditionId != null && !string.Equals(trace.ToCompatExpeditionId(), expeditionId, StringComparison.Ordinal)) return false;
        return true;
    }

    public static int LowestFreeSlot(IReadOnlyList<StashItem> items)
    {
        int slot = 0;
        while (FindSlotIndex(items, slot) >= 0) slot++;
        return slot;
    }

    public static int CountNewSlots(IReadOnlyList<StashItem> destination, IReadOnlyList<StashItem> incoming)
    {
        var availableSlots = new List<StashItem>(destination);
        int count = 0;
        foreach (StashItem item in incoming)
        {
            if (item.IsUniqueInstance)
            {
                count++;
                availableSlots.Add(item);
                continue;
            }

            int match = -1;
            for (int i = 0; i < availableSlots.Count; i++)
            {
                if (CanMerge(availableSlots[i], item))
                {
                    match = i;
                    break;
                }
            }

            if (match >= 0)
            {
                // Can merge into existing slot
            }
            else
            {
                count++;
                availableSlots.Add(item);
            }
        }
        return count;
    }

    public static bool ExceedsCapacity(IReadOnlyList<StashItem> destination, IReadOnlyList<StashItem> incoming, int slotCapacity)
    {
        if (!HasValidSlots(destination) || incoming == null || slotCapacity <= 0) return true;
        var next = new List<StashItem>(destination);
        // Capacity and reducing-only overflow rules are the same rules used by receive.
        foreach (StashItem item in incoming)
        {
            int index = -1;
            if (!item.IsUniqueInstance)
            {
                for (int i = 0; i < next.Count; i++)
                {
                    if (CanMerge(next[i], item))
                    {
                        if (index < 0 || next[i].Slot < next[index].Slot)
                        {
                            index = i;
                        }
                    }
                }
            }
            if (index >= 0)
            {
                if (next[index].Slot >= slotCapacity) return true;
            }
            else
            {
                if (next.Count >= slotCapacity) return true;
                int slot = LowestFreeSlot(next);
                if (slot >= slotCapacity) return true;
                next.Add(item.AtSlot(slot));
            }
        }
        return false;
    }

    /// <summary>Atomic whole-entry move, total merge or swap. Overflow is never a destination.</summary>
    public static bool TryMove(List<StashItem> source, int fromSlot, List<StashItem> target, int toSlot,
        LootId guard, int sourceCapacity, int targetCapacity)
    {
        if (!HasValidSlots(source) || !HasValidSlots(target)) return false;
        int from = FindSlotIndex(source, fromSlot);
        if (fromSlot < 0 || toSlot < 0 || toSlot >= targetCapacity || from < 0 || source[from].LootId != guard) return false;
        if (ReferenceEquals(source, target) && fromSlot == toSlot) return true;
        int to = FindSlotIndex(target, toSlot);
        StashItem moving = source[from];
        if (to < 0)
        {
            if (!ReferenceEquals(source, target) && target.Count >= targetCapacity) return false;
            source.RemoveAt(from);
            target.Add(moving.AtSlot(toSlot));
        }
        else if (target[to].LootId == guard && !moving.IsUniqueInstance && !target[to].IsUniqueInstance && CanMerge(target[to], moving))
        {
            StashItem receiving = target[to];
            if (receiving.Amount > int.MaxValue - moving.Amount) return false;
            target[to] = MergeStackItems(receiving, moving);
            source.RemoveAt(from);
        }
        else
        {
            if (fromSlot >= sourceCapacity) return false;
            StashItem displaced = target[to];
            source[from] = displaced.AtSlot(fromSlot);
            target[to] = moving.AtSlot(toSlot);
        }
        source.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        if (!ReferenceEquals(source, target)) target.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        return true;
    }

    /// <summary>Raid boundary: preserve ID-free equipment units; fold other loot in physical-slot order.</summary>
    public static bool TryAggregate(IReadOnlyList<StashItem> items, out List<LootEntry> entries)
    {
        entries = new List<LootEntry>();
        if (items == null) return false;
        var ordered = new List<StashItem>(items);
        ordered.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        var indices = new Dictionary<LootId, int>();
        foreach (StashItem item in ordered)
        {
            if (!item.IsValid) return false;
            if (item.Instance != null)
            {
                // The one Town-to-Raid conversion: sockets, armor level and elemental imbuing travel with the unit (TASK-348).
                entries.Add(LootEntry.ForInstance(item.LootId, item.Instance));
                continue;
            }
            if (indices.TryGetValue(item.LootId, out int index))
            {
                if (entries[index].Amount > int.MaxValue - item.Amount) return false;
                entries[index] = new LootEntry(item.LootId, entries[index].Amount + item.Amount);
            }
            else
            {
                indices.Add(item.LootId, entries.Count);
                entries.Add(new LootEntry(item.LootId, item.Amount));
            }
        }
        return true;
    }

    /// <summary>Reservation rollback never merges or drops units, including legacy overflow.</summary>
    public static void RestoreSlots(List<StashItem> destination, IReadOnlyList<StashItem> reserved)
    {
        var ordered = new List<StashItem>(reserved);
        ordered.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        foreach (StashItem item in ordered)
        {
            int slot = item.Slot >= 0 && FindSlotIndex(destination, item.Slot) < 0
                ? item.Slot : LowestFreeSlot(destination);
            destination.Add(item.AtSlot(slot));
        }
        destination.Sort((a, b) => a.Slot.CompareTo(b.Slot));
    }
}
