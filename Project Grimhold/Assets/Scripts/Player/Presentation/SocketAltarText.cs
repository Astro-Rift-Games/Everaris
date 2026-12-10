using System;

/// <summary>
/// Spanish words of the Dungeon socket Altar (Doc 25 section 7, TASK-349 S7): the interaction prompt per state, the panel labels, the
/// reasons a piece or a payment cannot be chosen and the result of every ritual attempt. One source for the prompt, the panel and the
/// feedback, with an explicit arm per enum value. An undefined value throws instead of showing a wrong message. No number lives here:
/// quantities, thresholds and maxima come from <see cref="SocketAltarRules"/> and <see cref="GemSocketRules"/>.
/// </summary>
public static class SocketAltarText
{
    public const string Title = "Altar de ranuras";
    public const string MaximumReached = "Esta pieza ya tiene el máximo de ranuras.";
    public const string InsufficientValueReason = "Valor insuficiente";
    public const string SacrificeWarning =
        "Advertencia: el sacrificio destruye la pieza con todas sus gemas, ranuras, escalados e imbución, y no se puede deshacer. Solo se pueden sacrificar piezas de la mochila, no las equipadas.";
    public const string RitualInProgress = "Ritual en curso…";
    public const string RequestingRitual = "Iniciando ritual…";
    public const string Completed = "Ranura desbloqueada.";
    public const string FragmentsLabel = "Fragmentos Rúnicos";
    public const string AttunementGemsLabel = "Gemas de Afinación";
    public const string TargetHeader = "PIEZA";
    public const string PaymentHeader = "PAGO";
    public const string SacrificeHeader = "PIEZA A SACRIFICAR";
    public const string ConfirmLabel = "Iniciar ritual";
    public const string CancelRitualLabel = "Cancelar ritual";
    public const string CloseLabel = "Cerrar";
    public const string EquippedLabel = "Equipada";
    public const string BackpackLabel = "Mochila";
    public const string SelectPiece = "Seleccionar una pieza";
    public const string SelectSacrifice = "Seleccionar la pieza a sacrificar";
    /// <summary>Ready to start: the duration (from the rule) and what interrupts the ritual, said before the player starts it.</summary>
    public static readonly string ReadyToStart =
        $"Todo listo. El ritual dura {SocketAltarRules.RitualDurationSeconds} s: se interrumpe si recibes daño, te alejas del Altar, caes abatido o lo cancelas, y entonces no se consume nada.";
    public const string RequestNotSent = "No se pudo iniciar el ritual. Vuelve a intentarlo; si se repite, cierra el panel y acércate de nuevo al Altar.";
    public const string NothingConsumed = "No se consumió nada.";
    private const string DownedOrDeadRejection = "No puedes usar el Altar mientras estás abatido o muerto.";
    /// <summary>Why the Altar cannot be used and what to do: said where the player reads a reason (status line, notices), never as the interaction label.</summary>
    public const string SpentExplanation = "Altar agotado: solo se puede usar una vez por Raid.";
    public const string ReservedExplanation = "Altar en uso: otro jugador está realizando el ritual. Espera a que termine.";
    public const string NoPieces = "No hay piezas con ranuras";
    public const string NoSacrifices = "No hay piezas para sacrificar";

    /// <summary>"Ranuras 2/4": the sockets a piece has now and its maximum.</summary>
    public static string SocketsLine(int count, int maximum) => $"Ranuras {count}/{maximum}";

    /// <summary>
    /// The cost of the next socket as the target list shows it, short enough for one line of a row: both materials and the minimum
    /// instance value of the sacrifice, read from <paramref name="cost"/>; empty when the row is unresolved.
    /// </summary>
    public static string CostLine(in SocketAltarCost cost) => !cost.IsResolved
        ? string.Empty
        : $"Fragmento Rúnico x{cost.FragmentQuantity} + Gema de Afinación x{cost.AttunementGemQuantity}  |  Sacrificio: valor {cost.MinimumSacrificeValue}";

    /// <summary>"Fragmentos Rúnicos: 3 / 5": what the backpack holds against what the next socket requires.</summary>
    public static string MaterialLine(string label, int owned, int required) => $"{label}: {owned} / {required}";

    /// <summary>"Valor 350": the instance value of a piece offered as the sacrifice.</summary>
    public static string ValueLine(int value) => $"Valor {value}";

    /// <summary>"Valor 350 (mínimo 200)": the value of a sacrifice and the minimum the next socket asks for.</summary>
    public static string ValueLine(int value, int minimum) => minimum > 0 ? $"Valor {value} (mínimo {minimum})" : ValueLine(value);

    /// <summary>The prompt of the Altar interaction in each of its three states.</summary>
    public static string Prompt(SocketAltarPromptState state) => state switch
    {
        SocketAltarPromptState.Available => Title,
        SocketAltarPromptState.Reserved => "Altar en uso",
        SocketAltarPromptState.Spent => "Altar agotado",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown socket Altar prompt state.")
    };

    /// <summary>A spent Altar is spent whatever its reservation; otherwise it is reserved or available.</summary>
    public static SocketAltarPromptState PromptState(bool isSpent, bool isReserved) =>
        isSpent ? SocketAltarPromptState.Spent : isReserved ? SocketAltarPromptState.Reserved : SocketAltarPromptState.Available;

