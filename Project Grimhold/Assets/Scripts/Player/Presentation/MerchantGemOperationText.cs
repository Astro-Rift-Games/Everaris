using System;
using System.Collections.Generic;
using Grimhold.Backend;

/// <summary>
/// Spanish copy and the transport-failure classification of the Gemas tab (TASK-347, TASK-348). Pure: the sessions decide what is
/// possible, this class only words it and says whether an unconfirmed outcome may be resent with the same transaction id.
/// </summary>
public static class MerchantGemOperationText
{
    /// <summary>Client-only code: the local inventory or equipment is still loading, not an old inventory version.</summary>
    public const string InventoryNotReadyCode = "INVENTORY_NOT_READY";
    public const string InventoryNotReadyMessage = "Tu inventario aún se está cargando. Espera un momento y vuelve a intentarlo.";
    public const string BusyMessage = "Hay otra operación de gemas en curso. Espera a que termine.";
    public const string BuildLockedMessage = "No puedes operar con el NPC mientras estás Listo para la Raid. Cancela Listo para continuar.";
    public const string TradeInFlightMessage = "Espera a que termine el intercambio en curso antes de operar con gemas.";
    public const string UnconfirmedMessage = "No se pudo confirmar la operación; el inventario se sincronizó";
    public const string UnsyncedMessage = "No se pudo confirmar la operación ni sincronizar el inventario. Puedes reintentar la misma operación";
    public const string ExtractionWarning = "Advertencia: el equipo se destruye, incluidos escalados e imbución.";
    public const string ExtractionIrreversibleLine = "Advertencia: el equipo destruido no se puede recuperar.";
    public const string PieceUnequippedLine = "La pieza se desequipa.";
    public const string SelectGemsHint = "Selecciona 3 gemas del mismo tipo y tamaño. Las elementales y las especiales no se fusionan.";
    public const string SelectPieceHint = "Selecciona una pieza de equipo con gemas instaladas.";
    public const string NoGemsHint = "No tienes 3 gemas iguales para fusionar.";
    public const string NoPiecesHint = "No tienes piezas de equipo para esta operación.";
    public const string ImbueScopeNote = "Se pueden imbuir armas físicas y mágicas, escudos, armaduras y collares; las armas de entrenamiento no.";
    public const string SelectImbueHint = "Selecciona una pieza y una gema elemental.";
    public const string SelectImbuePieceHint = "Selecciona la pieza que quieres imbuir. " + ImbueScopeNote;
    public const string SelectImbueGemHint = "Selecciona la gema elemental que se consumirá.";
    public const string NoImbuePiecesHint = "No tienes armas físicas o mágicas, escudos, armaduras ni collares para imbuir.";
    public const string NoElementalGemsHint = "No tienes gemas elementales para imbuir.";
    public const string NotElementalMessage = "La gema debe ser elemental: Fuego, Hielo, Electricidad o Tóxico";
    public const string PieceNotImbuableMessage = "Esta pieza no se puede imbuir: solo armas, escudos, armaduras y collares, salvo las armas de entrenamiento";

    /// <summary>One <see cref="ShopTransactionId"/> wire id; callers generate it once per preview and keep it for every retry.</summary>
    public static string NewTransactionId() =>
        new ShopTransactionId(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Guid.NewGuid()).ToString();

    public static string PendingMessage(MerchantGemOperation operation) => operation switch
    {
        MerchantGemOperation.Fusion => "Fusionando gemas…",
        MerchantGemOperation.Extraction => "Extrayendo gemas…",
        MerchantGemOperation.Removal => "Destruyendo gemas…",
        MerchantGemOperation.Imbuing => "Imbuyendo equipo…",
        _ => throw UnknownOperation(operation)
    };

    public static string SuccessMessage(MerchantGemOperation operation) => operation switch
    {
        MerchantGemOperation.Fusion => "Fusión completada: la gema nueva está en tu Inventario.",
        MerchantGemOperation.Extraction => "Gemas recuperadas en el Inventario; el equipo se destruyó.",
        MerchantGemOperation.Removal => "Gemas destruidas; el equipo se conserva.",
        MerchantGemOperation.Imbuing => "Imbución aplicada; la gema se consumió.",
        _ => throw UnknownOperation(operation)
    };

    public static string ConfirmLabel(MerchantGemOperation operation) => operation switch
    {
        MerchantGemOperation.Fusion => "Fusionar",
        MerchantGemOperation.Extraction => "Extraer gemas",
        MerchantGemOperation.Removal => "Destruir gemas",
        MerchantGemOperation.Imbuing => "Imbuir",
        _ => throw UnknownOperation(operation)
    };

    private static ArgumentOutOfRangeException UnknownOperation(MerchantGemOperation operation) =>
        new(nameof(operation), operation, "Unknown gem operation.");

    public const string FinalConfirmLabel = "Confirmar";
    public const string RetryLabel = "Reintentar";

