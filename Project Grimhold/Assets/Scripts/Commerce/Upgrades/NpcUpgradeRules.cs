using System;
using System.Collections.Generic;

/// <summary>
/// Client mirror of the Town NPC upgrade rules (Doc 23 §9, Doc 25 §6) used only to preview. The backend
/// (backend/src/services/ItemUpgrades.js) stays authoritative; backend/tests/item.upgrades.parity.test.js
/// keeps the tables below in parity. Socket unlock costs and merchants come from <see cref="GemSocketRules"/>: the Blacksmith unlocks the
/// sockets of every piece, physical or magic, while the Arcanist keeps the scaling of magic weapons.
/// Previewing never mutates or reserves an instance.
/// </summary>
public static class NpcUpgradeRules
{
    public const int ArmorMaxLevel = EquipmentInstance.MaxArmorUpgradeLevel;

    // Physical weapons the Blacksmith upgrades but never trades (backend UPGRADE_ONLY_PHYSICAL_WEAPONS).
    private static readonly HashSet<string> UpgradeOnlyPhysicalWeapons = new(StringComparer.OrdinalIgnoreCase)
    {
        "zweihander", "long_bow"
    };

    private readonly struct ScalingStep
    {
        public readonly WeaponScalingGrade From, To;
        public readonly int Gold;
        public readonly NpcUpgradeMaterialCost[] Materials;

        public ScalingStep(WeaponScalingGrade from, WeaponScalingGrade to, int gold, params NpcUpgradeMaterialCost[] materials)
        {
            From = from;
            To = to;
            Gold = gold;
            Materials = materials;
        }
    }

    private readonly struct ArmorStep
    {
        public readonly int Gold, Basic, Ancient;

        public ArmorStep(int gold, int basic, int ancient)
        {
            Gold = gold;
            Basic = basic;
            Ancient = ancient;
        }
    }

    // parity:primary-scaling-steps (Doc 23 §9.1)
    private static readonly ScalingStep[] PrimaryScalingSteps =
    {
        new(WeaponScalingGrade.None, WeaponScalingGrade.E, 60, new NpcUpgradeMaterialCost("RES_RUNE_FRAGMENT", 2)),
        new(WeaponScalingGrade.E, WeaponScalingGrade.D, 100, new NpcUpgradeMaterialCost("RES_RUNE_FRAGMENT", 3), new NpcUpgradeMaterialCost("RES_ETHER_DUST", 1)),
        new(WeaponScalingGrade.D, WeaponScalingGrade.C, 160, new NpcUpgradeMaterialCost("RES_RUNE_FRAGMENT", 4), new NpcUpgradeMaterialCost("RES_ETHER_DUST", 2)),
    };

    // A socket unlock costs only Gold (Doc 25 §6: no additional materials); the Gold comes from GemSocketRules.
    private static readonly NpcUpgradeMaterialCost[] NoMaterials = Array.Empty<NpcUpgradeMaterialCost>();

    // parity:armor-steps; index = target level, each row is the transition from the previous level (Doc 23 §9.2).
    private static readonly ArmorStep[] ArmorSteps =
    {
        default,
        new(40, 2, 0),
        new(80, 3, 1),
        new(140, 4, 2),
    };

    private const string AncientArmorMaterial = "RES_ANCIENT_ARMOR";
    private static readonly int[] ArmorValueBonus = { 0, 15, 35, 60 };
    private const int FirstSocketValueBonus = 60;

    // parity:armor-family-materials (Doc 23 §9.2: Caballero, Ranger, Mago).
    private static readonly (string Prefix, string Material)[] ArmorFamilyMaterials =
    {
        ("heavy_armor_", "RES_BLACK_IRON"), ("light_armor_", "RES_BLACK_IRON"),
        ("army_ranger_", "RES_TANNED_LEATHER"), ("forest_ranger_", "RES_TANNED_LEATHER"),
        ("placeholder_", "RES_ETHER_DUST"), ("fire_mage_", "RES_ETHER_DUST"),
    };

