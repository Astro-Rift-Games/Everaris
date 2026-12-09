using System;
using System.Collections.Generic;

/// <summary>
/// Pure Arcanist gem fusion rules (Doc 25 section 5, TASK-347): exactly three gems of the same type and size become one
/// gem of the next size on the Fragment, Shard, Gem, Perfect ladder. Success is 100%. Only conventional gems fuse: elemental
/// and special gems (single size, Doc 25 sections 2 and 5, TASK-362) and Perfect gems never do. Mirrors backend gem fusion config; the backend parity test parses the
/// constants below literally, so keep their declarations in the plain <c>public const T Name = value;</c> shape.
/// The client only previews; the backend owns the secondary effect roll and the new instance identity.
/// </summary>
public static class GemFusionRules
{
    /// <summary>Number of gem instances every fusion consumes.</summary>
    public const int GemsRequired = 3;

    public const int FragmentFusionGoldCost = 50;
    public const int ShardFusionGoldCost = 150;
    public const int GemFusionGoldCost = 350;

    public const float ConventionalSecondaryChance = 0.12f;
    public const float SpecialSecondaryChance = 0.03f;

    /// <summary>
    /// The directed secondary operation has no approved cost (Doc 25 section 5): it stays disabled by configuration
    /// and no endpoint or UI is exposed for it.
    /// </summary>
    public const bool DirectedSecondaryEnabled = false;

    /// <summary>Total spontaneous secondary chance shown for a conventional Perfect output (12% conventional + 3% special).</summary>
    public static float PerfectSecondaryChance => ConventionalSecondaryChance + SpecialSecondaryChance;

    public enum Reason
    {
        None = 0,
        /// <summary>Not exactly three distinct, backend-identified catalog gems.</summary>
        InvalidInput = 1,
        /// <summary>The three gems differ in type or size.</summary>
        Mismatch = 2,
        /// <summary>The gems are Perfect (no next size), elemental or special (single size, never fused).</summary>
        MaxSize = 3,
        /// <summary>The Inventory cannot receive the fused gem; only reported by the overload that knows the Inventory occupancy.</summary>
        InventoryFull = 4
    }

    /// <summary>One gem offered to the fusion: its catalog loot id, its backend-issued instance id and where it sits.</summary>
    public readonly struct Input
    {
        public string LootId { get; }
        public string InstanceId { get; }
        /// <summary>True when the gem is in the Inventory (loadout list), false when it is in the Stash.</summary>
        public bool InLoadout { get; }

        public Input(string lootId, string instanceId, bool inLoadout = false)
        {
            LootId = lootId;
            InstanceId = instanceId;
            InLoadout = inLoadout;
        }
    }

    /// <summary>Outcome of evaluating a fusion; the output fields are meaningful only when <see cref="CanFuse"/>.</summary>
    public readonly struct Preview
    {
        public bool CanFuse { get; }
        public Reason Rejection { get; }
        public GemType Type { get; }
        public GemSize InputSize { get; }
        public GemSize OutputSize { get; }
        public string OutputLootId { get; }
        public int GoldCost { get; }
        /// <summary>Total probability of a spontaneous secondary effect to display; 0 unless the output is a conventional Perfect.</summary>
        public float SecondaryChance { get; }

        internal Preview(Reason rejection)
        {
            CanFuse = false;
            Rejection = rejection;
            Type = GemType.None;
            InputSize = GemSize.None;
            OutputSize = GemSize.None;
            OutputLootId = null;
            GoldCost = 0;
            SecondaryChance = 0f;
        }

        internal Preview(GemType type, GemSize inputSize, GemSize outputSize, string outputLootId, int goldCost, float secondaryChance)
        {
            CanFuse = true;
            Rejection = Reason.None;
            Type = type;
            InputSize = inputSize;
            OutputSize = outputSize;
            OutputLootId = outputLootId;
            GoldCost = goldCost;
            SecondaryChance = secondaryChance;
        }
    }

    /// <summary>Gold charged for fusing three gems of <paramref name="inputSize"/>; false for sizes that cannot be fused.</summary>
    public static bool TryGetGoldCost(GemSize inputSize, out int gold)
    {
        switch (inputSize)
        {
            case GemSize.Fragment: gold = FragmentFusionGoldCost; return true;
            case GemSize.Shard: gold = ShardFusionGoldCost; return true;
            case GemSize.Gem: gold = GemFusionGoldCost; return true;
            default: gold = 0; return false;
        }
    }

