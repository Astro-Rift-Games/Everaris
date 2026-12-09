using System;
using System.Collections.Generic;

/// <summary>
/// Which merchants show the Gemas tab and with which operations (Doc 25 sections 5, 10 and 11): the Arcanist fuses and
/// extracts (TASK-347), the Blacksmith removes gems and imbues equipment (TASK-348) and every other merchant shows no tab.
/// The first operation of a merchant is the one its tab opens on. Pure; the view only reads it.
/// </summary>
public static class MerchantGemTabPolicy
{
    private static readonly MerchantGemOperation[] ArcanistOperations = { MerchantGemOperation.Fusion, MerchantGemOperation.Extraction };
    private static readonly MerchantGemOperation[] BlacksmithOperations = { MerchantGemOperation.Removal, MerchantGemOperation.Imbuing };

    public static IReadOnlyList<MerchantGemOperation> OperationsFor(TownMerchantType merchant) => merchant switch
    {
        TownMerchantType.Arcanist => ArcanistOperations,
        TownMerchantType.Blacksmith => BlacksmithOperations,
        _ => Array.Empty<MerchantGemOperation>()
    };

    public static bool HasTab(TownMerchantType merchant) => OperationsFor(merchant).Count > 0;

    public static string Label(MerchantGemOperation operation) => operation switch
    {
        MerchantGemOperation.Fusion => "Fusión",
        MerchantGemOperation.Extraction => "Extracción",
        MerchantGemOperation.Removal => "Destruir gemas",
        MerchantGemOperation.Imbuing => "Imbuir",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown gem operation.")
    };
}
