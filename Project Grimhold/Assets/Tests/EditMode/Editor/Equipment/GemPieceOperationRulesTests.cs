#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>TASK-347 S5, S6: Arcanist extraction capacity and Blacksmith gem removal eligibility (Doc 25 section 11).</summary>
    public sealed class GemPieceOperationRulesTests
    {
        private const int Capacity = LocalProfileSnapshot.MaxLoadoutSlots;
        private const GemPieceOperationRules.PieceLocation Stash = GemPieceOperationRules.PieceLocation.Stash;
        private const GemPieceOperationRules.PieceLocation Inventory = GemPieceOperationRules.PieceLocation.Inventory;
        private const GemPieceOperationRules.PieceLocation Equipped = GemPieceOperationRules.PieceLocation.Equipped;

        [Test]
        public void Extraction_WithoutInstalledGems_IsRejected()
        {
            GemPieceOperationRules.ExtractionPreview preview = GemPieceOperationRules.PreviewExtraction(0, 0, Stash);

            Assert.That(preview.CanExtract, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemPieceOperationRules.Reason.NoGemsInstalled));
            Assert.That(preview.GemCount, Is.EqualTo(0));
        }

        [Test]
        public void Extraction_WithRoom_RecoversEveryGem()
        {
            GemPieceOperationRules.ExtractionPreview preview = GemPieceOperationRules.PreviewExtraction(3, Capacity - 3, Stash);

            Assert.That(preview.CanExtract, Is.True);
            Assert.That(preview.Rejection, Is.EqualTo(GemPieceOperationRules.Reason.None));
            Assert.That(preview.GemCount, Is.EqualTo(3));
            Assert.That(preview.AvailableSlots, Is.EqualTo(3));
        }

        [Test]
        public void Extraction_OneSlotShort_IsRejectedWhenThePieceIsNotInTheInventory()
        {
            GemPieceOperationRules.ExtractionPreview preview = GemPieceOperationRules.PreviewExtraction(3, Capacity - 2, Stash);

            Assert.That(preview.CanExtract, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemPieceOperationRules.Reason.InventoryFull));
            Assert.That(preview.GemCount, Is.EqualTo(3));
            Assert.That(preview.AvailableSlots, Is.EqualTo(2));
        }

        [Test]
        public void Extraction_CountsTheSlotOfAnInventoryPiece()
        {
            // 29 of 30 slots held, the destroyed piece is one of them: one free slot plus the piece's own slot hold two gems.
            GemPieceOperationRules.ExtractionPreview preview = GemPieceOperationRules.PreviewExtraction(2, Capacity - 1, Inventory);

            Assert.That(preview.CanExtract, Is.True);
            Assert.That(preview.AvailableSlots, Is.EqualTo(2));
        }

        [Test]
        public void Extraction_FullInventoryWithTheInventoryPiece_HoldsExactlyOneGem()
        {
            Assert.That(GemPieceOperationRules.PreviewExtraction(1, Capacity, Inventory).CanExtract, Is.True);
            GemPieceOperationRules.ExtractionPreview two = GemPieceOperationRules.PreviewExtraction(2, Capacity, Inventory);
            Assert.That(two.CanExtract, Is.False);
            Assert.That(two.Rejection, Is.EqualTo(GemPieceOperationRules.Reason.InventoryFull));
        }

        [Test]
        public void Extraction_FullInventoryWithAPieceElsewhere_FreesNoSlot()
        {
            GemPieceOperationRules.ExtractionPreview preview = GemPieceOperationRules.PreviewExtraction(1, Capacity, Stash);

            Assert.That(preview.CanExtract, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemPieceOperationRules.Reason.InventoryFull));
            Assert.That(preview.AvailableSlots, Is.EqualTo(0));
        }

        [Test]
        public void Extraction_OfAnEquippedPiece_FreesNoInventorySlot()
        {
            // Destroying an equipped piece vacates an equipment slot, never an Inventory slot.
            GemPieceOperationRules.ExtractionPreview full = GemPieceOperationRules.PreviewExtraction(1, Capacity, Equipped);
            GemPieceOperationRules.ExtractionPreview room = GemPieceOperationRules.PreviewExtraction(2, Capacity - 2, Equipped);
            GemPieceOperationRules.ExtractionPreview oneShort = GemPieceOperationRules.PreviewExtraction(2, Capacity - 1, Equipped);

            Assert.That(full.CanExtract, Is.False);
            Assert.That(full.Rejection, Is.EqualTo(GemPieceOperationRules.Reason.InventoryFull));
            Assert.That(full.AvailableSlots, Is.EqualTo(0));
            Assert.That(room.CanExtract, Is.True);
            Assert.That(room.AvailableSlots, Is.EqualTo(2));
            Assert.That(oneShort.CanExtract, Is.False);
            Assert.That(oneShort.AvailableSlots, Is.EqualTo(1));
        }

        [Test]
        public void Extraction_WithoutGems_ReportsNoGemsBeforeCapacity()
        {
            GemPieceOperationRules.ExtractionPreview preview = GemPieceOperationRules.PreviewExtraction(0, Capacity, Stash);

            Assert.That(preview.Rejection, Is.EqualTo(GemPieceOperationRules.Reason.NoGemsInstalled));
        }

        // TASK-366 (Doc 23 section 9, Doc 25 section 11): the Blacksmith serves any compatible piece, physical or magic, so
        // removal depends only on the installed gems (magic weapons are covered end to end in TownGemPieceOperationSessionTests).
        [TestCase(1)]
        [TestCase(2)]
        public void Removal_AtTheBlacksmith_AcceptsAnyPieceWithGems(int gems)
        {
            GemPieceOperationRules.RemovalPreview preview = GemPieceOperationRules.PreviewRemoval(gems);

            Assert.That(preview.CanRemove, Is.True);
            Assert.That(preview.Rejection, Is.EqualTo(GemPieceOperationRules.Reason.None));
            Assert.That(preview.GemCount, Is.EqualTo(gems));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void Removal_WithoutInstalledGems_IsRejected(int gems)
        {
            GemPieceOperationRules.RemovalPreview preview = GemPieceOperationRules.PreviewRemoval(gems);

            Assert.That(preview.CanRemove, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemPieceOperationRules.Reason.NoGemsInstalled));
            Assert.That(preview.GemCount, Is.Zero);
        }
    }
}
#endif
