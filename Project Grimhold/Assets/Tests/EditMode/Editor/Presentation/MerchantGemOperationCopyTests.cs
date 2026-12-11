#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using Grimhold.Backend;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Gem UI communication P2 (audit C2-C5, S1, S3, S4, S6, S8): the rejection texts say what happened, why and what to do; the
    /// locks of a gem operation have their own words; irreversible consequences close the preview with "Advertencia:".
    /// </summary>
    public sealed class MerchantGemOperationCopyTests
    {
        // --- S1: definitive rejections are not worded as a sync, and the preview must be redone ---------------------------

        [TestCase("TRANSACTION_ID_REUSED", "Esta solicitud ya no es válida. Prepara la operación de nuevo.")]
        [TestCase("TRANSACTION_RETENTION_EXCEEDED", "La solicitud caducó. Prepara la operación de nuevo.")]
        [TestCase("INVALID_INVENTORY",
            "El servidor no aceptó el estado de tu inventario. Prepara la operación de nuevo; si se repite, vuelve a iniciar sesión.")]
        public void DefinitiveCodes_SayTheRequestIsDeadAndThePlayerMustPrepareItAgain(string code, string expected)
        {
            Assert.That(MerchantGemOperationText.FailureMessage(code), Is.EqualTo(expected));
            Assert.That(MerchantGemOperationText.IsRetryable(StashTransferOutcome.RemoteFailed(null, code)), Is.False,
                "the text and the retry policy must agree: a definitive rejection is never resent");
        }

        [TestCase("TIMEOUT")]
        [TestCase("NETWORK_ERROR")]
        [TestCase("REMOTE_RESULT_UNKNOWN")]
        [TestCase("SERVICE_UNAVAILABLE")]
        public void TransportFailures_KeepTheUnconfirmedText(string code) =>
            Assert.That(MerchantGemOperationText.FailureMessage(code), Is.EqualTo(MerchantGemOperationText.UnconfirmedMessage));

        [Test]
        public void ARevisionConflict_TellsThePlayerToPrepareTheOperationAgain() =>
            Assert.That(MerchantGemOperationText.FailureMessage("REVISION_CONFLICT"), Is.EqualTo("El inventario cambió. Prepara la operación de nuevo."));

        [Test]
        public void ThePendingRaidReservationAndTheMigration_UseNoInternalJargon()
        {
            Assert.That(MerchantGemOperationText.FailureMessage("RESERVATION_PENDING"),
                Is.EqualTo("Tu inventario está reservado para una Raid y no se puede modificar. Espera a que termine la Raid."));
            Assert.That(MerchantGemOperationText.FailureMessage("INVENTORY_MIGRATION_REQUIRED"),
                Is.EqualTo("Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo."));
        }

        [Test]
        public void TheMigrationText_SaysWhatHappened_AndDoesNotPromiseThatLoggingInAgainFixesIt()
        {
            string text = MerchantGemOperationText.FailureMessage("INVENTORY_MIGRATION_REQUIRED");

            Assert.That(text, Does.Not.Contain("sesión"));
            Assert.That(text, Does.Contain("versión antigua"));
            Assert.That(text, Does.EndWith("Avisa al equipo."));
        }

        [Test]
        public void AnUnknownBackendCode_GetsTheSessionGuidance_NotAGenericServerRefusal()
        {
            Assert.That(MerchantGemOperationText.FailureMessage("SOMETHING_ELSE"),
                Is.EqualTo("No se pudo completar la operación. Vuelve a iniciar sesión o contacta con soporte."));
            Assert.That(MerchantGemOperationText.FailureMessage("UNAUTHORIZED"), Is.EqualTo("Tu sesión ya no es válida. Vuelve a iniciar sesión."));
            Assert.That(MerchantGemOperationText.FailureMessage("TOKEN_EXPIRED"), Is.EqualTo("Tu sesión ha caducado. Vuelve a iniciar sesión."));
            Assert.That(MerchantGemOperationText.FailureMessage("TOO_MANY_REQUESTS"), Does.StartWith("Demasiadas solicitudes."));
        }

        [Test]
        public void TheFullInventory_HasOneTextPerSituation()
        {
            Assert.That(MerchantGemOperationText.FailureMessage("INVENTORY_FULL"),
                Is.EqualTo("Inventario lleno: libera espacio en el Inventario para recibir las gemas."));
            Assert.That(MerchantGemOperationText.FusionBlockMessage(TownGemFusionSession.Block.InventoryFull, 3, 0),
                Is.EqualTo("Inventario lleno: libera 1 espacio en el Inventario para recibir la gema fusionada."));
            Assert.That(MerchantGemOperationText.PieceBlockMessage(GemPieceOperationRules.Reason.InventoryFull, 2, 1),
                Is.EqualTo("Inventario lleno: libera espacio en el Inventario para recuperar las gemas (necesitas 2 espacios, hay 1 libres)."));
            Assert.That(MerchantGemOperationText.PieceBlockMessage(GemPieceOperationRules.Reason.InventoryFull, 1, 0),
                Is.EqualTo("Inventario lleno: libera espacio en el Inventario para recuperar las gemas (necesitas 1 espacio, hay 0 libres)."));
        }

        [Test]
        public void TheEmptyHints_NameNoInternalIdentity()
        {
            Assert.That(MerchantGemOperationText.NoGemsHint, Is.EqualTo("No tienes 3 gemas iguales para fusionar."));
            Assert.That(MerchantGemOperationText.NoElementalGemsHint, Is.EqualTo("No tienes gemas elementales para imbuir."));
        }

        // --- S2: every gold amount reads "N Oro" ------------------------------------------------------------------------

        [Test]
        public void TheGoldShortfall_ReadsInGold()
        {
            Assert.That(MerchantGemOperationText.FusionBlockMessage(TownGemFusionSession.Block.InsufficientGold, 3, 10),
                Is.EqualTo("Oro insuficiente: te faltan 10 Oro"));
            Assert.That(MerchantGemOperationText.ImbueBlockMessage(GemImbuingRules.Reason.InsufficientGold, 200),
                Is.EqualTo("Oro insuficiente: te faltan 200 Oro"));
        }

        // --- S3: a gem operation has its own lock texts ------------------------------------------------------------------

        [Test]
        public void TheLocks_AreGemOperationTexts_NotTheEquipmentUpgradeOnes()
        {
            Assert.That(MerchantGemOperationText.BuildLockedMessage,
                Is.EqualTo("No puedes operar con el NPC mientras estás Listo para la Raid. Cancela Listo para continuar."));
            Assert.That(MerchantGemOperationText.TradeInFlightMessage,
                Is.EqualTo("Espera a que termine el intercambio en curso antes de operar con gemas."));
            Assert.That(MerchantGemOperationText.BuildLockedMessage, Is.Not.EqualTo(TownUpgradeSession.BuildLockedMessage));
            Assert.That(MerchantGemOperationText.TradeInFlightMessage, Is.Not.EqualTo(TownUpgradeSession.TradeInFlightMessage));
        }

        // --- S4: irreversible consequences go last, prefixed "Advertencia:" --------------------------------------------------

        [Test]
        public void ExtractionPreview_PutsTheCostBeforeTheTwoWarnings()
        {
            Assert.That(MerchantGemOperationText.ExtractionPreviewLines(2, equipped: true), Is.EqualTo(new[]
            {
                "Recuperas 2 gemas en el Inventario, con sus efectos y registros.",
                "La pieza se desequipa.",
                "Operación gratuita.",
                "Advertencia: el equipo se destruye, incluidos escalados e imbución.",
                "Advertencia: el equipo destruido no se puede recuperar."
            }));
        }

        [Test]
        public void RemovalPreview_PutsTheCostBeforeTheWarning()
        {
            Assert.That(MerchantGemOperationText.RemovalPreviewLines(2), Is.EqualTo(new[]
            {
                "Se destruirán 2 gemas instaladas; el equipo se conserva",
                "Operación gratuita.",
                "Advertencia: las gemas destruidas no se pueden recuperar."
            }));
        }

        // --- S6: the fusion preview names what it consumes and what it produces -------------------------------------------

        [Test]
        public void FusionPreview_NamesTheConsumedGems_TheOrigin_AndEndsWithTheWarning()
        {
            var lines = MerchantGemOperationText.FusionPreviewLines("Esquirla de Rapidez", 50, 0,
                new[] { "Fragmento de Rapidez (Inventario)", "Fragmento de Rapidez (Inventario)", "Fragmento de Rapidez (Stash)" });

            Assert.That(lines, Is.EqualTo(new[]
            {
                "Resultado: Esquirla de Rapidez",
                "Se consumen: Fragmento de Rapidez (Inventario), Fragmento de Rapidez (Inventario), Fragmento de Rapidez (Stash)",
                "Costo: 50 Oro",
                "La nueva gema es de Origen Pueblo y no da XP al extraerla.",
                "Advertencia: las 3 gemas se consumen y no se pueden recuperar."
            }));
        }

        [Test]
        public void FusionPreview_ExplainsTheSecondaryChanceAsAProbability()
        {
            var lines = MerchantGemOperationText.FusionPreviewLines("Perfecta", 350, 15, new[] { "A", "B", "C" });

            Assert.That(lines, Does.Contain("15% de probabilidad de obtener un efecto secundario"));
            Assert.That(lines.Last(), Does.StartWith("Advertencia:"));
            Assert.That(lines.Count(l => l.Contains("secundario")), Is.EqualTo(1));
        }

        [Test]
        public void FusionHint_SaysElementalAndSpecialGemsAreNotOffered() =>
            Assert.That(MerchantGemOperationText.SelectGemsHint,
                Is.EqualTo("Selecciona 3 gemas del mismo tipo y tamaño. Las elementales y las especiales no se fusionan."));

        // --- S8: the imbuing persists, and the pieces it skips are explained --------------------------------------------------

        [Test]
        public void ImbuePreview_SaysTheImbuingPersists_AndNeverReadsLikeAChance()
        {
            var lines = MerchantGemOperationText.ImbuePreviewLines(new EquipmentImbue(ImbueElement.Ice), true, GemImbuingRules.ImbueGoldCost, "Gema de Hielo", default);

            Assert.That(lines, Is.EqualTo(new[]
            {
                "Resultado: Hielo",
                "Efecto: el elemento se aplica a todo el daño del golpe, sin daño adicional",
                "Costo: 350 Oro",
                "Se consume: Gema de Hielo",
                "La imbución dura hasta que la reemplaces o la pieza se destruya."
            }));
            Assert.That(lines.Any(l => l.Contains("Éxito")), Is.False);
        }

        [Test]
        public void ImbuePreview_ReplacementWarningIsTheLastLine_AndNamesOnlyTheLostElement()
        {
            var lines = MerchantGemOperationText.ImbuePreviewLines(
                new EquipmentImbue(ImbueElement.Ice), true, GemImbuingRules.ImbueGoldCost, "Gema de Hielo", new EquipmentImbue(ImbueElement.Fire));

            Assert.That(lines.Last(), Is.EqualTo("Advertencia: reemplaza la imbución de Fuego; se pierde su elemento sin devolución."));
        }

        [Test]
        public void ImbuePreview_ChargesTheSameFixedGold_ForAnyElementAndForAReplacement()
        {
            foreach (ImbueElement element in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
            {
                var applied = MerchantGemOperationText.ImbuePreviewLines(new EquipmentImbue(element), false, GemImbuingRules.ImbueGoldCost, "Gema", default);
                var replaced = MerchantGemOperationText.ImbuePreviewLines(
                    new EquipmentImbue(element), false, GemImbuingRules.ImbueGoldCost, "Gema", new EquipmentImbue(ImbueElement.Fire));

                Assert.That(applied, Does.Contain("Costo: 350 Oro"), element.ToString());
                Assert.That(replaced, Does.Contain("Costo: 350 Oro"), element.ToString());
            }
        }

        [Test]
        public void TheImbueScopeNote_SaysThatPhysicalAndMagicWeaponsShieldsArmorAndNecklacesAreImbued_AndTrainingWeaponsAreNot()
        {
            Assert.That(MerchantGemOperationText.ImbueScopeNote,
                Is.EqualTo("Se pueden imbuir armas físicas y mágicas, escudos, armaduras y collares; las armas de entrenamiento no."));
            Assert.That(MerchantGemOperationText.ImbueScopeNote, Does.Not.Contain("No se imbuyen"), "S6: a magic weapon can be imbued");
        }

        [Test]
        public void TheNoPiecesHint_NamesPhysicalAndMagicWeapons_ShieldsArmorAndNecklaces() =>
            Assert.That(MerchantGemOperationText.NoImbuePiecesHint, Is.EqualTo("No tienes armas físicas o mágicas, escudos, armaduras ni collares para imbuir."));

        [Test]
        public void ThePieceRejection_DoesNotClaimThatOnlyPhysicalWeaponsAreImbued() =>
            Assert.That(MerchantGemOperationText.PieceNotImbuableMessage,
                Is.EqualTo("Esta pieza no se puede imbuir: solo armas, escudos, armaduras y collares, salvo las armas de entrenamiento"));

        // The scope note is the panel subtitle; the hints under it must not repeat it.
        [TestCase(nameof(MerchantGemOperationText.SelectImbueHint))]
        [TestCase(nameof(MerchantGemOperationText.NoImbuePiecesHint))]
        public void TheImbueHintsUnderTheSubtitle_DoNotRepeatTheScopeNote(string field)
        {
            string text = (string)typeof(MerchantGemOperationText).GetField(field).GetValue(null);
            Assert.That(text, Does.Not.Contain(MerchantGemOperationText.ImbueScopeNote));
        }

        [TestCase(nameof(MerchantGemOperationText.ImbueScopeNote))]
        [TestCase(nameof(MerchantGemOperationText.SelectImbueHint))]
        [TestCase(nameof(MerchantGemOperationText.SelectImbuePieceHint))]
        [TestCase(nameof(MerchantGemOperationText.SelectImbueGemHint))]
        [TestCase(nameof(MerchantGemOperationText.NoImbuePiecesHint))]
        [TestCase(nameof(MerchantGemOperationText.NoElementalGemsHint))]
        [TestCase(nameof(MerchantGemOperationText.NotElementalMessage))]
        [TestCase(nameof(MerchantGemOperationText.PieceNotImbuableMessage))]
        public void EveryImbueConstant_WordsNoLevel(string field) =>
            ImbueCopyAssert.HasNoLevelWording((string)typeof(MerchantGemOperationText).GetField(field).GetValue(null));

        [Test]
        public void TheUpgradeTabEmptyMessage_EndsWithAPeriod() =>
            Assert.That(MerchantUpgradePanel.EmptyMessage, Is.EqualTo("Selecciona un objeto equipado o del Inventario para ver sus mejoras."));
    }
}
#endif
