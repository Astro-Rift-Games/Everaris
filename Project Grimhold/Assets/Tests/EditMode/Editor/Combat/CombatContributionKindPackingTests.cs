using NUnit.Framework;

/// <summary>
/// TASK-323: every contribution kind must survive the per-participant packing used by the replicated
/// contribution and support-received state, without disturbing the neighbouring slots.
/// </summary>
public sealed class CombatContributionKindPackingTests
{
    private static readonly CombatContributionKind[] AllKinds =
    {
        CombatContributionKind.Damage,
        CombatContributionKind.Healing,
        CombatContributionKind.Empower,
        CombatContributionKind.CrowdControl,
        CombatContributionKind.Debuff,
        CombatContributionKind.Purification
    };

    [Test]
    public void EveryKind_RoundTripsInEveryParticipantSlot()
    {
        foreach (CombatContributionKind kind in AllKinds)
        {
            for (int slot = 0; slot < RaidSessionRules.MaxParticipants; slot++)
            {
                var bits = CombatContributionTracker.WriteKind(default, slot, kind);

                Assert.That(CombatContributionTracker.ReadKind(bits, slot), Is.EqualTo(kind),
                    $"Kind {kind} in slot {slot} must read back unchanged.");
            }
        }
    }

    [Test]
    public void WritingOneSlot_LeavesEveryOtherSlotUnchanged()
    {
        var bits = CombatContributionTracker.WriteKind(default, 0, CombatContributionKind.None);
        for (int slot = 0; slot < RaidSessionRules.MaxParticipants; slot++)
        {
            bits = CombatContributionTracker.WriteKind(bits, slot, AllKinds[slot % AllKinds.Length]);
        }

        bits = CombatContributionTracker.WriteKind(bits, 7, CombatContributionKind.Purification);
        bits = CombatContributionTracker.WriteKind(bits, 7, CombatContributionKind.Damage);

        for (int slot = 0; slot < RaidSessionRules.MaxParticipants; slot++)
        {
            CombatContributionKind expected = slot == 7 ? CombatContributionKind.Damage : AllKinds[slot % AllKinds.Length];
            Assert.That(CombatContributionTracker.ReadKind(bits, slot), Is.EqualTo(expected),
                $"Slot {slot} must keep its own kind.");
        }
    }

    [Test]
    public void EmptyBits_ReadAsNoneInEverySlot()
    {
        for (int slot = 0; slot < RaidSessionRules.MaxParticipants; slot++)
        {
            Assert.That(CombatContributionTracker.ReadKind(default, slot), Is.EqualTo(CombatContributionKind.None));
        }
    }
}
