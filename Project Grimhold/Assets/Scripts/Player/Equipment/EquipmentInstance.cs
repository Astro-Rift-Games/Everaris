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

    /// <summary>Schema 8 per-unit traceability; default when absent on pre-v8 caches or Raid state.</summary>
    public LootTraceability Traceability { get; }

    private readonly EquipmentImbue _pieceImbue;
    private readonly GemSocketPieceKind? _declaredKind;

    /// <summary>
    /// The elemental imbuing (TASK-348), wherever the piece stores it: inside the weapon <see cref="Modifiers"/>, or on the
    /// shield or armor piece itself. Default when the piece has none.
    /// </summary>
    public EquipmentImbue Imbue => Modifiers.HasValue ? Modifiers.Value.Imbue : _pieceImbue;
    public bool HasImbue => Imbue.IsPresent;

    /// <summary>
    /// The piece family the instance itself knows: Weapon with modifiers, the kind of its socket set, or the kind declared for an
    /// imbued shield or armor piece without sockets (the persisted shapes of shield and armor differ, and nothing else on the
    /// instance tells them apart). Null for a plain piece, whose family comes from its template.
    /// </summary>
    public GemSocketPieceKind? PieceKind =>
        Modifiers.HasValue ? GemSocketPieceKind.Weapon : GemSockets.Count > 0 ? GemSockets.Kind : _declaredKind;

    /// <param name="imbue">Elemental imbuing of a shield or armor piece; a weapon keeps it in <paramref name="modifiers"/>.</param>
    /// <param name="pieceKind">Required with an <paramref name="imbue"/> on a piece without sockets (Shield or an armor kind);
    /// ignored otherwise, since sockets and modifiers already carry the family.</param>
    /// <param name="traceability">Optional schema 8 unit traceability.</param>
    public EquipmentInstance(string instanceId, WeaponInstanceModifiers? modifiers = null, int armorUpgradeLevel = 0,
        GemSocketSet gemSockets = default, EquipmentImbue imbue = default, GemSocketPieceKind? pieceKind = null,
        LootTraceability traceability = default)
    {
        if (armorUpgradeLevel < 0 || armorUpgradeLevel > MaxArmorUpgradeLevel)
            throw new ArgumentOutOfRangeException(nameof(armorUpgradeLevel), armorUpgradeLevel, "Armor upgrade level must be 0..3.");
        if (!imbue.TryValidate(out string imbueError))
            throw new ArgumentException(imbueError, nameof(imbue));
        GemSocketPieceKind? declaredKind = null;
        if (imbue.IsPresent)
        {
            if (modifiers.HasValue)
                throw new ArgumentException("A weapon keeps its imbuing in its modifiers.", nameof(imbue));
            if (gemSockets.Count > 0)
            {
                if (pieceKind.HasValue && pieceKind.Value != gemSockets.Kind)
                    throw new ArgumentException($"The piece kind {pieceKind} contradicts its {gemSockets.Kind} sockets.", nameof(pieceKind));
            }
            else
            {
                if (!pieceKind.HasValue || pieceKind.Value == GemSocketPieceKind.Weapon)
                    throw new ArgumentException("An imbued shield or armor piece without sockets needs its piece kind.", nameof(pieceKind));
                if (pieceKind.Value == GemSocketPieceKind.Shield && armorUpgradeLevel != 0)
                    throw new ArgumentException("A shield has no upgrade level.", nameof(armorUpgradeLevel));
                declaredKind = pieceKind;
            }
        }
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
        _pieceImbue = imbue;
        _declaredKind = declaredKind;
        Traceability = traceability;
    }

    public EquipmentInstance WithTraceability(LootTraceability traceability) =>
        new(InstanceId, Modifiers, ArmorUpgradeLevel, GemSockets, _pieceImbue, _declaredKind, traceability);

    /// <summary>Returns a copy whose installed sockets carry the supplied Schema 8 traceabilities.</summary>
    public EquipmentInstance WithGemTraceabilities(System.Collections.Generic.IReadOnlyList<LootTraceability> gemTraceabilities)
    {
        if (gemTraceabilities == null || gemTraceabilities.Count == 0) return this;
        if (Modifiers.HasValue)
        {
            return new(InstanceId, Modifiers.Value.WithGemTraceabilities(gemTraceabilities), ArmorUpgradeLevel, default, _pieceImbue, _declaredKind, Traceability);
        }

        return new(InstanceId, null, ArmorUpgradeLevel, GemSockets.WithTraceabilities(gemTraceabilities), _pieceImbue, _declaredKind, Traceability);
    }

    /// <summary>
    /// The same piece with another imbuing (default clears it): replacing never accumulates and every other fact of the piece
    /// is kept. A weapon rewrites it inside its modifiers; a shield or armor piece without sockets needs
    /// <paramref name="pieceKind"/> unless it already knows its kind.
    /// </summary>
    public EquipmentInstance WithImbue(EquipmentImbue imbue, GemSocketPieceKind? pieceKind = null)
    {
        if (Modifiers.HasValue)
        {
            if (!Modifiers.Value.TryWithImbue(imbue, out WeaponInstanceModifiers modifiers, out string error))
                throw new ArgumentException(error, nameof(imbue));
            return new EquipmentInstance(InstanceId, modifiers, ArmorUpgradeLevel, default, default, null, Traceability);
        }

        return new EquipmentInstance(InstanceId, null, ArmorUpgradeLevel, GemSockets, imbue, pieceKind ?? _declaredKind, Traceability);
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
            installed = new EquipmentInstance(InstanceId, modifiers, ArmorUpgradeLevel, default, default, null, Traceability);
            return true;
        }

        if (!GemSockets.TryInstall(gem, gemInstance, out GemSocketSet sockets, out failure)) return false;
        installed = new EquipmentInstance(InstanceId, null, ArmorUpgradeLevel, sockets, _pieceImbue, _declaredKind, Traceability);
        return true;
    }

    /// <summary>
    /// Admission gate: what the Raid record (<see cref="EquipmentUnitNetworkData"/>) can represent, which since TASK-344 T6a-4 is
    /// every piece up to its kind maximum (Weapon 4, Shield 4, Chest 5, Gloves 2, Helmet 1, Boots 2, Necklace 1) plus the armor level, and
    /// since TASK-348 T3 the elemental imbuing (word 1, bits 26 to 30). Whether a training weapon may be imbued needs the
    /// template, so <see cref="LootEntry.TryToUnitRecord"/> and <see cref="EquipmentUnitNetworkData.TryValidateFor"/> decide that. The
    /// kind of an armor piece is not known without its template, so the largest piece bounds a set here and
    /// <see cref="LootEntry.TryToUnitRecord"/> binds the real kind and maximum at the first catalog-aware step.
    /// Admission rejects with an explicit error instead of silently truncating.
    /// </summary>
    public bool TryValidateRaidTransport(out string error)
    {
        if (HasImbue)
        {
            if (!Imbue.TryValidate(out error)) return false;
            if (PieceKind is GemSocketPieceKind kind && !GemImbuingRules.IsEligiblePiece(kind))
            {
                error = $"A {kind} cannot carry an elemental imbuing.";
                return false;
            }
        }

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

    /// <summary>
    /// Every item kept as an individual unit with identity: weapons, shields, armor pieces and, since US-95, necklaces. A necklace
    /// is equipment but never an <see cref="IsArmorPiece"/>, so no armor upgrade level applies to it.
    /// </summary>
    public static bool IsEquipment(LootDefinition definition) => definition != null &&
        (definition.Category == LootCategory.Weapon || definition.Category == LootCategory.Shield ||
         definition.Category == LootCategory.Helmet || definition.Category == LootCategory.Armor ||
         definition.Category == LootCategory.Gloves || definition.Category == LootCategory.Boots ||
         definition.Category == LootCategory.Necklace);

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
        ArmorUpgradeLevel == other.ArmorUpgradeLevel && GemSockets.Equals(other.GemSockets) &&
        _pieceImbue.Equals(other._pieceImbue) && _declaredKind == other._declaredKind &&
        Traceability.Equals(other.Traceability);
    public override bool Equals(object obj) => obj is EquipmentInstance other && Equals(other);
    public override int GetHashCode() => (InstanceId?.GetHashCode() ?? 0) ^ (Modifiers?.GetHashCode() ?? 0) ^ (ArmorUpgradeLevel * 397) ^ GemSockets.GetHashCode() ^
        (_pieceImbue.GetHashCode() * 31) ^ (Traceability.GetHashCode() * 17);
}
