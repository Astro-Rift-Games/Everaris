#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// Retirement of the item "bone" (replaced by RES_WITHERED_BONE): a local profile that still stores it loads
/// with exactly those stacks deleted, never converted, and everything else intact. See
/// LocalPlayerPersistenceArchitecture.md, "Retired loot ids".
/// </summary>
public sealed class RetiredLootIdsProfileTests
{
    private static readonly ProfileId Profile = new("49494949494949494949494949494949");
    private static readonly LootId Bone = new("bone");
    private static readonly LootId Withered = new("RES_WITHERED_BONE");
    private static readonly LootId Potion = new("CON_HEALTH_POTION");

    private LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private static (string Id, int Amount)[] Summary(System.Collections.Generic.IEnumerable<StashItem> items) =>
        items.Select(item => (item.LootId.Value, item.Amount)).ToArray();

    private static LocalProfileSnapshot SnapshotWithBoneEverywhere()
    {
        var snapshot = new LocalProfileSnapshot
        {
            ProfileId = Profile,
            InventorySchemaVersion = 2,
            Currency = 321,
            GuildReputation = 7,
            Level = 3,
            CurrentExperience = 40
        };
        snapshot.Stash.AddRange(new[] { new StashItem(Bone, 3, 0), new StashItem(Withered, 4, 2), new StashItem(Bone, 2, 5) });
        snapshot.Loadout.AddRange(new[] { new StashItem(Potion, 2, 3), new StashItem(Bone, 1, 4) });
        snapshot.PendingReservation = new PendingLoadoutReservation("reserved",
            new[] { new StashItem(Bone, 6, 0), new StashItem(Withered, 1, 1) },
            new PreparedEquipmentLoadout(new LootId("rapier"), default)); // a reservation always carries a prepared weapon
        snapshot.PendingExtractionCommit = new PendingExtractionCommit(
            new ExtractionReceipt("raid-retired", Profile, 1),
            new[] { new StashItem(Bone, 5), new StashItem(Withered, 2) },
            default, 150, 2);
        snapshot.QuickSlots = QuickSlotBindings.Empty.With(0, Bone).With(2, Potion);
        return snapshot;
    }

    private static readonly string[] RemovedElementalIds =
    {
        "GEM_FIRE_FRAGMENT", "GEM_FIRE_SHARD", "GEM_FIRE_PERFECT", "GEM_ICE_FRAGMENT", "GEM_ICE_SHARD", "GEM_ICE_PERFECT",
        "GEM_LIGHTNING_FRAGMENT", "GEM_LIGHTNING_SHARD", "GEM_LIGHTNING_PERFECT", "GEM_TOXIC_FRAGMENT", "GEM_TOXIC_SHARD", "GEM_TOXIC_PERFECT"
    };

    [Test]
    public void RetiredIds_NameBoneAndTheTwelveRemovedElementalSizes_WithExactMatching()
    {
        Assert.That(RetiredLootIds.Ids, Is.EquivalentTo(new[] { "bone" }.Concat(RemovedElementalIds)));
        foreach (string id in RemovedElementalIds) Assert.That(RetiredLootIds.IsRetired(id), Is.True, id);
        foreach (string kept in new[] { "GEM_FIRE_GEM", "GEM_ICE_GEM", "GEM_LIGHTNING_GEM", "GEM_TOXIC_GEM", "GEM_SWIFTNESS_SHARD", "gem_fire_shard" })
            Assert.That(RetiredLootIds.IsRetired(kept), Is.False, kept);
        Assert.That(RetiredLootIds.IsRetired("bone"), Is.True);
        Assert.That(RetiredLootIds.IsRetired("Bone"), Is.False);
        Assert.That(RetiredLootIds.IsRetired(" bone "), Is.False);
        Assert.That(RetiredLootIds.IsRetired("RES_WITHERED_BONE"), Is.False);
        Assert.That(RetiredLootIds.IsRetired(null), Is.False);
        Assert.That(RetiredLootIds.IsRetired(string.Empty), Is.False);
    }

    [Test]
    public void Catalog_NoLongerDefinesBone_AndKeepsWitheredBone()
    {
        Assert.That(Catalog.TryGet("bone", out _), Is.False);
        Assert.That(Catalog.TryGet("RES_WITHERED_BONE", out _), Is.True);
    }

