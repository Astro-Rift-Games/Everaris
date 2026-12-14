using System;

/// <summary>
/// Immutable identity of one gem unit (Doc 25 section 3): the backend-issued id, its Origin and, on Perfect gems, the
/// optional secondary effect type. The default value means "no identity" (legacy cache entries, empty sockets and
/// Raid state, which only carries catalog indices). A gem is never a stack: it lives in an inventory entry of
/// amount 1 or in a weapon socket, and keeps this value unchanged across Town operations.
/// </summary>
public readonly struct GemInstance : IEquatable<GemInstance>
{
    public const string TownToken = "town";
    public const string DungeonToken = "dungeon";

    public string InstanceId { get; }
    public GemOrigin Origin { get; }
    /// <summary><see cref="GemType.None"/> when the gem carries no secondary effect.</summary>
    public GemType SecondaryEffect { get; }
    /// <summary>Schema 8 per-unit traceability; default when absent on pre-v8 caches or Raid state.</summary>
    public LootTraceability Traceability { get; }

    public bool IsPresent => !string.IsNullOrEmpty(InstanceId);
    public bool HasSecondaryEffect => SecondaryEffect != GemType.None;

    private GemInstance(string instanceId, GemOrigin origin, GemType secondaryEffect, LootTraceability traceability = default)
    {
        InstanceId = instanceId;
        Origin = origin;
        SecondaryEffect = secondaryEffect;
        Traceability = traceability;
    }

    public GemInstance WithTraceability(LootTraceability traceability) =>
        new(InstanceId, Origin, SecondaryEffect, traceability);

    /// <summary>Validates the identity shape only; the secondary effect depends on the definition (<see cref="TryValidateFor"/>).</summary>
    public static bool TryCreate(string instanceId, GemOrigin origin, GemType secondaryEffect, out GemInstance instance, out string error) =>
        TryCreate(instanceId, origin, secondaryEffect, default, out instance, out error);

    /// <summary>Validates the identity shape and optional schema 8 traceability block.</summary>
    public static bool TryCreate(string instanceId, GemOrigin origin, GemType secondaryEffect, LootTraceability traceability,
        out GemInstance instance, out string error)
    {
        instance = default;
        if (!EquipmentInstance.IsValidId(instanceId)) error = "A gem instance requires a backend-issued 24 hex id.";
        else if (origin != GemOrigin.Town && origin != GemOrigin.Dungeon) error = "A gem instance requires a 'town' or 'dungeon' origin.";
        else if (secondaryEffect != GemType.None && !GemCatalogRules.IsSocketable(secondaryEffect))
            error = "A gem secondary effect must be a conventional or special type.";
        else if (traceability.IsPresent && (!traceability.IsValidWire || !string.Equals(traceability.Origin, OriginToken(origin), StringComparison.Ordinal)))
            error = "Gem traceability must be valid and match gem origin.";
        else
        {
            instance = new GemInstance(instanceId, origin, secondaryEffect, traceability);
            error = null;
            return true;
        }
        return false;
    }

    /// <summary>The secondary effect exists only on Perfect gems and differs from the primary type (Doc 25 section 3).</summary>
    public bool TryValidateFor(GemDefinition definition, out string error)
    {
        error = null;
        if (!IsPresent || !HasSecondaryEffect) return true;
        if (definition == null || definition.Size != GemSize.Perfect) error = "Only Perfect gems can carry a secondary effect.";
        else if (SecondaryEffect == definition.Type) error = "A secondary effect must differ from the primary gem type.";
        return error == null;
    }

    public static string OriginToken(GemOrigin origin) => origin switch
    {
        GemOrigin.Town => TownToken,
        GemOrigin.Dungeon => DungeonToken,
        _ => null
    };

    public static bool TryParseOrigin(string token, out GemOrigin origin)
    {
        origin = token switch { TownToken => GemOrigin.Town, DungeonToken => GemOrigin.Dungeon, _ => GemOrigin.None };
        return origin != GemOrigin.None;
    }

    public bool Equals(GemInstance other) =>
        string.Equals(InstanceId, other.InstanceId, StringComparison.Ordinal) && Origin == other.Origin &&
        SecondaryEffect == other.SecondaryEffect && Traceability.Equals(other.Traceability);
    public override bool Equals(object obj) => obj is GemInstance other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(InstanceId, Origin, SecondaryEffect, Traceability);
}