    private static readonly NpcUpgradeOperation[] WeaponOperations = { NpcUpgradeOperation.PrimaryScaling, NpcUpgradeOperation.UnlockSocket };
    private static readonly NpcUpgradeOperation[] ScalingOnlyOperations = { NpcUpgradeOperation.PrimaryScaling };
    private static readonly NpcUpgradeOperation[] ArmorOperations = { NpcUpgradeOperation.ArmorLevel, NpcUpgradeOperation.UnlockSocket };
    private static readonly NpcUpgradeOperation[] ShieldOperations = { NpcUpgradeOperation.UnlockSocket };
    private static readonly NpcUpgradeOperation[] SocketOnlyOperations = { NpcUpgradeOperation.UnlockSocket };

    public static string WireName(NpcUpgradeOperation operation) => operation switch
    {
        NpcUpgradeOperation.PrimaryScaling => "primary_scaling",
        NpcUpgradeOperation.UnlockSocket => "unlock_socket",
        _ => "armor_level"
    };

    /// <summary>
    /// Which merchant owns the scaling or level upgrade of the item, or null when no Town NPC upgrades it. Socket unlocks do not follow it:
    /// the Blacksmith unlocks the sockets of every piece, including the magic weapons whose scaling belongs to the Arcanist
    /// (<see cref="GemSocketRules.TryResolveUnlockMerchant"/>).
    /// </summary>
    public static TownMerchantType? UpgradingMerchant(LootDefinition definition)
    {
        string id = definition?.Id;
        if (string.IsNullOrEmpty(id)) return null;
        if (definition.Category == LootCategory.Weapon)
        {
            if (MerchantSpecializationPolicy.IsPhysicalWeapon(id) || UpgradeOnlyPhysicalWeapons.Contains(id)) return TownMerchantType.Blacksmith;
            if (MerchantSpecializationPolicy.IsMagicalWeapon(id)) return TownMerchantType.Arcanist;
            return null;
        }
        if (definition.Category == LootCategory.Shield) return TownMerchantType.Blacksmith;
        return IsArmorPiece(definition.Category) && ArmorBasicMaterial(id) != null ? TownMerchantType.Blacksmith : null;
    }

    /// <summary>True when the merchant offers at least one operation on the item (see <see cref="OperationsFor"/>).</summary>
    public static bool IsUpgradableBy(TownMerchantType merchant, LootDefinition definition) => OperationsFor(merchant, definition).Count > 0;

    /// <summary>
    /// The operations <paramref name="merchant"/> offers on the item. A weapon is scaled by its owner (Blacksmith: physical, Arcanist: magic)
    /// while the Blacksmith unlocks the sockets of every weapon, so a magic weapon is listed at the Blacksmith for the unlock only and at the
    /// Arcanist for the scaling only. Armor and shields are the Blacksmith's.
    /// </summary>
    public static IReadOnlyList<NpcUpgradeOperation> OperationsFor(TownMerchantType merchant, LootDefinition definition)
    {
        var owner = UpgradingMerchant(definition);
        if (owner == null) return Array.Empty<NpcUpgradeOperation>();
        if (definition.Category == LootCategory.Weapon)
        {
            bool scales = merchant == owner.Value;
            bool unlocks = GemSocketRules.TryResolveUnlockMerchant(GemSocketPieceKind.Weapon, out var unlockMerchant) && unlockMerchant == merchant;
            if (scales && unlocks) return WeaponOperations;
            if (scales) return ScalingOnlyOperations;
            return unlocks ? SocketOnlyOperations : Array.Empty<NpcUpgradeOperation>();
        }
        if (merchant != owner.Value) return Array.Empty<NpcUpgradeOperation>();
        return definition.Category == LootCategory.Shield ? ShieldOperations : ArmorOperations;
    }

