#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using Fusion;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-349 T4 (S7): every string the socket Altar shows lives in <see cref="SocketAltarText"/>, one explicit arm per enum value, and
    /// an undefined value throws instead of showing a wrong message.
    /// </summary>
    public sealed class SocketAltarTextTests
    {
        // ---- the interaction prompt ---------------------------------------------------------------------------------------

        [TestCase(SocketAltarPromptState.Available, "Altar de ranuras")]
        [TestCase(SocketAltarPromptState.Reserved, "Altar en uso")]
        [TestCase(SocketAltarPromptState.Spent, "Altar agotado")]
        public void Prompt_HasOneTextPerState(SocketAltarPromptState state, string expected)
        {
            Assert.That(SocketAltarText.Prompt(state), Is.EqualTo(expected));
        }

        [TestCase(false, false, SocketAltarPromptState.Available)]
        [TestCase(false, true, SocketAltarPromptState.Reserved)]
        [TestCase(true, false, SocketAltarPromptState.Spent)]
        [TestCase(true, true, SocketAltarPromptState.Spent)]
        public void PromptState_ASpentAltarIsSpentWhateverTheReservation(bool spent, bool reserved, SocketAltarPromptState expected)
        {
            Assert.That(SocketAltarText.PromptState(spent, reserved), Is.EqualTo(expected));
        }

        [Test]
        public void Prompt_AnUndefinedState_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => SocketAltarText.Prompt((SocketAltarPromptState)99));
        }

        [TestCase(SocketAltarPromptState.Reserved, "Altar en uso: otro jugador está realizando el ritual. Espera a que termine.")]
        [TestCase(SocketAltarPromptState.Spent, "Altar agotado: solo se puede usar una vez por Raid.")]
        [TestCase(SocketAltarPromptState.Available, "No puedes usar el Altar ahora. Vuelve a intentarlo en un momento.")]
        public void InteractionRejected_NamesTheStateThatRefusedTheInteraction(SocketAltarPromptState state, string expected)
        {
            Assert.That(SocketAltarText.InteractionRejected(state), Is.EqualTo(expected));
        }

        // ---- the fixed strings --------------------------------------------------------------------------------------------

        [Test]
        public void FixedStrings_AreTheOnesTheSpecQuotes()
        {
            Assert.That(SocketAltarText.MaximumReached, Is.EqualTo("Esta pieza ya tiene el máximo de ranuras."));
            Assert.That(SocketAltarText.SacrificeWarning,
                Is.EqualTo("Advertencia: el sacrificio destruye la pieza con todas sus gemas, ranuras, escalados e imbución, y no se puede deshacer. Solo se pueden sacrificar piezas de la mochila, no las equipadas."));
            Assert.That(SocketAltarText.RitualInProgress, Is.EqualTo("Ritual en curso…"));
            Assert.That(SocketAltarText.Completed, Is.EqualTo("Ranura desbloqueada."));
            Assert.That(SocketAltarText.Title, Is.EqualTo("Altar de ranuras"));
        }

        [TestCase(SocketAltarPaymentKind.Materials, "Materiales")]
        [TestCase(SocketAltarPaymentKind.Sacrifice, "Sacrificio")]
        public void Payment_HasOneLabelPerKind(SocketAltarPaymentKind kind, string expected)
        {
            Assert.That(SocketAltarText.Payment(kind), Is.EqualTo(expected));
        }

        [Test]
        public void Payment_AnUndefinedKind_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => SocketAltarText.Payment((SocketAltarPaymentKind)99));
        }

        [Test]
        public void ReadyToStart_StatesTheDurationAndWhatInterruptsIt_BeforeTheRitualStarts()
        {
            Assert.That(SocketAltarText.ReadyToStart, Is.EqualTo(
                "Todo listo. El ritual dura 5 s: se interrumpe si recibes daño, te alejas del Altar, caes abatido o lo cancelas, y entonces no se consume nada."));
            Assert.That(SocketAltarText.ReadyToStart, Does.Contain(SocketAltarRules.RitualDurationSeconds + " s"));
        }

        [Test]
        public void RequestNotSent_SaysWhatToDo() =>
            Assert.That(SocketAltarText.RequestNotSent,
                Is.EqualTo("No se pudo iniciar el ritual. Vuelve a intentarlo; si se repite, cierra el panel y acércate de nuevo al Altar."));

        [Test]
        public void ThePrompts_StayShort_BecauseTheyAreTheLabelOfTheInteraction()
        {
            Assert.That(SocketAltarText.Prompt(SocketAltarPromptState.Spent), Is.EqualTo("Altar agotado"));
            Assert.That(SocketAltarText.Prompt(SocketAltarPromptState.Reserved), Is.EqualTo("Altar en uso"));
        }

        [Test]
        public void TheMaximumOfSockets_HasOneText() =>
            Assert.That(SocketAltarText.Failure(SocketAltarFailure.MaximumReached), Is.EqualTo(SocketAltarText.MaximumReached));

        // ---- the lines of the panel ------------------------------------------------------------------------------------------

        [Test]
        public void SocketsLine_ShowsTheCurrentAndMaximumSockets()
        {
            Assert.That(SocketAltarText.SocketsLine(2, 4), Is.EqualTo("Ranuras 2/4"));
        }

        [Test]
        public void CostLine_NamesBothMaterialsAndTheMinimumSacrificeValue_FromTheCostRow()
        {
            Assert.That(SocketAltarRules.TryGetCost(5, out SocketAltarCost cost), Is.True);

            string line = SocketAltarText.CostLine(cost);

            Assert.That(line, Does.Contain($"Fragmento Rúnico x{cost.FragmentQuantity}"));
            Assert.That(line, Does.Contain($"Gema de Afinación x{cost.AttunementGemQuantity}"));
            Assert.That(line, Does.Contain($"Sacrificio: valor {cost.MinimumSacrificeValue}"));
        }

        [Test]
        public void CostLine_WritesEachMaterialByItsFullName()
        {
            Assert.That(SocketAltarRules.TryGetCost(1, out SocketAltarCost cost), Is.True);

            Assert.That(SocketAltarText.CostLine(cost), Is.EqualTo("Fragmento Rúnico x2 + Gema de Afinación x1  |  Sacrificio: valor 200"));
        }

        [Test]
        public void CostLine_OfAnUnresolvedRow_IsEmpty()
        {
            Assert.That(SocketAltarText.CostLine(default), Is.Empty);
        }

        [Test]
        public void MaterialLine_AndValueLine_FormatTheirNumbers()
        {
            Assert.That(SocketAltarText.MaterialLine("Fragmentos Rúnicos", 3, 5), Is.EqualTo("Fragmentos Rúnicos: 3 / 5"));
            Assert.That(SocketAltarText.ValueLine(350), Is.EqualTo("Valor 350"));
            Assert.That(SocketAltarText.ValueLine(350, 200), Is.EqualTo("Valor 350 (mínimo 200)"));
        }

        // ---- the rule failures (rejections of the request and of the completion) ----------------------------------------------

        [TestCase(SocketAltarFailure.InvalidRequest, "Solicitud inválida")]
        [TestCase(SocketAltarFailure.InvalidTarget, "Pieza inválida")]
        [TestCase(SocketAltarFailure.NotRepresentable, "Esta pieza no se puede modificar")]
        [TestCase(SocketAltarFailure.MaximumReached, "Esta pieza ya tiene el máximo de ranuras.")]
        [TestCase(SocketAltarFailure.InsufficientMaterials, "Materiales insuficientes")]
        [TestCase(SocketAltarFailure.InvalidSacrifice, "Sacrificio inválido")]
        [TestCase(SocketAltarFailure.SacrificeIsTarget, "Sacrificio inválido: es la misma pieza")]
        [TestCase(SocketAltarFailure.InsufficientSacrificeValue, "Valor de sacrificio insuficiente")]
        public void Failure_HasOneTextPerRuleFailure(SocketAltarFailure failure, string expected)
        {
            Assert.That(SocketAltarText.Failure(failure), Is.EqualTo(expected));
        }

        [Test]
        public void Failure_NoneIsEmpty_AndAnUndefinedFailureThrows()
        {
            Assert.That(SocketAltarText.Failure(SocketAltarFailure.None), Is.Empty);
            Assert.Throws<ArgumentOutOfRangeException>(() => SocketAltarText.Failure((SocketAltarFailure)99));
        }

        // ---- the outcomes ---------------------------------------------------------------------------------------------------

        private static SocketAltarOutcomeEvent Event(SocketAltarOutcomeKind kind, SocketAltarOutcomeReason reason,
            SocketAltarFailure failure = SocketAltarFailure.None) =>
            new(kind == SocketAltarOutcomeKind.Rejected ? 0 : 1, kind, reason, failure, PlayerRef.FromIndex(1), 10);

        [Test]
        public void Outcome_Completed_IsRanuraDesbloqueada()
        {
            Assert.That(SocketAltarText.Outcome(Event(SocketAltarOutcomeKind.Completed, SocketAltarOutcomeReason.None)),
                Is.EqualTo("Ranura desbloqueada."));
        }

        [TestCase(SocketAltarOutcomeReason.Damage, "El ritual se interrumpió por daño. No se consumió nada.")]
        [TestCase(SocketAltarOutcomeReason.OutOfRange, "El ritual se interrumpió porque te alejaste del Altar. No se consumió nada.")]
        [TestCase(SocketAltarOutcomeReason.Cancelled, "Ritual cancelado. No se consumió nada.")]
        [TestCase(SocketAltarOutcomeReason.Dead, "El ritual se interrumpió porque estás abatido o muerto. No se consumió nada.")]
        [TestCase(SocketAltarOutcomeReason.Downed, "El ritual se interrumpió porque estás abatido o muerto. No se consumió nada.")]
        [TestCase(SocketAltarOutcomeReason.Disconnected, "El ritual se interrumpió por desconexión. No se consumió nada.")]
        public void Outcome_Interrupted_NamesTheReason(SocketAltarOutcomeReason reason, string expected)
        {
            Assert.That(SocketAltarText.Outcome(Event(SocketAltarOutcomeKind.Interrupted, reason)), Is.EqualTo(expected));
        }

        [Test]
        public void Outcome_InterruptedByARuleRejection_ShowsTheRuleFailure()
        {
            // The materials left the backpack during the five seconds: the completion fails and nothing is consumed.
            SocketAltarOutcomeEvent ended = Event(SocketAltarOutcomeKind.Interrupted, SocketAltarOutcomeReason.RuleRejected,
                SocketAltarFailure.InsufficientMaterials);

            Assert.That(SocketAltarText.Outcome(ended), Is.EqualTo("Materiales insuficientes. No se consumió nada."));
        }

        [TestCase(SocketAltarOutcomeReason.Spent)]
        [TestCase(SocketAltarOutcomeReason.Reserved)]
        [TestCase(SocketAltarOutcomeReason.None)]
        public void Outcome_InterruptedWithAReasonOnlyARequestCanHave_IsAGenericInterruption(SocketAltarOutcomeReason reason)
        {
            Assert.That(SocketAltarText.Outcome(Event(SocketAltarOutcomeKind.Interrupted, reason)), Is.EqualTo("El ritual se interrumpió. No se consumió nada."));
        }

        [TestCase(SocketAltarOutcomeReason.Reserved, "Altar en uso: otro jugador está realizando el ritual. Espera a que termine.")]
        [TestCase(SocketAltarOutcomeReason.Spent, "Altar agotado: solo se puede usar una vez por Raid.")]
        [TestCase(SocketAltarOutcomeReason.OutOfRange, "Estás demasiado lejos del Altar. Acércate para usarlo.")]
        [TestCase(SocketAltarOutcomeReason.Dead, "No puedes usar el Altar mientras estás abatido o muerto.")]
        [TestCase(SocketAltarOutcomeReason.Downed, "No puedes usar el Altar mientras estás abatido o muerto.")]
        [TestCase(SocketAltarOutcomeReason.Damage, "Solicitud inválida")]
        [TestCase(SocketAltarOutcomeReason.Cancelled, "Solicitud inválida")]
        [TestCase(SocketAltarOutcomeReason.Disconnected, "Solicitud inválida")]
        [TestCase(SocketAltarOutcomeReason.None, "Solicitud inválida")]
        public void Outcome_Rejected_NamesTheReason(SocketAltarOutcomeReason reason, string expected)
        {
            Assert.That(SocketAltarText.Outcome(Event(SocketAltarOutcomeKind.Rejected, reason)), Is.EqualTo(expected));
        }

        [TestCase(SocketAltarFailure.MaximumReached, "Esta pieza ya tiene el máximo de ranuras.")]
        [TestCase(SocketAltarFailure.InsufficientMaterials, "Materiales insuficientes")]
        [TestCase(SocketAltarFailure.InvalidSacrifice, "Sacrificio inválido")]
        [TestCase(SocketAltarFailure.InsufficientSacrificeValue, "Valor de sacrificio insuficiente")]
        [TestCase(SocketAltarFailure.InvalidRequest, "Solicitud inválida")]
        public void Outcome_RejectedByTheRule_ShowsTheRuleFailure(SocketAltarFailure failure, string expected)
        {
            SocketAltarOutcomeEvent rejected = Event(SocketAltarOutcomeKind.Rejected, SocketAltarOutcomeReason.RuleRejected, failure);

            Assert.That(SocketAltarText.Outcome(rejected), Is.EqualTo(expected));
        }

        [Test]
        public void Outcome_AnUndefinedKindOrReason_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                SocketAltarText.Outcome(Event((SocketAltarOutcomeKind)99, SocketAltarOutcomeReason.None)));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                SocketAltarText.Outcome(Event(SocketAltarOutcomeKind.Rejected, (SocketAltarOutcomeReason)99)));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                SocketAltarText.Outcome(Event(SocketAltarOutcomeKind.Interrupted, (SocketAltarOutcomeReason)99)));
        }

        [Test]
        public void Outcome_NoneKind_IsEmpty()
        {
            Assert.That(SocketAltarText.Outcome(Event(SocketAltarOutcomeKind.None, SocketAltarOutcomeReason.None)), Is.Empty);
        }
    }
}
#endif
