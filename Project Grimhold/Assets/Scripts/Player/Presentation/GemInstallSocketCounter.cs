/// <summary>
/// Counts gem sockets for the modal preview, reading the rules' own output (an installed instance or record) instead of
/// assuming "one more than before". Pure and scene-free.
/// </summary>
public static class GemInstallSocketCounter
{
    /// <summary>Occupied sockets of a piece wherever it stores them (weapon modifiers, or the shield and armor set).</summary>
    public static int CountOccupied(EquipmentInstance instance)
    {
        if (instance == null) return 0;
        int occupied = 0;
        for (int index = 0; index < instance.GemSocketCount; index++)
            if (instance.TryGetGemSocket(index, out WeaponGemSocket socket) && socket.IsOccupied) occupied++;
        return occupied;
    }

    /// <summary>Occupied and total sockets of a Raid record; false when the record cannot be decoded for the piece.</summary>
    public static bool TryCount(in EquipmentUnitNetworkData record, LootDefinition piece, LootDefinitionCatalog catalog,
        out int used, out int total)
    {
        used = total = 0;
        if (piece == null || !GemSocketRules.TryGetPieceKind(piece.Category, out GemSocketPieceKind kind)) return false;
        GemSocketSet sockets;
        if (kind == GemSocketPieceKind.Weapon)
        {
            if (piece.WeaponDefinition == null || !record.TryResolveWeapon(piece.WeaponDefinition.NaturalScalingAttribute, catalog,
                    out WeaponInstanceModifiers modifiers, out _)) return false;
            sockets = modifiers.GemSockets;
        }
        else if (!record.TryResolve(kind, catalog, out sockets, out _, out _)) return false;

        total = sockets.Count;
        for (int index = 0; index < total; index++)
            if (sockets.TryGetSocket(index, out WeaponGemSocket socket) && socket.IsOccupied) used++;
        return true;
    }
}