    /// <summary>
    /// ObjectValue the imbuing adds to its piece (Doc 25 section 13, TASK-348): the value of its level, whatever the element, 0
    /// without one. Mirrors the backend <c>objectValue(lootId, instance)</c>; replacing the imbuing replaces the value.
    /// </summary>
    public static int ImbueValue(EquipmentImbue imbue) => imbue.IsPresent ? imbue.ObjectValue : 0;

    /// <summary>
    /// ObjectValue of one equipment instance read from its Raid unit record (TASK-349): the same arithmetic as the projected value
    /// of the Town preview and the backend <c>objectValue(lootId, instance)</c>. A weapon is valued by its scaling grade and whether
    /// it has sockets, a necklace by whether it has its socket, an armor piece by its upgrade level, plus the imbuing value and every installed gem at 100% of its ObjectValue
    /// (TASK-350 S5). A Raid record stores an installed gem only as a catalog index, with no instance, so a Perfecta counts by its
    /// size here even when the Town knows a secondary effect for it: a consequence of the Raid transport, not a second rule. False
    /// (and 0) when <paramref name="definition"/> is not an equipment piece with a socket kind or the record does not decode for it.
    /// </summary>
    public static bool TryGetInstanceObjectValue(LootDefinition definition, in EquipmentUnitNetworkData record,
        LootDefinitionCatalog catalog, out int value)
    {
        value = 0;
        if (!EquipmentInstance.IsEquipment(definition) || !GemSocketRules.TryGetPieceKind(definition.Category, out var kind)) return false;
        int baseValue = definition.ObjectValue;
        if (kind == GemSocketPieceKind.Weapon)
        {
            if (definition.WeaponDefinition == null ||
                !record.TryResolveWeapon(definition.WeaponDefinition.NaturalScalingAttribute, catalog, out var weapon, out _)) return false;
            var grade = weapon.HasPrimary ? weapon.Primary.Grade : WeaponScalingGrade.None;
            value = WeaponValue(baseValue, grade, weapon.GemSocketCount) + ImbueValue(weapon.Imbue) +
                    GemEconomyRules.InstalledObjectValue(weapon.GemSockets);
            return true;
        }

        if (!record.TryResolve(kind, catalog, out GemSocketSet sockets, out int armorLevel, out var imbue, out _)) return false;
        if (kind == GemSocketPieceKind.Necklace)
        {
            value = NecklaceValue(baseValue, sockets.Count) + ImbueValue(imbue) + GemEconomyRules.InstalledObjectValue(sockets);
            return true;
        }

        int level = IsArmorPiece(definition.Category) ? Math.Clamp(armorLevel, 0, ArmorMaxLevel) : 0;
        value = ArmorValue(baseValue, level) + ImbueValue(imbue) + GemEconomyRules.InstalledObjectValue(sockets);
        return true;
    }

    /// <summary>
    /// Total ObjectValue of one Town equipment instance (TASK-350, S5): the template, the scaling grade or armor level, the first-socket
    /// bonus of a weapon or necklace, the imbuing and every installed gem at 100% of its own ObjectValue. The same arithmetic as the preview of
    /// <see cref="Preview"/> and the backend <c>objectValue(lootId, instance)</c>, but available for any piece, including those no NPC
    /// upgrades; it is what an NPC pays for the piece. A subject without a definition is worth 0.
    /// </summary>
    public static int GetObjectValue(in NpcUpgradeSubject subject)
    {
        var definition = subject.Definition;
        if (definition == null) return 0;
        int attachedValue = ImbueValue(subject.Imbue) + subject.InstalledGemValue;
        if (definition.Category == LootCategory.Weapon)
        {
            var grade = subject.Weapon.HasValue && subject.Weapon.Value.HasPrimary ? subject.Weapon.Value.Primary.Grade : WeaponScalingGrade.None;
            return WeaponValue(definition.ObjectValue, grade, subject.GemSocketCount) + attachedValue;
        }

        if (definition.Category == LootCategory.Necklace) return NecklaceValue(definition.ObjectValue, subject.GemSocketCount) + attachedValue;

        int level = IsArmorPiece(definition.Category) ? Math.Clamp(subject.ArmorLevel, 0, ArmorMaxLevel) : 0;
        return ArmorValue(definition.ObjectValue, level) + attachedValue;
    }

