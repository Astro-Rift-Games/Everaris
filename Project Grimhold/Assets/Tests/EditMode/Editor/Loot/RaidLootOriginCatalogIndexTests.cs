using System.Collections.Generic;
using NUnit.Framework;

namespace Tests.EditMode.Loot
{
    /// <summary>TASK-343 S7: the Raid catalog index is 8 bits wide, so catalogs of up to 256 entries are representable.</summary>
    public sealed class RaidLootOriginCatalogIndexTests
    {
        [Test]
        public void MaximumCatalogEntries_IsTwoHundredFiftySix_AndPackedKeyUsesThirteenBits()
        {
            Assert.That(RaidLootOriginPackedBuffer.MaximumCatalogEntries, Is.EqualTo(256));
            Assert.That(RaidLootOriginPackedBuffer.KeyBits, Is.EqualTo(13));
            Assert.That(RaidLootOriginPackedBuffer.PackKey(255, RaidLootOriginPackedBuffer.MaximumPlayerOrigins),
                Is.LessThan(1 << RaidLootOriginPackedBuffer.KeyBits));
        }

        [TestCase(0, 0)]
        [TestCase(127, 16)]
        [TestCase(128, 0)]
        [TestCase(200, 5)]
        [TestCase(255, 16)]
        public void PackedKey_RoundTripsCatalogIndexAndOriginSlot(int catalogIndex, int originSlot)
        {
            int key = RaidLootOriginPackedBuffer.PackKey(catalogIndex, originSlot);

            Assert.That(RaidLootOriginPackedBuffer.TryUnpackKey(key, out int unpackedIndex, out int unpackedSlot), Is.True);
            Assert.That(unpackedIndex, Is.EqualTo(catalogIndex));
            Assert.That(unpackedSlot, Is.EqualTo(originSlot));
        }

        [TestCase(256, 0)]
        [TestCase(300, 3)]
        [TestCase(5, 17)]
        public void PackedKey_RejectsAnIndexOrOriginSlotOutsideTheLayout(int catalogIndex, int originSlot)
        {
            int key = RaidLootOriginPackedBuffer.PackKey(catalogIndex, originSlot);

            Assert.That(RaidLootOriginPackedBuffer.TryUnpackKey(key, out _, out _), Is.False);
        }

        [Test]
        public void CompactBuckets_KeepHighCatalogIndicesAndAmountsIntactAcrossWordBoundaries()
        {
            var state = new RaidLootOriginPackedState();
            int[] indices = { 255, 0, 200, 128, 127, 254, 1 };
            int[] amounts = { int.MaxValue, 1, 12345, int.MaxValue, 7, 2, 99 };
            for (int bucket = 0; bucket < indices.Length; bucket++)
            {
                RaidLootOriginPackedBuffer.Write(ref state, bucket, new RaidLootOriginCompactBucket
                {
                    CatalogIndexAndOriginSlot = RaidLootOriginPackedBuffer.PackKey(indices[bucket], bucket % 17),
                    Amount = amounts[bucket]
                });
            }

            for (int bucket = 0; bucket < indices.Length; bucket++)
            {
                RaidLootOriginCompactBucket read = RaidLootOriginPackedBuffer.Read(state, bucket);
                Assert.That(RaidLootOriginPackedBuffer.TryUnpackKey(
                    read.CatalogIndexAndOriginSlot, out int index, out int slot), Is.True, $"bucket {bucket}");
                Assert.That(index, Is.EqualTo(indices[bucket]), $"bucket {bucket}");
                Assert.That(slot, Is.EqualTo(bucket % 17), $"bucket {bucket}");
                Assert.That(read.Amount, Is.EqualTo(amounts[bucket]), $"bucket {bucket}");
            }
        }

