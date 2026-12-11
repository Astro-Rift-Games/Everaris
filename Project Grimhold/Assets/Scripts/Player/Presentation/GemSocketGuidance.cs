using System;
using System.Collections.Generic;

/// <summary>
/// Spanish explanations of the gem socketing rules the player runs into (Doc 25 section 6): which pieces a gem category fits, why a piece
/// has no free socket and where more sockets come from. Pure: the matrix and the counts come from <see cref="GemSocketCompatibilityRules"/>
/// and <see cref="GemSocketRules"/>, so the words follow the rules when they change. Shared by the Town and the Raid socketing.
/// </summary>
public static class GemSocketGuidance
{
    private const string AltarPointer = "el Altar de la Dungeon";

    /// <summary>"Una gema Ofensiva solo se engarza en armas, escudos y guantes.": the pieces the category fits, read from the matrix.</summary>
    public static string Incompatible(GemEffectCategory category) =>
        $"{CategoryNoun(category)} solo se engarza en {Join(FittingPieces(category))}.";

    /// <summary>
    /// Catalog description of a gem loot definition: where a socketable gem fits (read from the matrix), or what an elemental gem
    /// imbues. The tooltip already carries the category, the effect and the elemental "No se engarza" note, so this never repeats them.
    /// </summary>
    public static string CatalogDescription(GemType type)
    {
        if (!GemSocketCompatibilityRules.TryGetEffectCategory(type, out GemEffectCategory category))
            return "Imbuye armas físicas o mágicas, escudos, armaduras y collares con su elemento.";
        return $"Se engarza de forma permanente en {Join(FittingPieces(category))}.";
    }

    private static List<string> FittingPieces(GemEffectCategory category)
    {
        var fitting = new List<string>();
        foreach (GemSocketPieceKind kind in Enum.GetValues(typeof(GemSocketPieceKind)))
            if (GemSocketCompatibilityRules.IsCompatible(kind, category)) fitting.Add(PiecePlural(kind));
        return fitting;
    }

    /// <summary>Plural noun of a piece kind as the copy names it.</summary>
    public static string PiecePlural(GemSocketPieceKind kind) => kind switch
    {
        GemSocketPieceKind.Weapon => "armas",
        GemSocketPieceKind.Shield => "escudos",
        GemSocketPieceKind.Chest => "armaduras",
        GemSocketPieceKind.Gloves => "guantes",
        GemSocketPieceKind.Helmet => "cascos",
        GemSocketPieceKind.Boots => "botas",
        GemSocketPieceKind.Necklace => "collares",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown gem socket piece kind.")
    };

    /// <summary>
    /// A piece with no unlocked socket: who unlocks the first ones (the NPC of <see cref="GemSocketRules.TryResolveUnlockMerchant"/>, if any:
    /// the Blacksmith, physical or magic) and that the Dungeon Altar unlocks the rest. The text does not
    /// depend on the physical/magic split of a weapon: the Blacksmith unlocks both.
    /// </summary>
    public static string NoUnlockedSockets(GemSocketPieceKind kind)
    {
        const string head = "Esta pieza no tiene ranuras desbloqueadas. ";
        int npc = GemSocketRules.NpcUnlockableSocketCount(kind);
        if (npc == 0 || !GemSocketRules.TryResolveUnlockMerchant(kind, out _))
            return head + $"Se desbloquean en {AltarPointer}.";

        string which = npc == 1 ? "la primera" : "las dos primeras";
        return head + $"El Herrero desbloquea {which}; {AltarPointer}, las demás.";
    }

    /// <summary>A piece whose unlocked sockets all hold a gem: how to free one, and whether another can still be unlocked.</summary>
    public static string AllSocketsOccupied(GemSocketPieceKind kind, int unlockedSockets) =>
        unlockedSockets >= GemSocketRules.MaxSockets(kind)
            ? "Todas las ranuras de esta pieza están ocupadas. Libera una quitando una gema."
            : "Todas las ranuras desbloqueadas de esta pieza están ocupadas. Libera una quitando una gema o desbloquea otra.";

    private static string CategoryNoun(GemEffectCategory category) => category == GemEffectCategory.Utility
        ? "Una gema de " + GemInstallPreview.LabelFor(category)
        : "Una gema " + GemInstallPreview.LabelFor(category);

    private static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => string.Join(", ", new List<string>(items).GetRange(0, items.Count - 1)) + " y " + items[items.Count - 1]
    };
}
