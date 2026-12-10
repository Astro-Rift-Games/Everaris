#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Gem UI communication P2 (S5, S1): every Raid socketing rejection says why it happened and what to do, in neutral Spanish, with the
    /// five seconds read from the rule and the incompatible and no-socket cases explained from the piece.
    /// </summary>
    public sealed class RaidGemSocketTextTests
    {
        private static readonly RaidGemSocketFailure[] Failures =
            Enum.GetValues(typeof(RaidGemSocketFailure)).Cast<RaidGemSocketFailure>().Where(f => f != RaidGemSocketFailure.None).ToArray();

        [Test]
        public void Moving_SaysToStandStill() =>
            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.Moving),
                Is.EqualTo("No puedes engarzar en movimiento. Quédate quieto y vuelve a intentarlo."));

        [Test]
        public void InCombat_SaysThatDealingDamageCountsToo_WithTheSecondsOfTheRule() =>
            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.InCombat),
                Is.EqualTo($"No puedes engarzar en combate. Espera {RaidGemSocketRules.OutOfCombatSeconds} s sin recibir daño ni atacar."));

        [Test]
        public void InCombat_ReadsFiveSeconds() =>
            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.InCombat), Does.Contain("Espera 5 s sin recibir daño ni atacar"));

        [Test]
        public void Unavailable_NamesTheStatesThatBlockIt() =>
            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.Unavailable),
                Is.EqualTo("No puedes engarzar ahora: estás abatido, aturdido, ocupado con otra acción o extrayendo."));

        [Test]
        public void TheDamage_SaysNothingWasInstalledAndItCanBeRetried() =>
            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.InterruptedByDamage),
                Is.EqualTo("El daño canceló el engarce. No se instaló nada; vuelve a intentarlo fuera de combate."));

        [TestCase(RaidGemSocketFailure.StaleRequest)]
        [TestCase(RaidGemSocketFailure.InvalidRequest)]
        public void AChangedInventory_SaysToPrepareTheSocketingAgain(RaidGemSocketFailure failure) =>
            Assert.That(RaidGemSocketSession.FailureMessage(failure), Is.EqualTo("El inventario cambió. Prepara el engarce de nuevo."));

        [Test]
        public void NoText_UsesVoseo_OrTheOldInstallVerb()
        {
            foreach (RaidGemSocketFailure failure in Failures)
            {
                string text = RaidGemSocketSession.FailureMessage(failure);
                Assert.That(text, Does.Not.Contain("podés").And.Not.Contain("Esperá").And.Not.Contain("Volvé").And.Not.Contain("tenés"), failure.ToString());
                Assert.That(text, Is.Not.Empty, failure.ToString());
            }
        }

        [Test]
        public void EveryFailure_HasItsOwnText() =>
            Assert.That(Failures.Where(f => f != RaidGemSocketFailure.InvalidRequest).Select(f => RaidGemSocketSession.FailureMessage(f)).Distinct().Count(),
                Is.EqualTo(Failures.Length - 1), "one text per situation; a malformed request reads like a stale one");

        [Test]
        public void Incompatible_WithTheGemCategory_NamesTheAllowedPieces()
        {
            var offensive = new GemInstallFailureContext(GemSocketPieceKind.Helmet, false, 1, GemEffectCategory.Offensive);

            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.Incompatible, offensive),
                Is.EqualTo("Una gema Ofensiva solo se engarza en armas, escudos y guantes."));
            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.Incompatible), Is.EqualTo("Esta gema no es compatible con esta pieza"));
        }

        [Test]
        public void NoFreeSocket_ToldApart_WhenThePieceHasNoUnlockedSocketsOrAllAreOccupied()
        {
            var none = new GemInstallFailureContext(GemSocketPieceKind.Chest, false, 0, GemEffectCategory.Defensive);
            var full = new GemInstallFailureContext(GemSocketPieceKind.Chest, false, 2, GemEffectCategory.Defensive);

            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.NoFreeSocket, none),
                Is.EqualTo("Esta pieza no tiene ranuras desbloqueadas. El Herrero desbloquea las dos primeras; el Altar de la Dungeon, las demás."));
            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.NoFreeSocket, full),
                Is.EqualTo("Todas las ranuras desbloqueadas de esta pieza están ocupadas. Libera una quitando una gema o desbloquea otra."));
            Assert.That(RaidGemSocketSession.FailureMessage(RaidGemSocketFailure.NoFreeSocket),
                Is.EqualTo("Esta pieza ya no tiene ranuras libres. Revisa sus ranuras y vuelve a intentarlo."));
        }

        [Test]
        public void TheRequestNotSent_SaysToCheckTheConnection() =>
            Assert.That(RaidGemSocketSession.RequestNotSentMessage,
                Is.EqualTo("No se pudo enviar el engarce. Comprueba tu conexión y vuelve a intentarlo."));
    }
}
#endif
