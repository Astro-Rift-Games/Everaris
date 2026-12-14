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
    [SerializeField] private bool _hasTraceability;
    [SerializeField] private string _traceOrigin;
    [SerializeField] private string _acquisitionRunId;
    [SerializeField] private string _acquiredByPlayerId;
    [SerializeField] private bool _hasBeenExtracted;
    [SerializeField] private string _firstExtractionRunId;
    [SerializeField] private string _firstExtractedByPlayerId;

    public bool IsOccupied => !string.IsNullOrWhiteSpace(_gemLootId);
    public LootId GemLootId => IsOccupied ? new LootId(_gemLootId) : default;

    /// <summary>The installed gem's identity; default (absent) for an empty socket or an id-free gem.</summary>
    public GemInstance Instance
    {
        get
        {
            if (!IsOccupied) return default;
            LootTraceability trace = _hasTraceability
                ? new LootTraceability(_traceOrigin, _acquisitionRunId, _acquiredByPlayerId, _hasBeenExtracted, _firstExtractionRunId, _firstExtractedByPlayerId)
                : default;
            return GemInstance.TryCreate(_instanceId, _origin, _secondaryEffect, trace, out GemInstance instance, out _) ? instance : default;
        }
    }

    private WeaponGemSocket(LootId gemLootId, GemInstance instance)
    {
        _gemLootId = gemLootId.Value;
        _instanceId = instance.InstanceId;
        _origin = instance.Origin;
        _secondaryEffect = instance.SecondaryEffect;
        _hasTraceability = instance.Traceability.IsPresent;
        _traceOrigin = instance.Traceability.Origin;
        _acquisitionRunId = instance.Traceability.AcquisitionRunId;
        _acquiredByPlayerId = instance.Traceability.AcquiredByPlayerId;
        _hasBeenExtracted = instance.Traceability.HasBeenExtracted;
        _firstExtractionRunId = instance.Traceability.FirstExtractionRunId;
        _firstExtractedByPlayerId = instance.Traceability.FirstExtractedByPlayerId;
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

    public bool TryGetTraceability(out LootTraceability traceability)
    {
        if (_hasTraceability)
        {
            traceability = new LootTraceability(
                _traceOrigin,
                _acquisitionRunId,
                _acquiredByPlayerId,
                _hasBeenExtracted,
                _firstExtractionRunId,
                _firstExtractedByPlayerId);
            return traceability.IsValidWire;
        }

        traceability = default;
        return false;
    }

    public WeaponGemSocket WithTraceability(LootTraceability traceability)
    {
        if (!IsOccupied) return default;
        WeaponGemSocket copy = this;
        copy._hasTraceability = traceability.IsPresent;
        copy._traceOrigin = traceability.Origin;
        copy._acquisitionRunId = traceability.AcquisitionRunId;
        copy._acquiredByPlayerId = traceability.AcquiredByPlayerId;
        copy._hasBeenExtracted = traceability.HasBeenExtracted;
        copy._firstExtractionRunId = traceability.FirstExtractionRunId;
        copy._firstExtractedByPlayerId = traceability.FirstExtractedByPlayerId;
        return copy;
    }

    /// <summary>Canonicalizes blank serialized identifiers as an empty socket.</summary>
    public WeaponGemSocket Normalize() => IsOccupied ? this : default;
}