        [Test]
        public void FullEndpoint_HoldsEveryOriginOfTheHighestCatalogIndices()
        {
            var state = new RaidLootOriginPackedState();
            IReadOnlyList<RaidLootOriginBucket> allOrigins = CreateAllOrigins();
            int[] indices = { 255, 254, 200, 128 };

            foreach (int catalogIndex in indices)
            {
                Assert.That(RaidLootOriginIndexedStateUtility.TryAdd(
                    ref state, catalogIndex, new RaidLootOriginTransfer(allOrigins)), Is.True, $"index {catalogIndex}");
            }

            Assert.That(RaidLootOriginIndexedStateUtility.TryValidateState(state), Is.True);
            foreach (int catalogIndex in indices)
            {
                Assert.That(RaidLootOriginIndexedStateUtility.TryResolveTransfer(
                    state, catalogIndex, RaidLootOriginPackedBuffer.OriginsPerLoot, out RaidLootOriginTransfer transfer), Is.True);
                CollectionAssert.AreEqual(allOrigins, transfer.Buckets, $"index {catalogIndex}");
            }
        }

        [Test]
        public void Endpoint_RejectsACatalogIndexBeyondTheEightBitRangeWithoutMutation()
        {
            var state = new RaidLootOriginPackedState();
            var transfer = new RaidLootOriginTransfer(new[] { new RaidLootOriginBucket(RaidLootOrigin.Dungeon, 1) });

            Assert.That(RaidLootOriginIndexedStateUtility.TryAdd(ref state, 256, transfer), Is.False);
            Assert.That(RaidLootOriginIndexedStateUtility.CanAdd(state, 256, transfer), Is.False);
            Assert.That(state.BucketCount, Is.Zero);
        }

        [Test]
        public void InventorySlot_AcceptsTheLastCatalogIndexAndRejectsTheNext()
        {
            Assert.That(LootInventorySlot.TryCreate(255, 3, RaidLootOrigin.Dungeon, out LootInventorySlot slot), Is.True);
            Assert.That(slot.CatalogIndex, Is.EqualTo(255));
            Assert.That(slot.Quantity, Is.EqualTo(3));
            Assert.That(slot.Origin, Is.EqualTo(RaidLootOrigin.Dungeon));
            Assert.That(slot.IsValid, Is.True);

            Assert.That(LootInventorySlot.TryCreate(256, 3, RaidLootOrigin.Dungeon, out LootInventorySlot rejected), Is.False);
            Assert.That(rejected.IsEmpty, Is.True);
        }

        [Test]
        public void ContainerWeaponUnit_AcceptsTheLastCatalogIndexAndRejectsTheNext()
        {
            Assert.That(ContainerWeaponUnit.TryCreate(255, RaidLootOrigin.Dungeon, default, out ContainerWeaponUnit unit), Is.True);
            Assert.That(unit.CatalogIndex, Is.EqualTo(255));
            Assert.That(unit.Origin, Is.EqualTo(RaidLootOrigin.Dungeon));

            Assert.That(ContainerWeaponUnit.TryCreate(256, RaidLootOrigin.Dungeon, default, out ContainerWeaponUnit rejected), Is.False);
            Assert.That(rejected.IsEmpty, Is.True);
        }

        [Test]
        public void ReceiverAndContainer_ExposeTheSameCatalogLimit()
        {
            Assert.That(PlayerLootReceiver.MaxCatalogEntries, Is.EqualTo(256));
            Assert.That(NetworkLootContainer.MaxCatalogEntries, Is.EqualTo(256));
        }

        private static IReadOnlyList<RaidLootOriginBucket> CreateAllOrigins()
        {
            var buckets = new List<RaidLootOriginBucket>(RaidLootOriginPackedBuffer.OriginsPerLoot)
            {
                new(RaidLootOrigin.Dungeon, 1)
            };
            for (int index = 0; index < RaidLootOriginPackedBuffer.MaximumPlayerOrigins; index++)
            {
                Assert.That(RaidParticipantId.TryCreate(index + 1, out RaidParticipantId participantId), Is.True);
                Assert.That(RaidLootOrigin.TryCreatePlayer(participantId, out RaidLootOrigin origin), Is.True);
                buckets.Add(new RaidLootOriginBucket(origin, 1));
            }

            return buckets.AsReadOnly();
        }
    }
}
