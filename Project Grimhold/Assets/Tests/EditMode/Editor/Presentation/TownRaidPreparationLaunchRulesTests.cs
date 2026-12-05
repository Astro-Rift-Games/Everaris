#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>Launch overlay ("Iniciando la expedición") and "Conectando" texts, progress and switch (mockup states 6 and 7).</summary>
    public sealed class TownRaidPreparationLaunchRulesTests
    {
        private static TownRaidPreparationPresentation Launching(
            int count, int local, System.Func<int, bool> acknowledged, System.Func<int, int> teamOrdinal = null) =>
            TownRaidPreparationFixtures.Build(
                count, local, _ => true, state: TownRaidPreparationState.Launching,
                acknowledged: acknowledged, teamOrdinal: teamOrdinal);

        [Test]
        public void Constants_MatchTheMockup()
        {
            Assert.That(TownRaidPreparationLaunchRules.Title, Is.EqualTo("Iniciando la expedición"));
            Assert.That(TownRaidPreparationLaunchRules.ConfirmCaption,
                Is.EqualTo("No cierres el juego. La preparación ya no se puede modificar."));
            Assert.That(TownRaidPreparationLaunchRules.ConnectingTitle, Is.EqualTo("Conectando"));
            Assert.That(TownRaidPreparationLaunchRules.ConnectedCaption,
                Is.EqualTo("La expedición ya comenzó para todos los participantes."));
            Assert.That(TownRaidPreparationLaunchRules.NoActionsCaption,
                Is.EqualTo("No hay acciones disponibles durante la conexión."));
            Assert.That(TownRaidPreparationLaunchRules.FooterCaption,
                Is.EqualTo("Equipos fijados: ya no cambian aunque cambie una Party."));
            Assert.That(TownRaidPreparationLaunchRules.LocalTeamFixedTitle, Is.EqualTo("Tu equipo · fijado"));
            Assert.That(TownRaidPreparationLaunchRules.OtherTeamsFixedTitle, Is.EqualTo("LOS DEMÁS EQUIPOS · FIJADOS"));
            Assert.That(TownRaidPreparationLaunchRules.ProgressTitle, Is.EqualTo("PROGRESO"));
        }

        [Test]
        public void TeamsFixedText_CountsTeamsAndParticipantsWithTheirPlural()
        {
            Assert.That(TownRaidPreparationLaunchRules.TeamsFixedText(10, 16),
                Is.EqualTo("Los equipos quedaron fijados: 10 equipos, 16 participantes."));
            Assert.That(TownRaidPreparationLaunchRules.TeamsFixedText(1, 2),
                Is.EqualTo("El equipo quedó fijado: 1 equipo, 2 participantes."));
            Assert.That(TownRaidPreparationLaunchRules.TeamsFixedText(1, 1),
                Is.EqualTo("El equipo quedó fijado: 1 equipo, 1 participante."));
        }

        [Test]
        public void ConfirmingTextAndProgress_FollowTheAcknowledgedCount()
        {
            Assert.That(TownRaidPreparationLaunchRules.ConfirmingText(12, 16), Is.EqualTo("Confirmando participantes: 12 de 16"));
            Assert.That(TownRaidPreparationLaunchRules.ProgressFraction(12, 16), Is.EqualTo(0.75f).Within(1e-6f));
            Assert.That(TownRaidPreparationLaunchRules.ProgressFraction(0, 16), Is.EqualTo(0f));
            Assert.That(TownRaidPreparationLaunchRules.ProgressFraction(16, 16), Is.EqualTo(1f));
            Assert.That(TownRaidPreparationLaunchRules.ProgressFraction(3, 0), Is.EqualTo(0f), "An empty roster never divides by zero.");
            Assert.That(TownRaidPreparationLaunchRules.ProgressFraction(20, 16), Is.EqualTo(1f), "Never overflows the bar.");
        }

        [Test]
        public void IsConnecting_OnlyWhenLaunchingAndEveryMemberAcknowledged()
        {
            Assert.That(TownRaidPreparationLaunchRules.IsConnecting(Launching(4, 0, i => i < 3)), Is.False);
            Assert.That(TownRaidPreparationLaunchRules.IsConnecting(Launching(4, 0, _ => true)), Is.True);

            TownRaidPreparationPresentation waiting = TownRaidPreparationFixtures.Build(4, 0, _ => true);
            Assert.That(TownRaidPreparationLaunchRules.IsConnecting(waiting), Is.False,
                "A Waiting preparation is never Conectando, however ready it is.");
        }

        [Test]
        public void FooterStatus_NamesTheHostWhoStartedTheExpedition()
        {
            TownRaidPreparationFooterStatus status = TownRaidPreparationLaunchRules.FooterStatus(Launching(3, 2, _ => false));

            Assert.That(status.Text, Is.EqualTo("Expedición iniciada por Member 0."));
            Assert.That(status.Tone, Is.EqualTo(TownRaidPreparationTone.Ready));
        }

        [Test]
        public void FooterRules_LaunchingUsesTheLaunchStatusAndTheFixedTeamsCaption()
        {
            TownRaidPreparationPresentation launching = Launching(3, 2, _ => false);
            TownRaidPreparationPresentation waiting = TownRaidPreparationFixtures.Build(3, 2, _ => false);

            TownRaidPreparationFooterStatus status = TownRaidPreparationFooterRules.Resolve(launching, null, null, false);

            Assert.That(status.Text, Is.EqualTo("Expedición iniciada por Member 0."));
            Assert.That(TownRaidPreparationFooterRules.CaptionFor(launching), Is.EqualTo(TownRaidPreparationLaunchRules.FooterCaption));
            Assert.That(TownRaidPreparationFooterRules.CaptionFor(waiting), Is.EqualTo(TownRaidPreparationFooterRules.Caption));
        }

        [Test]
        public void TeamTitles_SayFixedOnlyWhileLaunching()
        {
            Assert.That(TownRaidPreparationLaunchRules.LocalTeamTitle(true), Is.EqualTo("Tu equipo · fijado"));
            Assert.That(TownRaidPreparationLaunchRules.LocalTeamTitle(false), Is.EqualTo(TownRaidPreparationPanelRules.LocalTeamTitle));
            Assert.That(TownRaidPreparationLaunchRules.OtherTeamsTitle(true), Is.EqualTo("LOS DEMÁS EQUIPOS · FIJADOS"));
            Assert.That(TownRaidPreparationLaunchRules.OtherTeamsTitle(false), Is.EqualTo(TownRaidPreparationPanelRules.OtherTeamsTitle));
        }

        [Test]
        public void ConnectingSubtitle_ShowsTheGroupedCodeAndTheParticipantCount()
        {
            Assert.That(TownRaidPreparationLaunchRules.ConnectingSubtitle(Launching(16, 0, _ => true)),
                Is.EqualTo("Raid 482 913 · 16 participantes"));
            Assert.That(TownRaidPreparationLaunchRules.ConnectingSubtitle(Launching(1, 0, _ => true)),
                Is.EqualTo("Raid 482 913 · 1 participante"));
        }

        [Test]
        public void ConnectingChecklist_ReservesEquipmentOnlyOnceTheLocalMemberAcknowledged()
        {
            // The local member acknowledges only after the loadout reservation was created and persisted, so
            // its own acknowledgement is the one real signal that its equipment is reserved.
            TownRaidPreparationChecklistItem[] done = TownRaidPreparationLaunchRules.ConnectingChecklist(Launching(4, 1, _ => true));
            Assert.That(done[0].Text, Is.EqualTo("Equipamiento reservado"));
            Assert.That(done[0].Tone, Is.EqualTo(TownRaidPreparationTone.Ready));
            Assert.That(done[1].Text, Is.EqualTo("Participantes confirmados: 4 de 4"));
            Assert.That(done[1].Tone, Is.EqualTo(TownRaidPreparationTone.Ready));
            Assert.That(done[2].Text, Is.EqualTo("Entrando a la expedición…"));
            Assert.That(done[2].Tone, Is.EqualTo(TownRaidPreparationTone.Pending));
            Assert.That(done, Has.Length.EqualTo(3));

            TownRaidPreparationChecklistItem[] partial = TownRaidPreparationLaunchRules.ConnectingChecklist(Launching(4, 1, i => i != 1));
            Assert.That(partial[0].Tone, Is.EqualTo(TownRaidPreparationTone.Pending));
            Assert.That(partial[1].Text, Is.EqualTo("Participantes confirmados: 3 de 4"));
            Assert.That(partial[1].Tone, Is.EqualTo(TownRaidPreparationTone.Pending));
        }

        [Test]
        public void SummaryText_IsTheFlatViewLaunchStatusAndEmptyOutsideALaunch()
        {
            Assert.That(TownRaidPreparationLaunchRules.SummaryText(Launching(2, 0, i => i == 0)),
                Is.EqualTo("Iniciando la expedición. Confirmando participantes: 1 de 2"));
            Assert.That(TownRaidPreparationLaunchRules.SummaryText(Launching(2, 0, _ => true)),
                Is.EqualTo("Conectando. La expedición ya comenzó para todos los participantes."));
            Assert.That(TownRaidPreparationLaunchRules.SummaryText(TownRaidPreparationFixtures.Build(2, 0, _ => true)), Is.Empty);
        }

        [Test]
        public void FrozenTeams_FollowTheStateAuthorityOrdinalsForTheFixedTeamsCount()
        {
            // Members 0/1 share ordinal 1 (a Duo), members 2 and 3 stand alone: three fixed teams.
            TownRaidPreparationPresentation presentation = Launching(4, 0, _ => false, i => i <= 1 ? 1 : i);

            Assert.That(presentation.Teams, Has.Count.EqualTo(3));
            Assert.That(TownRaidPreparationLaunchRules.TeamsFixedText(presentation.Teams.Count, presentation.Members.Count),
                Is.EqualTo("Los equipos quedaron fijados: 3 equipos, 4 participantes."));
        }
    }
}
#endif
