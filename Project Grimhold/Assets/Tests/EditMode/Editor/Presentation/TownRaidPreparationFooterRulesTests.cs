#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>Status line, caption and action visibility of the Waiting-state footer.</summary>
    public sealed class TownRaidPreparationFooterRulesTests
    {
        private const TownRaidPreparationPresentation.WeaponReadiness Missing = TownRaidPreparationPresentation.WeaponReadiness.Missing;

        [Test]
        public void Status_NamesWhoIsMissing_LocalIncluded()
        {
            // Local (member 3) and 5 others are not ready: 6 missing in total.
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(16, 3, i => i != 3 && i < 11);

            TownRaidPreparationFooterStatus status = TownRaidPreparationFooterRules.Resolve(presentation, null, null, false);

            Assert.That(status.Text, Is.EqualTo("No se puede iniciar: faltás vos y 5 más."));
            Assert.That(status.Tone, Is.EqualTo(TownRaidPreparationTone.Pending));
        }

        [Test]
        public void Status_WhenOnlyTheLocalMemberIsMissing()
        {
            TownRaidPreparationPresentation presentation =
                TownRaidPreparationFixtures.Build(3, 2, i => i != 2);

            Assert.That(TownRaidPreparationFooterRules.Resolve(presentation, null, null, false).Text,
                Is.EqualTo("No se puede iniciar: faltás vos."));
        }

        [Test]
        public void Status_WhenOthersAreMissingAndTheLocalMemberIsReady()
        {
            Assert.That(TownRaidPreparationFooterRules.Resolve(
                TownRaidPreparationFixtures.Build(4, 0, i => i < 3), null, null, false).Text,
                Is.EqualTo("No se puede iniciar: falta 1 participante."));
            Assert.That(TownRaidPreparationFooterRules.Resolve(
                TownRaidPreparationFixtures.Build(5, 0, i => i < 3), null, null, false).Text,
                Is.EqualTo("No se puede iniciar: faltan 2 participantes."));
        }

        [Test]
        public void Status_AllReady_HostMayStart_GuestWaitsForTheHost()
        {
            TownRaidPreparationFooterStatus host = TownRaidPreparationFooterRules.Resolve(
                TownRaidPreparationFixtures.Build(4, 0, _ => true), null, null, false);
            TownRaidPreparationFooterStatus guest = TownRaidPreparationFooterRules.Resolve(
                TownRaidPreparationFixtures.Build(4, 2, _ => true), null, null, false);

            Assert.That(host.Text, Is.EqualTo("Todos listos. Podés iniciar la expedición."));
            Assert.That(guest.Text, Is.EqualTo("Todos listos. Falta que el Host inicie la expedición."));
            Assert.That(host.Tone, Is.EqualTo(TownRaidPreparationTone.Ready));
            Assert.That(guest.Tone, Is.EqualTo(TownRaidPreparationTone.Ready));
        }

        [Test]
        public void Status_MissingWeaponBeforeReadyExplainsTheFix()
        {
            TownRaidPreparationPresentation presentation =
                TownRaidPreparationFixtures.Build(4, 2, i => i != 2, weapon: Missing);

            TownRaidPreparationFooterStatus status = TownRaidPreparationFooterRules.Resolve(presentation, null, null, false);

            Assert.That(status.Text, Is.EqualTo("Necesitás un arma equipada para salir de expedición. Pedile una al Entrenador."));
            Assert.That(status.Tone, Is.EqualTo(TownRaidPreparationTone.Failed));
        }

        [Test]
        public void Status_MissingWeaponIsIgnoredOnceTheLocalMemberIsReady()
        {
            TownRaidPreparationPresentation presentation =
                TownRaidPreparationFixtures.Build(3, 1, i => i != 0, weapon: Missing);

            Assert.That(TownRaidPreparationFooterRules.Resolve(presentation, null, null, false).Text,
                Does.StartWith("No se puede iniciar"));
        }

        [Test]
        public void Status_AwaitingPartyCompletionOutranksTheSummary()
        {
            TownRaidPreparationPresentation presentation =
                TownRaidPreparationFixtures.Build(3, 2, i => i != 2, weapon: Missing);

            TownRaidPreparationFooterStatus status = TownRaidPreparationFooterRules.Resolve(presentation, null, null, true);

            Assert.That(status.Text, Is.EqualTo("Tu compañero sigue en la Dungeon. Esperá a que termine su expedición."));
            Assert.That(status.Tone, Is.EqualTo(TownRaidPreparationTone.Pending));
        }

        [Test]
        public void Status_ANoticeOutranksEverythingElse()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(3, 2, i => i != 2);

            TownRaidPreparationFooterStatus status = TownRaidPreparationFooterRules.Resolve(
                presentation, "Todos los integrantes deben marcar Listo antes de iniciar.", "Código copiado.", true);

            Assert.That(status.Text, Is.EqualTo("Todos los integrantes deben marcar Listo antes de iniciar."));
            Assert.That(status.Tone, Is.EqualTo(TownRaidPreparationTone.Failed));
        }

        [Test]
        public void Status_ATransientMessageOutranksTheSummaryButNotANotice()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(3, 2, i => i != 2);

            TownRaidPreparationFooterStatus status = TownRaidPreparationFooterRules.Resolve(
                presentation, null, "Código copiado.", false);

            Assert.That(status.Text, Is.EqualTo("Código copiado."));
            Assert.That(status.Tone, Is.EqualTo(TownRaidPreparationTone.Neutral));
        }

        [Test]
        public void Status_WhileLaunchingNamesTheHostThatStartedTheExpedition()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(
                3, 0, _ => true, state: TownRaidPreparationState.Launching);

            TownRaidPreparationFooterStatus status = TownRaidPreparationFooterRules.Resolve(presentation, null, null, false);

            Assert.That(status.Text, Is.EqualTo(TownRaidPreparationLaunchRules.FooterStatus(presentation).Text));
            Assert.That(status.Text, Is.EqualTo("Expedición iniciada por Member 0."));
        }

        [Test]
        public void ReadyButtonLabel_TogglesBetweenReadyAndCancel()
        {
            Assert.That(TownRaidPreparationFooterRules.ReadyButtonLabel(false), Is.EqualTo("Estoy Listo"));
            Assert.That(TownRaidPreparationFooterRules.ReadyButtonLabel(true), Is.EqualTo("Cancelar Listo"));
        }

        [Test]
        public void ButtonLabels_AreTheMockupTexts()
        {
            Assert.That(TownRaidPreparationFooterRules.LeaveLabel, Is.EqualTo("Abandonar"));
            Assert.That(TownRaidPreparationFooterRules.StartLabel, Is.EqualTo("Iniciar Expedición"));
        }

        [Test]
        public void Status_ACancellationNoticeKeepsThePendingToneTheNoPreparationLineUses()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(3, 2, i => i != 2);

            TownRaidPreparationFooterStatus cancelled = TownRaidPreparationFooterRules.Resolve(
                presentation, "Se canceló la expedición: un integrante se desconectó.", null, false,
                TownRaidPreparationTone.Pending);
            TownRaidPreparationFooterStatus refused = TownRaidPreparationFooterRules.Resolve(
                presentation, "Todos los integrantes deben marcar Listo antes de iniciar.", null, false);

            Assert.That(cancelled.Tone, Is.EqualTo(TownRaidPreparationTone.Pending));
            Assert.That(cancelled.Text, Is.EqualTo("Se canceló la expedición: un integrante se desconectó."));
            Assert.That(refused.Tone, Is.EqualTo(TownRaidPreparationTone.Failed), "a refusal stays a failure by default");
        }

        [Test]
        public void StartIsOfferedToTheHostAndGuestsSeeAnInfoBoxInstead()
        {
            TownRaidPreparationPresentation host = TownRaidPreparationFixtures.Build(3, 0, _ => true);
            TownRaidPreparationPresentation guest = TownRaidPreparationFixtures.Build(3, 1, _ => true);

            Assert.That(TownRaidPreparationFooterRules.ShowStartButton(host), Is.True);
            Assert.That(TownRaidPreparationFooterRules.ShowWaitingForHost(host), Is.False);
            Assert.That(TownRaidPreparationFooterRules.ShowStartButton(guest), Is.False);
            Assert.That(TownRaidPreparationFooterRules.ShowWaitingForHost(guest), Is.True);
            Assert.That(TownRaidPreparationFooterRules.WaitingForHostText, Is.EqualTo("Esperando al Host de la Raid"));
        }

        [Test]
        public void Caption_ExplainsTheProvisionalTeams()
        {
            Assert.That(TownRaidPreparationFooterRules.Caption,
                Is.EqualTo("Equipos provisionales: siguen a las Party y se fijan al iniciar la expedición."));
        }
    }
}
#endif