    public static string OutcomeMessage(in StashTransferOutcome outcome, MerchantGemOperation operation) => outcome.Status switch
    {
        StashTransferStatus.Success => SuccessMessage(operation),
        StashTransferStatus.RecoveryFailed => UnsyncedMessage,
        StashTransferStatus.Diverged => "La operación se confirmó; el inventario se sincronizó con el servidor",
        StashTransferStatus.Unavailable => "El servicio de gemas no está disponible",
        _ => FailureMessage(outcome.RemoteErrorCode)
    };

    /// <summary>A confirmed operation (even when only the local copy had to be resynced) is a success; anything else an error.</summary>
    public static UpgradeFeedbackKind OutcomeKind(in StashTransferOutcome outcome) =>
        outcome.Status is StashTransferStatus.Success or StashTransferStatus.Diverged ? UpgradeFeedbackKind.Success : UpgradeFeedbackKind.Error;

    public static string FailureMessage(string code) => code switch
    {
        "INSUFFICIENT_FUNDS" => "Oro insuficiente para esta operación",
        "INVENTORY_FULL" => "Inventario lleno: libera espacio en el Inventario para recibir las gemas.",
        "INSTANCE_MISMATCH" or "GEM_NOT_AVAILABLE" => "El objeto ya no está disponible",
        BackendErrorUtility.GemFusionInvalidInput => "Selecciona exactamente 3 gemas válidas",
        BackendErrorUtility.GemFusionMismatch => "Las 3 gemas deben ser del mismo tipo y tamaño",
        BackendErrorUtility.GemFusionMaxSize => "Las gemas Perfectas, elementales y especiales no se pueden fusionar",
        BackendErrorUtility.NoGemsInstalled => "Esta pieza no tiene gemas instaladas",
        // TASK-366: the Blacksmith serves magic weapons; only a backend older than that change still sends this code.
        BackendErrorUtility.GemRemoveWrongMerchant => "El Herrero no pudo quitar las gemas de esta pieza",
        BackendErrorUtility.GemNotElemental => NotElementalMessage,
        BackendErrorUtility.ImbuePieceNotEligible => PieceNotImbuableMessage,
        "REVISION_CONFLICT" => "El inventario cambió. Prepara la operación de nuevo.",
        "RESERVATION_PENDING" => "Tu inventario está reservado para una Raid y no se puede modificar. Espera a que termine la Raid.",
        InventoryNotReadyCode => InventoryNotReadyMessage,
        "INVENTORY_MIGRATION_REQUIRED" => "Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo.",
        // Definitive rejections: the request is dead and the preview must be redone; never worded as a sync (IsRetryable agrees).
        "TRANSACTION_ID_REUSED" => "Esta solicitud ya no es válida. Prepara la operación de nuevo.",
        "TRANSACTION_RETENTION_EXCEEDED" => "La solicitud caducó. Prepara la operación de nuevo.",
        "INVALID_INVENTORY" => "El servidor no aceptó el estado de tu inventario. Prepara la operación de nuevo; si se repite, vuelve a iniciar sesión.",
        null or "" or "REMOTE_RESULT_UNKNOWN" or "TIMEOUT" or "NETWORK_ERROR" or "REQUEST_CANCELLED" or
            "INTERNAL_SERVER_ERROR" or "SERVICE_UNAVAILABLE" => UnconfirmedMessage,
        // Session and rate-limit codes keep the guidance the rest of the game gives them.
        _ => BackendErrorMessages.ForError(new BackendError { error = code })
    };

    /// <summary>
    /// True when the backend may or may not have applied the operation and resending the same request (same transaction id)
    /// is safe: a transport failure, an unknown result or a failed reconciliation. A definitive rejection is never retried:
    /// the player previews again and gets a new transaction id.
    /// </summary>
    public static bool IsRetryable(in StashTransferOutcome outcome)
    {
        if (outcome.Status == StashTransferStatus.RecoveryFailed) return true;
        if (outcome.Status != StashTransferStatus.RemoteFailed) return false;
        return outcome.RemoteErrorCode switch
        {
            null or "" or "REMOTE_RESULT_UNKNOWN" or "TIMEOUT" or "NETWORK_ERROR" or "REQUEST_CANCELLED" or
                "INTERNAL_SERVER_ERROR" or "SERVICE_UNAVAILABLE" => true,
            _ => false
        };
    }

    public static string GemCount(int count) => count == 1 ? "1 gema" : count + " gemas";

    // Fusion

