using System.Collections.Generic;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

public class ProfileInventoryRulesTests
{
    private static readonly LootId Potion = new LootId("healthpotion");
    private static readonly LootId Bone = new LootId("RES_WITHERED_BONE");

    [Test]
    public void TryMerge_StacksExistingLootAndPlacesNewLootInLowestFreeSlot()
    {
        var items = new List<StashItem> { new StashItem(Potion, 2, 0) };
        Assert.That(ProfileInventoryRules.TryMerge(items, new[] { new StashItem(Potion, 3), new StashItem(Bone, 1) }), Is.True);
        Assert.That(items, Is.EqualTo(new[] { new StashItem(Potion, 5, 0), new StashItem(Bone, 1, 1) }));
    }

    [Test]
    public void TryMerge_RejectsStackOverflow()
    {
        var items = new List<StashItem> { new StashItem(Potion, int.MaxValue, 0) };
        Assert.That(ProfileInventoryRules.TryMerge(items, new[] { new StashItem(Potion, 1) }), Is.False);
        Assert.That(items, Is.EqualTo(new[] { new StashItem(Potion, int.MaxValue, 0) }));
    }

    [Test]
    public void TryRemove_FreesTheSlotOnlyWhenNoUnitsRemain()
    {
        var items = new List<StashItem> { new StashItem(Potion, 3, 0), new StashItem(Bone, 1, 1) };
        Assert.That(ProfileInventoryRules.TryRemove(items, Potion, 2), Is.True);
        Assert.That(ProfileInventoryRules.TryRemove(items, Bone, 1), Is.True);
        Assert.That(ProfileInventoryRules.TryRemove(items, Potion, 2), Is.False);
        Assert.That(items, Is.EqualTo(new[] { new StashItem(Potion, 1, 0) }));
    }

    [Test]
    public void ExceedsCapacity_CountsOnlyNewSlots()
    {
        var items = new List<StashItem> { new StashItem(Potion, 1, 0) };
        Assert.That(ProfileInventoryRules.ExceedsCapacity(items, new[] { new StashItem(Potion, 99) }, 1), Is.False);
        Assert.That(ProfileInventoryRules.ExceedsCapacity(items, new[] { new StashItem(Bone, 1) }, 1), Is.True);
        Assert.That(ProfileInventoryRules.ExceedsCapacity(items, new[] { new StashItem(Bone, 1) }, 2), Is.False);
    }

    // US-102 (GD 07 §6): stackable units merge whatever their provenance; the per-unit history survives as ordered lots.
    private static LootTraceabilityLot Lot(int amount, string origin, string expeditionId) =>
        new(amount, LootTraceability.LegacyFromV7(origin, expeditionId));

    [Test]
    public void TryMerge_WhenLootHasDifferentProvenance_MergesAndKeepsOneOrderedLotPerProvenance()
    {
        var items = new List<StashItem>
        {
            new StashItem(Potion, 2, 0, null, "exp-1", "Dungeon")
        };

        var incoming = new[]
        {
            new StashItem(Potion, 3, -1, null, "exp-1", "Dungeon"),
            new StashItem(Potion, 1, -1, null, "exp-2", "Dungeon"),
            new StashItem(Potion, 4, -1, null, string.Empty, "Town")
        };

        Assert.That(ProfileInventoryRules.TryMerge(items, incoming), Is.True);
        Assert.That(items, Has.Count.EqualTo(1));
        Assert.That(items[0].Amount, Is.EqualTo(10));
        Assert.That(items[0].Slot, Is.Zero);
        Assert.That(items[0].TraceabilityLots, Is.EqualTo(new[]
        {
            Lot(5, "Dungeon", "exp-1"), Lot(1, "Dungeon", "exp-2"), Lot(4, "Town", string.Empty)
        }));
    }

    [Test]
    public void TryMove_WhenTargetHasSameLootIdButDifferentExpedition_MergesTargetLotsFirst()
    {
        var items = new List<StashItem>
        {
            new StashItem(Potion, 2, 0, null, "exp-1", "Dungeon"),
            new StashItem(Potion, 3, 1, null, "exp-2", "Dungeon")
        };

        Assert.That(ProfileInventoryRules.TryMove(items, 0, items, 1, Potion, 10, 10), Is.True);
        Assert.That(items, Has.Count.EqualTo(1));
        Assert.That(items[0].Amount, Is.EqualTo(5));
        Assert.That(items[0].Slot, Is.EqualTo(1));
        Assert.That(items[0].TraceabilityLots, Is.EqualTo(new[]
        {
            Lot(3, "Dungeon", "exp-2"), Lot(2, "Dungeon", "exp-1")
        }));
    }

    [Test]
    public void ExceedsCapacity_WhenSameLootIdHasDifferentProvenance_NeedsNoNewSlot()
    {
        var items = new List<StashItem>
        {
            new StashItem(Potion, 1, 0, null, "exp-1", "Dungeon")
        };

        Assert.That(ProfileInventoryRules.ExceedsCapacity(items, new[] { new StashItem(Potion, 5, -1, null, "exp-1", "Dungeon") }, 1), Is.False);
        Assert.That(ProfileInventoryRules.ExceedsCapacity(items, new[] { new StashItem(Potion, 1, -1, null, "exp-2", "Dungeon") }, 1), Is.False);
        Assert.That(ProfileInventoryRules.ExceedsCapacity(items, new[] { new StashItem(Bone, 1, -1, null, "exp-1", "Dungeon") }, 1), Is.True);
    }
}
