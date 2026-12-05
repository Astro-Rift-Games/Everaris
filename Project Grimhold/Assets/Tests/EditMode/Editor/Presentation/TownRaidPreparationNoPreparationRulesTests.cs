#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>Texts of the no-preparation panel ("Tablón de la expedición") and its "Tu Party" block.</summary>
    public sealed class TownRaidPreparationNoPreparationRulesTests
    {
        private static readonly ProfileId Local = new("local");
        private static readonly ProfileId Companion = new("companion");

        [Test]
        public void Constants_MatchTheMockupInVoseo()
        {
            Assert.That(TownRaidPreparationNoPreparationRules.Subtitle, Is.EqualTo("Creá una Raid o ingresá el código de una existente"));
            Assert.That(TownRaidPreparationNoPreparationRules.CreateTitle, Is.EqualTo("Crear una Raid"));
            Assert.That(TownRaidPreparationNoPreparationRules.CreateLines, Is.EqualTo(new[]
            {
                "Vas a ser el Host de la Raid.",
                "Vas a recibir un código de 6 números para compartirlo con quien quieras.",
                "Entran hasta 16 participantes."
            }));
            Assert.That(TownRaidPreparationNoPreparationRules.CreateButtonLabel, Is.EqualTo("Crear Raid"));
            Assert.That(TownRaidPreparationNoPreparationRules.JoinTitle, Is.EqualTo("Unirse a una Raid"));
            Assert.That(TownRaidPreparationNoPreparationRules.CodeLabel, Is.EqualTo("Código de 6 números"));
            Assert.That(TownRaidPreparationNoPreparationRules.CodeHelper, Is.EqualTo("Te lo comparte quien creó la Raid."));
            Assert.That(TownRaidPreparationNoPreparationRules.JoinButtonLabel, Is.EqualTo("Unirse con este código"));
            Assert.That(TownRaidPreparationNoPreparationRules.PartyTitle, Is.EqualTo("Tu Party"));
            Assert.That(TownRaidPreparationNoPreparationRules.PartyRule,
                Is.EqualTo("La Party no entra sola a la Raid: cada integrante se une con el código."));
            Assert.That(TownRaidPreparationNoPreparationRules.ReconnectLabel, Is.EqualTo("Volver a la raid"));
            Assert.That(TownRaidPreparationNoPreparationRules.DiscardReconnectLabel, Is.EqualTo("Descartar reconexión"));
        }

        [Test]
        public void CreateLines_NameTheRaidCapacityFromTheSharedRule()
        {
            Assert.That(TownRaidPreparationNoPreparationRules.CreateLines[2],
                Is.EqualTo($"Entran hasta {TownRaidPreparationRules.MaxMembers} participantes."));
        }

        [Test]
        public void PartyHeadline_NamesTheCompanionOfADuoAndOtherwiseJustSolo()
        {
            Assert.That(TownRaidPreparationNoPreparationRules.PartyHeadline(Summary("Aldric", "Kael")), Is.EqualTo("Dúo con Kael"));
            Assert.That(TownRaidPreparationNoPreparationRules.PartyHeadline(Summary("Aldric", "")), Is.EqualTo("Dúo"),
                "A Duo whose partner name did not resolve never prints a dangling 'con'.");
            Assert.That(TownRaidPreparationNoPreparationRules.PartyHeadline(Solo("Aldric")), Is.EqualTo("Solo"));
            Assert.That(TownRaidPreparationNoPreparationRules.PartyHeadline(TownRaidPreparationPartySummary.None), Is.Empty);
        }

        [Test]
        public void ShowParty_IsHiddenWithoutAResolvedTownParty()
        {
            Assert.That(TownRaidPreparationNoPreparationRules.ShowParty(Summary("Aldric", "Kael")), Is.True);
            Assert.That(TownRaidPreparationNoPreparationRules.ShowParty(Solo("Aldric")), Is.True);
            Assert.That(TownRaidPreparationNoPreparationRules.ShowParty(TownRaidPreparationPartySummary.None), Is.False);
        }

        [Test]
        public void PortraitLabels_MarkTheLocalPlayerAndFallBackWhenNamesAreUnresolved()
        {
            Assert.That(TownRaidPreparationNoPreparationRules.LocalPortraitLabel(Summary("Aldric", "Kael")), Is.EqualTo("Aldric · vos"));
            Assert.That(TownRaidPreparationNoPreparationRules.CompanionPortraitLabel(Summary("Aldric", "Kael")), Is.EqualTo("Kael"));
            Assert.That(TownRaidPreparationNoPreparationRules.LocalPortraitLabel(Summary("", "Kael")), Is.EqualTo("Vos"));
            Assert.That(TownRaidPreparationNoPreparationRules.CompanionPortraitLabel(Summary("Aldric", "")), Is.EqualTo("Compañero"));
        }

        [Test]
        public void PortraitCount_IsTwoForADuoOneForSoloAndZeroForNone()
        {
            Assert.That(TownRaidPreparationNoPreparationRules.PortraitCount(Summary("Aldric", "Kael")), Is.EqualTo(2));
            Assert.That(TownRaidPreparationNoPreparationRules.PortraitCount(Solo("Aldric")), Is.EqualTo(1));
            Assert.That(TownRaidPreparationNoPreparationRules.PortraitCount(TownRaidPreparationPartySummary.None), Is.EqualTo(0));
        }

        [Test]
        public void ShowsNotice_HidesTheDefaultHintAndTheValidationThatLivesUnderTheCodeField()
        {
            Assert.That(TownRaidPreparationNoPreparationRules.ShowsNotice(TownRaidPreparationNoPreparationRules.DefaultStatus), Is.False);
            Assert.That(TownRaidPreparationNoPreparationRules.ShowsNotice(TownRaidPreparationCodeRules.InvalidCodeMessage), Is.False);
            Assert.That(TownRaidPreparationNoPreparationRules.ShowsNotice(""), Is.False);
            Assert.That(TownRaidPreparationNoPreparationRules.ShowsNotice(null), Is.False);
            Assert.That(TownRaidPreparationNoPreparationRules.ShowsNotice(TownRaidPreparationView.AwaitingPartyCompletionMessage), Is.True);
            Assert.That(TownRaidPreparationNoPreparationRules.ShowsNotice("No existe ninguna preparación con ese código."), Is.True);
        }

        private static TownRaidPreparationPartySummary Summary(string local, string companion)
        {
            var party = new TownPartySnapshot(1, Local, new[] { Local, Companion }, 1);
            return TownRaidPreparationPartySummary.FromParty(party, Local, local, companion);
        }

        private static TownRaidPreparationPartySummary Solo(string local)
        {
            var party = new TownPartySnapshot(1, Local, new[] { Local }, 1);
            return TownRaidPreparationPartySummary.FromParty(party, Local, local, null);
        }
    }
}
#endif
