using Fusion;
using UnityEngine;

/// <summary>
/// State-Authority-owned ledger for tracking mission contributions during a raid.
/// Events are replicated to the Input Authority via RPC, who evaluates them locally 
/// against the MissionProgressEngine and commits them to the LocalProfileStore.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkRaidParticipant))]
public sealed class PlayerMissionContributionLedger : NetworkBehaviour
{
    private NetworkRaidParticipant _participant;

    private void Awake()
    {
        _participant = GetComponent<NetworkRaidParticipant>();
    }

    /// <summary>
    /// Called by the State Authority (e.g. DamageResolver) when a valid contribution event occurs.
    /// </summary>
    public void RecordContribution(
        ObjectiveFamily family,
        int amount,
        string targetId,
        string zoneId,
        bool isCompanionContribution = false,
        string eventId = null,
        ElevationBand? elevationBand = null,
        DungeonPressurePhase? pressurePhase = null,
        string uniqueKey = null)
    {
        if (!HasStateAuthority) return;

        if (string.IsNullOrEmpty(eventId))
        {
            eventId = System.Guid.NewGuid().ToString("N");
        }

        int packedMeta = PackMeta(isCompanionContribution, elevationBand, pressurePhase);
        Rpc_ReplicateContribution(
            (int)family,
            amount,
            packedMeta,
            targetId ?? string.Empty,
            zoneId ?? string.Empty,
            eventId,
            uniqueKey ?? string.Empty);
    }

    private static int PackMeta(
        bool isCompanion,
        ElevationBand? elevationBand,
        DungeonPressurePhase? pressurePhase)
    {
        int meta = isCompanion ? 1 : 0;
        if (elevationBand.HasValue)
        {
            meta |= 1 << 1;
            meta |= ((byte)(sbyte)elevationBand.Value) << 2;
        }
        if (pressurePhase.HasValue)
        {
            meta |= 1 << 10;
            meta |= ((byte)pressurePhase.Value) << 11;
        }
        return meta;
    }

    private static void UnpackMeta(
        int packedMeta,
        out bool isCompanion,
        out ElevationBand? elevationBand,
        out DungeonPressurePhase? pressurePhase)
    {
        isCompanion = (packedMeta & 1) != 0;
        bool hasElevationBand = (packedMeta & (1 << 1)) != 0;
        elevationBand = hasElevationBand
            ? ElevationMath.ClampBand((sbyte)((packedMeta >> 2) & 0xFF))
            : (ElevationBand?)null;
        bool hasPressurePhase = (packedMeta & (1 << 10)) != 0;
        pressurePhase = hasPressurePhase
            ? (DungeonPressurePhase)((packedMeta >> 11) & 0xFF)
            : (DungeonPressurePhase?)null;
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void Rpc_ReplicateContribution(
        int familyInt,
        int amount,
        int packedMeta,
        string targetId,
        string zoneId,
        string eventId,
        string uniqueKey)
    {
        if (_participant == null || string.IsNullOrEmpty(_participant.ProfileId.Value)) return;

        var profileId = new ProfileId(_participant.ProfileId.Value);
        UnpackMeta(packedMeta, out bool isCompanion, out ElevationBand? resolvedBand, out DungeonPressurePhase? resolvedPhase);

        var ev = new MissionContributionEvent(
            (ObjectiveFamily)familyInt,
            amount,
            profileId,
            targetId ?? string.Empty,
            zoneId ?? string.Empty,
            isCompanion,
            eventId ?? string.Empty,
            resolvedBand,
            resolvedPhase,
            uniqueKey ?? string.Empty);

        var context = FindAnyObjectByType<ApplicationStashContext>();
        if (context != null && context.Store != null && context.Store.ProfileId == profileId)
        {
            context.Store.TryApplyMissionProgress(ev);
            TownMissionProgressReporter.TrySyncContributionRemote(ev, context.Store);
        }
    }

    /// <summary>
    /// Called by the State Authority whenever a player's Raid inventory changes for an item,
    /// synchronizing dynamic Dungeon-origin resource possession on the owning Input Authority.
    /// </summary>
    public void SyncRaidResourcePossession(string lootId, int currentDungeonAmount, int sameExpeditionAmount)
    {
        if (!HasStateAuthority || string.IsNullOrEmpty(lootId)) return;

        Rpc_SyncRaidResourcePossession(lootId, currentDungeonAmount, sameExpeditionAmount);
    }

    /// <summary>
    /// Resolves the participant ledger and current Dungeon-origin inventory amount for a player component
    /// and replicates the updated possession count to the owning client.
    /// </summary>
    public static void NotifyPlayerRaidResourcePossession(Component playerComponent, LootId lootId)
    {
        if (playerComponent == null || !lootId.IsValid) return;

        var receiver = playerComponent.GetComponent<PlayerLootReceiver>();
        if (receiver == null) return;

        if (!playerComponent.TryGetComponent(out RaidAvatarParticipantLink link) ||
            !link.TryResolveParticipant(out NetworkRaidParticipant participant) ||
            participant == null || !participant.HasStateAuthority)
        {
            return;
        }

        var ledger = participant.GetComponent<PlayerMissionContributionLedger>();
        if (ledger == null) return;

        // CON_E_005 counts Dungeon units of any expedition (Raid Dungeon plus carried-in Dungeon units); CON_E_006 the most of one.
        receiver.TryGetRaidDungeonPossession(lootId, out int anyExpedition, out int sameExpedition);
        ledger.SyncRaidResourcePossession(lootId.Value, anyExpedition, sameExpedition);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
    private void Rpc_SyncRaidResourcePossession(NetworkString<_32> lootId, int currentDungeonAmount, int sameExpeditionAmount)
    {
        if (_participant == null || string.IsNullOrEmpty(_participant.ProfileId.Value)) return;

        var profileId = new ProfileId(_participant.ProfileId.Value);
        var context = FindAnyObjectByType<ApplicationStashContext>();
        if (context != null && context.Store != null && context.Store.ProfileId == profileId)
        {
            context.Store.TrySyncRaidResourcePossession(lootId.Value, currentDungeonAmount, sameExpeditionAmount);
        }
    }
}
