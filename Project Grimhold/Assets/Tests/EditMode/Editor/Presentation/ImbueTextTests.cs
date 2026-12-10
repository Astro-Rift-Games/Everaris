#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using Grimhold.Backend;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-348 T5 (S8, S1, S2, S5): the Spanish words of the Blacksmith imbuing, shared by the Town preview and the equipment
    /// tooltip, and every mode-keyed text of the Gemas tab: no mode may fall into the text of another mode.
    /// </summary>
    public sealed class ImbueTextTests
    {
        private static readonly MerchantGemOperation[] AllModes = Enum.GetValues(typeof(MerchantGemOperation)).Cast<MerchantGemOperation>().ToArray();

        // --- Element, level and effect ---------------------------------------------------------------------------------

        [TestCase(ImbueElement.Fire, "Fuego")]
        [TestCase(ImbueElement.Ice, "Hielo")]
        [TestCase(ImbueElement.Lightning, "Electricidad")]
        [TestCase(ImbueElement.Toxic, "Tóxico")]
        [TestCase(ImbueElement.None, "")]
        public void ElementName_IsTheSpanishName(ImbueElement element, string expected) =>
            Assert.That(ImbueText.ElementName(element), Is.EqualTo(expected));

        [TestCase(1, "I")]
        [TestCase(2, "II")]
        [TestCase(3, "III")]
        [TestCase(4, "IV")]
        [TestCase(0, "")]
        [TestCase(5, "")]
        public void Roman_CoversTheFourLevelsAndNothingElse(int level, string expected) =>
            Assert.That(ImbueText.Roman(level), Is.EqualTo(expected));

        [Test]
        public void Name_JoinsTheElementAndTheRomanLevel() =>
            Assert.That(ImbueText.Name(new EquipmentImbue(ImbueElement.Fire, 2)), Is.EqualTo("Fuego II"));

        [TestCase(ImbueElement.Fire, 1, true, "+5% de daño de Fuego")]
        [TestCase(ImbueElement.Ice, 2, true, "+9% de daño de Hielo")]
        [TestCase(ImbueElement.Lightning, 3, true, "+12% de daño de Electricidad")]
        [TestCase(ImbueElement.Toxic, 4, true, "+14% de daño de Tóxico")]
        [TestCase(ImbueElement.Fire, 1, false, "+5% de resistencia a Fuego")]
        [TestCase(ImbueElement.Ice, 2, false, "+9% de resistencia a Hielo")]
        [TestCase(ImbueElement.Lightning, 3, false, "+12% de resistencia a Electricidad")]
        [TestCase(ImbueElement.Toxic, 4, false, "+14% de resistencia a Tóxico")]
        public void Effect_IsDamageOnAWeapon_AndResistanceOnAShieldOrArmor(ImbueElement element, int level, bool weapon, string expected) =>
            Assert.That(ImbueText.Effect(new EquipmentImbue(element, level), weapon), Is.EqualTo(expected));

        [Test]
        public void Line_ShowsTheImbuingAndItsEffect()
        {
            Assert.That(ImbueText.Line(new EquipmentImbue(ImbueElement.Fire, 2), true), Is.EqualTo("Fuego II (+9% de daño de Fuego)"));
            Assert.That(ImbueText.Line(new EquipmentImbue(ImbueElement.Ice, 3), false), Is.EqualTo("Hielo III (+12% de resistencia a Hielo)"));
        }

        [Test]
        public void Line_OfAnAbsentOrInvalidImbuing_IsEmpty()
        {
            Assert.That(ImbueText.Line(default, true), Is.Empty);
            Assert.That(ImbueText.Line(new EquipmentImbue(ImbueElement.Fire, 9), true), Is.Empty, "an invalid level is never worded");
            Assert.That(ImbueText.Line(new EquipmentImbue(ImbueElement.None, 2), false), Is.Empty);
        }

        // --- Every mode has its own text (no mode falls into another one) -----------------------------------------------

        [Test]
        public void EveryMode_HasItsOwnNonEmptyLabelPendingSuccessAndConfirmText()
        {
            Assert.That(AllModes, Is.EquivalentTo(new[]
            {
                MerchantGemOperation.Fusion, MerchantGemOperation.Extraction, MerchantGemOperation.Removal, MerchantGemOperation.Imbuing
            }), "a new mode must extend this test and every text switch");
            foreach (MerchantGemOperation mode in AllModes)
            {
                Assert.That(MerchantGemTabPolicy.Label(mode), Is.Not.Empty, mode.ToString());
                Assert.That(MerchantGemOperationText.PendingMessage(mode), Is.Not.Empty, mode.ToString());
                Assert.That(MerchantGemOperationText.SuccessMessage(mode), Is.Not.Empty, mode.ToString());
                Assert.That(MerchantGemOperationText.ConfirmLabel(mode), Is.Not.Empty, mode.ToString());
            }

            Assert.That(AllModes.Select(MerchantGemTabPolicy.Label).Distinct().Count(), Is.EqualTo(AllModes.Length));
            Assert.That(AllModes.Select(MerchantGemOperationText.PendingMessage).Distinct().Count(), Is.EqualTo(AllModes.Length));
            Assert.That(AllModes.Select(MerchantGemOperationText.SuccessMessage).Distinct().Count(), Is.EqualTo(AllModes.Length));
            Assert.That(AllModes.Select(MerchantGemOperationText.ConfirmLabel).Distinct().Count(), Is.EqualTo(AllModes.Length));
        }

        [Test]
        public void Imbuing_PinsItsSpanishTexts()
        {
            Assert.That(MerchantGemTabPolicy.Label(MerchantGemOperation.Imbuing), Is.EqualTo("Imbuir"));
            Assert.That(MerchantGemOperationText.PendingMessage(MerchantGemOperation.Imbuing), Is.EqualTo("Imbuyendo equipo…"));
            Assert.That(MerchantGemOperationText.SuccessMessage(MerchantGemOperation.Imbuing), Is.EqualTo("Imbución aplicada; la gema se consumió."));
            Assert.That(MerchantGemOperationText.ConfirmLabel(MerchantGemOperation.Imbuing), Is.EqualTo("Imbuir"));
        }

        [Test]
        public void ExtractionPreview_OfAnEquippedPiece_SaysItIsUnequippedAndTheDestroyedEquipmentIsGone()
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
        public void ExtractionPreview_OfAPieceThatIsNotEquipped_DoesNotMentionUnequipping()
        {
            Assert.That(MerchantGemOperationText.ExtractionPreviewLines(1, equipped: false), Is.EqualTo(new[]
            {
                "Recuperas 1 gema en el Inventario, con sus efectos y registros.",
                "Operación gratuita.",
                "Advertencia: el equipo se destruye, incluidos escalados e imbución.",
                "Advertencia: el equipo destruido no se puede recuperar."
            }));
        }

        [Test]
        public void ExistingModes_KeepTheirExactTexts()
        {
            Assert.That(MerchantGemTabPolicy.Label(MerchantGemOperation.Fusion), Is.EqualTo("Fusión"));
            Assert.That(MerchantGemTabPolicy.Label(MerchantGemOperation.Extraction), Is.EqualTo("Extracción"));
            Assert.That(MerchantGemTabPolicy.Label(MerchantGemOperation.Removal), Is.EqualTo("Destruir gemas"));
            Assert.That(MerchantGemOperationText.PendingMessage(MerchantGemOperation.Fusion), Is.EqualTo("Fusionando gemas…"));
            Assert.That(MerchantGemOperationText.PendingMessage(MerchantGemOperation.Extraction), Is.EqualTo("Extrayendo gemas…"));
            Assert.That(MerchantGemOperationText.PendingMessage(MerchantGemOperation.Removal), Is.EqualTo("Destruyendo gemas…"));
            Assert.That(MerchantGemOperationText.SuccessMessage(MerchantGemOperation.Fusion), Is.EqualTo("Fusión completada: la gema nueva está en tu Inventario."));
            Assert.That(MerchantGemOperationText.SuccessMessage(MerchantGemOperation.Extraction), Is.EqualTo("Gemas recuperadas en el Inventario; el equipo se destruyó."));
            Assert.That(MerchantGemOperationText.SuccessMessage(MerchantGemOperation.Removal), Is.EqualTo("Gemas destruidas; el equipo se conserva."));
            Assert.That(MerchantGemOperationText.ConfirmLabel(MerchantGemOperation.Fusion), Is.EqualTo("Fusionar"));
            Assert.That(MerchantGemOperationText.ConfirmLabel(MerchantGemOperation.Extraction), Is.EqualTo("Extraer gemas"));
            Assert.That(MerchantGemOperationText.ConfirmLabel(MerchantGemOperation.Removal), Is.EqualTo("Destruir gemas"));
        }

        [Test]
        public void OutcomeMessage_UsesTheTextOfTheOperationThatRan()
        {
            Assert.That(MerchantGemOperationText.OutcomeMessage(StashTransferOutcome.Success(1), MerchantGemOperation.Imbuing),
                Is.EqualTo("Imbución aplicada; la gema se consumió."));
            Assert.That(MerchantGemOperationText.OutcomeMessage(StashTransferOutcome.Success(1), MerchantGemOperation.Removal),
                Is.EqualTo("Gemas destruidas; el equipo se conserva."));
        }

        // --- Backend error codes ----------------------------------------------------------------------------------------

        [Test]
        public void FailureMessage_NamesTheTwoNewImbuingCodes()
        {
            Assert.That(MerchantGemOperationText.FailureMessage(BackendErrorUtility.GemNotElemental),
                Is.EqualTo("La gema debe ser elemental: Fuego, Hielo, Electricidad o Tóxico"));
            Assert.That(MerchantGemOperationText.FailureMessage(BackendErrorUtility.ImbuePieceNotEligible),
                Is.EqualTo("Esta pieza no se puede imbuir: solo armas físicas, escudos y armaduras"));
            Assert.That(MerchantGemOperationText.FailureMessage("GEM_NOT_ELEMENTAL"), Is.Not.EqualTo("No se pudo completar la operación. Vuelve a iniciar sesión o contacta con soporte."));
            Assert.That(MerchantGemOperationText.FailureMessage("IMBUE_PIECE_NOT_ELIGIBLE"), Is.Not.EqualTo("No se pudo completar la operación. Vuelve a iniciar sesión o contacta con soporte."));
        }

        [TestCase("GEM_NOT_ELEMENTAL")]
        [TestCase("IMBUE_PIECE_NOT_ELIGIBLE")]
        public void TheTwoNewCodes_AreDefinitiveRejections_NeverRetried(string code) =>
            Assert.That(MerchantGemOperationText.IsRetryable(StashTransferOutcome.RemoteFailed(null, code)), Is.False);

        [Test]
        public void FailureMessage_KeepsTheExistingMappings()
        {
            Assert.That(MerchantGemOperationText.FailureMessage("INSUFFICIENT_FUNDS"), Is.EqualTo("Oro insuficiente para esta operación"));
            Assert.That(MerchantGemOperationText.FailureMessage("GEM_NOT_AVAILABLE"), Is.EqualTo("El objeto ya no está disponible"));
            Assert.That(MerchantGemOperationText.FailureMessage("GEM_REMOVE_WRONG_MERCHANT"), Is.EqualTo("El Herrero no trabaja con armas mágicas"));
            Assert.That(MerchantGemOperationText.FailureMessage("SOMETHING_ELSE"), Is.EqualTo("No se pudo completar la operación. Vuelve a iniciar sesión o contacta con soporte."));
        }

        // --- Block reasons and preview lines ---------------------------------------------------------------------------

        [Test]
        public void ImbueBlockMessage_HasOneExplicitTextPerReason()
        {
            Assert.That(MerchantGemOperationText.ImbueBlockMessage(GemImbuingRules.Reason.None, 0), Is.Empty);
            Assert.That(MerchantGemOperationText.ImbueBlockMessage(GemImbuingRules.Reason.NotElementalGem, 0),
                Is.EqualTo("La gema debe ser elemental: Fuego, Hielo, Electricidad o Tóxico"));
            Assert.That(MerchantGemOperationText.ImbueBlockMessage(GemImbuingRules.Reason.PieceNotEligible, 0),
                Is.EqualTo("Esta pieza no se puede imbuir: solo armas físicas, escudos y armaduras"));
            Assert.That(MerchantGemOperationText.ImbueBlockMessage(GemImbuingRules.Reason.InsufficientGold, 200), Is.EqualTo("Oro insuficiente: te faltan 200 Oro"));
            Assert.That(MerchantGemOperationText.ImbueBlockMessage(GemImbuingRules.Reason.MigrationRequired, 0),
                Is.EqualTo("Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo."));

            var reasons = Enum.GetValues(typeof(GemImbuingRules.Reason)).Cast<GemImbuingRules.Reason>().Where(r => r != GemImbuingRules.Reason.None).ToArray();
            Assert.That(reasons.Select(r => MerchantGemOperationText.ImbueBlockMessage(r, 1)).Distinct().Count(), Is.EqualTo(reasons.Length),
                "a new reason must get its own text");
        }

        [Test]
        public void ImbuePreviewLines_ShowResultEffectCostAndTheConsumedGem()
        {
            var lines = MerchantGemOperationText.ImbuePreviewLines(new EquipmentImbue(ImbueElement.Ice, 2), true, 150, "Esquirla de Hielo", default);

            Assert.That(lines, Is.EqualTo(new[]
            {
                "Resultado: Hielo II",
                "Efecto: +9% de daño de Hielo",
                "Costo: 150 Oro",
                "Se consume: Esquirla de Hielo",
                "La imbución dura hasta que la reemplaces o la pieza se destruya."
            }));
        }

        [Test]
        public void ImbuePreviewLines_OnAShieldOrArmor_SayResistance()
        {
            var lines = MerchantGemOperationText.ImbuePreviewLines(new EquipmentImbue(ImbueElement.Toxic, 4), false, 700, "Tóxico Perfecta", default);

            Assert.That(lines[1], Is.EqualTo("Efecto: +14% de resistencia a Tóxico"));
        }

        [Test]
        public void ImbuePreviewLines_WarnThatAReplacedImbuingIsLostWithoutRefund()
        {
            var lines = MerchantGemOperationText.ImbuePreviewLines(
                new EquipmentImbue(ImbueElement.Ice, 1), true, 50, "Fragmento de Hielo", new EquipmentImbue(ImbueElement.Fire, 3));

            Assert.That(lines, Is.EqualTo(new[]
            {
                "Resultado: Hielo I",
                "Efecto: +5% de daño de Hielo",
                "Costo: 50 Oro",
                "Se consume: Fragmento de Hielo",
                "La imbución dura hasta que la reemplaces o la pieza se destruya.",
                "Advertencia: reemplaza la imbución Fuego III; se pierden su elemento y nivel sin devolución."
            }));
        }
    }
}
#endif
