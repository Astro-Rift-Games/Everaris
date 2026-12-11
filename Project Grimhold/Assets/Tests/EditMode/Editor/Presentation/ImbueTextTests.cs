#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using System.Text.RegularExpressions;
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

        // --- Element and effect (an imbuing has no level, TASK-363 S2) -------------------------------------------------

        private static readonly ImbueElement[] Elements = { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic };

        [TestCase(ImbueElement.Fire, "Fuego")]
        [TestCase(ImbueElement.Ice, "Hielo")]
        [TestCase(ImbueElement.Lightning, "Electricidad")]
        [TestCase(ImbueElement.Toxic, "Tóxico")]
        [TestCase(ImbueElement.None, "")]
        public void ElementName_IsTheSpanishName(ImbueElement element, string expected) =>
            Assert.That(ImbueText.ElementName(element), Is.EqualTo(expected));

        [TestCase(ImbueElement.Fire, "Fuego")]
        [TestCase(ImbueElement.Ice, "Hielo")]
        [TestCase(ImbueElement.Lightning, "Electricidad")]
        [TestCase(ImbueElement.Toxic, "Tóxico")]
        public void Name_IsJustTheElement_BecauseAnImbuingHasNoLevel(ImbueElement element, string expected) =>
            Assert.That(ImbueText.Name(new EquipmentImbue(element)), Is.EqualTo(expected));

        // TASK-367: a weapon imbuing assigns its element to the whole hit and adds no damage, so its copy carries no percent.
        private const string WeaponEffect = "el elemento se aplica a todo el daño del golpe, sin daño adicional";

        [TestCase(ImbueElement.Fire, WeaponEffect, "+15% de resistencia a Fuego")]
        [TestCase(ImbueElement.Ice, WeaponEffect, "+15% de resistencia a Hielo")]
        [TestCase(ImbueElement.Lightning, WeaponEffect, "+15% de resistencia a Electricidad")]
        [TestCase(ImbueElement.Toxic, WeaponEffect, "+15% de resistencia a Tóxico")]
        public void Effect_AssignsTheElementToTheWholeHitOnAWeapon_AndIsResistanceOnAShieldOrArmor(ImbueElement element, string onWeapon, string onDefensivePiece)
        {
            Assert.That(ImbueText.Effect(new EquipmentImbue(element), isWeapon: true), Is.EqualTo(onWeapon));
            Assert.That(ImbueText.Effect(new EquipmentImbue(element), isWeapon: false), Is.EqualTo(onDefensivePiece));
        }

        [Test]
        public void Effect_OfAWeapon_PromisesNoDamageIncrease_AndOfADefensivePiece_TakesItsPercentFromTheRules()
        {
            var fire = new EquipmentImbue(ImbueElement.Fire);
            Assert.That(ImbueText.Effect(fire, true), Does.Not.Contain("%").And.Not.Contain("+"),
                "The weapon imbuing adds no damage: no percent, no bonus.");
            Assert.That(ImbueText.Effect(fire, true), Does.Contain("sin daño adicional"));
            Assert.That(ImbueText.Effect(fire, false), Does.StartWith($"+{GemImbuingRules.DefensiveImbueResistance * 100f:0}%"));
        }

        [Test]
        public void Line_ShowsTheElementAndItsEffect()
        {
            Assert.That(ImbueText.Line(new EquipmentImbue(ImbueElement.Fire), true), Is.EqualTo($"Fuego ({WeaponEffect})"));
            Assert.That(ImbueText.Line(new EquipmentImbue(ImbueElement.Ice), false), Is.EqualTo("Hielo (+15% de resistencia a Hielo)"));
        }

        [Test]
        public void Line_OfAnAbsentOrInvalidImbuing_IsEmpty()
        {
            var undefinedElement = new EquipmentImbue((ImbueElement)99);
            Assert.That(undefinedElement.IsPresent, Is.True, "the fixture must be a present value that does not validate");
            Assert.That(undefinedElement.TryValidate(out _), Is.False);

            foreach (bool weapon in new[] { true, false })
            {
                Assert.That(ImbueText.Line(EquipmentImbue.None, weapon), Is.Empty, "absent");
                Assert.That(ImbueText.Line(new EquipmentImbue(ImbueElement.None), weapon), Is.Empty, "no element is no imbuing");
                Assert.That(ImbueText.Line(undefinedElement, weapon), Is.Empty, "an undefined element is never worded");
                Assert.That(ImbueText.Name(undefinedElement), Is.Empty);
                Assert.That(ImbueText.Effect(undefinedElement, weapon), Is.Empty);
            }
        }

        [Test]
        public void NoImbueText_CarriesALevel_ForAnyElementOrPieceKind()
        {
            var replaced = new EquipmentImbue(ImbueElement.Toxic);
            foreach (ImbueElement element in Elements)
            foreach (bool weapon in new[] { true, false })
            {
                var imbue = new EquipmentImbue(element);
                ImbueCopyAssert.HasNoLevelWording(ImbueText.Name(imbue));
                ImbueCopyAssert.HasNoLevelWording(ImbueText.Effect(imbue, weapon));
                ImbueCopyAssert.HasNoLevelWording(ImbueText.Line(imbue, weapon));
                ImbueCopyAssert.HasNoLevelWording(string.Join("\n",
                    MerchantGemOperationText.ImbuePreviewLines(imbue, weapon, GemImbuingRules.ImbueGoldCost, "Gema", default)));
                ImbueCopyAssert.HasNoLevelWording(string.Join("\n",
                    MerchantGemOperationText.ImbuePreviewLines(imbue, weapon, GemImbuingRules.ImbueGoldCost, "Gema", replaced)));
            }
        }

        [Test]
        public void TheLevelDetector_FlagsNumeralsAndTheWordNivel_ButNotWordsThatStartWithI()
        {
            foreach (string leveled in new[] { "Fuego II", "Imbución de Hielo III (+12%)", "Hielo IV", "Fuego I", "el nivel de la imbución", "Nivel 2" })
                Assert.That(ImbueCopyAssert.HasLevelWording(leveled), Is.True, leveled);
            foreach (string clean in new[] { "Imbución elemental", "Inventario lleno", "Fuego (+15% de resistencia a Fuego)" })
                Assert.That(ImbueCopyAssert.HasLevelWording(clean), Is.False, clean);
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
                Is.EqualTo("Esta pieza no se puede imbuir: solo armas, escudos, armaduras y collares, salvo las armas de entrenamiento"));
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
            // TASK-366: the Blacksmith serves magic weapons; only an older backend still sends this code, so the copy stays neutral.
            Assert.That(MerchantGemOperationText.FailureMessage("GEM_REMOVE_WRONG_MERCHANT"), Is.EqualTo("El Herrero no pudo quitar las gemas de esta pieza"));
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
                Is.EqualTo("Esta pieza no se puede imbuir: solo armas, escudos, armaduras y collares, salvo las armas de entrenamiento"));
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
            var lines = MerchantGemOperationText.ImbuePreviewLines(new EquipmentImbue(ImbueElement.Ice), true, 350, "Esquirla de Hielo", default);

            Assert.That(lines, Is.EqualTo(new[]
            {
                "Resultado: Hielo",
                $"Efecto: {WeaponEffect}",
                "Costo: 350 Oro",
                "Se consume: Esquirla de Hielo",
                "La imbución dura hasta que la reemplaces o la pieza se destruya."
            }));
        }

        [Test]
        public void ImbuePreviewLines_OnAShieldOrArmor_SayResistance()
        {
            var lines = MerchantGemOperationText.ImbuePreviewLines(new EquipmentImbue(ImbueElement.Toxic), false, 350, "Gema de Tóxico", default);

            Assert.That(lines[1], Is.EqualTo("Efecto: +15% de resistencia a Tóxico"));
        }

        [Test]
        public void ImbuePreviewLines_WarnThatAReplacedImbuingIsLostWithoutRefund()
        {
            var lines = MerchantGemOperationText.ImbuePreviewLines(
                new EquipmentImbue(ImbueElement.Ice), true, 350, "Gema de Hielo", new EquipmentImbue(ImbueElement.Fire));

            Assert.That(lines, Is.EqualTo(new[]
            {
                "Resultado: Hielo",
                $"Efecto: {WeaponEffect}",
                "Costo: 350 Oro",
                "Se consume: Gema de Hielo",
                "La imbución dura hasta que la reemplaces o la pieza se destruya.",
                "Advertencia: reemplaza la imbución de Fuego; se pierde su elemento sin devolución."
            }));
        }
    }

    /// <summary>
    /// TASK-363 S2: an imbuing has no level, so no player-facing imbuing string may carry a Roman numeral (I to IV, as a whole
    /// word) or the word "nivel". Shared by every presentation test that words an imbuing.
    /// </summary>
    internal static class ImbueCopyAssert
    {
        // Roman numerals are matched case-sensitively; a lower-case "i" or "ii" is never a numeral, "nivel" is matched in any case.
        private static readonly Regex Numeral = new(@"\b(?:I{1,3}|IV)\b", RegexOptions.CultureInvariant);
        private static readonly Regex Word = new(@"\bnivel(?:es)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool HasLevelWording(string text) => text != null && (Numeral.IsMatch(text) || Word.IsMatch(text));

        public static void HasNoLevelWording(string text) =>
            Assert.That(HasLevelWording(text), Is.False, $"an imbuing has no level, but the copy reads: \"{text}\"");
    }
}
#endif
