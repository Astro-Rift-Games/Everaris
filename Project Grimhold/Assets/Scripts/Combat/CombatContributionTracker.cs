using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// State-Authority-owned tracker for combat contributions.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed class CombatContributionTracker : NetworkBehaviour, ICombatContributionTracker
{
    [SerializeField, Min(0f), Tooltip("Duration in seconds that a contribution remains valid for assist credit.")]
    private float _assistWindowSeconds = 10f;

    [Networked, Capacity(RaidSessionRules.MaxParticipants)]
    private NetworkArray<int> _contributionTicks { get; }

    // Three bits per participant (16 x 3 = 48): one word instead of a word per participant.
    [Networked]
    private long ContributionKindBits { get; set; }

    private const int KindBitsPerSlot = 3;
    private const long KindSlotMask = 0b111;

    private int _assistWindowTicks;
    public int AssistWindowTicks => _assistWindowTicks;
    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _isRegistered;

    public new EntityId Id => Object != null && Object.IsValid
        ? new EntityId(unchecked((int)Object.Id.Raw))
        : default;

    public override void Spawned()
    {
        _assistWindowTicks = Mathf.CeilToInt(_assistWindowSeconds / Runner.DeltaTime);

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            for (int i = 0; i < RaidSessionRules.MaxParticipants; i++)
            {
                _contributionTicks.Set(i, 0);
            }

            ContributionKindBits = 0;
        }

        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        if (_registry == null)
        {
            Debug.LogError($"{nameof(CombatContributionTracker)} requires a runner registry.", this);
            return;
        }

        _registeredId = Id;
        _isRegistered = _registry.TryRegisterCombatContributionTracker(_registeredId, this);
        if (!_isRegistered)
        {
            Debug.LogError(
                $"{nameof(CombatContributionTracker)} could not register entity {_registeredId}.",
                this);
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        UnregisterTracker();
    }

    public void TryRecordContribution(RaidParticipantId contributor, int simulationTick,
        CombatContributionKind kind = CombatContributionKind.Damage)
    {
        if (!HasStateAuthority || !contributor.IsValid || !IsRecordableKind(kind))
        {
            return;
        }

        int index = contributor.Value - 1;
        _contributionTicks.Set(index, simulationTick);
        ContributionKindBits = WriteKind(ContributionKindBits, index, kind);
    }

    public void GetValidContributors(int currentTick, HashSet<RaidParticipantId> contributors)
    {
        if (!HasStateAuthority)
        {
            return;
        }

        for (int i = 0; i < RaidSessionRules.MaxParticipants; i++)
        {
            int tick = _contributionTicks.Get(i);
            int elapsedTicks = currentTick - tick;
            if (tick > 0 && elapsedTicks >= 0 && elapsedTicks <= _assistWindowTicks)
            {
                if (RaidParticipantId.TryCreate(i + 1, out RaidParticipantId id))
                {
                    contributors.Add(id);
                }
            }
        }
    }

    public bool TryGetLatestContribution(RaidParticipantId contributor, out int simulationTick, out CombatContributionKind kind)
    {
        simulationTick = 0;
        kind = CombatContributionKind.None;
        if (Object == null || !Object.IsValid || !contributor.IsValid) return false;
        simulationTick = _contributionTicks.Get(contributor.Value - 1);
        kind = ReadKind(ContributionKindBits, contributor.Value - 1);
        return simulationTick > 0 && kind != CombatContributionKind.None;
    }

    /// <summary>Every effective kind is recordable; None is only the empty-slot sentinel.</summary>
    internal static bool IsRecordableKind(CombatContributionKind kind) =>
        kind >= CombatContributionKind.Damage && kind <= CombatContributionKind.Purification;

    internal static long WriteKind(long bits, int index, CombatContributionKind kind)
    {
        int shift = index * KindBitsPerSlot;
        return (bits & ~(KindSlotMask << shift)) | (((long)kind & KindSlotMask) << shift);
    }

    internal static CombatContributionKind ReadKind(long bits, int index) =>
        (CombatContributionKind)((bits >> (index * KindBitsPerSlot)) & KindSlotMask);

    private void UnregisterTracker()
    {
        if (!_isRegistered)
        {
            return;
        }

        _registry?.TryUnregisterCombatContributionTracker(_registeredId, this);
        _registeredId = default;
        _isRegistered = false;
    }

    private void OnDestroy()
    {
        UnregisterTracker();
    }
}