    /// <summary>Short message of an Altar interaction the pipeline rejected, from the Altar state read when the rejection arrived.</summary>
    public static string InteractionRejected(SocketAltarPromptState state) => state switch
    {
        SocketAltarPromptState.Available => "No puedes usar el Altar ahora. Vuelve a intentarlo en un momento.",
        SocketAltarPromptState.Reserved => ReservedExplanation,
        SocketAltarPromptState.Spent => SpentExplanation,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown socket Altar prompt state.")
    };

    public static string Payment(SocketAltarPaymentKind kind) => kind switch
    {
        SocketAltarPaymentKind.Materials => "Materiales",
        SocketAltarPaymentKind.Sacrifice => "Sacrificio",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown socket Altar payment kind.")
    };

    /// <summary>Why the unlock rule refused a request; empty for <see cref="SocketAltarFailure.None"/>.</summary>
    public static string Failure(SocketAltarFailure failure) => failure switch
    {
        SocketAltarFailure.None => string.Empty,
        SocketAltarFailure.InvalidRequest => "Solicitud inválida",
        SocketAltarFailure.InvalidTarget => "Pieza inválida",
        SocketAltarFailure.NotRepresentable => "Esta pieza no se puede modificar",
        SocketAltarFailure.MaximumReached => MaximumReached,
        SocketAltarFailure.InsufficientMaterials => "Materiales insuficientes",
        SocketAltarFailure.InvalidSacrifice => "Sacrificio inválido",
        SocketAltarFailure.SacrificeIsTarget => "Sacrificio inválido: es la misma pieza",
        SocketAltarFailure.InsufficientSacrificeValue => "Valor de sacrificio insuficiente",
        _ => throw new ArgumentOutOfRangeException(nameof(failure), failure, "Unknown socket Altar failure.")
    };

    /// <summary>The message of one observable result: a completed ritual, an interrupted one or a rejected request.</summary>
    public static string Outcome(SocketAltarOutcomeEvent outcome) => outcome.Kind switch
    {
        SocketAltarOutcomeKind.None => string.Empty,
        SocketAltarOutcomeKind.Completed => Completed,
        SocketAltarOutcomeKind.Interrupted => Interruption(outcome.Reason, outcome.RuleFailure),
        SocketAltarOutcomeKind.Rejected => Rejection(outcome.Reason, outcome.RuleFailure),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome.Kind, "Unknown socket Altar outcome kind.")
    };

    /// <summary>
    /// An interrupted ritual says its cause and that nothing was consumed (Doc 25 section 7: the cost is paid only when the five
    /// seconds complete).
    /// </summary>
    private static string Interruption(SocketAltarOutcomeReason reason, SocketAltarFailure failure) => reason switch
    {
        SocketAltarOutcomeReason.Damage => $"El ritual se interrumpió por daño. {NothingConsumed}",
        SocketAltarOutcomeReason.OutOfRange => $"El ritual se interrumpió porque te alejaste del Altar. {NothingConsumed}",
        SocketAltarOutcomeReason.Cancelled => $"Ritual cancelado. {NothingConsumed}",
        SocketAltarOutcomeReason.Dead => $"El ritual se interrumpió porque estás abatido o muerto. {NothingConsumed}",
        SocketAltarOutcomeReason.Downed => $"El ritual se interrumpió porque estás abatido o muerto. {NothingConsumed}",
        SocketAltarOutcomeReason.Disconnected => $"El ritual se interrumpió por desconexión. {NothingConsumed}",
        // The completion re-checked the cost and it no longer held (the materials moved during the five seconds): the rule is
        // atomic, so nothing was consumed either.
        SocketAltarOutcomeReason.RuleRejected => $"{RuleFailureOrInvalid(failure)}. {NothingConsumed}",
        // A request can be refused as spent or reserved but a running ritual is never interrupted by those.
        SocketAltarOutcomeReason.Spent => $"El ritual se interrumpió. {NothingConsumed}",
        SocketAltarOutcomeReason.Reserved => $"El ritual se interrumpió. {NothingConsumed}",
        SocketAltarOutcomeReason.None => $"El ritual se interrumpió. {NothingConsumed}",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown socket Altar outcome reason.")
    };

    private static string Rejection(SocketAltarOutcomeReason reason, SocketAltarFailure failure) => reason switch
    {
        SocketAltarOutcomeReason.Reserved => ReservedExplanation,
        SocketAltarOutcomeReason.Spent => SpentExplanation,
        SocketAltarOutcomeReason.OutOfRange => "Estás demasiado lejos del Altar. Acércate para usarlo.",
        SocketAltarOutcomeReason.Dead => DownedOrDeadRejection,
        SocketAltarOutcomeReason.Downed => DownedOrDeadRejection,
        SocketAltarOutcomeReason.RuleRejected => RuleFailureOrInvalid(failure),
        // A request is never refused for these; the malformed-request text is the safe reading.
        SocketAltarOutcomeReason.Damage => Failure(SocketAltarFailure.InvalidRequest),
        SocketAltarOutcomeReason.Cancelled => Failure(SocketAltarFailure.InvalidRequest),
        SocketAltarOutcomeReason.Disconnected => Failure(SocketAltarFailure.InvalidRequest),
        SocketAltarOutcomeReason.None => Failure(SocketAltarFailure.InvalidRequest),
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown socket Altar outcome reason.")
    };

    private static string RuleFailureOrInvalid(SocketAltarFailure failure) =>
        failure == SocketAltarFailure.None ? Failure(SocketAltarFailure.InvalidRequest) : Failure(failure);
}