    /// <summary>Next size on the ladder; false for Perfect and for undefined sizes.</summary>
    public static bool TryGetOutputSize(GemSize inputSize, out GemSize outputSize)
    {
        switch (inputSize)
        {
            case GemSize.Fragment: outputSize = GemSize.Shard; return true;
            case GemSize.Shard: outputSize = GemSize.Gem; return true;
            case GemSize.Gem: outputSize = GemSize.Perfect; return true;
            default: outputSize = GemSize.None; return false;
        }
    }

    /// <summary>
    /// Probability of a spontaneous secondary effect shown to the player for the output of a fusion. Only conventional
    /// Perfect outputs roll it (TASK-347 decision); every other output shows 0.
    /// </summary>
    public static float GetSecondaryChance(GemType outputType, GemSize outputSize) =>
        outputSize == GemSize.Perfect && GemCatalogRules.GetFamily(outputType) == GemFamily.Conventional
            ? PerfectSecondaryChance
            : 0f;

    /// <summary>
    /// <see cref="Evaluate(IReadOnlyList{Input})"/> plus the capacity rule: the fused gem always goes to the Inventory, so with a
    /// full Inventory the fusion needs at least one input that sits in the Inventory (its slot is freed). Three Stash inputs
    /// and a full Inventory are rejected as <see cref="Reason.InventoryFull"/>; every other rejection keeps its precedence.
    /// </summary>
    /// <param name="loadoutOccupiedSlots">Inventory (loadout list) entries currently held, including the inputs that sit there.</param>
    public static Preview Evaluate(IReadOnlyList<Input> gems, int loadoutOccupiedSlots)
    {
        Preview preview = Evaluate(gems);
        if (!preview.CanFuse) return preview;

        int inputsInLoadout = 0;
        foreach (Input gem in gems)
            if (gem.InLoadout) inputsInLoadout++;
        int free = Math.Max(0, LocalProfileSnapshot.MaxLoadoutSlots - Math.Max(0, loadoutOccupiedSlots));
        return free + inputsInLoadout >= 1 ? preview : new Preview(Reason.InventoryFull);
    }

    /// <summary>
    /// Evaluates the offered gems. Rejection precedence: <see cref="Reason.InvalidInput"/> (count, unknown catalog id,
    /// malformed or repeated instance id), then <see cref="Reason.Mismatch"/>, then <see cref="Reason.MaxSize"/>.
    /// </summary>
    public static Preview Evaluate(IReadOnlyList<Input> gems)
    {
        if (gems == null || gems.Count != GemsRequired) return new Preview(Reason.InvalidInput);

        var entries = new GemCatalogEntry[GemsRequired];
        for (int i = 0; i < GemsRequired; i++)
        {
            if (!EquipmentInstance.IsValidId(gems[i].InstanceId) || !GemCatalogRules.TryGetEntry(gems[i].LootId, out entries[i]))
                return new Preview(Reason.InvalidInput);
            for (int previous = 0; previous < i; previous++)
                if (string.Equals(gems[previous].InstanceId, gems[i].InstanceId, StringComparison.Ordinal))
                    return new Preview(Reason.InvalidInput);
        }

        GemCatalogEntry first = entries[0];
        for (int i = 1; i < GemsRequired; i++)
            if (entries[i].Type != first.Type || entries[i].Size != first.Size) return new Preview(Reason.Mismatch);

        // Elemental and special gems have a single size and never fuse: rejected before any cost or output is derived.
        GemFamily family = GemCatalogRules.GetFamily(first.Type);
        if (family == GemFamily.Elemental || family == GemFamily.Special ||
            !TryGetOutputSize(first.Size, out GemSize outputSize) ||
            !TryGetGoldCost(first.Size, out int gold) ||
            !GemCatalogRules.TryGetEntry(first.Type, outputSize, out GemCatalogEntry output))
            return new Preview(Reason.MaxSize);

        return new Preview(first.Type, first.Size, outputSize, output.Id, gold, GetSecondaryChance(first.Type, outputSize));
    }
}
