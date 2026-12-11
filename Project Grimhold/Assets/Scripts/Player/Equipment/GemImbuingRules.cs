using System;

/// <summary>
/// Pure Blacksmith elemental imbuing rules (Doc 25 section 10, TASK-348 and TASK-363): consuming one elemental gem applies a single
/// imbuing to a weapon (physical or magic), a shield, an armor piece or a necklace, replacing the previous one without refund. Imbuings have
/// no levels: applying or replacing costs a fixed amount of Gold and one gem of the chosen element, the imbuing adds a fixed
/// ObjectValue whatever its element, and a defensive piece gives a fixed resistance. Success is 100%. Mirrors the backend imbuing
/// config; the backend parity test parses the constants below literally, so keep their declarations in the plain
/// <c>public const T Name = value;</c> shape. The client only previews; the backend owns the operation.
/// These rules are the single source that the Raid transport, the elemental combat and the Town UI reuse.
/// </summary>
public static class GemImbuingRules
{
    /// <summary>Gold charged to apply or to replace an imbuing (Doc 25 section 10).</summary>
    public const int ImbueGoldCost = 350;

    /// <summary>ObjectValue an imbuing adds to its piece, for every element; replacing never accumulates (Doc 25 section 13).</summary>
    public const int ImbueObjectValue = 180;

    /// <summary>Resistance to its element that each active imbued shield or armor piece gives (Doc 25 section 10).</summary>
    public const float DefensiveImbueResistance = 0.15f;

    // A weapon imbuing has no damage percent (TASK-367): it assigns the element to the whole hit and adds nothing. The target scales
    // the hit by the affinity and resistance below (ElementalDamageRules).

    // Resistances combine multiplicatively and are capped (Doc 25 section 10).
    public const float ElementalResistanceCap = 0.75f;

    // PvE affinity multipliers of an enemy against an element.
    public const float VulnerableAffinityMultiplier = 2f;
    public const float NormalAffinityMultiplier = 1f;
    public const float ResistantAffinityMultiplier = 0.5f;
    public const float ImmuneAffinityMultiplier = 0f;

    /// <summary>First backend inventory schema that accepts <c>modifiers.imbue</c> (the TASK-344 schema 5 rollout precedent).</summary>
    public const int ImbueSchemaVersion = 6;

    public enum Reason
    {
        None = 0,
        /// <summary>The consumed gem is not an elemental catalog gem (conventional, special, unknown or missing).</summary>
        NotElementalGem = 1,
        /// <summary>The piece cannot be imbued (a training weapon, or a piece kind outside the eligible ones).</summary>
        PieceNotEligible = 2,
        InsufficientGold = 3,
        /// <summary>The profile is on an inventory schema older than <see cref="ImbueSchemaVersion"/>.</summary>
        MigrationRequired = 4
    }

    /// <summary>
    /// Outcome of evaluating an imbuing. When the gem is elemental the gem-derived fields (<see cref="Element"/>,
    /// <see cref="GoldCost"/>...) are filled whatever the rejection, so the UI can still show what the operation would cost.
    /// </summary>
    public readonly struct Preview
    {
        public bool CanImbue => Rejection == Reason.None;
        public Reason Rejection { get; }
        public ImbueElement Element { get; }
        /// <summary>The fixed Gold of an application or a replacement; zero when the gem is not elemental.</summary>
        public int GoldCost { get; }
        /// <summary>The fixed ObjectValue of the resulting imbuing (replacing never accumulates); zero when the gem is not elemental.</summary>
        public int ObjectValue { get; }
        /// <summary>The imbuing the operation would apply.</summary>
        public EquipmentImbue Result => new(Element);
        /// <summary>The imbuing that would be lost, without refund; absent when the piece has none.</summary>
        public EquipmentImbue Replaced { get; }
        public bool ReplacesExisting => Replaced.IsPresent;

        internal Preview(Reason rejection, ImbueElement element, EquipmentImbue replaced)
        {
            Rejection = rejection;
            Element = element;
            bool elemental = element != ImbueElement.None;
            GoldCost = elemental ? ImbueGoldCost : 0;
            ObjectValue = elemental ? ImbueObjectValue : 0;
            Replaced = replaced;
        }
    }

    // ---- elements -----------------------------------------------------------------------------------------------------

    /// <summary>Element of an elemental gem type; false for every other type.</summary>
    public static bool TryGetElement(GemType type, out ImbueElement element)
    {
        switch (type)
        {
            case GemType.Fire: element = ImbueElement.Fire; return true;
            case GemType.Ice: element = ImbueElement.Ice; return true;
            case GemType.Lightning: element = ImbueElement.Lightning; return true;
            case GemType.Toxic: element = ImbueElement.Toxic; return true;
            default: element = ImbueElement.None; return false;
        }
    }

