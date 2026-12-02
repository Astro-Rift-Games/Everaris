using System;
using System.Collections.Generic;

/// <summary>
/// Pure gem-to-piece compatibility (Doc 25 sections 6 and 9): the gem type decides an effect category and the
/// category decides which pieces accept it; slot shapes or colors never restrict socketing. Mirrors
/// backend/src/config/gemSockets.js; backend/tests/gem.sockets.parity.test.js fails when the two drift.
///
/// To change the rules edit only the two tables below, and the backend tables with them:
///   1. EffectCategoryByGemType - which category each gem type has (one line per gem type).
///   2. PiecesByCategory        - which pieces accept each category (one line per category).
/// </summary>
public static class GemSocketCompatibilityRules
{
    // PROVISIONAL (approved 2026-12-01, pending Game Design in Doc 25): Doc 25 section 9 classifies only the
    // special gems; the 9 conventional ones were assigned by the team. Elemental gems are not socketable and
    // have no entry. The backend mirror (GEM_EFFECT_CATEGORY in gemSockets.js) must change together with it.
    private static readonly Dictionary<GemType, GemEffectCategory> EffectCategoryByGemType = new Dictionary<GemType, GemEffectCategory>
    {
        [GemType.Swiftness] = GemEffectCategory.Offensive,
        [GemType.Focus] = GemEffectCategory.Offensive,
        [GemType.Fortitude] = GemEffectCategory.Defensive,
        [GemType.PhysicalProtection] = GemEffectCategory.Defensive,
        [GemType.MagicProtection] = GemEffectCategory.Defensive,
        [GemType.Guardian] = GemEffectCategory.Defensive,
        [GemType.Energy] = GemEffectCategory.Utility,
        [GemType.Mana] = GemEffectCategory.Utility,
        [GemType.Agility] = GemEffectCategory.Utility,
        [GemType.Stability] = GemEffectCategory.Defensive,
        [GemType.Healing] = GemEffectCategory.Defensive,
        [GemType.Recovery] = GemEffectCategory.Utility
    };

    // PROVISIONAL (approved 2026-12-01, pending Game Design in Doc 25): Doc 25 section 6 also lists Collar for the
    // offensive and defensive categories; it has no equipment in code yet. The backend mirror
    // (CATEGORY_PIECES in gemSockets.js) must change together with it.
    private static readonly Dictionary<GemEffectCategory, GemSocketPieceKind[]> PiecesByCategory = new Dictionary<GemEffectCategory, GemSocketPieceKind[]>
    {
        [GemEffectCategory.Offensive] = new[] { GemSocketPieceKind.Weapon, GemSocketPieceKind.Shield, GemSocketPieceKind.Gloves },
        [GemEffectCategory.Defensive] = new[] { GemSocketPieceKind.Shield, GemSocketPieceKind.Chest, GemSocketPieceKind.Gloves, GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots },
        [GemEffectCategory.Utility] = new[] { GemSocketPieceKind.Weapon, GemSocketPieceKind.Shield, GemSocketPieceKind.Chest, GemSocketPieceKind.Gloves, GemSocketPieceKind.Helmet, GemSocketPieceKind.Boots }
    };

    /// <summary>Effect category of a socketable gem type; false for elemental, None and undefined types.</summary>
    public static bool TryGetEffectCategory(GemType type, out GemEffectCategory category)
    {
        return EffectCategoryByGemType.TryGetValue(type, out category);
    }

    /// <summary>True when pieces of the given kind accept gems of the category.</summary>
    public static bool IsCompatible(GemSocketPieceKind kind, GemEffectCategory category)
    {
        if (!Enum.IsDefined(typeof(GemSocketPieceKind), kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown gem socket piece kind.");
        }

        if (!PiecesByCategory.TryGetValue(category, out GemSocketPieceKind[] pieces))
        {
            throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown gem effect category.");
        }

        return Array.IndexOf(pieces, kind) >= 0;
    }

    /// <summary>True when a gem of the type can be socketed into a piece of the kind; false for elemental gems.</summary>
    public static bool CanSocket(GemType type, GemSocketPieceKind kind)
    {
        return TryGetEffectCategory(type, out GemEffectCategory category) && IsCompatible(kind, category);
    }
}
