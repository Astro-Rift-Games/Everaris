using System;

/// <summary>
/// Pure Blacksmith elemental imbuing rules (Doc 25 section 10, TASK-348): consuming one elemental gem applies a single imbuing
/// to a physical weapon, a shield or an armor piece, replacing the previous one without refund. Success is 100%. The level,
/// percentage, Gold and ObjectValue come from the size of the consumed gem; the element comes from its type. Mirrors the backend
/// imbuing config; the backend parity test parses the constants below literally, so keep their declarations in the plain
/// <c>public const T Name = value;</c> shape. The client only previews; the backend owns the operation.
/// These rules are the single source that the Raid transport, the elemental combat and the Town UI reuse.
/// </summary>
public static class GemImbuingRules
{
    // Gold per consumed gem size (Doc 25 section 10).
    public const int FragmentImbueGoldCost = 50;
    public const int ShardImbueGoldCost = 150;
    public const int GemImbueGoldCost = 350;
    public const int PerfectImbueGoldCost = 700;

    // Elemental damage (weapons) or resistance (shields and armor) per level.
    public const float FragmentImbuePercent = 0.05f;
    public const float ShardImbuePercent = 0.09f;
    public const float GemImbuePercent = 0.12f;
    public const float PerfectImbuePercent = 0.14f;

