using System;
using System.Collections.Generic;
using Grimhold.Backend;

/// <summary>
/// Spanish copy and the transport-failure classification of the Gemas tab (TASK-347). Pure: the sessions decide what is
/// possible, this class only words it and says whether an unconfirmed outcome may be resent with the same transaction id.
/// </summary>
public static class MerchantGemOperationText
{
    public const string BusyMessage = "Hay otra operación de gemas en curso";
    public const string UnconfirmedMessage = "No se pudo confirmar la operación; el inventario se sincronizó";
    public const string UnsyncedMessage = "No se pudo confirmar la operación ni sincronizar el inventario. Puedes reintentar la misma operación";
    public const string ExtractionWarning = "Advertencia: el equipo se destruye, incluidas mejoras e imbución.";
    public const string SelectGemsHint = "Selecciona 3 gemas del mismo tipo y tamaño";
    public const string SelectPieceHint = "Selecciona una pieza de equipo con gemas instaladas";
    public const string NoGemsHint = "No tienes gemas con identidad para fusionar";
    public const string NoPiecesHint = "No tienes piezas de equipo para esta operación";

    /// <summary>One <see cref="ShopTransactionId"/> wire id; callers generate it once per preview and keep it for every retry.</summary>
    public static string NewTransactionId() =>
        new ShopTransactionId(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Guid.NewGuid()).ToString();

    public static string PendingMessage(MerchantGemOperation operation) => operation switch
    {
        MerchantGemOperation.Fusion => "Fusionando gemas…",
        MerchantGemOperation.Extraction => "Extrayendo gemas…",
        _ => "Quitando gemas…"
    };

    public static string SuccessMessage(MerchantGemOperation operation) => operation switch
    {
        MerchantGemOperation.Fusion => "Fusión completada: la gema nueva está en tu Inventario",
        MerchantGemOperation.Extraction => "Gemas recuperadas en el Inventario; el equipo se destruyó",
        _ => "Gemas destruidas; el equipo se conserva"
    };

    public static string ConfirmLabel(MerchantGemOperation operation) => operation switch
    {
        MerchantGemOperation.Fusion => "Fusionar",
        MerchantGemOperation.Extraction => "Extraer gemas",
        _ => "Quitar gemas"
    };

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
        "INVENTORY_FULL" => "No hay espacio en el Inventario para recibir las gemas",
        "INSTANCE_MISMATCH" or "GEM_NOT_AVAILABLE" => "El objeto ya no está disponible",
        BackendErrorUtility.GemFusionInvalidInput => "Selecciona exactamente 3 gemas válidas",
        BackendErrorUtility.GemFusionMismatch => "Las 3 gemas deben ser del mismo tipo y tamaño",
        BackendErrorUtility.GemFusionMaxSize => "Las gemas Perfectas y especiales no se pueden fusionar",
        BackendErrorUtility.NoGemsInstalled => "Esta pieza no tiene gemas instaladas",
        BackendErrorUtility.GemRemoveWrongMerchant => "El Herrero no trabaja con armas mágicas",
        "REVISION_CONFLICT" => "El inventario cambió. Vuelve a intentarlo",
        "RESERVATION_PENDING" => "No se puede modificar el inventario mientras hay una reserva de Raid pendiente",
        "INVENTORY_MIGRATION_REQUIRED" => "El inventario debe sincronizarse antes de operar con gemas",
        null or "" or "REMOTE_RESULT_UNKNOWN" or "TRANSACTION_ID_REUSED" or "TIMEOUT" or "NETWORK_ERROR" or
            "REQUEST_CANCELLED" or "INVALID_INVENTORY" or "INTERNAL_SERVER_ERROR" or "SERVICE_UNAVAILABLE" or
            "TRANSACTION_RETENTION_EXCEEDED" => UnconfirmedMessage,
        _ => "El servidor rechazó la operación"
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
        TownGemFusionSession.Block.NeedMoreGems => selected == 0 ? SelectGemsHint : $"Selecciona {GemsMissing(GemFusionRules.GemsRequired - selected)} más",
        TownGemFusionSession.Block.InvalidInput => "Selecciona exactamente 3 gemas válidas",
        TownGemFusionSession.Block.Mismatch => "Las 3 gemas deben ser del mismo tipo y tamaño",
        TownGemFusionSession.Block.MaxSize => "Las gemas Perfectas y especiales no se pueden fusionar",
        TownGemFusionSession.Block.InventoryFull => "Inventario lleno: libera un espacio para recibir la gema fusionada",
        TownGemFusionSession.Block.InsufficientGold => $"Oro insuficiente: te faltan {missingGold}",
        _ => string.Empty
    };

    private static string GemsMissing(int missing) => missing == 1 ? "1 gema" : missing + " gemas";

    public static IReadOnlyList<string> FusionPreviewLines(string outputName, int goldCost, int secondaryPercent)
    {
        var lines = new List<string> { $"Resultado: {outputName}", $"Coste: {goldCost} Oro" };
        if (secondaryPercent > 0) lines.Add($"{secondaryPercent}% de efecto secundario");
        lines.Add("Éxito 100%. Las 3 gemas se consumen y la nueva gema llega al Inventario.");
        return lines;
    }

    // Extraction and removal

    public static string PieceBlockMessage(GemPieceOperationRules.Reason reason, int gems, int availableSlots) => reason switch
    {
        GemPieceOperationRules.Reason.NoGemsInstalled => "Esta pieza no tiene gemas instaladas",
        GemPieceOperationRules.Reason.InventoryFull =>
            $"Inventario sin espacio para recuperar todas las gemas (necesitas {(gems == 1 ? "1 espacio" : gems + " espacios")}, hay {availableSlots} libres)",
        GemPieceOperationRules.Reason.WrongMerchant => "El Herrero no trabaja con armas mágicas",
        _ => string.Empty
    };

    public static IReadOnlyList<string> ExtractionPreviewLines(int gems) => new[]
    {
        $"Recuperas {GemCount(gems)} en el Inventario, con sus efectos y registros.",
        ExtractionWarning,
        "Operación gratuita."
    };

    public static IReadOnlyList<string> RemovalPreviewLines(int gems) => new[]
    {
        gems == 1 ? "Se destruirá 1 gema instalada; el equipo se conserva" : $"Se destruirán {gems} gemas instaladas; el equipo se conserva",
        "Las gemas destruidas no se pueden recuperar.",
        "Operación gratuita."
    };
}