    /// <summary>DefensaFinal = floor(DefensaBase × (1 + BonoMejora)); single source in ArmorUpgradeDefense.</summary>
    public static int UpgradedDefense(int baseDefense, int level) => ArmorUpgradeDefense.Apply(baseDefense, level);

    /// <summary>
    /// Projects one upgrade. Material counts come from the Inventory only; stash counts are used solely to
    /// tell the player that a missing material sits in the Stash.
    /// </summary>
    /// <remarks>NPC upgrades keep the elemental imbuing (<see cref="NpcUpgradeSubject.Imbue"/>) and the installed gems
    /// (<see cref="NpcUpgradeSubject.InstalledGemValue"/>), so both values are part of the current and the projected ObjectValue.</remarks>
    public static NpcUpgradePreview Preview(TownMerchantType merchant, NpcUpgradeOperation operation, NpcUpgradeSubject subject,
        int gold, IReadOnlyDictionary<string, int> inventoryCounts, IReadOnlyDictionary<string, int> stashCounts)
    {
        var definition = subject.Definition;
        int attachedValue = ImbueValue(subject.Imbue) + subject.InstalledGemValue;
        var preview = new NpcUpgradePreview { Operation = operation, LootId = definition?.Id, GoldAvailable = gold };
        var owner = UpgradingMerchant(definition);
        if (owner == null || !Supports(definition, operation))
        {
            preview.BlockReason = NpcUpgradeBlockReason.NotEligible;
            return preview;
        }

        int stepGold;
        NpcUpgradeMaterialCost[] materials;
        // Socket unlocks decide the merchant themselves, in the backend order, so only the other operations compare the owner here.
        var expectedMerchant = operation == NpcUpgradeOperation.UnlockSocket ? merchant : owner.Value;
        switch (operation)
        {
            case NpcUpgradeOperation.UnlockSocket:
                preview.BlockReason = ProjectSocketUnlock(preview, subject, merchant, attachedValue, out stepGold, out materials);
                break;
            case NpcUpgradeOperation.ArmorLevel:
                preview.BlockReason = ProjectArmor(preview, subject, attachedValue, out stepGold, out materials);
                break;
            default:
                preview.BlockReason = ProjectWeapon(preview, subject, attachedValue, out stepGold, out materials);
                break;
        }
        if (preview.BlockReason == NpcUpgradeBlockReason.None && expectedMerchant != merchant) preview.BlockReason = NpcUpgradeBlockReason.WrongMerchant;
        if (materials == null) return preview;

        preview.GoldRequired = stepGold;
        var lines = new NpcUpgradeMaterialLine[materials.Length];
        bool missing = false;
        for (int i = 0; i < materials.Length; i++)
        {
            lines[i] = new NpcUpgradeMaterialLine(materials[i].LootId, materials[i].Amount,
                Count(inventoryCounts, materials[i].LootId), Count(stashCounts, materials[i].LootId));
            missing |= !lines[i].IsSatisfied;
        }
        preview.Materials = lines;
        if (preview.BlockReason != NpcUpgradeBlockReason.None) return preview;
        if (gold < stepGold) preview.BlockReason = NpcUpgradeBlockReason.InsufficientGold;
        else if (missing) preview.BlockReason = NpcUpgradeBlockReason.MissingMaterials;
        return preview;
    }

    private static bool Supports(LootDefinition definition, NpcUpgradeOperation operation) => operation switch
    {
        NpcUpgradeOperation.PrimaryScaling => definition.Category == LootCategory.Weapon,
        NpcUpgradeOperation.ArmorLevel => IsArmorPiece(definition.Category),
        _ => GemSocketRules.TryGetPieceKind(definition.Category, out _)
    };

