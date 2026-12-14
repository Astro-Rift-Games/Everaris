using System;
using UnityEngine;

/// <summary>Canonical optional scaling slots and gem sockets owned by a unique weapon instance.</summary>
[Serializable]
public struct WeaponInstanceModifiers
{
    /// <summary>
    /// Sockets the weapon generation rules and the one-word Raid carrier hold today (two). A weapon can hold up to
    /// <see cref="PersistedMaxGemSocketCount"/> in Town data, and <see cref="EquipmentUnitNetworkData"/> encodes them all; the
    /// networked storage lifts to it in TASK-344 T6a-2 and T6a-3. The six-argument
    /// <see cref="TryCreate(WeaponScalingModifier, WeaponScalingModifier, CharacterAttribute, int, WeaponGemSocket, WeaponGemSocket, out WeaponInstanceModifiers, out string)"/>
    /// can only express two sockets and keeps this cap.
    /// </summary>
    public const int MaxGemSocketCount = 2;

    /// <summary>Sockets a weapon can hold at most (Doc 25 section 6), owned by <see cref="GemSocketRules"/>.</summary>
    public static int PersistedMaxGemSocketCount => GemSocketRules.MaxSockets(GemSocketPieceKind.Weapon);

    [SerializeField] private WeaponScalingModifier _primary;
    [SerializeField] private WeaponScalingModifier _secondary;
    [SerializeField] private GemSocketSet _gems;
    [SerializeField] private EquipmentImbue _imbue;

    public WeaponScalingModifier Primary => _primary.Normalize();
    public WeaponScalingModifier Secondary => _secondary.Normalize();
    public bool HasPrimary => _primary.IsPresent;
    public bool HasSecondary => _secondary.IsPresent;
    public int GemSocketCount => _gems.Count;

    /// <summary>The weapon's sockets as one set; a valid instance always holds the Weapon piece kind.</summary>
    public GemSocketSet GemSockets => _gems;

    /// <summary>The weapon's single elemental imbuing (TASK-348); default when it has none. A physical weapon only.</summary>
    public EquipmentImbue Imbue => _imbue;
    public bool HasImbue => _imbue.IsPresent;

    private WeaponInstanceModifiers(WeaponScalingModifier primary, WeaponScalingModifier secondary, GemSocketSet gems, EquipmentImbue imbue)
    {
        _primary = primary.Normalize();
        _secondary = secondary.Normalize();
        _gems = gems;
        _imbue = imbue;
    }

    public static bool TryCreate(
        WeaponScalingModifier primary,
        WeaponScalingModifier secondary,
        CharacterAttribute naturalAttribute,
        out WeaponInstanceModifiers modifiers,
        out string error) =>
        TryCreate(primary, secondary, naturalAttribute, 0, default, default, out modifiers, out error);

    public static bool TryCreate(
        WeaponScalingModifier primary,
        WeaponScalingModifier secondary,
        CharacterAttribute naturalAttribute,
        int gemSocketCount,
        WeaponGemSocket firstGemSocket,
        WeaponGemSocket secondGemSocket,
        out WeaponInstanceModifiers modifiers,
        out string error)
    {
        if (gemSocketCount < 0 || gemSocketCount > MaxGemSocketCount)
        {
            modifiers = default;
            error = $"Weapon gem socket count must be between 0 and {MaxGemSocketCount}, not '{gemSocketCount}'.";
            return false;
        }

        return TryCreate(
            primary,
            secondary,
            naturalAttribute,
            GemSocketSet.CreateUnchecked(GemSocketPieceKind.Weapon, gemSocketCount, firstGemSocket, secondGemSocket, default, default, default),
            out modifiers,
            out error);
    }

    /// <summary>Creates a weapon with up to <see cref="PersistedMaxGemSocketCount"/> sockets held by <paramref name="gems"/> and no imbuing.</summary>
    public static bool TryCreate(
        WeaponScalingModifier primary,
        WeaponScalingModifier secondary,
        CharacterAttribute naturalAttribute,
        GemSocketSet gems,
        out WeaponInstanceModifiers modifiers,
        out string error) =>
        TryCreate(primary, secondary, naturalAttribute, gems, default, out modifiers, out error);

