#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>Local Party summary shown by the Town Raid preparation panel when no preparation exists.</summary>
    public sealed class TownRaidPreparationPartySummaryTests
    {
        private static readonly ProfileId Local = new("11111111111111111111111111111111");
        private static readonly ProfileId Companion = new("22222222222222222222222222222222");
        private static readonly ProfileId Stranger = new("33333333333333333333333333333333");

        [Test]
        public void DefaultSummary_IsNone()
        {
            TownRaidPreparationPartySummary summary = default;

            Assert.That(summary.Kind, Is.EqualTo(TownRaidPreparationPartySummaryKind.None));
            Assert.That(summary.LocalDisplayName, Is.Empty);
            Assert.That(summary.CompanionDisplayName, Is.Empty);
            Assert.That(TownRaidPreparationPartySummary.None, Is.EqualTo(summary));
        }

        [Test]
        public void SoloParty_IsSoloWithoutCompanion()
        {
            var party = new TownPartySnapshot(1, Local, new[] { Local }, 1);

            TownRaidPreparationPartySummary summary =
                TownRaidPreparationPartySummary.FromParty(party, Local, "Astra", "ignored");

            Assert.That(summary.Kind, Is.EqualTo(TownRaidPreparationPartySummaryKind.Solo));
            Assert.That(summary.LocalDisplayName, Is.EqualTo("Astra"));
            Assert.That(summary.CompanionDisplayName, Is.Empty);
        }

        [Test]
        public void DuoParty_ExposesLocalAndCompanionNames()
        {
            var party = new TownPartySnapshot(2, Local, new[] { Local, Companion }, 1);

            TownRaidPreparationPartySummary summary =
                TownRaidPreparationPartySummary.FromParty(party, Local, "Astra", "Kael");

            Assert.That(summary.Kind, Is.EqualTo(TownRaidPreparationPartySummaryKind.Duo));
            Assert.That(summary.LocalDisplayName, Is.EqualTo("Astra"));
            Assert.That(summary.CompanionDisplayName, Is.EqualTo("Kael"));
        }

        [Test]
        public void DuoParty_WithUnresolvedNames_NormalizesBlankNamesToEmpty()
        {
            var party = new TownPartySnapshot(2, Local, new[] { Local, Companion }, 1);

            TownRaidPreparationPartySummary summary =
                TownRaidPreparationPartySummary.FromParty(party, Local, null, "   ");

            Assert.That(summary.Kind, Is.EqualTo(TownRaidPreparationPartySummaryKind.Duo));
            Assert.That(summary.LocalDisplayName, Is.Empty);
            Assert.That(summary.CompanionDisplayName, Is.Empty);
        }

        [Test]
        public void PartyThatDoesNotContainTheLocalPlayer_IsNone()
        {
            var party = new TownPartySnapshot(3, Companion, new[] { Companion, Stranger }, 1);

            Assert.That(
                TownRaidPreparationPartySummary.FromParty(party, Local, "Astra", "Kael").Kind,
                Is.EqualTo(TownRaidPreparationPartySummaryKind.None));
        }

        [Test]
        public void InvalidParty_IsNone()
        {
            // Revision 0 is not a valid authoritative party observation.
            var party = new TownPartySnapshot(4, Local, new[] { Local }, 0);

            Assert.That(
                TownRaidPreparationPartySummary.FromParty(party, Local, "Astra", null).Kind,
                Is.EqualTo(TownRaidPreparationPartySummaryKind.None));
            Assert.That(
                TownRaidPreparationPartySummary.FromParty(default, Local, "Astra", null).Kind,
                Is.EqualTo(TownRaidPreparationPartySummaryKind.None));
        }

        [Test]
        public void Equality_ComparesKindAndNames_SoPresentersCanSkipUnchangedRefreshes()
        {
            var party = new TownPartySnapshot(2, Local, new[] { Local, Companion }, 1);
            TownRaidPreparationPartySummary first = TownRaidPreparationPartySummary.FromParty(party, Local, "Astra", "Kael");
            TownRaidPreparationPartySummary same = TownRaidPreparationPartySummary.FromParty(party, Local, "Astra", "Kael");
            TownRaidPreparationPartySummary renamed = TownRaidPreparationPartySummary.FromParty(party, Local, "Astra", "Kaela");

            Assert.That(first, Is.EqualTo(same));
            Assert.That(first == same, Is.True);
            Assert.That(first, Is.Not.EqualTo(renamed));
            Assert.That(first != renamed, Is.True);
        }
    }
}
#endif
