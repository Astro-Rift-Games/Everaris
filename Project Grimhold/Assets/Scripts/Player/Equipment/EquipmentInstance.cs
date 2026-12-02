using System;

/// <summary>Immutable Town/cache identity. Only the backend issues IDs; legacy cache entries have no ID.</summary>
public sealed class EquipmentInstance : IEquatable<EquipmentInstance>
{
    public const int MaxArmorUpgradeLevel = 3;

    public string InstanceId { get; }
    public WeaponInstanceModifiers? Modifiers { get; }

    /// <summary>Town NPC armor level +0..+3 (Doc 23 §9.2); always 0 for weapons and shields.</summary>
    public int ArmorUpgradeLevel { get; }
    public bool HasIdentity => IsValidId(InstanceId);

    /// <summary>
    /// Gem sockets of a shield or armor piece (TASK-344). A weapon keeps its sockets inside <see cref="Modifiers"/>, so this
    /// is always empty for weapons; use <see cref="GemSocketCount"/> and <see cref="TryGetGemSocket"/> to read either.
    /// </summary>
    public GemSocketSet GemSockets { get; }

    /// <summary>Sockets of the instance, wherever the piece stores them.</summary>
    public int GemSocketCount => Modifiers.HasValue ? Modifiers.Value.GemSocketCount : GemSockets.Count;

    public EquipmentInstance(string instanceId, WeaponInstanceModifiers? modifiers = null, int armorUpgradeLevel = 0,
        GemSocketSet gemSockets = default)
    {
        if (armorUpgradeLevel < 0 || armorUpgradeLevel > MaxArmorUpgradeLevel)
            throw new ArgumentOutOfRangeException(nameof(armorUpgradeLevel), armorUpgradeLevel, "Armor upgrade level must be 0..3.");
        if (gemSockets.Count > 0)
        {
            if (modifiers.HasValue || gemSockets.Kind == GemSocketPieceKind.Weapon)
                throw new ArgumentException("A weapon keeps its gem sockets in its modifiers.", nameof(gemSockets));
            if (gemSockets.Kind == GemSocketPieceKind.Shield && armorUpgradeLevel != 0)
                throw new ArgumentException("A shield has no upgrade level.", nameof(gemSockets));
            if (!gemSockets.TryValidate(out string socketError))
                throw new ArgumentException(socketError, nameof(gemSockets));
        }
        InstanceId = instanceId;
        Modifiers = modifiers?.Normalize();
        ArmorUpgradeLevel = armorUpgradeLevel;
        GemSockets = gemSockets.Count > 0 ? gemSockets : default;
    }

    /// <summary>Returns one of the existing gem sockets, empty or occupied, whichever way the piece stores them.</summary>
    public bool TryGetGemSocket(int index, out WeaponGemSocket socket)
    {
        if (Modifiers.HasValue) return Modifiers.Value.TryGetGemSocket(index, out socket);
        return GemSockets.TryGetSocket(index, out socket);
    }

    /// <summary>
    /// Installs a socketable gem permanently in the lowest empty socket, wherever the piece stores its sockets (weapon
    /// modifiers, or <see cref="GemSockets"/> for a shield or armor piece). Gem-to-piece compatibility is not decided here
    /// (<see cref="GemSocketCompatibilityRules"/>). A rejection leaves the instance unchanged and returns it as
    /// <paramref name="installed"/>.
    /// </summary>
    public bool TryInstallGem(LootDefinition gem, GemInstance gemInstance, out EquipmentInstance installed, out WeaponGemInstallFailure failure)
    {
        installed = this;
        if (Modifiers.HasValue)
        {
            if (!Modifiers.Value.TryInstallGem(gem, gemInstance, out WeaponInstanceModifiers modifiers, out failure)) return false;
            installed = new EquipmentInstance(InstanceId, modifiers, ArmorUpgradeLevel);
            return true;
        }

        if (!GemSockets.TryInstall(gem, gemInstance, out GemSocketSet sockets, out failure)) return false;
        installed = new EquipmentInstance(InstanceId, null, ArmorUpgradeLevel, sockets);
        return true;
    }