    /// <summary>
    /// Creates a weapon with sockets and an optional elemental imbuing (default is none). Whether the weapon may be imbued at all
    /// (physical weapons only) depends on its template and is decided by the caller (<see cref="GemImbuingRules.IsEligible"/>).
    /// </summary>
    public static bool TryCreate(
        WeaponScalingModifier primary,
        WeaponScalingModifier secondary,
        CharacterAttribute naturalAttribute,
        GemSocketSet gems,
        EquipmentImbue imbue,
        out WeaponInstanceModifiers modifiers,
        out string error)
    {
        modifiers = new WeaponInstanceModifiers(primary, secondary, gems, imbue);
        if (gems.Count > 0 && gems.Kind != GemSocketPieceKind.Weapon)
        {
            modifiers = default;
            error = $"A weapon cannot hold the sockets of a {gems.Kind}.";
            return false;
        }

        if (!modifiers.TryValidate(naturalAttribute, out error))
        {
            modifiers = default;
            return false;
        }

        return true;
    }

    /// <summary>Returns a copy whose occupied sockets carry the supplied traceabilities.</summary>
    public WeaponInstanceModifiers WithGemTraceabilities(System.Collections.Generic.IReadOnlyList<LootTraceability> traceabilities) =>
        new(_primary, _secondary, _gems.WithTraceabilities(traceabilities), _imbue);

    /// <summary>Removes ignored attributes from absent serialized slots.</summary>
    public WeaponInstanceModifiers Normalize() => new(_primary, _secondary, _gems, _imbue);

    /// <summary>
    /// The same weapon with another imbuing (default clears it): replacing never accumulates. A rejected value leaves the weapon
    /// unchanged and returns it as <paramref name="result"/>.
    /// </summary>
    public bool TryWithImbue(EquipmentImbue imbue, out WeaponInstanceModifiers result, out string error)
    {
        result = this;
        if (!imbue.TryValidate(out error)) return false;
        result = new WeaponInstanceModifiers(_primary, _secondary, _gems, imbue);
        return true;
    }

    /// <summary>Returns one of the instance's existing gem sockets, empty or occupied.</summary>
    public bool TryGetGemSocket(int index, out WeaponGemSocket socket)
    {
        return _gems.TryGetSocket(index, out socket);
    }

    /// <summary>
    /// Installs a socketable gem (conventional or special) permanently in the lowest empty socket. Elemental
    /// gems and materials are rejected as <see cref="WeaponGemInstallFailure.NotAGem"/>. A rejection leaves
    /// the instance unchanged and returns it as <paramref name="installed"/>.
    /// </summary>
    public bool TryInstallGem(
        LootDefinition gem,
        out WeaponInstanceModifiers installed,
        out WeaponGemInstallFailure failure) =>
        TryInstallGem(gem, default, out installed, out failure);

    /// <summary>
    /// Same rules as the id-free overload, but the socket keeps the installed unit's <see cref="GemInstance"/>
    /// (id, Origin, secondary effect) instead of dropping it. A default instance installs an id-free gem.
    /// </summary>
    public bool TryInstallGem(
        LootDefinition gem,
        GemInstance instance,
        out WeaponInstanceModifiers installed,
        out WeaponGemInstallFailure failure)
    {
        installed = this;
        if (!_gems.TryInstall(gem, instance, out GemSocketSet gems, out failure)) return false;

        installed._gems = gems;
        return true;
    }

    public bool TryValidate(CharacterAttribute naturalAttribute, out string error)
    {
        return TryValidateScaling(naturalAttribute, out error) && TryValidateGemSockets(out error) && _imbue.TryValidate(out error);
    }

    private bool TryValidateScaling(CharacterAttribute naturalAttribute, out string error)
    {
        WeaponScalingModifier primary = _primary.Normalize();
        WeaponScalingModifier secondary = _secondary.Normalize();

        if (primary.IsPresent)
        {
            if (!primary.TryValidatePresent(out error))
            {
                return false;
            }

            if (primary.Attribute != naturalAttribute)
            {
                error = $"Primary weapon scaling attribute '{primary.Attribute}' must match natural attribute '{naturalAttribute}'.";
                return false;
            }
        }

        if (!secondary.IsPresent)
        {
            error = null;
            return true;
        }

        if (!primary.IsPresent)
        {
            error = "Secondary weapon scaling cannot exist without a primary scaling modifier.";
            return false;
        }

        if (!secondary.TryValidatePresent(out error))
        {
            return false;
        }

        if (secondary.Attribute == primary.Attribute)
        {
            error = "Primary and secondary weapon scaling modifiers cannot use the same attribute.";
            return false;
        }

        error = null;
        return true;
    }

    private bool TryValidateGemSockets(out string error)
    {
        if (_gems.Count > 0 && _gems.Kind != GemSocketPieceKind.Weapon)
        {
            error = $"A weapon cannot hold the sockets of a {_gems.Kind}.";
            return false;
        }

        return _gems.TryValidate(out error);
    }
}
