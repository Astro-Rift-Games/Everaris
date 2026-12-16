using System;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEngine;

/// <summary>
/// Resolves the Wwise <see cref="AudioSurface"/> (Material switch group) for combat targets,
/// world geometry, and ground surfaces without runtime heap allocations.
/// </summary>
public static class AudioMaterialResolver
{
    private const float GeometryQueryRadius = 0.2f;
    private static readonly Collider2D[] s_overlapBuffer = new Collider2D[8];

    private static readonly EquipmentSlot[] ArmorLookupOrder =
    {
        EquipmentSlot.Armor,
        EquipmentSlot.Boots,
        EquipmentSlot.Helmet,
        EquipmentSlot.Gloves
    };

    /// <summary>
    /// Returns true when <c>Attack_Hit_*</c> must be suppressed on this target because the entity
    /// owns its own Wwise reaction sound:
    /// - Destructibles (<see cref="BreakableObject"/>, <see cref="NetworkBreakableFloor"/>) use Option B
    ///   (<c>Destructible_Damage</c> / <c>Destructible_Break</c> with <c>DestructibleType</c>).
    /// - Enemies (<see cref="EnemyCharacter"/>, <see cref="SpecterAIController"/>, non-player <see cref="CharacterBase"/>)
    ///   use unified <c>Enemy_Damage_Taken</c> / <c>Enemy_Damage_Immune</c> / <c>Enemy_Death</c> with <c>EnemyType</c>.
    /// </summary>
    public static bool ShouldSuppressWeaponImpactAudio(Transform target)
    {
        if (target == null)
        {
            return false;
        }

        if (target.GetComponent<BreakableObject>() != null ||
            target.GetComponentInParent<BreakableObject>() != null ||
            target.GetComponent<NetworkBreakableFloor>() != null ||
            target.GetComponentInParent<NetworkBreakableFloor>() != null)
        {
            return true;
        }

        if (target.GetComponent<EnemyCharacter>() != null ||
            target.GetComponentInParent<EnemyCharacter>() != null ||
            target.GetComponent<SpecterAIController>() != null ||
            target.GetComponentInParent<SpecterAIController>() != null)
        {
            return true;
        }

        CharacterBase character = target.GetComponent<CharacterBase>() ?? target.GetComponentInParent<CharacterBase>();
        return character != null && character is not PlayerCharacter;
    }

    /// <summary>
    /// Checks for an indestructible world obstacle in front of a melee swing (ignoring players,
    /// enemies, and destructibles under Option B) and resolves its <see cref="AudioSurface"/>.
    /// </summary>
    public static bool TryResolveIndestructibleObstacle(
        Vector2 origin,
        Vector2 direction,
        float checkRadius,
        LayerMask obstacleLayers,
        out Vector2 contactPoint,
        out AudioSurface surface)
    {
        contactPoint = origin;
        surface = AudioSurface.Wall;

        Vector2 checkCenter = origin + direction * (checkRadius * 0.7f);
        ContactFilter2D filter = obstacleLayers.value != 0
            ? new ContactFilter2D { useLayerMask = true, layerMask = obstacleLayers, useTriggers = false }
            : new ContactFilter2D { useTriggers = false };

        int count = Physics2D.OverlapCircle(checkCenter, checkRadius, filter, s_overlapBuffer);
        try
        {
            for (int i = 0; i < count; i++)
            {
                Collider2D col = s_overlapBuffer[i];
                if (col == null)
                {
                    continue;
                }

                Transform colTransform = col.transform;
                if (ShouldSuppressWeaponImpactAudio(colTransform) ||
                    colTransform.GetComponent<PlayerCharacter>() != null ||
                    colTransform.GetComponentInParent<PlayerCharacter>() != null)
                {
                    continue;
                }

                contactPoint = col.ClosestPoint(origin);
                AudioProperties props = col.GetComponent<AudioProperties>() ?? col.GetComponentInParent<AudioProperties>();
                surface = props != null ? props.audioSurface : AudioSurface.Wall;
                return true;
            }
        }
        finally
        {
            Array.Clear(s_overlapBuffer, 0, count);
        }

        return false;
    }

    public static AudioSurface ResolveTargetSurface(
        Transform target,
        Vector2 incomingDirection,
        AudioSurface fallback = AudioSurface.Cloth)
    {
        if (target == null)
        {
            return fallback;
        }

        if (IsBlockingWithShield(target, incomingDirection))
        {
            return AudioSurface.Shield;
        }

        AudioProperties explicitSurface = FindAudioProperties(target);
        if (explicitSurface != null)
        {
            return explicitSurface.audioSurface;
        }

        IEquipmentVisualSource equipment = target.GetComponent<IEquipmentVisualSource>()
            ?? target.GetComponentInParent<IEquipmentVisualSource>();
        if (equipment != null)
        {
            return ResolveEquippedArmorSurface(equipment, AudioSurface.Cloth);
        }

        return target.GetComponent<PlayerCharacter>() != null || target.GetComponentInParent<PlayerCharacter>() != null
            ? AudioSurface.Cloth
            : fallback;
    }

