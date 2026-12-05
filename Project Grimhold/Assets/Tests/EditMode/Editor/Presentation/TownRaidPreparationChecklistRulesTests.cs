#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>The "PARA INICIAR LA EXPEDICIÓN" checklist of the Waiting-state panel.</summary>
    public sealed class TownRaidPreparationChecklistRulesTests
    {
        private const TownRaidPreparationPresentation.WeaponReadiness Ready = TownRaidPreparationPresentation.WeaponReadiness.Ready;
        private const TownRaidPreparationPresentation.WeaponReadiness Missing = TownRaidPreparationPresentation.WeaponReadiness.Missing;
        private const TownRaidPreparationPresentation.WeaponReadiness Unknown = TownRaidPreparationPresentation.WeaponReadiness.Unknown;

        [Test]
        public void Items_ListWeaponReadyCountHostAndFriendlyFireInOrder()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(16, 0, i => i < 10);

            TownRaidPreparationChecklistItem[] items = TownRaidPreparationChecklistRules.Build(presentation);

            Assert.That(items, Has.Length.EqualTo(4));
            Assert.That(items[0].Text, Is.EqualTo("Tu arma equipada"));
            Assert.That(items[1].Text, Is.EqualTo("Participantes listos: 10 de 16"));
            Assert.That(items[2].Text, Is.EqualTo("Inicia el Host de la Raid: Member 0"));
            Assert.That(items[3].Text, Is.EqualTo("Fuego amigo: Desactivado"));
        }

        [TestCase(Ready, TownRaidPreparationTone.Ready)]
        [TestCase(Missing, TownRaidPreparationTone.Failed)]
        [TestCase(Unknown, TownRaidPreparationTone.Neutral)]
        public void WeaponItem_ShowsTheTriStateOfTheLocalWeapon(
            TownRaidPreparationPresentation.WeaponReadiness readiness, TownRaidPreparationTone tone)
        {
            TownRaidPreparationPresentation presentation =
                TownRaidPreparationFixtures.Build(2, 1, _ => true, weapon: readiness);

            Assert.That(TownRaidPreparationChecklistRules.Build(presentation)[0].Tone, Is.EqualTo(tone));
        }

        [Test]
        public void ReadyItem_IsPendingUntilEveryMemberIsReady()
        {
            Assert.That(TownRaidPreparationChecklistRules.Build(
                TownRaidPreparationFixtures.Build(4, 0, i => i < 3))[1].Tone, Is.EqualTo(TownRaidPreparationTone.Pending));
            Assert.That(TownRaidPreparationChecklistRules.Build(
                TownRaidPreparationFixtures.Build(4, 0, _ => true))[1].Tone, Is.EqualTo(TownRaidPreparationTone.Ready));
        }

        [Test]
        public void FriendlyFireItem_IsNeutralWhetherEnabledOrNot()
        {
            // S4e: a neutral setting must not read as a failed prerequisite.
            TownRaidPreparationChecklistItem off = TownRaidPreparationChecklistRules.Build(
                TownRaidPreparationFixtures.Build(2, 0, _ => true, friendlyFire: false))[3];
            TownRaidPreparationChecklistItem on = TownRaidPreparationChecklistRules.Build(
                TownRaidPreparationFixtures.Build(2, 0, _ => true, friendlyFire: true))[3];

            Assert.That(off.Text, Is.EqualTo("Fuego amigo: Desactivado"));
            Assert.That(on.Text, Is.EqualTo("Fuego amigo: Activado"));
            Assert.That(off.Tone, Is.EqualTo(TownRaidPreparationTone.Neutral));
            Assert.That(on.Tone, Is.EqualTo(TownRaidPreparationTone.Neutral));
            Assert.That(TownRaidPreparationChecklistRules.Build(
                TownRaidPreparationFixtures.Build(2, 0, _ => true))[2].Tone, Is.EqualTo(TownRaidPreparationTone.Neutral));
        }

        [Test]
        public void ChangeFriendlyFire_IsOnlyOfferedToTheHostWhileWaiting()
        {
            Assert.That(TownRaidPreparationChecklistRules.ShowFriendlyFireChange(
                TownRaidPreparationFixtures.Build(3, 0, _ => false)), Is.True);
            Assert.That(TownRaidPreparationChecklistRules.ShowFriendlyFireChange(
                TownRaidPreparationFixtures.Build(3, 2, _ => false)), Is.False);
            Assert.That(TownRaidPreparationChecklistRules.ShowFriendlyFireChange(
                TownRaidPreparationFixtures.Build(3, 0, _ => true, state: TownRaidPreparationState.Launching)), Is.False);
        }
    }
}
#endif