    // ObjectValue of the imbuing level, equal to the consumed gem (Doc 25 section 13, provisional).
    public const int FragmentImbueObjectValue = 20;
    public const int ShardImbueObjectValue = 60;
    public const int GemImbueObjectValue = 180;
    public const int PerfectImbueObjectValue = 540;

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
        /// <summary>The piece cannot be imbued (a magic weapon, or a piece kind outside the eligible ones).</summary>
        PieceNotEligible = 2,
        InsufficientGold = 3,
        /// <summary>The profile is on an inventory schema older than <see cref="ImbueSchemaVersion"/>.</summary>
        MigrationRequired = 4
    }

    /// <summary>
    /// Outcome of evaluating an imbuing. When the gem is elemental the gem-derived fields (<see cref="Element"/>, <see cref="Level"/>,
    /// <see cref="GoldCost"/>...) are filled whatever the rejection, so the UI can still show what the operation would cost.
    /// </summary>
    public readonly struct Preview
    {
        public bool CanImbue => Rejection == Reason.None;
        public Reason Rejection { get; }
        /// <summary>Size of the consumed gem; <see cref="GemSize.None"/> when the gem is not elemental.</summary>
        public GemSize GemSize { get; }
        public ImbueElement Element { get; }
        public int Level { get; }
        /// <summary>Elemental damage or resistance percentage of the resulting level.</summary>
        public float Percent { get; }
        public int GoldCost { get; }
        /// <summary>ObjectValue of the resulting level (replacing never accumulates).</summary>
        public int ObjectValue { get; }
        /// <summary>The imbuing the operation would apply.</summary>
        public EquipmentImbue Result => new(Element, Level);
        /// <summary>The imbuing that would be lost, without refund; absent when the piece has none.</summary>
        public EquipmentImbue Replaced { get; }
        public bool ReplacesExisting => Replaced.IsPresent;

        internal Preview(Reason rejection, GemSize gemSize, ImbueElement element, EquipmentImbue replaced)
        {
            Rejection = rejection;
            GemSize = gemSize;
            Element = element;
            Level = GetLevel(gemSize);
            Percent = GetPercent(gemSize);
            GoldCost = GetGoldCost(gemSize);
            ObjectValue = GetObjectValue(gemSize);
            Replaced = replaced;
        }
    }

    // ---- lookups by consumed gem size ---------------------------------------------------------------------------------

    /// <summary>Imbuing level 1..4 of a consumed gem size; 0 for an undefined size.</summary>
    public static int GetLevel(GemSize size) => size switch
    {
        GemSize.Fragment => 1,
        GemSize.Shard => 2,
        GemSize.Gem => 3,
        GemSize.Perfect => 4,
        _ => 0
    };

    public static float GetPercent(GemSize size) => GetPercentForLevel(GetLevel(size));

    public static int GetGoldCost(GemSize size) => GetGoldCostForLevel(GetLevel(size));

    public static int GetObjectValue(GemSize size) => GetObjectValueForLevel(GetLevel(size));

    // ---- lookups by level ---------------------------------------------------------------------------------------------

    /// <summary>The gem size whose consumption yields <paramref name="level"/>; false for an undefined level.</summary>
    public static bool TryGetSize(int level, out GemSize size)
    {
        switch (level)
        {
            case 1: size = GemSize.Fragment; return true;
            case 2: size = GemSize.Shard; return true;
            case 3: size = GemSize.Gem; return true;
            case 4: size = GemSize.Perfect; return true;
            default: size = GemSize.None; return false;
        }
    }

    /// <summary>Elemental damage or resistance fraction of a level; 0 for an undefined level.</summary>
    public static float GetPercentForLevel(int level) => level switch
    {
        1 => FragmentImbuePercent,
        2 => ShardImbuePercent,
        3 => GemImbuePercent,
        4 => PerfectImbuePercent,
        _ => 0f
    };

    /// <summary>Gold charged to reach a level; 0 for an undefined level.</summary>
    public static int GetGoldCostForLevel(int level) => level switch
    {
        1 => FragmentImbueGoldCost,
        2 => ShardImbueGoldCost,
        3 => GemImbueGoldCost,
        4 => PerfectImbueGoldCost,
        _ => 0
    };

    /// <summary>ObjectValue of a level; 0 for an undefined level.</summary>
    public static int GetObjectValueForLevel(int level) => level switch
    {
        1 => FragmentImbueObjectValue,
        2 => ShardImbueObjectValue,
        3 => GemImbueObjectValue,
        4 => PerfectImbueObjectValue,
        _ => 0
    };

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
    /// Decisions L2: physical weapons, shields and armor pieces. Magic weapons and training weapons (fixed damage, returned to
    /// the Trainer; <see cref="LootDefinition.IsTrainingWeapon"/>) are rejected, as the backend <c>isImbuablePiece</c> does, and
    /// no necklace slot exists, so no other piece kind is eligible. The caller supplies the physical/magical weapon split
    /// (<see cref="MerchantSpecializationPolicy"/>).
    /// </summary>
    public static bool IsEligiblePiece(GemSocketPieceKind kind, bool isMagicWeapon, bool isTrainingWeapon = false)
    {
        switch (kind)
        {
            case GemSocketPieceKind.Weapon: return !isMagicWeapon && !isTrainingWeapon;
            case GemSocketPieceKind.Shield:
            case GemSocketPieceKind.Chest:
            case GemSocketPieceKind.Gloves:
            case GemSocketPieceKind.Helmet:
            case GemSocketPieceKind.Boots:
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Eligibility of a catalog definition: its piece kind and, for weapons, the merchant specialization split and the
    /// training weapon flag of the definition.
    /// </summary>
    public static bool IsEligible(LootDefinition definition) =>
        definition != null && GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind) &&
        IsEligiblePiece(kind, kind == GemSocketPieceKind.Weapon && MerchantSpecializationPolicy.IsMagicalWeapon(definition.Id),
            kind == GemSocketPieceKind.Weapon && definition.IsTrainingWeapon);

    // ---- preview ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Blacksmith preview. Rejection precedence: <see cref="Reason.MigrationRequired"/>, <see cref="Reason.NotElementalGem"/>,
    /// <see cref="Reason.PieceNotEligible"/>, then <see cref="Reason.InsufficientGold"/>. Replacing an existing imbuing is
    /// always allowed and reported as <see cref="Preview.Replaced"/>.
    /// </summary>
    /// <param name="gemLootId">Catalog id of the consumed gem.</param>
    /// <param name="gold">Gold the player holds.</param>
    /// <param name="inventorySchemaVersion">Inventory schema of the local profile.</param>
    /// <param name="current">Current imbuing of the piece; default when none.</param>
    /// <param name="isTrainingWeapon">The weapon is a training weapon (never imbued).</param>
    public static Preview Evaluate(GemSocketPieceKind pieceKind, bool isMagicWeapon, string gemLootId, long gold,
        int inventorySchemaVersion, EquipmentImbue current, bool isTrainingWeapon = false)
    {
        GemSize size = GemSize.None;
        ImbueElement element = ImbueElement.None;
        bool elemental = GemCatalogRules.TryGetEntry(gemLootId, out GemCatalogEntry gem) &&
            GemCatalogRules.GetFamily(gem.Type) == GemFamily.Elemental && TryGetElement(gem.Type, out element);
        if (elemental) size = gem.Size;

        Reason rejection;
        if (inventorySchemaVersion < ImbueSchemaVersion) rejection = Reason.MigrationRequired;
        else if (!elemental) rejection = Reason.NotElementalGem;
        else if (!IsEligiblePiece(pieceKind, isMagicWeapon, isTrainingWeapon)) rejection = Reason.PieceNotEligible;
        else if (gold < GetGoldCost(size)) rejection = Reason.InsufficientGold;
        else rejection = Reason.None;

        return new Preview(rejection, size, element, current);
    }
}
