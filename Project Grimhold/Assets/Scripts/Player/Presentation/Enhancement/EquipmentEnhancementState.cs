using UnityEngine;

/// <summary>
/// What the equipped instance of one piece looks like to a viewer (presentation only): its elemental imbuing, its weapon
/// scaling grade, its armor upgrade level and the gem type of each socket. A plain value with fixed capacity, so reading or
/// copying it never allocates. Built from the replicated unit record of a Raid slot or from a Town instance, never from
/// backend identity.
/// </summary>
public readonly struct EquipmentEnhancementState
{
    /// <summary>The largest socket count of any piece.</summary>
    public const int MaxSockets = GemSocketSet.AbsoluteMaxCount;

    private readonly GemType _gem0;
    private readonly GemType _gem1;
    private readonly GemType _gem2;
    private readonly GemType _gem3;
    private readonly GemType _gem4;

    internal EquipmentEnhancementState(ImbueElement imbue, WeaponScalingGrade weaponGrade, int armorUpgradeLevel, int socketCount,
        GemType gem0, GemType gem1, GemType gem2, GemType gem3, GemType gem4)
    {
        Imbue = imbue;
        WeaponGrade = weaponGrade;
        ArmorUpgradeLevel = armorUpgradeLevel;
        SocketCount = socketCount;
        _gem0 = gem0;
        _gem1 = gem1;
        _gem2 = gem2;
        _gem3 = gem3;
        _gem4 = gem4;
    }

    /// <summary>The plain piece: nothing to show.</summary>
    public static EquipmentEnhancementState None => default;

    /// <summary><see cref="ImbueElement.None"/> when the piece is not imbued.</summary>
    public ImbueElement Imbue { get; }

    /// <summary><see cref="WeaponScalingGrade.None"/> for a piece without weapon scaling (every non-weapon).</summary>
    public WeaponScalingGrade WeaponGrade { get; }

    /// <summary>Armor upgrade level 0..3; always 0 for a weapon or a shield.</summary>
    public int ArmorUpgradeLevel { get; }

    /// <summary>Unlocked sockets, empty or occupied.</summary>
    public int SocketCount { get; }

    /// <summary>True when any socket holds a gem of a known type.</summary>
    public bool HasGems
    {
        get
        {
            for (int index = 0; index < SocketCount; index++)
            {
                if (GetGem(index) != GemType.None) return true;
            }

            return false;
        }
    }

    /// <summary>True when the viewer should see anything different from a plain piece.</summary>
    public bool HasEnhancement =>
        Imbue != ImbueElement.None || WeaponGrade != WeaponScalingGrade.None || ArmorUpgradeLevel > 0 || HasGems;

    /// <summary>The gem type of a socket, <see cref="GemType.None"/> for an empty socket or an index outside the sockets.</summary>
    public GemType GetGem(int index)
    {
        if (index < 0 || index >= SocketCount) return GemType.None;
        return index switch
        {
            0 => _gem0,
            1 => _gem1,
            2 => _gem2,
            3 => _gem3,
            4 => _gem4,
            _ => GemType.None
        };
    }

    /// <summary>
    /// Decodes the Raid unit record of the piece described by <paramref name="definition"/>. The zero record is the plain piece. A
    /// record that does not decode against its template reports <paramref name="error"/> and yields <see cref="None"/>.
    /// Decoding allocates, so callers read it when the equipment changes, never per frame.
    /// </summary>
    public static bool TryFrom(in EquipmentUnitNetworkData record, LootDefinition definition, LootDefinitionCatalog catalog,
        out EquipmentEnhancementState state, out string error)
    {
        state = None;
        error = null;
        if (record.IsEmpty) return true;
        if (definition == null || !GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind))
        {
            error = "A unit record belongs to a weapon, shield or armor template.";
            return false;
        }

        if (kind == GemSocketPieceKind.Weapon)
        {
            if (definition.WeaponDefinition == null)
            {
                error = "A weapon template without a weapon definition cannot carry a unit record.";
                return false;
            }

            if (!record.TryResolveWeapon(definition.WeaponDefinition.NaturalScalingAttribute, catalog,
                    out WeaponInstanceModifiers modifiers, out error))
                return false;
            state = Build(modifiers.Imbue.Element, modifiers.Primary.Grade, 0, modifiers.GemSockets, catalog);
            return true;
        }

        if (!record.TryResolve(kind, catalog, out GemSocketSet sockets, out int level, out EquipmentImbue imbue, out error)) return false;
        state = Build(imbue.Element, WeaponScalingGrade.None, level, sockets, catalog);
        return true;
    }

    /// <summary>The state of a Town instance, readable without a loot template: weapon modifiers or the armor and socket data.</summary>
    public static EquipmentEnhancementState From(EquipmentInstance instance, LootDefinitionCatalog catalog)
    {
        if (instance == null) return None;
        if (instance.Modifiers.HasValue)
        {
            WeaponInstanceModifiers modifiers = instance.Modifiers.Value;
            return Build(modifiers.Imbue.Element, modifiers.Primary.Grade, 0, modifiers.GemSockets, catalog);
        }

        return Build(instance.Imbue.Element, WeaponScalingGrade.None, instance.ArmorUpgradeLevel, instance.GemSockets, catalog);
    }

    private static EquipmentEnhancementState Build(ImbueElement imbue, WeaponScalingGrade grade, int armorUpgradeLevel,
        in GemSocketSet sockets, LootDefinitionCatalog catalog)
    {
        int count = Mathf.Min(sockets.Count, MaxSockets);
        return new EquipmentEnhancementState(imbue, grade, armorUpgradeLevel, count,
            GemTypeAt(sockets, 0, count, catalog), GemTypeAt(sockets, 1, count, catalog), GemTypeAt(sockets, 2, count, catalog),
            GemTypeAt(sockets, 3, count, catalog), GemTypeAt(sockets, 4, count, catalog));
    }

    // None for an empty socket, or for a gem the catalog does not know (nothing to colour, nothing to show).
    private static GemType GemTypeAt(in GemSocketSet sockets, int index, int count, LootDefinitionCatalog catalog)
    {
        if (index >= count || catalog == null || !sockets.TryGetSocket(index, out WeaponGemSocket socket) || !socket.IsOccupied)
            return GemType.None;
        return catalog.TryGet(socket.GemLootId.Value, out LootDefinition gem) && gem != null && gem.GemDefinition != null
            ? gem.GemDefinition.Type
            : GemType.None;
    }
}
