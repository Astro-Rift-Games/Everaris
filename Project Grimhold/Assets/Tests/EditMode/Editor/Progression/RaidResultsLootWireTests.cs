using System;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Progression
{
    public sealed class RaidResultsLootWireTests
    {
        private static readonly LootId Coin = new("coin");
        private static readonly LootId Sword = new("sword");
        private static readonly string[] Catalog = { "coin", "sword" };

        [Test]
        public void EncodeThenDecode_RoundTripsTheSummaryInCatalogOrder()
        {
            RaidResultsLootSummary summary = CreateSummary(
                RaidResultsLootKind.Lost, 123, new RaidResultsLootEntry(Sword, 1), new RaidResultsLootEntry(Coin, 7));

            Assert.That(
                RaidResultsLootWire.TryEncode(summary, TryGetIndex, 10, 64, out int[] indices, out int[] amounts, out string error),
                Is.True,
                error);
            Assert.That(indices, Is.EqualTo(new[] { 0, 1 }));
            Assert.That(amounts, Is.EqualTo(new[] { 7, 1 }));

            Assert.That(
                RaidResultsLootWire.TryDecode(
                    summary.Kind, summary.TotalValue, indices, amounts, TryGetLootId, out RaidResultsLootSummary decoded),
                Is.True);
            Assert.That(decoded.Kind, Is.EqualTo(RaidResultsLootKind.Lost));
            Assert.That(decoded.TotalValue, Is.EqualTo(123));
            Assert.That(decoded.Entries[0], Is.EqualTo(new RaidResultsLootEntry(Coin, 7)));
            Assert.That(decoded.Entries[1], Is.EqualTo(new RaidResultsLootEntry(Sword, 1)));
        }

        [Test]
        public void Encode_RejectsMoreEntriesThanTheNetworkCapacity()
        {
            RaidResultsLootSummary summary = CreateSummary(
                RaidResultsLootKind.Extracted, 1, new RaidResultsLootEntry(Coin, 1), new RaidResultsLootEntry(Sword, 1));

            Assert.That(
                RaidResultsLootWire.TryEncode(summary, TryGetIndex, 1, 64, out _, out _, out _),
                Is.False);
        }

        [Test]
        public void Encode_RejectsLootOutsideTheCatalog()
        {
            RaidResultsLootSummary summary = CreateSummary(
                RaidResultsLootKind.Extracted, 1, new RaidResultsLootEntry(new LootId("unknown"), 1));

            Assert.That(
                RaidResultsLootWire.TryEncode(summary, TryGetIndex, 10, 64, out _, out _, out _),
                Is.False);
        }

        [Test]
        public void Encode_RejectsCatalogIndexBeyondTheWireRange()
        {
            RaidResultsLootSummary summary = CreateSummary(
                RaidResultsLootKind.Extracted, 1, new RaidResultsLootEntry(Sword, 1));

            Assert.That(
                RaidResultsLootWire.TryEncode(summary, TryGetIndex, 10, 1, out _, out _, out _),
                Is.False);
        }

        [Test]
        public void Decode_RejectsMismatchedOrInvalidPayloads()
        {
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, 0, new[] { 0 }, new[] { 1, 2 }, TryGetLootId, out _),
                Is.False);
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, 0, new[] { 0 }, new[] { 0 }, TryGetLootId, out _),
                Is.False);
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, 0, new[] { 5 }, new[] { 1 }, TryGetLootId, out _),
                Is.False);
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.None, 0, new int[0], new int[0], TryGetLootId, out _),
                Is.False);
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, -1, new int[0], new int[0], TryGetLootId, out _),
                Is.False);
        }

        [Test]
        public void Decode_AcceptsAnEmptySummary()
        {
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Extracted, 0, new int[0], new int[0], TryGetLootId,
                    out RaidResultsLootSummary summary),
                Is.True);
            Assert.That(summary.Entries, Is.Empty);
        }

        // ---- TASK-344 T6a-5b (S13): the Results grid lists equipment piece by piece. ---------------------------------------
        // The carrier stays one NetworkDictionary<int, int>; the key of an entry is (unitOrdinal << 8) | catalogIndex.

        [Test]
        public void EncodeThenDecode_RoundTripsRepeatedEquipmentEntriesThroughTheUnitOrdinalKey()
        {
            RaidResultsLootSummary summary = CreateSummary(
                RaidResultsLootKind.Extracted, 330,
                new RaidResultsLootEntry(Sword, 1), new RaidResultsLootEntry(Coin, 7),
                new RaidResultsLootEntry(Sword, 1), new RaidResultsLootEntry(Sword, 1));

            Assert.That(
                RaidResultsLootWire.TryEncode(summary, TryGetIndex, 10, 64, out int[] keys, out int[] amounts, out string error),
                Is.True,
                error);

            // Coin is catalog index 0 and Sword index 1; the ordinal of the second and third Sword rides above bit 8.
            Assert.That(keys, Is.EqualTo(new[] { 0, 1, (1 << 8) | 1, (2 << 8) | 1 }));
            Assert.That(amounts, Is.EqualTo(new[] { 7, 1, 1, 1 }));

            Assert.That(
                RaidResultsLootWire.TryDecode(
                    summary.Kind, summary.TotalValue, keys, amounts, TryGetLootId, out RaidResultsLootSummary decoded),
                Is.True);
            Assert.That(decoded.Entries, Is.EqualTo(new[]
            {
                new RaidResultsLootEntry(Coin, 7),
                new RaidResultsLootEntry(Sword, 1),
                new RaidResultsLootEntry(Sword, 1),
                new RaidResultsLootEntry(Sword, 1)
            }));
            Assert.That(decoded.TotalValue, Is.EqualTo(330));
        }

        [Test]
        public void Decode_ListsTheUnitsOfOneTemplateTogether_WhateverTheKeyOrder()
        {
            // A NetworkDictionary enumerates in no promised order; the grid groups identical pieces by catalog index.
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, 0,
                    new[] { (1 << 8) | 0, 1, 0, (1 << 8) | 1 }, new[] { 1, 1, 1, 1 },
                    TryGetLootId, out RaidResultsLootSummary decoded),
                Is.True);

            Assert.That(decoded.Entries, Is.EqualTo(new[]
            {
                new RaidResultsLootEntry(Coin, 1),
                new RaidResultsLootEntry(Coin, 1),
                new RaidResultsLootEntry(Sword, 1),
                new RaidResultsLootEntry(Sword, 1)
            }));
        }

        [Test]
        public void Encode_RejectsARepeatedLootIdThatIsNotMadeOfSingleUnits()
        {
            // Only equipment pieces repeat, and a piece always has amount 1: a repeated stack is a duplicate, as before.
            RaidResultsLootSummary summary = CreateSummary(
                RaidResultsLootKind.Extracted, 1, new RaidResultsLootEntry(Coin, 2), new RaidResultsLootEntry(Coin, 1));

            Assert.That(
                RaidResultsLootWire.TryEncode(summary, TryGetIndex, 10, 64, out int[] keys, out int[] amounts, out _),
                Is.False);
            Assert.That(keys, Is.Null);
            Assert.That(amounts, Is.Null);
        }

        [Test]
        public void Encode_RejectsACatalogIndexTheKeyCannotHold()
        {
            // The ordinal occupies the bits above the catalog index, so an index above 255 would collide with it.
            RaidResultsLootSummary summary = CreateSummary(
                RaidResultsLootKind.Extracted, 1, new RaidResultsLootEntry(Sword, 1));

            Assert.That(
                RaidResultsLootWire.TryEncode(
                    summary, (LootId _, out int index) => { index = 256; return true; }, 10, 1000, out _, out _, out _),
                Is.False);
            Assert.That(
                RaidResultsLootWire.TryEncode(
                    summary, (LootId _, out int index) => { index = 255; return true; }, 10, 1000, out int[] keys, out _, out _),
                Is.True);
            Assert.That(keys, Is.EqualTo(new[] { 255 }));
        }

        [Test]
        public void Decode_RejectsKeyCollisionsAndOrdinalsThatAreNotContiguousSingleUnits()
        {
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, 0, new[] { 1, 1 }, new[] { 1, 1 }, TryGetLootId, out _),
                Is.False,
                "the same key twice is a collision");
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, 0, new[] { 1, (2 << 8) | 1 }, new[] { 1, 1 }, TryGetLootId, out _),
                Is.False,
                "ordinal 2 without ordinal 1 leaves a gap");
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, 0, new[] { (1 << 8) | 1 }, new[] { 1 }, TryGetLootId, out _),
                Is.False,
                "ordinal 1 without ordinal 0");
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, 0, new[] { 1, (1 << 8) | 1 }, new[] { 2, 1 }, TryGetLootId, out _),
                Is.False,
                "a repeated template is made of single units only");
            Assert.That(
                RaidResultsLootWire.TryDecode(
                    RaidResultsLootKind.Lost, 0, new[] { -1 }, new[] { 1 }, TryGetLootId, out _),
                Is.False,
                "a negative key");
        }

        [Test]
        public void ResultsEntryBound_EqualsTheRaidSlotsAndTheReplicatedDictionaryCapacity()
        {
            // Every Results entry is a non-equipment type or one equipment piece, and each occupies a physical slot of the
            // Raid inventory (30) or one of the equipment slots (nine with the Necklace, US-95), so 39 bounds the summary.
            int bound = PlayerLootReceiver.PhysicalSlotCount + EquipmentSlotRules.SlotCount;
            Assert.That(bound, Is.EqualTo(39));
            Assert.That(PlayerExtractionLootSaver.MaximumSnapshotEntries, Is.EqualTo(bound));
            Assert.That(RaidResultsLootSummaryBuilder.MaximumEntries, Is.EqualTo(bound));

            PropertyInfo carrier = typeof(NetworkRaidParticipant).GetProperty(
                "ResultsLootAmounts", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(carrier, Is.Not.Null, "the Results carrier is the networked dictionary ResultsLootAmounts");
            Assert.That(carrier.PropertyType, Is.EqualTo(typeof(NetworkDictionary<int, int>)));
            var capacity = (CapacityAttribute)Attribute.GetCustomAttribute(carrier, typeof(CapacityAttribute));
            Assert.That(capacity, Is.Not.Null);
            Assert.That(capacity.Length, Is.EqualTo(RaidResultsLootSummaryBuilder.MaximumEntries));
        }

        [Test]
        public void Encode_FitsTheWorstCase_OfOneUnitPerRaidSlotOfOneTemplate_WithUniqueKeys()
        {
            var entries = new RaidResultsLootEntry[RaidResultsLootSummaryBuilder.MaximumEntries];
            Array.Fill(entries, new RaidResultsLootEntry(Sword, 1));

            RaidResultsLootSummary summary = CreateSummary(RaidResultsLootKind.Lost, 0, entries);
            Assert.That(
                RaidResultsLootWire.TryEncode(
                    summary, TryGetIndex, RaidResultsLootSummaryBuilder.MaximumEntries, 256,
                    out int[] keys, out int[] amounts, out string error),
                Is.True,
                error);
            Assert.That(keys.Length, Is.EqualTo(RaidResultsLootSummaryBuilder.MaximumEntries));
            Assert.That(new HashSet<int>(keys).Count, Is.EqualTo(RaidResultsLootSummaryBuilder.MaximumEntries), "the dictionary holds one slot per key");
            Assert.That(
                RaidResultsLootWire.TryDecode(summary.Kind, 0, keys, amounts, TryGetLootId, out RaidResultsLootSummary decoded),
                Is.True);
            Assert.That(decoded.Entries.Count, Is.EqualTo(RaidResultsLootSummaryBuilder.MaximumEntries));

            var overflow = new RaidResultsLootEntry[RaidResultsLootSummaryBuilder.MaximumEntries + 1];
            Array.Fill(overflow, new RaidResultsLootEntry(Sword, 1));
            Assert.That(
                RaidResultsLootWire.TryEncode(
                    CreateSummary(RaidResultsLootKind.Lost, 0, overflow), TryGetIndex,
                    RaidResultsLootSummaryBuilder.MaximumEntries, 256, out _, out _, out _),
                Is.False);
        }

        private static RaidResultsLootSummary CreateSummary(
            RaidResultsLootKind kind,
            long totalValue,
            params RaidResultsLootEntry[] entries) => new(kind, entries, totalValue);

        private static bool TryGetIndex(LootId lootId, out int index)
        {
            index = System.Array.IndexOf(Catalog, lootId.Value);
            return index >= 0;
        }

        private static bool TryGetLootId(int index, out LootId lootId)
        {
            lootId = default;
            if (index < 0 || index >= Catalog.Length)
            {
                return false;
            }

            lootId = new LootId(Catalog[index]);
            return true;
        }
    }
}
