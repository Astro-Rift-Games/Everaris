/// <summary>
/// What the Town rejection popup shows after a confirmed rejection of a merchant operation: what failed (<see cref="Title"/>)
/// and why plus what to do (<see cref="Body"/>, the same text the inline line already carries). Raised only by
/// confirmed-result paths, never by the gate checks that run before anything is sent.
/// </summary>
public readonly struct MerchantRejectionNotice
{
    public const string ShopTitle = "No se pudo completar la transacción";

    public string Title { get; }
    public string Body { get; }

    public MerchantRejectionNotice(string title, string body)
    {
        Title = title;
        Body = body;
    }

    /// <summary>Gem tab operation (Arcanist fusion and extraction, Blacksmith destruction and imbuing).</summary>
    public static MerchantRejectionNotice ForGemOperation(MerchantGemOperation operation, string body) =>
        new MerchantRejectionNotice(GemOperationTitle(operation), body);

    /// <summary>Upgrades tab operation of the Blacksmith or the Arcanist (scaling, socket unlock, armor level).</summary>
    public static MerchantRejectionNotice ForUpgrade(NpcUpgradeOperation operation, string body) =>
        new MerchantRejectionNotice(UpgradeTitle(operation), body);

    /// <summary>Shop purchase, sale or buyback.</summary>
    public static MerchantRejectionNotice ForShop(string body) => new MerchantRejectionNotice(ShopTitle, body);

    public static string GemOperationTitle(MerchantGemOperation operation) => operation switch
    {
        MerchantGemOperation.Fusion => "No se pudo fusionar",
        MerchantGemOperation.Extraction => "No se pudo extraer",
        MerchantGemOperation.Removal => "No se pudieron destruir las gemas",
        MerchantGemOperation.Imbuing => "No se pudo imbuir",
        _ => throw new System.ArgumentOutOfRangeException(nameof(operation), operation, "Unknown gem operation.")
    };

    public static string UpgradeTitle(NpcUpgradeOperation operation) => operation switch
    {
        NpcUpgradeOperation.UnlockSocket => "No se pudo desbloquear la ranura",
        NpcUpgradeOperation.PrimaryScaling => "No se pudo mejorar el escalado",
        NpcUpgradeOperation.ArmorLevel => "No se pudo mejorar la armadura",
        _ => throw new System.ArgumentOutOfRangeException(nameof(operation), operation, "Unknown upgrade operation.")
    };
}
