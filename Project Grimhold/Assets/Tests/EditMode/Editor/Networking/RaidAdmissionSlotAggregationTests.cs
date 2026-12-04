#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

public sealed class RaidAdmissionSlotAggregationTests
{
    [Test]
    public void DuplicateSlotReservation_CreatesOneAggregateAdmissionEntry()
    {
        RaidCode.TryParse("123456", out var code);
        var bone = new LootId("RES_WITHERED_BONE");
        var sword = new LootId("rapier");
        var reservation = new PendingLoadoutReservation("reservation", new[]
        {
            new StashItem(bone, 3, 7), new StashItem(bone, 2, 1)
        }, new PreparedEquipmentLoadout(sword, default));
        Assert.That(RaidAdmissionData.TryCreate(code, new ProfileId("49494949494949494949494949494949"),
            reservation, ProgressionBalanceDefaults.InitialCharacterAttributeState, 1, 0, 0, out var data), Is.True);
        Assert.That(data.ReservedLoadout.Count, Is.EqualTo(2));
        Assert.That(data.ReservedLoadout[0].LootId, Is.EqualTo(bone));
        Assert.That(data.ReservedLoadout[0].Amount, Is.EqualTo(5));
        Assert.That(reservation.Items.Count, Is.EqualTo(2), "Admission must not merge the durable reservation.");
    }

    [TestCase(5, true)]
    [TestCase(4, false)]
    public void ConfirmationComparison_AggregatesSplitStacks_RejectsRealQuantityMismatch(int actual, bool matches)
    {
        var bone = new LootId("RES_WITHERED_BONE");
        Assert.That(RaidAdmissionLoadoutMatcherTests.MatchesInventory(
            new[] { new StashItem(bone, 3, 7), new StashItem(bone, 2, 1) },
            new[] { new LootEntry(bone, actual) }), Is.EqualTo(matches));
    }

    [Test]
    public void ConfirmationComparison_PreservesEquipmentUnitOwnership()
    {
        var sword = new LootId("arming_sword");
        Assert.That(RaidAdmissionLoadoutMatcherTests.MatchesInventory(
            new[] { new StashItem(sword, 1, 0, new EquipmentInstance(null, default(WeaponInstanceModifiers))) },
            new[] { new LootEntry(sword, 1) }), Is.True,
            "Runtime inventory aggregates equipment quantities without the admission unit marker.");
    }

    [Test]
    public void AdmissionAggregate_OverflowRejected()
    {
        Assert.That(ProfileInventoryRules.TryAggregate(new[]
        {
            new StashItem(new LootId("RES_WITHERED_BONE"), int.MaxValue, 0), new StashItem(new LootId("RES_WITHERED_BONE"), 1, 2)
        }, out _), Is.False);
    }
}
#endif