    [Test]
    public void Profile_WithBoneStacks_LoadsWithOnlyThoseStacksDeleted_AndEverythingElseIntact()
    {
        string json = LocalProfileSaveCodec.Encode(SnapshotWithBoneEverywhere());
        Assert.That(json, Does.Contain("\"bone\""), "the fixture must really store the retired id");

        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var loaded, out _, out string error), Is.True, error);

        Assert.That(loaded.Stash, Is.EqualTo(new[] { new StashItem(Withered, 4, 2) }), "slots are kept, not compacted");
        Assert.That(loaded.Loadout, Is.EqualTo(new[] { new StashItem(Potion, 2, 3) }));
        Assert.That(Summary(loaded.PendingReservation.Items), Is.EqualTo(new[] { ("RES_WITHERED_BONE", 1) }));
        Assert.That(loaded.PendingReservation.ReservationId, Is.EqualTo("reserved"));
        Assert.That(Summary(loaded.PendingExtractionCommit.Items), Is.EqualTo(new[] { ("RES_WITHERED_BONE", 2) }));
        Assert.That(loaded.PendingExtractionCommit.Receipt.RaidId, Is.EqualTo("raid-retired"));
        Assert.That(loaded.PendingExtractionCommit.ConsolidatedExperience, Is.EqualTo(150));
        Assert.That(loaded.PendingExtractionCommit.ResultingLevel, Is.EqualTo(2));
        Assert.That(loaded.Currency, Is.EqualTo(321));
        Assert.That(loaded.GuildReputation, Is.EqualTo(7));
        Assert.That(loaded.Level, Is.EqualTo(3));
        Assert.That(loaded.CurrentExperience, Is.EqualTo(40));
        Assert.That(loaded.InventorySchemaVersion, Is.EqualTo(2));
    }

    [Test]
    public void Profile_WithBoneQuickSlotBinding_LoadsThatSlotUnassigned_AndKeepsTheOthers()
    {
        string json = LocalProfileSaveCodec.Encode(SnapshotWithBoneEverywhere());

        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var loaded, out _, out string error), Is.True, error);

        Assert.That(loaded.QuickSlots.IsAssigned(0), Is.False);
        Assert.That(loaded.QuickSlots.IsAssigned(2), Is.True);
        Assert.That(loaded.QuickSlots.Get(2), Is.EqualTo(Potion));
    }

    [Test]
    public void LoadedProfile_NoLongerStoresBone_SoTheNextSaveOmitsIt()
    {
        string json = LocalProfileSaveCodec.Encode(SnapshotWithBoneEverywhere());
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var loaded, out _, out string error), Is.True, error);

        string resaved = LocalProfileSaveCodec.Encode(loaded);

        Assert.That(resaved, Does.Not.Contain("\"bone\""));
        Assert.That(resaved, Does.Contain("RES_WITHERED_BONE"));
    }

    [Test]
    public void OlderSchemaCache_WithBone_AlsoLoadsWithTheStacksDeleted()
    {
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile };
        snapshot.Stash.AddRange(new[] { new StashItem(Bone, 3, 7), new StashItem(Potion, 4, 11) });
        snapshot.Loadout.Add(new StashItem(Bone, 5, 9));
        string json = LocalProfileSaveCodec.Encode(snapshot)
            .Replace($"\"schemaVersion\": {LocalProfileSnapshot.CurrentSchemaVersion}", "\"schemaVersion\": 9");

        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var loaded, out _, out string error), Is.True, error);

        Assert.That(Summary(loaded.Stash), Is.EqualTo(new[] { ("CON_HEALTH_POTION", 4) }));
        Assert.That(loaded.Loadout, Is.Empty);
    }

    // TASK-362 S5: a local cache written before the elemental single size still stores the removed ids, as identified gems. Without
    // this drop they survive the decode as unknown content drift and then fail Raid admission (RaidLoadoutRules.TryValidate:
    // "Loadout references unknown loot") and the backend (422 UNKNOWN_LOOT_ID) when the stack is sent back.
    [Test]
    public void Profile_WithRemovedElementalGems_LoadsWithOnlyThoseGemsDeleted_AndTheSurvivingElementalIsKept()
    {
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 6, Currency = 321 };
        snapshot.Loadout.AddRange(new[] { Gem("GEM_FIRE_SHARD", 0, 0x10), Gem("GEM_TOXIC_GEM", 1, 0x11), Gem("GEM_ICE_FRAGMENT", 2, 0x12) });
        snapshot.Stash.AddRange(new[] { Gem("GEM_LIGHTNING_PERFECT", 5, 0x13), new StashItem(Potion, 2, 6) });
        snapshot.PendingExtractionCommit = new PendingExtractionCommit(new ExtractionReceipt("raid-removed-elemental", Profile, 1),
            new[] { Gem("GEM_FIRE_FRAGMENT", -1, 0x14), Gem("GEM_ICE_GEM", -1, 0x15) }, default, 150, 2);
        string json = LocalProfileSaveCodec.Encode(snapshot);
        Assert.That(json, Does.Contain("GEM_FIRE_SHARD"), "the fixture must really store a removed id");

        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var loaded, out _, out string error), Is.True, error);

        Assert.That(Summary(loaded.Loadout), Is.EqualTo(new[] { ("GEM_TOXIC_GEM", 1) }));
        Assert.That(Summary(loaded.Stash), Is.EqualTo(new[] { ("CON_HEALTH_POTION", 2) }));
        Assert.That(Summary(loaded.PendingExtractionCommit.Items), Is.EqualTo(new[] { ("GEM_ICE_GEM", 1) }));
        Assert.That(loaded.PendingExtractionCommit.Receipt.RaidId, Is.EqualTo("raid-removed-elemental"));
        Assert.That(loaded.Currency, Is.EqualTo(321));
        string resaved = LocalProfileSaveCodec.Encode(loaded);
        foreach (string id in RemovedElementalIds) Assert.That(resaved, Does.Not.Contain(id), id);
    }

    private static StashItem Gem(string lootId, int slot, int n)
    {
        Assert.That(GemInstance.TryCreate(n.ToString("x").PadLeft(24, 'a'), GemOrigin.Town, GemType.None, out var instance, out string error), Is.True, error);
        return new StashItem(new LootId(lootId), 1, slot, null, null, null, instance);
    }

    [Test]
    public void ProfileWithoutRetiredIds_RoundTripsUnchanged_AndOtherUnknownIdsAreStillKept()
    {
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 2 };
        snapshot.Stash.AddRange(new[] { new StashItem(Withered, 4, 2), new StashItem(new LootId("unknown_content_drift_item"), 3, 6) });
        snapshot.Loadout.Add(new StashItem(Potion, 2, 3));
        string json = LocalProfileSaveCodec.Encode(snapshot);

        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var loaded, out _, out string error), Is.True, error);

        Assert.That(loaded.Stash, Is.EqualTo(snapshot.Stash), "only listed retired ids are deleted; other unknown ids keep the drift path");
        Assert.That(loaded.Loadout, Is.EqualTo(snapshot.Loadout));
        Assert.That(LocalProfileSaveCodec.Encode(loaded), Is.EqualTo(json));
    }
}
#endif
