using UnityEngine;

public enum DeployableInstallRejectReason : byte
{
    None = 0,
    InvalidConnectionType = 1,
    OpeningNotOpen = 2,
    AlreadyInstalled = 3,
    InstallationAlreadyInProgress = 4,
    MustInstallFromUpperCota = 5,
    SpanExceedsDeviceLimit = 6,
    ActorCannotInstall = 7,
    MissingRequiredItem = 8
}

/// <summary>
/// Pure installation, consumption, concurrency and exclusive-occupancy rules for Portable Ladder
/// and Rope (Doc 24 §3, §3.2, §7, §11, CA-06, CA-12, TASK-356).
/// </summary>
public static class DeployableConnectionRules
{
    public const int PortableLadderMaxSpan = 1;
    public const int RopeMaxSpan = 2;

    public static int GetMaxSpanCotas(ElevationConnectionType type)
    {
        return type switch
        {
            ElevationConnectionType.PortableLadder => PortableLadderMaxSpan,
            ElevationConnectionType.Rope => RopeMaxSpan,
            _ => 0
        };
    }

    public static float GetInstallDurationSeconds(ElevationConnectionType type, ElevationConfig config = null)
    {
        return type switch
        {
            ElevationConnectionType.PortableLadder => config != null ? config.PortableLadderInstallSeconds : 2.0f,
            ElevationConnectionType.Rope => config != null ? config.RopeInstallSeconds : 1.5f,
            _ => 0f
        };
    }

    public static int ComputeInstallDurationTicks(ElevationConnectionType type, float deltaTime, ElevationConfig config = null)
    {
        float seconds = GetInstallDurationSeconds(type, config);
        float dt = deltaTime > 0f ? deltaTime : (1f / 60f);
        return Mathf.Max(1, Mathf.CeilToInt(seconds / dt));
    }

    /// <summary>
    /// Validates whether an actor can begin installing a Portable Ladder or Rope on an opening.
    /// Enforces: open aperture, no existing connection, no concurrent installation in progress,
    /// actor on upper cota, span within device limit (1 for ladder, 1..2 for rope), actor alive/not Downed,
    /// and actor carries at least 1 unit of the item (item is NOT consumed yet).
    /// </summary>
    public static DeployableInstallRejectReason ValidateInstallStart(
        ElevationConnectionType requestedType,
        bool openingIsOpen,
        ElevationConnectionType installedType,
        int activeInstallerEntityId,
        byte openingFloor,
        ElevationBand openingUpperBand,
        ElevationBand openingLowerBand,
        in SpatialIdentity actorIdentity,
        bool actorAlive,
        bool actorDowned,
        VerticalMovementState actorVerticalState,
        bool actorHasRequiredItem)
    {
        int maxSpan = GetMaxSpanCotas(requestedType);
        if (maxSpan <= 0)
        {
            return DeployableInstallRejectReason.InvalidConnectionType;
        }

        if (!openingIsOpen)
        {
            return DeployableInstallRejectReason.OpeningNotOpen;
        }

        if (installedType != ElevationConnectionType.None)
        {
            return DeployableInstallRejectReason.AlreadyInstalled;
        }

        if (activeInstallerEntityId != 0)
        {
            return DeployableInstallRejectReason.InstallationAlreadyInProgress;
        }

        if (!actorAlive || actorDowned || actorVerticalState != VerticalMovementState.Grounded)
        {
            return DeployableInstallRejectReason.ActorCannotInstall;
        }

        if (actorIdentity.FloorIndex != openingFloor || actorIdentity.EffectiveBand != openingUpperBand)
        {
            return DeployableInstallRejectReason.MustInstallFromUpperCota;
        }

        int span = (int)openingUpperBand - (int)openingLowerBand;
        if (span < 1 || span > maxSpan)
        {
            return DeployableInstallRejectReason.SpanExceedsDeviceLimit;
        }

        if (!actorHasRequiredItem)
        {
            return DeployableInstallRejectReason.MissingRequiredItem;
        }

        return DeployableInstallRejectReason.None;
    }

    /// <summary>
    /// Evaluates exclusive single-entity occupancy (Doc 24 §3.2, CA-06).
    /// Any alive, non-Downed Grounded player on either the upper or lower anchor may enter when unoccupied.
    /// </summary>
    public static bool CanEnterConnection(
        ElevationConnectionType installedType,
        int currentOccupantEntityId,
        byte connectionFloor,
        ElevationBand upperBand,
        ElevationBand lowerBand,
        in SpatialIdentity actorIdentity,
        bool actorAlive,
        bool actorDowned,
        VerticalMovementState actorVerticalState,
        out bool startingAtTop)
    {
        startingAtTop = false;
        if (installedType != ElevationConnectionType.PortableLadder && installedType != ElevationConnectionType.Rope)
        {
            return false;
        }

        if (currentOccupantEntityId != 0)
        {
            return false;
        }

        if (!actorAlive || actorDowned || actorVerticalState != VerticalMovementState.Grounded)
        {
            return false;
        }

        if (actorIdentity.FloorIndex != connectionFloor)
        {
            return false;
        }

        if (actorIdentity.EffectiveBand == upperBand)
        {
            startingAtTop = true;
            return true;
        }

        if (actorIdentity.EffectiveBand == lowerBand)
        {
            startingAtTop = false;
            return true;
        }

        return false;
    }
}