    public static AudioSurface ResolveEquippedArmorSurface(
        IEquipmentVisualSource equipment,
        AudioSurface fallback = AudioSurface.Cloth)
    {
        if (equipment == null)
        {
            return fallback;
        }

        for (int i = 0; i < ArmorLookupOrder.Length; i++)
        {
            if (equipment.TryGetSlotDefinition(ArmorLookupOrder[i], out LootDefinition definition) &&
                definition != null &&
                definition.ArmorDefinition != null)
            {
                return definition.ArmorDefinition.MaterialSurface;
            }
        }

        return fallback;
    }

    public static AudioSurface ResolveSlotArmorSurface(
        IEquipmentVisualSource equipment,
        EquipmentSlot slot,
        AudioSurface fallback = AudioSurface.Cloth)
    {
        if (equipment != null &&
            equipment.TryGetSlotDefinition(slot, out LootDefinition definition) &&
            definition != null &&
            definition.ArmorDefinition != null)
        {
            return definition.ArmorDefinition.MaterialSurface;
        }

        return fallback;
    }

    public static AudioSurface ResolveGeometrySurface(
        Vector2 worldPoint,
        int layerMask = 0,
        AudioSurface fallback = AudioSurface.Wall)
    {
        ContactFilter2D filter = layerMask != 0
            ? new ContactFilter2D { useLayerMask = true, layerMask = layerMask, useTriggers = true }
            : ContactFilter2D.noFilter;

        int count = Physics2D.OverlapCircle(worldPoint, GeometryQueryRadius, filter, s_overlapBuffer);
        try
        {
            for (int i = 0; i < count; i++)
            {
                Collider2D col = s_overlapBuffer[i];
                if (col == null)
                {
                    continue;
                }

                AudioProperties props = col.GetComponent<AudioProperties>() ?? col.GetComponentInParent<AudioProperties>();
                if (props != null)
                {
                    return props.audioSurface;
                }
            }
        }
        finally
        {
            Array.Clear(s_overlapBuffer, 0, count);
        }

        if (GroundAudioSurfaceProvider.TryResolveAt(worldPoint, out AudioSurface groundSurface))
        {
            return groundSurface;
        }

        return fallback;
    }

    public static AudioSurface ResolveGroundSurface(
        Vector2 worldPoint,
        AudioSurface fallback = AudioSurface.Stone)
    {
        if (GroundAudioSurfaceProvider.TryResolveAt(worldPoint, out AudioSurface tileSurface))
        {
            return tileSurface;
        }

        int count = Physics2D.OverlapPoint(worldPoint, ContactFilter2D.noFilter, s_overlapBuffer);
        try
        {
            for (int i = 0; i < count; i++)
            {
                Collider2D col = s_overlapBuffer[i];
                if (col == null)
                {
                    continue;
                }

                AudioProperties props = col.GetComponent<AudioProperties>() ?? col.GetComponentInParent<AudioProperties>();
                if (props != null)
                {
                    return props.audioSurface;
                }
            }
        }
        finally
        {
            Array.Clear(s_overlapBuffer, 0, count);
        }

        return fallback;
    }

    public static bool IsBlockingWithShield(Transform target, Vector2 incomingDirection)
    {
        PlayerShieldDefenseNetworkController defense = target.GetComponent<PlayerShieldDefenseNetworkController>()
            ?? target.GetComponentInParent<PlayerShieldDefenseNetworkController>();
        if (defense == null || defense.Object == null || !defense.Object.IsValid || !defense.IsDefending)
        {
            return false;
        }

        PlayerWeaponEquipmentNetworkController equipment = target.GetComponent<PlayerWeaponEquipmentNetworkController>()
            ?? target.GetComponentInParent<PlayerWeaponEquipmentNetworkController>();
        IMovementState movement = target.GetComponent<IMovementState>()
            ?? target.GetComponentInParent<IMovementState>();
        if (equipment == null || movement == null || !equipment.TryGetActiveShieldDefinition(out ShieldDefinition shield))
        {
            return false;
        }

        return ShieldDefenseMath.TryMitigate(
            1f,
            shield.DamageReduction,
            shield.DefensiveConeDegrees,
            movement.FacingDirection,
            incomingDirection,
            out _);
    }

    private static AudioProperties FindAudioProperties(Transform target) =>
        target.GetComponent<AudioProperties>()
        ?? target.GetComponentInParent<AudioProperties>()
        ?? target.GetComponentInChildren<AudioProperties>(true);
}
