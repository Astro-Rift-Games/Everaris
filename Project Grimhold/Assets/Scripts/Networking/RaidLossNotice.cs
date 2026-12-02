using System;
using System.Collections.Generic;

/// <summary>
/// Immutable record of a technical Raid failure that consumed the local loadout. It is captured from
/// the application-owned reservation before the loss is cleared, so it never depends on the runner.
/// </summary>
public sealed class RaidLossNotice
{
    private RaidLossNotice(RaidLossNoticeReason reason, RaidResultsLootSummary lost)
    {
        Reason = reason;
        Lost = lost;
    }

    public RaidLossNoticeReason Reason { get; }
    public RaidResultsLootSummary Lost { get; }

    /// <summary>
    /// Describes everything the reservation carried into the Raid, with no exclusion. Production capture
    /// uses the catalog overload so training weapons are never reported as lost.
    /// </summary>
    public static bool TryCreate(
        RaidLossNoticeReason reason,
        PendingLoadoutReservation reservation,
        out RaidLossNotice notice,
        out string error) =>
        TryCreate(reason, reservation, static _ => false, out notice, out error);

    /// <summary>
    /// Describes what the reservation carried into the Raid and the player lost: reserved items plus
    /// prepared Equipment, without training weapons (Doc 09 §15.2: they return to the Trainer). Returns
    /// false when nothing lost was carried or the snapshot is inconsistent.
    /// </summary>
    public static bool TryCreate(
        RaidLossNoticeReason reason,
        PendingLoadoutReservation reservation,
        LootDefinitionCatalog catalog,
        out RaidLossNotice notice,
        out string error)
    {
        if (catalog == null)
        {
            notice = null;
            error = "A loot catalog is required to exclude training weapons.";
            return false;
        }

        return TryCreate(
            reason,
            reservation,
            lootId => CorpseLootProjection.IsTrainingWeapon(lootId, catalog),
            RaidResultsLootSummaryBuilder.CreateEquipmentPredicate(null, catalog),
            out notice,
            out error);
    }

    private static bool TryCreate(
        RaidLossNoticeReason reason,
        PendingLoadoutReservation reservation,
        Func<LootId, bool> isExcluded,
        out RaidLossNotice notice,
        out string error) =>
        TryCreate(reason, reservation, isExcluded, static _ => false, out notice, out error);

    private static bool TryCreate(
        RaidLossNoticeReason reason,
        PendingLoadoutReservation reservation,
        Func<LootId, bool> isExcluded,
        Func<LootId, bool> isEquipment,
        out RaidLossNotice notice,
        out string error)
    {
        notice = null;
        error = null;
        if (reservation == null)
        {
            error = "A loadout reservation is required.";
            return false;
        }

        if (!ProfileInventoryRules.TryAggregate(reservation.Items, out List<LootEntry> carried) ||
            !RaidAdmissionData.TryAppendPreparedEquipment(carried, reservation.PreparedEquipment, out _))
        {
            error = "The reservation snapshot is inconsistent.";
            return false;
        }

        List<LootEntry> folded = FoldByLootId(carried, isEquipment);
        if (!RaidResultsLootSummaryBuilder.TryBuildLost(folded, isExcluded, isEquipment, out RaidResultsLootSummary lost, out error))
        {
            return false;
        }

        if (lost.Entries.Count == 0)
        {
            error = "The reservation carried nothing that counts as lost.";
            return false;
        }

        notice = new RaidLossNotice(reason, lost);
        return true;
    }

    // Non-equipment folds into one entry per definition. Equipment is never folded (TASK-344 S13): every piece, a unit or a
    // legacy stack of a template the rule selects, stays its own entry for the builder to list piece by piece.
    private static List<LootEntry> FoldByLootId(List<LootEntry> entries, Func<LootId, bool> isEquipment)
    {
        var folded = new List<LootEntry>(entries.Count);
        var indices = new Dictionary<LootId, int>();
        for (int index = 0; index < entries.Count; index++)
        {
            LootEntry entry = entries[index];
            if (entry.IsEquipmentUnit || isEquipment(entry.LootId))
            {
                folded.Add(entry);
                continue;
            }

            if (indices.TryGetValue(entry.LootId, out int existing))
            {
                folded[existing] = new LootEntry(entry.LootId, folded[existing].Amount + entry.Amount);
                continue;
            }

            indices.Add(entry.LootId, folded.Count);
            folded.Add(new LootEntry(entry.LootId, entry.Amount));
        }

        return folded;
    }
}
