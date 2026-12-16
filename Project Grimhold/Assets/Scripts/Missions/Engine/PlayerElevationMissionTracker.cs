using Fusion;
using UnityEngine;

/// <summary>
/// Tracks discrete elevation band visits on State Authority during a raid and emits
/// personal <see cref="ObjectiveFamily.Exploracion"/> mission events for newly entered cotas
/// (e.g., cota -1 / Fosa for CON_D_002 and CON_C_001).
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(EntityElevationNetworkController))]
public sealed class PlayerElevationMissionTracker : NetworkBehaviour
{
    private EntityElevationNetworkController _elevation;
    private RaidAvatarParticipantLink _participantLink;
    private byte _visitedBandMask;

    private void Awake()
    {
        _elevation = GetComponent<EntityElevationNetworkController>();
        _participantLink = GetComponent<RaidAvatarParticipantLink>();
    }

    public override void Spawned()
    {
        _visitedBandMask = 0;
        if (HasStateAuthority)
        {
            TryRecordCurrentBand();
        }
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority)
        {
            return;
        }

        TryRecordCurrentBand();
    }

    internal static int BandMaskBit(ElevationBand band) => band switch
    {
        ElevationBand.Lower => 1 << 0,
        ElevationBand.Base => 1 << 1,
        ElevationBand.Upper => 1 << 2,
        _ => 0
    };

    private void TryRecordCurrentBand()
    {
        if (_elevation == null || _elevation.VerticalState != VerticalMovementState.Grounded)
        {
            return;
        }

        ElevationBand band = _elevation.EffectiveBand;
        int bit = BandMaskBit(band);
        if (bit == 0 || (_visitedBandMask & bit) != 0)
        {
            return;
        }

        if (_participantLink == null ||
            !_participantLink.TryResolveParticipant(out NetworkRaidParticipant participant) ||
            participant == null)
        {
            return;
        }

        PlayerMissionContributionLedger ledger = participant.GetComponent<PlayerMissionContributionLedger>();
        if (ledger == null)
        {
            return;
        }

        _visitedBandMask |= (byte)bit;
        string zoneId = RaidZoneTrigger.TryResolveZoneIdAt(transform.position, out string resolvedZone)
            ? resolvedZone
            : string.Empty;

        ledger.RecordContribution(
            ObjectiveFamily.Exploracion,
            1,
            null,
            zoneId,
            isCompanionContribution: false,
            elevationBand: band);
    }
}
