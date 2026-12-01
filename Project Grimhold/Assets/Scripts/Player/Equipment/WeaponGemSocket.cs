using System;
using UnityEngine;

/// <summary>
/// One gem socket owned by a weapon instance: empty or holding one installed gem. An installed gem keeps its
/// <see cref="GemInstance"/> (id, Origin, secondary effect) when the Town knows it; Raid state and legacy caches only
/// know the gem LootId, so <see cref="Instance"/> is then absent.
/// </summary>
[Serializable]
public struct WeaponGemSocket
{
    [SerializeField] private string _gemLootId;
    [SerializeField] private string _instanceId;
    [SerializeField] private GemOrigin _origin;
    [SerializeField] private GemType _secondaryEffect;

    public bool IsOccupied => !string.IsNullOrWhiteSpace(_gemLootId);
    public LootId GemLootId => IsOccupied ? new LootId(_gemLootId) : default;

    /// <summary>The installed gem's identity; default (absent) for an empty socket or an id-free gem.</summary>
    public GemInstance Instance =>
        IsOccupied && GemInstance.TryCreate(_instanceId, _origin, _secondaryEffect, out GemInstance instance, out _) ? instance : default;

    private WeaponGemSocket(LootId gemLootId, GemInstance instance)
    {
        _gemLootId = gemLootId.Value;
        _instanceId = instance.InstanceId;
        _origin = instance.Origin;
        _secondaryEffect = instance.SecondaryEffect;
    }

    public static bool TryCreateOccupied(LootId gemLootId, out WeaponGemSocket socket, out string error) =>
        TryCreateOccupied(gemLootId, default, out socket, out error);

    public static bool TryCreateOccupied(LootId gemLootId, GemInstance instance, out WeaponGemSocket socket, out string error)
    {
        if (!gemLootId.IsValid)
        {
            socket = default;
            error = "An occupied gem socket requires a valid gem LootId.";
            return false;
        }

        socket = new WeaponGemSocket(gemLootId, instance);
        error = null;
        return true;
    }

    /// <summary>Canonicalizes blank serialized identifiers as an empty socket.</summary>
    public WeaponGemSocket Normalize() => IsOccupied ? this : default;
}
