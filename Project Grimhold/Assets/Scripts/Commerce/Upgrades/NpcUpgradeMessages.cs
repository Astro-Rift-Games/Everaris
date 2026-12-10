/// <summary>Player-facing Spanish copy for blocked upgrade previews (Doc 23 §§9.4, 11; Doc 25 §6).</summary>
public static class NpcUpgradeMessages
{
    public const string NpcLimit = "Límite de mejora del NPC alcanzado; grados superiores disponibles en Dungeon";
    public const string GradeLocked = "El NPC no modifica escalados de grado B, A o S; grados superiores disponibles en Dungeon";
    public const string SocketLimit = "Las demás ranuras se desbloquean en el Altar de la Dungeon.";
    /// <summary>Kept for the backend alias path (UPGRADE_SOCKET_EXISTS); the NPC unlocks up to two sockets, so the old "first only" copy no longer holds.</summary>
    public const string SocketExists = SocketLimit;
    public const string WrongMerchant = "Este mercader no mejora este objeto";
    /// <summary>The current rule of Doc 25 section 6 as the merchants apply it: the Arcanist unlocks magic weapons, the Blacksmith every other piece.</summary>
    public const string SocketWrongMerchant = "Este mercader no desbloquea las ranuras de esta pieza: las de las armas mágicas las desbloquea el Arcanista; las del resto, el Herrero.";
    public const string MissingMaterialsStash = "Faltan materiales en el Inventario; los del Stash no se usan para mejorar.";
    public const string MigrationRequired = "Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo.";

    public static string For(NpcUpgradePreview preview)
    {
        if (preview == null) return string.Empty;
        switch (preview.BlockReason)
        {
            case NpcUpgradeBlockReason.None: return string.Empty;
            case NpcUpgradeBlockReason.LimitReached:
                return preview.Operation switch
                {
                    NpcUpgradeOperation.ArmorLevel => "Límite de mejora del NPC alcanzado (+3)",
                    NpcUpgradeOperation.UnlockSocket => SocketLimit,
                    _ => NpcLimit
                };
            case NpcUpgradeBlockReason.GradeLocked: return GradeLocked;
            case NpcUpgradeBlockReason.SocketExists: return SocketExists;
            case NpcUpgradeBlockReason.WrongMerchant: return preview.Operation == NpcUpgradeOperation.UnlockSocket ? SocketWrongMerchant : WrongMerchant;
            case NpcUpgradeBlockReason.InventoryMigrationRequired: return MigrationRequired;
            case NpcUpgradeBlockReason.InsufficientGold:
                return $"Oro insuficiente: se requieren {preview.GoldRequired} Oro y tienes {preview.GoldAvailable} Oro.";
            case NpcUpgradeBlockReason.MissingMaterials:
                foreach (var line in preview.Materials)
                    if (line.AvailableInStash) return MissingMaterialsStash;
                return "Faltan materiales en el Inventario.";
            default: return "Este objeto no admite esta mejora";
        }
    }
}
