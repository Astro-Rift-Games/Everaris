#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// The player-facing texts of the preparation panel, pinned as literal strings straight from the feature specs
    /// (the user's mockup plus the voseo/"expedición" corrections). Every other test may read the production constants;
    /// these are the ones that fail when a text drifts from what was specified.
    /// </summary>
    public sealed class TownRaidPreparationSpecTextTests
    {
        [Test]
        public void PanelHeader_UsesTheMockupTexts()
        {
            Assert.That(TownRaidPreparationPanelRules.Title, Is.EqualTo("Tablón de la expedición"));
            Assert.That(TownRaidPreparationPanelRules.Subtitle(16),
                Is.EqualTo("Preparación en el Pueblo · Expedición de hasta 16 participantes"));
            Assert.That(TownRaidPreparationPanelRules.CodeLabel, Is.EqualTo("CÓDIGO DE LA RAID"));
            Assert.That(TownRaidPreparationPanelRules.CopyLabel, Is.EqualTo("Copiar"));
            Assert.That(TownRaidPreparationPanelRules.CloseLabel, Is.EqualTo("Cerrar"));
            Assert.That(TownRaidPreparationPanelRules.HostLabel, Is.EqualTo("Host de la Raid"));
            Assert.That(TownRaidPreparationPanelRules.CapacityLabel, Is.EqualTo("en la Raid"));
        }

        [Test]
        public void TeamAreas_UseTheMockupTexts()
        {
            Assert.That(TownRaidPreparationPanelRules.LocalTeamTitle, Is.EqualTo("Tu equipo"));
            Assert.That(TownRaidPreparationPanelRules.OtherTeamsTitle, Is.EqualTo("LOS DEMÁS EQUIPOS"));
            Assert.That(TownRaidPreparationPanelRules.NoOtherTeams, Is.EqualTo("Sin otros equipos"));
            Assert.That(TownRaidPreparationPanelRules.TeamKindLabel(TownRaidPreparationTeamKind.Solo), Is.EqualTo("Solo"));
            Assert.That(TownRaidPreparationPanelRules.TeamKindLabel(TownRaidPreparationTeamKind.Duo), Is.EqualTo("Dúo"));
        }

        [Test]
        public void Checklist_UsesTheMockupTexts()
        {
            Assert.That(TownRaidPreparationChecklistRules.Title, Is.EqualTo("PARA INICIAR LA EXPEDICIÓN"));
            Assert.That(TownRaidPreparationChecklistRules.ChangeLabel, Is.EqualTo("Cambiar"));
            Assert.That(TownRaidPreparationChecklistRules.WeaponText, Is.EqualTo("Tu arma equipada"));
        }

        [Test]
        public void Footer_UsesTheMockupTextsAndCapitalisation()
        {
            Assert.That(TownRaidPreparationFooterRules.LeaveLabel, Is.EqualTo("Abandonar"));
            Assert.That(TownRaidPreparationFooterRules.ReadyButtonLabel(false), Is.EqualTo("Estoy Listo"));
            Assert.That(TownRaidPreparationFooterRules.ReadyButtonLabel(true), Is.EqualTo("Cancelar Listo"));
            Assert.That(TownRaidPreparationFooterRules.StartLabel, Is.EqualTo("Iniciar Expedición"));
            Assert.That(TownRaidPreparationFooterRules.WaitingForHostText, Is.EqualTo("Esperando al Host de la Raid"));
            Assert.That(TownRaidPreparationFooterRules.Caption,
                Is.EqualTo("Equipos provisionales: siguen a las Party y se fijan al iniciar la expedición."));
            Assert.That(TownRaidPreparationFooterRules.WeaponRequiredMessage,
                Is.EqualTo("Necesitás un arma equipada para salir de expedición. Pedile una al Entrenador."));
        }

        [Test]
        public void AwaitingPartyCompletion_UsesTheVoseoNotice()
        {
            Assert.That(TownRaidPreparationView.AwaitingPartyCompletionMessage,
                Is.EqualTo("Tu compañero sigue en la Dungeon. Esperá a que termine su expedición."));
        }

        [Test]
        public void PreparationLaunchingRefusal_UsesTheExpedicionTermNotLanzamiento()
        {
            Assert.That(TownRaidPreparationActionText.TryGetMessage(
                TownRaidPreparationActionResult.PreparationLaunching, out string message), Is.True);
            Assert.That(message, Is.EqualTo("La expedición ya se está iniciando y la preparación no admite cambios."));
        }

        [Test]
        public void Launch_UsesTheMockupTexts()
        {
            Assert.That(TownRaidPreparationLaunchRules.Title, Is.EqualTo("Iniciando la expedición"));
            Assert.That(TownRaidPreparationLaunchRules.ConfirmCaption,
                Is.EqualTo("No cierres el juego. La preparación ya no se puede modificar."));
            Assert.That(TownRaidPreparationLaunchRules.ConnectingTitle, Is.EqualTo("Conectando"));
            Assert.That(TownRaidPreparationLaunchRules.NoActionsCaption,
                Is.EqualTo("No hay acciones disponibles durante la conexión."));
        }

        [Test]
        public void NoPreparation_UsesTheMockupTexts()
        {
            Assert.That(TownRaidPreparationNoPreparationRules.CreateTitle, Is.EqualTo("Crear una Raid"));
            Assert.That(TownRaidPreparationNoPreparationRules.JoinTitle, Is.EqualTo("Unirse a una Raid"));
            Assert.That(TownRaidPreparationNoPreparationRules.JoinButtonLabel, Is.EqualTo("Unirse con este código"));
            Assert.That(TownRaidPreparationNoPreparationRules.CodeHelper, Is.EqualTo("Te lo comparte quien creó la Raid."));
            Assert.That(TownRaidPreparationNoPreparationRules.PartyTitle, Is.EqualTo("Tu Party"));
            Assert.That(TownRaidPreparationNoPreparationRules.PartyRule,
                Is.EqualTo("La Party no entra sola a la Raid: cada integrante se une con el código."));
            Assert.That(TownRaidPreparationCodeRules.InvalidCodeMessage,
                Is.EqualTo("El código debe tener exactamente 6 números."));
        }
    }
}
#endif
