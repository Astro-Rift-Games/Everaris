using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Progression
{
    public sealed class RaidResultsLootSummaryBuilderTests
    {
        private static readonly LootId Coin = new("coin");
        private static readonly LootId Sword = new("sword");
        private static readonly LootId Herb = new("herb");
        private static readonly LootId TrainingDagger = new("training_dagger");

        [Test]
        public void TryBuildExtracted_KeepsOnlyEligibleQuantitiesAndSumsTheirValue()
        {
            var eligibility = CreateEligibility(
                new RaidLootEligibilityEntry(Coin, 10, 4),
                new RaidLootEligibilityEntry(Sword, 1, 0),
                new RaidLootEligibilityEntry(Herb, 3, 3));
            var values = new FakeValueSource { [Coin] = 5, [Sword] = 100, [Herb] = 7 };

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(
                    eligibility, values, out RaidResultsLootSummary summary, out string error),
                Is.True,
                error);

            Assert.That(summary.Kind, Is.EqualTo(RaidResultsLootKind.Extracted));
            Assert.That(summary.Entries.Count, Is.EqualTo(2));
            Assert.That(summary.Entries[0], Is.EqualTo(new RaidResultsLootEntry(Coin, 4)));
            Assert.That(summary.Entries[1], Is.EqualTo(new RaidResultsLootEntry(Herb, 3)));
            Assert.That(summary.TotalValue, Is.EqualTo(4 * 5 + 3 * 7));
        }

        [Test]
        public void TryBuildExtracted_OmitsEverythingBroughtFromTown()
        {
            var eligibility = CreateEligibility(new RaidLootEligibilityEntry(Sword, 1, 0));

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(
                    eligibility, new FakeValueSource { [Sword] = 100 },
                    out RaidResultsLootSummary summary, out _),
                Is.True);

            Assert.That(summary.Entries, Is.Empty);
            Assert.That(summary.TotalValue, Is.Zero);
        }

        [Test]
        public void TryBuildExtracted_FromTheProductiveCatalogs_NeverListsATrainingWeaponTheExtractorBroughtFromTown()
        {
            var values = AssetDatabase.LoadAssetAtPath<RaidLootValueCatalog>(
                "Assets/Scriptable Objects/RaidLootValueCatalog.asset");
            Assert.That(values, Is.Not.Null);
            var profile = new ProfileId("alpha");
            RaidTeamId.TryCreate(1, out RaidTeamId team);
            Assert.That(
                RaidInitialAffiliationSnapshot.TryCreate(new[] { new RaidLaunchParticipant(profile, team) }, out var affiliations),
                Is.True);
            Assert.That(RaidParticipantIdAssignment.TryResolve(new[] { profile }, profile, out RaidParticipantId extractor), Is.True);
            Assert.That(RaidLootOrigin.TryCreatePlayer(extractor, out RaidLootOrigin own), Is.True);
            LootId arminSword = new("arming_sword");

            // The Trainer-issued dagger is the extractor's own Town loadout; the sword was found in the Dungeon.
            Assert.That(
                RaidLootEligibilityResolver.TryResolve(
                    extractor,
                    new[] { new LootEntry(TrainingDagger, 1, isEquipmentUnit: true), new LootEntry(arminSword, 1, isEquipmentUnit: true) },
                    new[] { new RaidLootOriginEntry(TrainingDagger, own, 1), new RaidLootOriginEntry(arminSword, RaidLootOrigin.Dungeon, 1) },
                    affiliations,
                    out RaidLootEligibilitySnapshot eligibility,
                    out string error),
                Is.True,
                error);

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(eligibility, values, out RaidResultsLootSummary summary, out error),
                Is.True,
                error);

            Assert.That(summary.Kind, Is.EqualTo(RaidResultsLootKind.Extracted));
            Assert.That(summary.Entries, Is.EqualTo(new[] { new RaidResultsLootEntry(arminSword, 1) }));
            Assert.That(summary.TotalValue, Is.EqualTo(100));
        }

        [Test]
        public void TryBuildExtracted_FailsWhenAnEligibleEntryHasNoValue()
        {
            var eligibility = CreateEligibility(new RaidLootEligibilityEntry(Coin, 2, 2));

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(
                    eligibility, new FakeValueSource(), out _, out string error),
                Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void TryBuildLost_ReportsEveryCarriedUnitIncludingTownItemsWithoutNeedingValues()
        {
            LootEntry[] carried = { new(Coin, 10), new(Sword, 1) };

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    carried, out RaidResultsLootSummary summary, out string error),
                Is.True,
                error);

            Assert.That(summary.Kind, Is.EqualTo(RaidResultsLootKind.Lost));
            Assert.That(summary.Entries.Count, Is.EqualTo(2));
            Assert.That(summary.Entries[0], Is.EqualTo(new RaidResultsLootEntry(Coin, 10)));
            Assert.That(summary.Entries[1], Is.EqualTo(new RaidResultsLootEntry(Sword, 1)));
            Assert.That(summary.TotalValue, Is.Zero);
        }

        [Test]
        public void TryBuildLost_WithExclusion_OmitsExcludedLootAndKeepsTheRest()
        {
            LootEntry[] carried = { new(Coin, 10), new(TrainingDagger, 1, isEquipmentUnit: true), new(Sword, 1) };

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    carried, id => id == TrainingDagger, out RaidResultsLootSummary summary, out string error),
                Is.True,
                error);

            Assert.That(summary.Kind, Is.EqualTo(RaidResultsLootKind.Lost));
            Assert.That(summary.Entries, Is.EqualTo(new[]
            {
                new RaidResultsLootEntry(Coin, 10),
                new RaidResultsLootEntry(Sword, 1)
            }));
            Assert.That(summary.TotalValue, Is.Zero);
        }

        [Test]
        public void TryBuildLost_WithExclusion_ReturnsAnEmptyLostSummaryWhenOnlyExcludedLootWasCarried()
        {
            LootEntry[] carried = { new(TrainingDagger, 1, isEquipmentUnit: true) };

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    carried, id => id == TrainingDagger, out RaidResultsLootSummary summary, out string error),
                Is.True,
                error);

            Assert.That(summary.Kind, Is.EqualTo(RaidResultsLootKind.Lost));
            Assert.That(summary.Entries, Is.Empty);
        }

        [Test]
        public void TryBuildLost_WithExclusion_StillRejectsInvalidOrDuplicateEntriesAndMissingPredicate()
        {
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new[] { new LootEntry(Coin, 1), new LootEntry(Coin, 2) }, id => false, out _, out string duplicateError),
                Is.False);
            Assert.That(duplicateError, Is.Not.Empty);
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new[] { new LootEntry(Coin, 1) }, null, out RaidResultsLootSummary summary, out string missingError),
                Is.False);
            Assert.That(summary, Is.Null);
            Assert.That(missingError, Is.Not.Empty);
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(null, id => false, out _, out _),
                Is.False);
        }

        [Test]
        public void TryBuildLost_AcceptsAnEmptyInventory()
        {
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new List<LootEntry>(), out RaidResultsLootSummary summary, out _),
                Is.True);

            Assert.That(summary.Entries, Is.Empty);
        }

        [Test]
        public void TryBuildLost_RejectsDuplicateOrInvalidEntries()
        {
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new[] { new LootEntry(Coin, 1), new LootEntry(Coin, 2) }, out _, out _),
                Is.False);
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new[] { new LootEntry(Coin, 0) }, out _, out _),
                Is.False);
            Assert.That(RaidResultsLootSummaryBuilder.TryBuildLost(null, out _, out _), Is.False);
        }

        [Test]
        public void TryBuildExtracted_RejectsMissingValueSource()
        {
            var eligibility = CreateEligibility(new RaidLootEligibilityEntry(Coin, 1, 1));

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(eligibility, null, out _, out _),
                Is.False);
        }

        // ---- TASK-344 T6a-5b (S13): equipment is listed piece by piece, never as an aggregate. -------------------------------

        private static readonly LootId Boots = new("boots");

        private static bool IsBoots(LootId lootId) => lootId == Boots;

        [Test]
        public void TryBuildExtracted_AnEquipmentTemplateWithNEligibleGivesNEntriesOfAmountOne()
        {
            var eligibility = CreateEligibility(
                new RaidLootEligibilityEntry(Boots, 4, 3),
                new RaidLootEligibilityEntry(Coin, 10, 4));
            var values = new FakeValueSource { [Boots] = 40, [Coin] = 5 };

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(
                    eligibility, values, IsBoots, out RaidResultsLootSummary summary, out string error),
                Is.True,
                error);

            Assert.That(summary.Entries, Is.EqualTo(new[]
            {
                new RaidResultsLootEntry(Boots, 1),
                new RaidResultsLootEntry(Boots, 1),
                new RaidResultsLootEntry(Boots, 1),
                new RaidResultsLootEntry(Coin, 4)
            }));
            Assert.That(summary.TotalValue, Is.EqualTo(3 * 40 + 4 * 5));
        }

        [Test]
        public void TryBuildExtracted_TheTotalValueIsTheSameWhetherEquipmentIsListedPieceByPieceOrAsAnAggregate()
        {
            var eligibility = CreateEligibility(
                new RaidLootEligibilityEntry(Boots, 3, 3), new RaidLootEligibilityEntry(Coin, 10, 4));
            var values = new FakeValueSource { [Boots] = 40, [Coin] = 5 };

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(
                    eligibility, values, IsBoots, out RaidResultsLootSummary pieceByPiece, out string error),
                Is.True,
                error);
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(
                    eligibility, values, out RaidResultsLootSummary aggregate, out error),
                Is.True,
                error);

            Assert.That(pieceByPiece.Entries.Count, Is.EqualTo(4));
            Assert.That(aggregate.Entries.Count, Is.EqualTo(2));
            Assert.That(pieceByPiece.TotalValue, Is.EqualTo(aggregate.TotalValue));
        }

        [Test]
        public void TryBuildExtracted_AnEquipmentTemplateWithNothingEligibleGivesNoEntry()
        {
            var eligibility = CreateEligibility(new RaidLootEligibilityEntry(Boots, 2, 0));

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(
                    eligibility, new FakeValueSource { [Boots] = 40 }, IsBoots,
                    out RaidResultsLootSummary summary, out _),
                Is.True);

            Assert.That(summary.Entries, Is.Empty);
        }

        [Test]
        public void TryBuildExtracted_StillRejectsARepeatedNonEquipmentLootId()
        {
            var eligibility = CreateEligibility(
                new RaidLootEligibilityEntry(Coin, 2, 2), new RaidLootEligibilityEntry(Coin, 3, 3));

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(
                    eligibility, new FakeValueSource { [Coin] = 5 }, IsBoots, out _, out string error),
                Is.False);
            Assert.That(error, Does.Contain("duplicate"));
        }

        [Test]
        public void TryBuildExtracted_RejectsMoreEntriesThanTheRaidCanCarry_WithoutExpandingThem()
        {
            var eligibility = CreateEligibility(
                new RaidLootEligibilityEntry(Boots, int.MaxValue, int.MaxValue));

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildExtracted(
                    eligibility, new FakeValueSource { [Boots] = 1 }, IsBoots, out _, out string error),
                Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void TryBuildLost_ListsAnEquipmentStackOfNAsNPieces_AndKeepsTheNonEquipmentAmount()
        {
            LootEntry[] carried = { new(Coin, 10), new(Boots, 3) };

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    carried, static _ => false, IsBoots, out RaidResultsLootSummary summary, out string error),
                Is.True,
                error);

            Assert.That(summary.Entries, Is.EqualTo(new[]
            {
                new RaidResultsLootEntry(Coin, 10),
                new RaidResultsLootEntry(Boots, 1),
                new RaidResultsLootEntry(Boots, 1),
                new RaidResultsLootEntry(Boots, 1)
            }));
            Assert.That(summary.TotalValue, Is.Zero);
        }

        [Test]
        public void TryBuildLost_AcceptsRepeatedEquipmentUnitEntries_WithoutAnEquipmentRule()
        {
            // Equipment units arrive as flagged amount-1 entries, so the unit flag alone makes a repeat legal.
            LootEntry[] carried =
            {
                new(Sword, 1, isEquipmentUnit: true), new(Coin, 2), new(Sword, 1, isEquipmentUnit: true)
            };

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(carried, out RaidResultsLootSummary summary, out string error),
                Is.True,
                error);

            Assert.That(summary.Entries, Is.EqualTo(new[]
            {
                new RaidResultsLootEntry(Sword, 1),
                new RaidResultsLootEntry(Coin, 2),
                new RaidResultsLootEntry(Sword, 1)
            }));
        }

        [Test]
        public void TryBuildLost_StillRejectsARepeatedNonEquipmentLootId_EvenWhenAnEquipmentRuleIsGiven()
        {
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new[] { new LootEntry(Coin, 1), new LootEntry(Coin, 2) }, static _ => false, IsBoots, out _, out string error),
                Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new[] { new LootEntry(Coin, 1) }, static _ => false, null, out _, out _),
                Is.False);
        }

        [Test]
        public void TryBuildLost_ExcludedEquipmentIsOmittedPieceByPiece()
        {
            LootEntry[] carried =
            {
                new(TrainingDagger, 1, isEquipmentUnit: true), new(Boots, 2), new(TrainingDagger, 1, isEquipmentUnit: true)
            };

            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    carried, id => id == TrainingDagger, IsBoots, out RaidResultsLootSummary summary, out string error),
                Is.True,
                error);

            Assert.That(summary.Entries, Is.EqualTo(new[]
            {
                new RaidResultsLootEntry(Boots, 1), new RaidResultsLootEntry(Boots, 1)
            }));
        }

        [Test]
        public void TryBuildLost_RejectsMoreEntriesThanTheRaidCanCarry_WithoutExpandingThem()
        {
            Assert.That(
                RaidResultsLootSummaryBuilder.TryBuildLost(
                    new[] { new LootEntry(Boots, int.MaxValue) }, static _ => false, IsBoots, out _, out string error),
                Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void CreateEquipmentPredicate_RecognisesTemplatesOfTheSnapshotUnitsAndTheCatalog()
        {
            var units = new[] { new ExpeditionEquipmentUnit(Boots, RaidLootOrigin.Dungeon, default) };

            Func<LootId, bool> fromUnits = RaidResultsLootSummaryBuilder.CreateEquipmentPredicate(units, null);

            Assert.That(fromUnits(Boots), Is.True);
            Assert.That(fromUnits(Coin), Is.False);
            Assert.That(RaidResultsLootSummaryBuilder.CreateEquipmentPredicate(null, null)(Boots), Is.False);

            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(catalog, Is.Not.Null);
            Func<LootId, bool> fromCatalog = RaidResultsLootSummaryBuilder.CreateEquipmentPredicate(null, catalog);
            Assert.That(fromCatalog(new LootId("arming_sword")), Is.True);
            Assert.That(fromCatalog(new LootId("unknown_template")), Is.False);
        }

        private static RaidLootEligibilitySnapshot CreateEligibility(
            params RaidLootEligibilityEntry[] entries)
        {
            long total = 0;
            long eligible = 0;
            foreach (RaidLootEligibilityEntry entry in entries)
            {
                total += entry.TotalAmount;
                eligible += entry.EligibleAmount;
            }

            return new RaidLootEligibilitySnapshot(entries, total, eligible);
        }

        private sealed class FakeValueSource : IRaidLootValueSource
        {
            private readonly Dictionary<LootId, long> _values = new();

            public long this[LootId lootId]
            {
                set => _values[lootId] = value;
            }

            public bool TryGetValuePerUnit(LootId lootId, out long valuePerUnit) =>
                _values.TryGetValue(lootId, out valuePerUnit);
        }
    }
}
