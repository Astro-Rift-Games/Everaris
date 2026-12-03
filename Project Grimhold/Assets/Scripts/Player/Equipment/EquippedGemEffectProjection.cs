using System;
using System.Collections.Generic;

/// <summary>
/// Projects the gem sockets of what a player has equipped into <see cref="GemEffectTotals"/> (Doc 25 section 8): it reads the
/// replicated unit record of every active slot through an <see cref="IEquippedUnitSource"/>, decodes its sockets against the
/// loot catalog and lets <see cref="GemEffectAggregator"/> combine them with the configured <see cref="GemEffectTable"/>.
/// <para>
/// Nothing is replicated for the result: every peer derives the same totals from the same replicated records. The totals are
/// cached by equipment revision, active Weapon Set and catalog, so a steady state costs three comparisons and no allocation;
/// only a change of equipment or set rebuilds them (the working collections are reused). A record that cannot be decoded is an
/// explicit failure with the slot named and is never cached, so it is never mistaken for "no gems".
/// </para>
/// Not thread safe: one instance per owner, used from the simulation or presentation thread of that owner.
/// </summary>
public sealed class EquippedGemEffectProjection
{
    private readonly GemEffectTable _table;
    private readonly Dictionary<EquipmentSlot, GemSocketSet> _sockets = new();
    private readonly Func<LootId, LootDefinition> _resolveLoot;

    private LootDefinitionCatalog _catalog;
    private bool _hasCache;
    private int _cachedRevision;
    private WeaponSetSlot _cachedActiveSet;
    private LootDefinitionCatalog _cachedCatalog;
    private GemEffectTotals _cachedTotals;

    public EquippedGemEffectProjection(GemEffectTable table)
    {
        _table = table ?? throw new ArgumentNullException(nameof(table));
        _resolveLoot = ResolveLoot;
    }

    /// <summary>
    /// The totals for the equipment state identified by <paramref name="equipmentRevision"/> and
    /// <paramref name="activeSet"/>. False with <paramref name="error"/> when a record cannot be decoded.
    /// </summary>
    public bool TryGet(IEquippedUnitSource source, LootDefinitionCatalog catalog, int equipmentRevision,
        WeaponSetSlot activeSet, out GemEffectTotals totals, out string error)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        error = null;
        if (_hasCache && _cachedRevision == equipmentRevision && _cachedActiveSet == activeSet &&
            ReferenceEquals(_cachedCatalog, catalog))
        {
            totals = _cachedTotals;
            return true;
        }

        _hasCache = false;
        if (!TryCollectSockets(source, catalog, activeSet, out error))
        {
            totals = GemEffectTotals.None;
            return false;
        }

        _catalog = catalog;
        totals = GemEffectAggregator.Aggregate(_sockets, activeSet, _resolveLoot, _table);
        _catalog = null;
        _sockets.Clear();
        _cachedTotals = totals;
        _cachedRevision = equipmentRevision;
        _cachedActiveSet = activeSet;
        _cachedCatalog = catalog;
        _hasCache = true;
        return true;
    }

    private bool TryCollectSockets(IEquippedUnitSource source, LootDefinitionCatalog catalog, WeaponSetSlot activeSet,
        out string error)
    {
        error = null;
        _sockets.Clear();
        EquipmentSlot[] slots = EquipmentSlotRules.AllSlots;
        for (int index = 0; index < slots.Length; index++)
        {
            EquipmentSlot slot = slots[index];
            if (!GemEffectRules.IsSlotActive(slot, activeSet) || !source.TryGetSlotDefinition(slot, out LootDefinition piece) ||
                !source.TryGetSlotRecord(slot, out EquipmentUnitNetworkData record) || record.IsEmpty)
            {
                continue;
            }

            if (!TryDecodeSockets(piece, record, catalog, out GemSocketSet sockets, out string decodeError))
            {
                _sockets.Clear();
                error = $"The {slot} unit record cannot be decoded for its gem effects: {decodeError}";
                return false;
            }

            _sockets[slot] = sockets;
        }

        return true;
    }

    private static bool TryDecodeSockets(LootDefinition piece, in EquipmentUnitNetworkData record, LootDefinitionCatalog catalog,
        out GemSocketSet sockets, out string error)
    {
        sockets = default;
        if (!GemSocketRules.TryGetPieceKind(piece.Category, out GemSocketPieceKind kind))
        {
            error = $"Category '{piece.Category}' has no gem sockets.";
            return false;
        }

        if (kind != GemSocketPieceKind.Weapon) return record.TryResolve(kind, catalog, out sockets, out _, out error);

        if (piece.WeaponDefinition == null)
        {
            error = $"Weapon template '{piece.Id}' has no weapon definition.";
            return false;
        }

        if (!record.TryResolveWeapon(piece.WeaponDefinition.NaturalScalingAttribute, catalog, out WeaponInstanceModifiers modifiers,
                out error))
        {
            return false;
        }

        sockets = modifiers.GemSockets;
        return true;
    }

    private LootDefinition ResolveLoot(LootId id) =>
        _catalog != null && _catalog.TryGet(id.Value, out LootDefinition definition) ? definition : null;
}