    public static string FusionBlockMessage(TownGemFusionSession.Block block, int selected, int missingGold) => block switch
    {
        TownGemFusionSession.Block.NeedMoreGems => selected == 0 ? SelectGemsHint : $"Selecciona {GemsMissing(GemFusionRules.GemsRequired - selected)} más.",
        TownGemFusionSession.Block.InvalidInput => "Selecciona exactamente 3 gemas válidas",
        TownGemFusionSession.Block.Mismatch => "Las 3 gemas deben ser del mismo tipo y tamaño",
        TownGemFusionSession.Block.MaxSize => "Las gemas Perfectas, elementales y especiales no se pueden fusionar",
        TownGemFusionSession.Block.InventoryFull => "Inventario lleno: libera 1 espacio en el Inventario para recibir la gema fusionada.",
        TownGemFusionSession.Block.InsufficientGold => $"Oro insuficiente: te faltan {missingGold} Oro",
        _ => string.Empty
    };

    private static string GemsMissing(int missing) => missing == 1 ? "1 gema" : missing + " gemas";

    /// <summary>
    /// What the fusion would do: the result and the gems it consumes, the Gold, the chance of a secondary effect and the rule of
    /// the new gem (Doc 25 section 5), then the irreversible consumption as the last line.
    /// </summary>
    public static IReadOnlyList<string> FusionPreviewLines(string outputName, int goldCost, int secondaryPercent,
        IReadOnlyList<string> consumedNames = null)
    {
        var lines = new List<string> { $"Resultado: {outputName}" };
        if (consumedNames != null && consumedNames.Count > 0) lines.Add("Se consumen: " + string.Join(", ", consumedNames));
        lines.Add($"Costo: {goldCost} Oro");
        if (secondaryPercent > 0) lines.Add($"{secondaryPercent}% de probabilidad de obtener un efecto secundario");
        lines.Add("La nueva gema es de Origen Pueblo y no da XP al extraerla.");
        lines.Add("Advertencia: las 3 gemas se consumen y no se pueden recuperar.");
        return lines;
    }

    // Extraction and removal

    public static string PieceBlockMessage(GemPieceOperationRules.Reason reason, int gems, int availableSlots) => reason switch
    {
        GemPieceOperationRules.Reason.NoGemsInstalled => "Esta pieza no tiene gemas instaladas",
        GemPieceOperationRules.Reason.InventoryFull =>
            $"Inventario lleno: libera espacio en el Inventario para recuperar las gemas (necesitas {(gems == 1 ? "1 espacio" : gems + " espacios")}, hay {availableSlots} libres).",
        _ => string.Empty
    };

    /// <summary>
    /// What the extraction would do: the gems recovered, an equipped piece leaving its slot, the destruction warning and that the
    /// destroyed equipment is gone for good (Doc 25 section 11), then the cost. Irreversible lines stay last, as in the removal preview.
    /// </summary>
    public static IReadOnlyList<string> ExtractionPreviewLines(int gems, bool equipped = false)
    {
        var lines = new List<string> { $"Recuperas {GemCount(gems)} en el Inventario, con sus efectos y registros." };
        if (equipped) lines.Add(PieceUnequippedLine);
        lines.Add("Operación gratuita.");
        lines.Add(ExtractionWarning);
        lines.Add(ExtractionIrreversibleLine);
        return lines;
    }

    public static IReadOnlyList<string> RemovalPreviewLines(int gems) => new[]
    {
        gems == 1 ? "Se destruirá 1 gema instalada; el equipo se conserva" : $"Se destruirán {gems} gemas instaladas; el equipo se conserva",
        "Operación gratuita.",
        "Advertencia: las gemas destruidas no se pueden recuperar."
    };

    // Imbuing (TASK-348)

    public static string ImbueBlockMessage(GemImbuingRules.Reason reason, int missingGold) => reason switch
    {
        GemImbuingRules.Reason.None => string.Empty,
        GemImbuingRules.Reason.NotElementalGem => NotElementalMessage,
        GemImbuingRules.Reason.PieceNotEligible => PieceNotImbuableMessage,
        GemImbuingRules.Reason.InsufficientGold => $"Oro insuficiente: te faltan {missingGold} Oro",
        GemImbuingRules.Reason.MigrationRequired => FailureMessage("INVENTORY_MIGRATION_REQUIRED"),
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown imbuing rejection.")
    };

    /// <summary>
    /// What the imbuing would do: the result and its effect, the Gold, the consumed gem and, when the piece already has an
    /// imbuing, the warning that it is lost without refund (Doc 25 section 10).
    /// </summary>
    public static IReadOnlyList<string> ImbuePreviewLines(EquipmentImbue result, bool isWeapon, int goldCost, string gemName, EquipmentImbue replaced)
    {
        var lines = new List<string>
        {
            $"Resultado: {ImbueText.Name(result)}",
            $"Efecto: {ImbueText.Effect(result, isWeapon)}",
            $"Costo: {goldCost} Oro",
            $"Se consume: {gemName}",
            "La imbución dura hasta que la reemplaces o la pieza se destruya."
        };
        if (replaced.IsPresent)
            lines.Add($"Advertencia: reemplaza la imbución de {ImbueText.Name(replaced)}; se pierde su elemento sin devolución.");
        return lines;
    }
}
