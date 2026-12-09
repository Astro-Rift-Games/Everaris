using UnityEngine;

/// <summary>
/// Resolves the configured <see cref="GemEffectTable"/> for a tooltip presenter once. A missing or invalid
/// <see cref="GemEffectConfig"/> is reported with one clear error and never replaced by the baseline table, so a misconfigured
/// prefab fails loudly while the tooltip keeps showing everything except the gem effect lines.
/// </summary>
public sealed class GemEffectTableCache
{
    private GemEffectTable _table;
    private bool _resolved;

    /// <summary>
    /// The table for the tooltip of <paramref name="instance"/>, resolved only when a gem is installed in it: an item without
    /// gems never needs the configuration, so a missing one is reported where it actually hides information.
    /// </summary>
    public GemEffectTable ResolveFor(EquipmentInstance instance, GemEffectConfig config, Object logContext) =>
        HasInstalledGem(instance) ? Resolve(config, logContext) : null;

    /// <summary>
    /// The table for the tooltip of one item cell: needed by a loose socketable gem (conventional or special), which has no
    /// equipment instance of its own, and by an item with an installed gem. Elemental gems and plain items never need it.
    /// </summary>
    public GemEffectTable ResolveFor(LootDefinition definition, EquipmentInstance instance, GemEffectConfig config, Object logContext) =>
        IsLooseSocketableGem(definition) ? Resolve(config, logContext) : ResolveFor(instance, config, logContext);

    private static bool IsLooseSocketableGem(LootDefinition definition) =>
        definition != null && definition.GemDefinition != null && definition.GemDefinition.IsSocketable;

    /// <summary>The table of <paramref name="config"/>, or null (after logging once) when it is missing or invalid.</summary>
    public GemEffectTable Resolve(GemEffectConfig config, Object logContext)
    {
        if (_resolved) return _table;

        _resolved = true;
        if (!GemEffectConfig.TryResolveTable(config, out _table, out string error))
        {
            _table = null;
            Debug.LogError($"[{nameof(GemEffectTableCache)}] The equipment tooltips will not show gem effects: {error}", logContext);
        }

        return _table;
    }

    private static bool HasInstalledGem(EquipmentInstance instance)
    {
        if (instance == null) return false;
        for (int index = 0; index < instance.GemSocketCount; index++)
        {
            if (instance.TryGetGemSocket(index, out WeaponGemSocket socket) && socket.IsOccupied) return true;
        }

        return false;
    }
}
