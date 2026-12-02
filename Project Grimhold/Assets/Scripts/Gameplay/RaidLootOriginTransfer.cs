using System;
using System.Collections.Generic;

/// <summary>
/// Immutable origin breakdown for one transferred LootId quantity. An equipment unit (always one unit, plain ones included)
/// also carries its exact two-word <see cref="EquipmentUnitNetworkData"/> record, resolved by the source's State Authority
/// (ItemInstanceArchitecture section 6.4).
/// </summary>
public sealed class RaidLootOriginTransfer
{
    private static readonly RaidLootOriginTransfer EmptyTransfer = new(Array.Empty<RaidLootOriginBucket>());
    private readonly RaidLootOriginBucket[] _buckets;

    public RaidLootOriginTransfer(IReadOnlyList<RaidLootOriginBucket> buckets)
        : this(buckets, default(EquipmentUnitNetworkData))
    {
    }

    public RaidLootOriginTransfer(IReadOnlyList<RaidLootOriginBucket> buckets, EquipmentUnitNetworkData record)
    {
        Record = record;
        if (buckets == null)
        {
            throw new ArgumentNullException(nameof(buckets));
        }

        _buckets = new RaidLootOriginBucket[buckets.Count];
        for (int index = 0; index < buckets.Count; index++)
        {
            _buckets[index] = buckets[index];
        }
    }

    public IReadOnlyList<RaidLootOriginBucket> Buckets => _buckets;

    /// <summary>The record of the transferred equipment unit; the zero record for stacks and plain units.</summary>
    public EquipmentUnitNetworkData Record { get; }

    /// <summary>
    /// The one-word weapon view of <see cref="Record"/> for readers that still hold a word. A record the word cannot hold
    /// answers <see cref="WeaponInstanceModifiersNetworkData.Unrepresentable"/>, which never decodes: read
    /// <see cref="Record"/>.
    /// </summary>
    public WeaponInstanceModifiersNetworkData Modifiers =>
        WeaponInstanceModifiersNetworkData.FromRecordOrUnrepresentable(Record);

    public RaidLootOriginTransfer WithRecord(EquipmentUnitNetworkData record) => new(_buckets, record);

    /// <summary>Carries a weapon word as its record. A word with reserved bits carries the unrepresentable record, never a plain one.</summary>
    public RaidLootOriginTransfer WithModifiers(WeaponInstanceModifiersNetworkData modifiers) =>
        modifiers.TryWiden(out EquipmentUnitNetworkData record, out _)
            ? new RaidLootOriginTransfer(_buckets, record)
            : new RaidLootOriginTransfer(_buckets, EquipmentUnitNetworkData.FromWords(int.MinValue, int.MinValue));

    public int Count => _buckets.Length;
    public static RaidLootOriginTransfer Empty => EmptyTransfer;

    public bool TryGetTotal(out int total)
    {
        total = 0;
        var origins = new HashSet<RaidLootOrigin>();
        try
        {
            for (int index = 0; index < _buckets.Length; index++)
            {
                RaidLootOriginBucket bucket = _buckets[index];
                if (!bucket.IsValid || !origins.Add(bucket.Origin) ||
                    index > 0 && _buckets[index - 1].Origin.CompareTo(bucket.Origin) >= 0)
                {
                    total = 0;
                    return false;
                }

                total = checked(total + bucket.Amount);
            }
        }
        catch (OverflowException)
        {
            total = 0;
            return false;
        }

        return _buckets.Length > 0;
    }

    /// <summary>
    /// Splits a canonical transfer into its first <paramref name="amount"/> units, taken in
    /// canonical (Dungeon-first) order, and the exact remainder. A full split yields an empty remainder.
    /// </summary>
    public bool TrySplit(int amount, out RaidLootOriginTransfer taken, out RaidLootOriginTransfer remainder)
    {
        taken = null;
        remainder = null;
        if (!TryGetTotal(out int total) || amount <= 0 || amount > total)
        {
            return false;
        }

        var takenBuckets = new List<RaidLootOriginBucket>(_buckets.Length);
        var remainderBuckets = new List<RaidLootOriginBucket>(_buckets.Length);
        int pending = amount;
        for (int index = 0; index < _buckets.Length; index++)
        {
            RaidLootOriginBucket bucket = _buckets[index];
            int takenAmount = Math.Min(pending, bucket.Amount);
            pending -= takenAmount;
            if (takenAmount > 0)
            {
                takenBuckets.Add(new RaidLootOriginBucket(bucket.Origin, takenAmount));
            }

            if (takenAmount < bucket.Amount)
            {
                remainderBuckets.Add(new RaidLootOriginBucket(bucket.Origin, bucket.Amount - takenAmount));
            }
        }

        // Only a whole transfer keeps its record: an equipment unit cannot be divided.
        taken = new RaidLootOriginTransfer(takenBuckets, remainderBuckets.Count == 0 ? Record : default);
        remainder = remainderBuckets.Count == 0 ? EmptyTransfer : new RaidLootOriginTransfer(remainderBuckets);
        return true;
    }

    public static RaidLootOriginTransfer Dungeon(int amount) =>
        new(new[] { new RaidLootOriginBucket(RaidLootOrigin.Dungeon, amount) });

    public static bool TryCreate(RaidLootOrigin origin, int amount, out RaidLootOriginTransfer transfer)
    {
        transfer = null;
        if (!origin.IsValid || amount <= 0)
        {
            return false;
        }

        transfer = new RaidLootOriginTransfer(new[] { new RaidLootOriginBucket(origin, amount) });
        return true;
    }

    public static bool TryCreatePlayer(RaidParticipantId participantId, int amount, out RaidLootOriginTransfer transfer)
    {
        transfer = null;
        if (amount <= 0 || !RaidLootOrigin.TryCreatePlayer(participantId, out RaidLootOrigin origin))
        {
            return false;
        }

        transfer = new RaidLootOriginTransfer(new[] { new RaidLootOriginBucket(origin, amount) });
        return true;
    }
}