    /// <summary>
    /// Projects unlocking the next NPC socket (Doc 25 section 6). Cost and merchant come from <see cref="GemSocketRules"/>; the
    /// projection only adds one empty socket, so the existing sockets and their gems are untouched. Blocks follow the backend
    /// order: a piece with no NPC socket at all (Helmet), the merchant, the inventory schema, the NPC socket limit, then gold
    /// (decided by the caller). A weapon needs schema 3 or newer; every other piece stores sockets only from schema 5.
    /// </summary>
    private static NpcUpgradeBlockReason ProjectSocketUnlock(NpcUpgradePreview preview, NpcUpgradeSubject subject,
        TownMerchantType viewingMerchant, int attachedValue, out int gold, out NpcUpgradeMaterialCost[] materials)
    {
        gold = 0;
        materials = null;
        var definition = subject.Definition;
        bool isWeapon = definition.Category == LootCategory.Weapon;
        int sockets = subject.GemSocketCount;
        int baseValue = definition.ObjectValue;
        int level = IsArmorPiece(definition.Category) ? Math.Clamp(subject.ArmorLevel, 0, ArmorMaxLevel) : 0;
        var grade = subject.Weapon.HasValue && subject.Weapon.Value.HasPrimary ? subject.Weapon.Value.Primary.Grade : WeaponScalingGrade.None;

        preview.CurrentSocketCount = preview.ProjectedSocketCount = sockets;
        preview.CurrentGrade = preview.ProjectedGrade = grade;
        preview.CurrentArmorLevel = preview.ProjectedArmorLevel = level;
        // Weapons keep the flat first-socket bonus; no value weights exist yet for the sockets of other pieces (Doc 25 section 14).
        preview.CurrentObjectValue = preview.ProjectedObjectValue =
            (isWeapon ? WeaponValue(baseValue, grade, sockets) : ArmorValue(baseValue, level)) + attachedValue;

        GemSocketRules.TryGetPieceKind(definition.Category, out var kind);
        if (!GemSocketRules.TryResolveUnlockMerchant(kind, out var unlockMerchant))
            return NpcUpgradeBlockReason.LimitReached;

        bool hasNext = GemSocketRules.TryGetNextNpcUnlock(kind, sockets, out _, out gold);
        if (hasNext)
        {
            preview.ProjectedSocketCount = sockets + 1;
            if (isWeapon) preview.ProjectedObjectValue = WeaponValue(baseValue, grade, sockets + 1) + attachedValue;
            materials = NoMaterials;
        }
        else gold = 0;

        if (unlockMerchant != viewingMerchant) return NpcUpgradeBlockReason.WrongMerchant;
        if (!isWeapon && subject.InventorySchemaVersion < ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion)
            return NpcUpgradeBlockReason.InventoryMigrationRequired;
        return hasNext ? NpcUpgradeBlockReason.None : NpcUpgradeBlockReason.LimitReached;
    }

    private static NpcUpgradeBlockReason ProjectWeapon(NpcUpgradePreview preview, NpcUpgradeSubject subject, int attachedValue,
        out int gold, out NpcUpgradeMaterialCost[] materials)
    {
        gold = 0;
        materials = null;
        var grade = subject.Weapon.HasValue && subject.Weapon.Value.HasPrimary ? subject.Weapon.Value.Primary.Grade : WeaponScalingGrade.None;
        int sockets = subject.GemSocketCount;
        int baseValue = subject.Definition.ObjectValue;
        preview.CurrentGrade = preview.ProjectedGrade = grade;
        preview.CurrentSocketCount = preview.ProjectedSocketCount = sockets;
        preview.CurrentObjectValue = preview.ProjectedObjectValue = WeaponValue(baseValue, grade, sockets) + attachedValue;

        if (grade >= WeaponScalingGrade.B) return NpcUpgradeBlockReason.GradeLocked;
        foreach (var step in PrimaryScalingSteps)
        {
            if (step.From != grade) continue;
            preview.ProjectedGrade = step.To;
            preview.ProjectedObjectValue = WeaponValue(baseValue, step.To, sockets) + attachedValue;
            gold = step.Gold;
            materials = step.Materials;
            return NpcUpgradeBlockReason.None;
        }
        return NpcUpgradeBlockReason.LimitReached;
    }

