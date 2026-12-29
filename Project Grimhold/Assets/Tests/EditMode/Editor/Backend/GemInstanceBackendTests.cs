#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>TASK-343 T6a: schema v4 gem instances on the Unity backend boundary (S2, S3, S5).</summary>
public sealed class GemInstanceBackendTests
{
    private const string WeaponId = "0123456789abcdef01234567";
    private const string GemA = "1123456789abcdef01234567";
    private const string GemB = "2123456789abcdef01234567";
    private const string GemC = "3123456789abcdef01234567";
    private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
    private static readonly ProfileId Profile = new("49494949494949494949494949494949");

    private LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private static string Gem(int slot, string lootId, string id, string origin = "town", string extra = "") =>
        "{\"slot\":" + slot + ",\"lootId\":\"" + lootId + "\",\"amount\":1,\"instance\":{\"instanceId\":\"" + id +
        "\",\"origin\":\"" + origin + "\"" + extra + "}}";

    private static string Socket(string id, string lootId = Fortitude, string origin = "dungeon") =>
        "{\"instanceId\":\"" + id + "\",\"lootId\":\"" + lootId + "\",\"origin\":\"" + origin + "\"}";

    private static string Weapon(int slot, string gems) =>
        "{\"slot\":" + slot + ",\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId +
        "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":" + gems + "}}}";

    private static string Document(string loadout, int schema = 4, string stash = "") =>
        "{\"inventorySchemaVersion\":" + schema + ",\"revision\":9,\"loadout\":[" + loadout + "],\"stash\":[" + stash + "]}";

    private bool Hydrate(string json, out LocalProfileSnapshot snapshot)
    {
        snapshot = new LocalProfileSnapshot { ProfileId = Profile, RemoteRevision = 2, RequiresEquipmentHydration = true };
        var data = JsonConvert.DeserializeObject<InventoryData>(json);
        return ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, Catalog, null);
    }

    [Test]
    public void V4_HydratesLooseAndSocketedGems_WithIdentityOriginAndSecondary()
    {
        string perfect = Gem(5, "GEM_SWIFTNESS_PERFECT", GemC, "dungeon", ",\"secondaryEffect\":\"MANA\"");
        string json = Document(Gem(3, Fortitude, GemA) + "," + Weapon(4, "[" + Socket(GemB) + ",null]"), 4, perfect);
        Assert.That(Hydrate(json, out var snapshot), Is.True);

        Assert.That(snapshot.InventorySchemaVersion, Is.EqualTo(4));
        Assert.That(snapshot.RequiresEquipmentHydration, Is.False);
        StashItem loose = snapshot.Loadout[0];
        Assert.That(loose.Slot, Is.EqualTo(3));
        Assert.That(loose.Amount, Is.EqualTo(1));
        Assert.That(loose.Instance, Is.Null);
        Assert.That(loose.GemInstance.IsPresent, Is.True);
        Assert.That(loose.GemInstance.InstanceId, Is.EqualTo(GemA));
        Assert.That(loose.GemInstance.Origin, Is.EqualTo(GemOrigin.Town));
        Assert.That(loose.GemInstance.HasSecondaryEffect, Is.False);

        StashItem special = snapshot.Stash.Single();
        Assert.That(special.GemInstance.Origin, Is.EqualTo(GemOrigin.Dungeon));
        Assert.That(special.GemInstance.SecondaryEffect, Is.EqualTo(GemType.Mana));

        var modifiers = snapshot.Loadout[1].Instance.Modifiers.Value;
        Assert.That(modifiers.TryGetGemSocket(0, out var occupied), Is.True);
        Assert.That(occupied.GemLootId.Value, Is.EqualTo(Fortitude));
        Assert.That(occupied.Instance.InstanceId, Is.EqualTo(GemB));
        Assert.That(occupied.Instance.Origin, Is.EqualTo(GemOrigin.Dungeon));
        Assert.That(modifiers.TryGetGemSocket(1, out var empty), Is.True);
        Assert.That(empty.IsOccupied, Is.False);
        Assert.That(empty.Instance.IsPresent, Is.False);
    }

    [Test]
    public void V4_SameLootIdGemsStayDistinctEntries_AndElementalGemsHoldInstances()
    {
        string json = Document(Gem(0, Fortitude, GemA) + "," + Gem(1, Fortitude, GemB, "dungeon") + "," + Gem(2, "GEM_FIRE_GEM", GemC));
        Assert.That(Hydrate(json, out var snapshot), Is.True);
        Assert.That(snapshot.Loadout.Count, Is.EqualTo(3));
        Assert.That(snapshot.Loadout.Select(item => item.Amount), Is.All.EqualTo(1));
        Assert.That(snapshot.Loadout.Select(item => item.GemInstance.InstanceId), Is.EqualTo(new[] { GemA, GemB, GemC }));
        Assert.That(snapshot.Loadout[0].GemInstance.Origin, Is.EqualTo(GemOrigin.Town));
        Assert.That(snapshot.Loadout[1].GemInstance.Origin, Is.EqualTo(GemOrigin.Dungeon));
    }

    // TASK-362 S5: a stale backend document that still holds an elemental size that no longer exists (before the backend migration
    // deleted it) hydrates without error: the unknown id is skipped, never fatal, and every other gem survives.
    [TestCase("GEM_FIRE_FRAGMENT")]
    [TestCase("GEM_ICE_SHARD")]
    [TestCase("GEM_TOXIC_PERFECT")]
    public void V4_AStaleRemovedElementalSize_IsSkippedWithoutFailingTheHydration(string removedId)
    {
        string json = Document(Gem(0, Fortitude, GemA) + "," + Gem(1, removedId, GemB) + "," + Gem(2, "GEM_FIRE_GEM", GemC));

        Assert.That(Hydrate(json, out var snapshot), Is.True);

        Assert.That(snapshot.Loadout.Select(item => item.LootId.Value), Is.EqualTo(new[] { Fortitude, "GEM_FIRE_GEM" }));
        Assert.That(snapshot.Loadout.Select(item => item.GemInstance.InstanceId), Is.EqualTo(new[] { GemA, GemC }));
    }

    [Test]
    public void V4_WireShapeRoundTripsUnchanged_ForLooseAndSocketedGems()
    {
        string perfect = Gem(5, "GEM_SWIFTNESS_PERFECT", GemC, "dungeon", ",\"secondaryEffect\":\"PHYSICAL_PROTECTION\"");
        string json = Document(Gem(3, Fortitude, GemA) + "," + Weapon(4, "[" + Socket(GemB) + ",null]"), 4, perfect);
        Assert.That(Hydrate(json, out var snapshot), Is.True);

        JObject source = JObject.Parse(json);
        JToken Serialized(InventoryItemData item) => JToken.FromObject(item, JsonSerializer.CreateDefault());
        var loose = InventoryItemFrom(snapshot.Loadout[0]);
        var weapon = InventoryItemFrom(snapshot.Loadout[1]);
        var special = InventoryItemFrom(snapshot.Stash[0]);
        Assert.That(JToken.DeepEquals(Serialized(loose)["instance"], source["loadout"][0]["instance"]), Is.True,
            Serialized(loose)["instance"].ToString(Formatting.None));
        Assert.That(JToken.DeepEquals(Serialized(special)["instance"], source["stash"][0]["instance"]), Is.True,
            Serialized(special)["instance"].ToString(Formatting.None));
        Assert.That(JToken.DeepEquals(Serialized(weapon)["instance"]["modifiers"]["gems"], source["loadout"][1]["instance"]["modifiers"]["gems"]),
            Is.True, Serialized(weapon)["instance"]["modifiers"]["gems"].ToString(Formatting.None));
    }

    private static InventoryItemData InventoryItemFrom(StashItem item) => new()
    { slot = item.Slot, lootId = item.LootId.Value, amount = item.Amount, instance = EquipmentInstanceData.FromItem(item) };

    [Test]
    public void V3_StackedGemsAndLootIdSocketsStillHydrate_AndSerializeAsStrings()
    {
        string socketed = "{\"slot\":4,\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId +
            "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[\"" + Fortitude + "\",null]}}}";
        string stack = "{\"slot\":3,\"lootId\":\"" + Fortitude + "\",\"amount\":3}";
        Assert.That(Hydrate(Document(stack + "," + socketed, 3), out var snapshot), Is.True);
        Assert.That(snapshot.InventorySchemaVersion, Is.EqualTo(3));
        Assert.That(snapshot.Loadout[0].Amount, Is.EqualTo(3));
        Assert.That(snapshot.Loadout[0].GemInstance.IsPresent, Is.False);
        var instance = snapshot.Loadout[1].Instance;
        Assert.That(instance.Modifiers.Value.TryGetGemSocket(0, out var socket), Is.True);
        Assert.That(socket.GemLootId.Value, Is.EqualTo(Fortitude));
        Assert.That(socket.Instance.IsPresent, Is.False);
        var gems = JToken.FromObject(EquipmentInstanceData.FromInstance(instance))["modifiers"]["gems"];
        Assert.That(gems.ToString(Formatting.None), Is.EqualTo("[\"" + Fortitude + "\",null]"));
    }

    [TestCase("gem-without-instance")]
    [TestCase("gem-amount-two")]
    [TestCase("origin-map-id")]
    [TestCase("bad-instance-id")]
    [TestCase("duplicate-loose-ids")]
    [TestCase("duplicate-loose-and-socket-id")]
    [TestCase("secondary-on-fragment")]
    [TestCase("secondary-same-as-primary")]
    [TestCase("secondary-elemental")]
    [TestCase("socket-bare-lootid")]
    [TestCase("socket-elemental-gem")]
    [TestCase("socket-removed-elemental-size")]
    [TestCase("socket-origin-missing")]
    [TestCase("resource-with-instance")]
    public void V4_InvalidGemShapesRejectHydration_LeavingSnapshotUntouched(string invalid)
    {
        string perfect(string extra) => Gem(0, "GEM_SWIFTNESS_PERFECT", GemA, "town", extra);
        string items = invalid switch
        {
            "gem-without-instance" => "{\"slot\":0,\"lootId\":\"" + Fortitude + "\",\"amount\":1}",
            "gem-amount-two" => Gem(0, Fortitude, GemA).Replace("\"amount\":1", "\"amount\":2"),
            "origin-map-id" => Gem(0, Fortitude, GemA, "map-7"),
            "bad-instance-id" => Gem(0, Fortitude, "not-an-id"),
            "duplicate-loose-ids" => Gem(0, Fortitude, GemA) + "," + Gem(1, Fortitude, GemA),
            "duplicate-loose-and-socket-id" => Gem(0, Fortitude, GemA) + "," + Weapon(1, "[" + Socket(GemA) + ",null]"),
            "secondary-on-fragment" => Gem(0, Fortitude, GemA, "town", ",\"secondaryEffect\":\"MANA\""),
            "secondary-same-as-primary" => perfect(",\"secondaryEffect\":\"SWIFTNESS\""),
            "secondary-elemental" => perfect(",\"secondaryEffect\":\"FIRE\""),
            "socket-bare-lootid" => Weapon(0, "[\"" + Fortitude + "\",null]"),
            "socket-elemental-gem" => Weapon(0, "[" + Socket(GemA, "GEM_FIRE_GEM") + ",null]"),
            "socket-removed-elemental-size" => Weapon(0, "[" + Socket(GemA, "GEM_FIRE_FRAGMENT") + ",null]"),
            "socket-origin-missing" => Weapon(0, "[{\"instanceId\":\"" + GemA + "\",\"lootId\":\"" + Fortitude + "\"},null]"),
            _ => Gem(0, "RES_WITHERED_BONE", GemA)
        };
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, Currency = 3, RemoteRevision = 2, RequiresEquipmentHydration = true };
        snapshot.Stash.Add(new StashItem(new LootId("RES_WITHERED_BONE"), 2, 1));
        string before = LocalProfileSaveCodec.Encode(snapshot);
        var data = JsonConvert.DeserializeObject<InventoryData>(Document(items));
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, Catalog, null), Is.False);
        Assert.That(LocalProfileSaveCodec.Encode(snapshot), Is.EqualTo(before));
        Assert.That(snapshot.RemoteRevision, Is.EqualTo(2));
    }

    [Test]
    public void SchemaAboveMaximum_IsRejected()
    {
        Assert.That(Hydrate(Document(Gem(0, Fortitude, GemA), ApplicationStashServiceBootstrapper.MaxInventorySchemaVersion + 1), out _), Is.False);
    }

    [Test]
    public void RaidBoundaryProjection_OfSocketedGems_IsIdFreeByDefault()
    {
        Assert.That(Hydrate(Document(Weapon(4, "[" + Socket(GemB) + ",null]")), out var snapshot), Is.True);
        var modifiers = snapshot.Loadout[0].Instance.Modifiers.Value;
        string raid = JsonConvert.SerializeObject(WeaponInstanceModifiersData.FromModifiers(modifiers).gems);
        Assert.That(raid, Is.EqualTo("[\"" + Fortitude + "\",null]"));
        string town = JsonConvert.SerializeObject(WeaponInstanceModifiersData.FromModifiers(modifiers, includeGemIdentity: true).gems);
        Assert.That(town, Does.Contain(GemB));
    }

    [Test]
    public void PublishBody_StaysIdFree_ForGemsAndSocketedGems()
    {
        Assert.That(Hydrate(Document(Gem(3, Fortitude, GemA) + "," + Weapon(4, "[" + Socket(GemB) + ",null]")), out var snapshot), Is.True);
        string body = InventoryRequestJson.Encode(new PublishExtractionResultRequest
        {
            raidId = "raid-1", resultId = "result-1", resultSequence = 1, targetCharacterId = "character-1",
            items = snapshot.Loadout.Select(InventoryItemFrom).ToArray(), issuedAt = "2026-12-01T00:00:00.000Z", hostSignature = "sig"
        });
        var items = JObject.Parse(body)["items"];
        Assert.That(items[0].ToString(Formatting.None), Is.EqualTo("{\"lootId\":\"" + Fortitude + "\",\"amount\":1}"));
        Assert.That(items[1]["modifiers"]["gems"].ToString(Formatting.None), Is.EqualTo("[\"" + Fortitude + "\",null]"));
        Assert.That(body, Does.Not.Contain(GemA).And.Not.Contain(GemB).And.Not.Contain("origin"));
    }
}
#endif