    /// <summary>
    /// Admission gate: what the Raid record (<see cref="EquipmentUnitNetworkData"/>) can represent, which since TASK-344 T6a-4 is
    /// every piece up to its kind maximum (Weapon 4, Shield 4, Chest 5, Gloves 2, Helmet 1, Boots 2) plus the armor level. The
    /// kind of an armor piece is not known without its template, so the largest piece bounds a set here and
    /// <see cref="LootEntry.TryToUnitRecord"/> binds the real kind and maximum at the first catalog-aware step.
    /// Admission rejects with an explicit error instead of silently truncating.
    /// </summary>
    public bool TryValidateRaidTransport(out string error)
    {
        if (GemSockets.Count > 0 && (!GemSockets.TryValidate(out error) || GemSockets.Count > GemSocketSet.AbsoluteMaxCount))
            return false;

        if (Modifiers.HasValue && Modifiers.Value.GemSocketCount > GemSocketRules.MaxSockets(GemSocketPieceKind.Weapon))
        {
            error = $"The Raid carries at most {GemSocketRules.MaxSockets(GemSocketPieceKind.Weapon)} weapon gem sockets, not {Modifiers.Value.GemSocketCount}.";
            return false;
        }

        error = null;
        return true;
    }

    public static bool IsArmorPiece(LootDefinition definition) => definition != null &&
        (definition.Category == LootCategory.Helmet || definition.Category == LootCategory.Armor ||
         definition.Category == LootCategory.Gloves || definition.Category == LootCategory.Boots);

    public static bool IsValidId(string value)
    {
        if (value == null || value.Length != 24) return false;
        foreach (char character in value)
            if (!(character >= '0' && character <= '9') && !(character >= 'a' && character <= 'f')) return false;
        return true;
    }

    public static bool IsEquipment(LootDefinition definition) => definition != null &&
        (definition.Category == LootCategory.Weapon || definition.Category == LootCategory.Shield ||
         definition.Category == LootCategory.Helmet || definition.Category == LootCategory.Armor ||
         definition.Category == LootCategory.Gloves || definition.Category == LootCategory.Boots);

    public static EquipmentInstance PlainCache(LootDefinition definition)
    {
        if (definition.Category != LootCategory.Weapon) return new EquipmentInstance(null);
        return PlainCache(definition.WeaponDefinition);
    }

    /// <summary>Legacy/template projection only; never issues a durable identity.</summary>
    public static EquipmentInstance PlainCache(WeaponDefinition weapon)
    {
        WeaponScalingModifier primary = default;
        if (weapon != null && weapon.OffensiveScaling.HasScaling)
        {
            for (WeaponScalingGrade grade = WeaponScalingGrade.E; grade <= WeaponScalingGrade.S; grade++)
            {
                WeaponScalingModifier.TryCreate(weapon.NaturalScalingAttribute, grade, out var scaling, out _);
                scaling.TryGetCoefficient(out float coefficient);
                if (coefficient == weapon.OffensiveScaling.Coefficient) { primary = scaling; break; }
            }
        }
        WeaponInstanceModifiers.TryCreate(primary, default, weapon != null ? weapon.NaturalScalingAttribute : CharacterAttribute.Strength,
            out var modifiers, out _);
        return new EquipmentInstance(null, modifiers);
    }

    public bool Equals(EquipmentInstance other) => other != null &&
        string.Equals(InstanceId, other.InstanceId, StringComparison.Ordinal) && Nullable.Equals(Modifiers, other.Modifiers) &&
        ArmorUpgradeLevel == other.ArmorUpgradeLevel && GemSockets.Equals(other.GemSockets);
    public override bool Equals(object obj) => obj is EquipmentInstance other && Equals(other);
    public override int GetHashCode() => (InstanceId?.GetHashCode() ?? 0) ^ (Modifiers?.GetHashCode() ?? 0) ^ (ArmorUpgradeLevel * 397) ^ GemSockets.GetHashCode();
}