    private static NpcUpgradeBlockReason ProjectArmor(NpcUpgradePreview preview, NpcUpgradeSubject subject, int attachedValue,
        out int gold, out NpcUpgradeMaterialCost[] materials)
    {
        gold = 0;
        materials = null;
        int level = Math.Clamp(subject.ArmorLevel, 0, ArmorMaxLevel);
        var armor = subject.Definition.ArmorDefinition;
        int physical = armor != null ? armor.PhysicalDefense : 0;
        int magical = armor != null ? armor.MagicalDefense : 0;
        int baseValue = subject.Definition.ObjectValue;
        preview.CurrentArmorLevel = preview.ProjectedArmorLevel = level;
        preview.CurrentPhysicalDefense = preview.ProjectedPhysicalDefense = UpgradedDefense(physical, level);
        preview.CurrentMagicalDefense = preview.ProjectedMagicalDefense = UpgradedDefense(magical, level);
        preview.CurrentObjectValue = preview.ProjectedObjectValue = ArmorValue(baseValue, level) + attachedValue;
        if (level >= ArmorMaxLevel) return NpcUpgradeBlockReason.LimitReached;

        int target = level + 1;
        var step = ArmorSteps[target];
        preview.ProjectedArmorLevel = target;
        preview.ProjectedPhysicalDefense = UpgradedDefense(physical, target);
        preview.ProjectedMagicalDefense = UpgradedDefense(magical, target);
        preview.ProjectedObjectValue = ArmorValue(baseValue, target) + attachedValue;
        gold = step.Gold;
        string basic = ArmorBasicMaterial(subject.Definition.Id);
        materials = step.Ancient > 0
            ? new[] { new NpcUpgradeMaterialCost(basic, step.Basic), new NpcUpgradeMaterialCost(AncientArmorMaterial, step.Ancient) }
            : new[] { new NpcUpgradeMaterialCost(basic, step.Basic) };
        return NpcUpgradeBlockReason.None;
    }

    // Doc 23 §9.3: E +20, D +35, C +50 replace each other; B/A/S bonuses belong to GD-09 (0 here, as in the backend).
    private static int WeaponValue(int baseValue, WeaponScalingGrade grade, int sockets) => baseValue + grade switch
    {
        WeaponScalingGrade.E => 20,
        WeaponScalingGrade.D => 35,
        WeaponScalingGrade.C => 50,
        _ => 0
    } + (sockets > 0 ? FirstSocketValueBonus : 0);

    // Necklace value (Doc 09 section 24: base, sockets, gems and imbuing): the template value plus the first-socket value a weapon
    // gets, once its single socket is unlocked. It has no scaling and no upgrade level; gems and imbuing are added by the callers.
    private static int NecklaceValue(int baseValue, int sockets) => baseValue + (sockets > 0 ? FirstSocketValueBonus : 0);

    // Armor and shield value: the template value plus the bonus of the upgrade level (always level 0 for a shield).
    private static int ArmorValue(int baseValue, int level) => baseValue + ArmorValueBonus[level];

    private static bool IsArmorPiece(LootCategory category) =>
        category is LootCategory.Helmet or LootCategory.Armor or LootCategory.Gloves or LootCategory.Boots;

    private static string ArmorBasicMaterial(string lootId)
    {
        foreach (var (prefix, material) in ArmorFamilyMaterials)
            if (lootId.StartsWith(prefix, StringComparison.Ordinal)) return material;
        return null;
    }

    private static int Count(IReadOnlyDictionary<string, int> counts, string lootId) =>
        counts != null && counts.TryGetValue(lootId, out int amount) ? amount : 0;
}