    /// <summary>The elemental gem type of an element (the same numeric value); <see cref="GemType.None"/> for none or undefined.</summary>
    public static GemType ToGemType(ImbueElement element) => TryGetElementType(element) ?? GemType.None;

    /// <summary>Wire token of an element (the elemental gem type token); null for none or an undefined element.</summary>
    public static string GetElementToken(ImbueElement element) =>
        TryGetElementType(element) is GemType type ? GemCatalogRules.GetTypeToken(type) : null;

    /// <summary>Exact, case-sensitive wire token parse; anything else (including other gem types) is not an element.</summary>
    public static bool TryParseElementToken(string token, out ImbueElement element)
    {
        element = ImbueElement.None;
        if (!GemCatalogRules.TryParseTypeToken(token, out GemType type)) return false;
        return TryGetElement(type, out element);
    }

    private static GemType? TryGetElementType(ImbueElement element) => element switch
    {
        ImbueElement.Fire => GemType.Fire,
        ImbueElement.Ice => GemType.Ice,
        ImbueElement.Lightning => GemType.Lightning,
        ImbueElement.Toxic => GemType.Toxic,
        _ => null
    };

    // ---- eligible pieces ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Every weapon (physical or magic, S6), shield, armor piece and necklace (US-95 T7, Doc 25 section 10) may be imbued; training
    /// weapons (fixed damage, returned to the Trainer; <see cref="LootDefinition.IsTrainingWeapon"/>) are rejected, as the backend
    /// <c>isImbuablePiece</c> does, and no other piece kind is eligible. The necklace is never an armor piece: it has no upgrade level.
    /// The caller supplies the training weapon flag.
    /// </summary>
    public static bool IsEligiblePiece(GemSocketPieceKind kind, bool isTrainingWeapon = false)
    {
        switch (kind)
        {
            case GemSocketPieceKind.Weapon: return !isTrainingWeapon;
            case GemSocketPieceKind.Shield:
            case GemSocketPieceKind.Chest:
            case GemSocketPieceKind.Gloves:
            case GemSocketPieceKind.Helmet:
            case GemSocketPieceKind.Boots:
            case GemSocketPieceKind.Necklace:
                return true;
            default:
                return false;
        }
    }

    /// <summary>Eligibility of a catalog definition: its piece kind and, for weapons, the training weapon flag of the definition.</summary>
    public static bool IsEligible(LootDefinition definition) =>
        definition != null && GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind) &&
        IsEligiblePiece(kind, kind == GemSocketPieceKind.Weapon && definition.IsTrainingWeapon);

    // ---- preview ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Blacksmith preview. Rejection precedence: <see cref="Reason.MigrationRequired"/>, <see cref="Reason.NotElementalGem"/>,
    /// <see cref="Reason.PieceNotEligible"/>, then <see cref="Reason.InsufficientGold"/>. Replacing an existing imbuing is
    /// always allowed, costs the same as applying one, and is reported as <see cref="Preview.Replaced"/>.
    /// </summary>
    /// <param name="gemLootId">Catalog id of the consumed gem.</param>
    /// <param name="gold">Gold the player holds.</param>
    /// <param name="inventorySchemaVersion">Inventory schema of the local profile.</param>
    /// <param name="current">Current imbuing of the piece; default when none.</param>
    /// <param name="isTrainingWeapon">The weapon is a training weapon (never imbued).</param>
    public static Preview Evaluate(GemSocketPieceKind pieceKind, string gemLootId, long gold,
        int inventorySchemaVersion, EquipmentImbue current, bool isTrainingWeapon = false)
    {
        ImbueElement element = ImbueElement.None;
        bool elemental = GemCatalogRules.TryGetEntry(gemLootId, out GemCatalogEntry gem) &&
            GemCatalogRules.GetFamily(gem.Type) == GemFamily.Elemental && TryGetElement(gem.Type, out element);

        Reason rejection;
        if (inventorySchemaVersion < ImbueSchemaVersion) rejection = Reason.MigrationRequired;
        else if (!elemental) rejection = Reason.NotElementalGem;
        else if (!IsEligiblePiece(pieceKind, isTrainingWeapon)) rejection = Reason.PieceNotEligible;
        else if (gold < ImbueGoldCost) rejection = Reason.InsufficientGold;
        else rejection = Reason.None;

        return new Preview(rejection, element, current);
    }
}
