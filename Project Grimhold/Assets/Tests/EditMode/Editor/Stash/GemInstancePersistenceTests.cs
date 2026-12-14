#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>TASK-343 T6a: gem instances survive hydrate, local save, load and Town inventory rules (S2, S3, S5).</summary>
public sealed class GemInstancePersistenceTests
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

    private static string Weapon(int slot, string gems) =>
        "{\"slot\":" + slot + ",\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId +
        "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":" + gems + "}}}";

    private LocalProfileSnapshot HydratedV4()
    {
        string json = "{\"inventorySchemaVersion\":4,\"revision\":9,\"loadout\":[" + Gem(3, Fortitude, GemA) + "," +
            Weapon(4, "[{\"instanceId\":\"" + GemB + "\",\"lootId\":\"" + Fortitude + "\",\"origin\":\"dungeon\"},null]") +
            "],\"stash\":[" + Gem(5, "GEM_SWIFTNESS_PERFECT", GemC, "dungeon", ",\"secondaryEffect\":\"MANA\"") + "]}";
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RequiresEquipmentHydration = true };
        var data = JsonConvert.DeserializeObject<InventoryData>(json);
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, Catalog, null), Is.True);
        return snapshot;
    }

    private static string SaveJson(int version, int inventorySchema, string fields) =>
        "{\"schemaVersion\":" + version + ",\"inventorySchemaVersion\":" + inventorySchema + ",\"profileId\":\"" + Profile.Value +
        "\",\"level\":1," + fields + "}";

    [Test]
    public void CurrentSchemaIsTwentyOne_AndSaveCarriesIt()
    {
        Assert.That(LocalProfileSnapshot.CurrentSchemaVersion, Is.EqualTo(21));
        Assert.That(JObject.Parse(LocalProfileSaveCodec.Encode(HydratedV4())).Value<int>("schemaVersion"), Is.EqualTo(21));
    }

    [Test]
    public void V4_SaveRoundTripKeepsGemIdentityOriginAndSecondary_ForLooseAndSocketedGems()
    {
        var snapshot = HydratedV4();
        string encoded = LocalProfileSaveCodec.Encode(snapshot);
        foreach (string id in new[] { GemA, GemB, GemC, WeaponId }) Assert.That(encoded, Does.Contain(id));

        Assert.That(LocalProfileSaveCodec.TryDecode(encoded, Profile, Catalog, out var loaded, out _, out string error), Is.True, error);
        Assert.That(loaded.InventorySchemaVersion, Is.EqualTo(4));
        Assert.That(loaded.Loadout, Is.EqualTo(snapshot.Loadout));
        Assert.That(loaded.Stash, Is.EqualTo(snapshot.Stash));
        Assert.That(loaded.Loadout[0].GemInstance.InstanceId, Is.EqualTo(GemA));
        Assert.That(loaded.Loadout[0].GemInstance.Origin, Is.EqualTo(GemOrigin.Town));
        Assert.That(loaded.Stash[0].GemInstance.Origin, Is.EqualTo(GemOrigin.Dungeon));
        Assert.That(loaded.Stash[0].GemInstance.SecondaryEffect, Is.EqualTo(GemType.Mana));
        loaded.Loadout[1].Instance.Modifiers.Value.TryGetGemSocket(0, out var socket);
        Assert.That(socket.Instance.InstanceId, Is.EqualTo(GemB));
        Assert.That(socket.Instance.Origin, Is.EqualTo(GemOrigin.Dungeon));
        Assert.That(LocalProfileSaveCodec.Encode(loaded), Is.EqualTo(encoded));
    }

    [Test]
    public void V15Cache_WithStackedGemsAndLootIdSockets_StillLoads_AndUpgradesOnSave()
    {
        string socketed = "{\"slot\":4,\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId +
            "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[\"" + Fortitude + "\",null]}}}";
        string json = SaveJson(15, 3, "\"requiresEquipmentHydration\":false,\"loadout\":[{\"slot\":3,\"lootId\":\"" + Fortitude +
            "\",\"amount\":3}," + socketed + "]");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out string error), Is.True, error);
        Assert.That(snapshot.InventorySchemaVersion, Is.EqualTo(3));
        Assert.That(snapshot.Loadout[0].Amount, Is.EqualTo(3));
        Assert.That(snapshot.Loadout[0].GemInstance.IsPresent, Is.False);
        snapshot.Loadout[1].Instance.Modifiers.Value.TryGetGemSocket(0, out var socket);
        Assert.That(socket.GemLootId.Value, Is.EqualTo(Fortitude));
        Assert.That(socket.Instance.IsPresent, Is.False);
        Assert.That(JObject.Parse(LocalProfileSaveCodec.Encode(snapshot)).Value<int>("schemaVersion"), Is.EqualTo(LocalProfileSnapshot.CurrentSchemaVersion));
    }

    private const string WeaponB = "4123456789abcdef01234567";
    private const string WeaponC = "5123456789abcdef01234567";

    private static string LegacyInstance(string id) =>
        "{\"instanceId\":\"" + id + "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[\"RES_RUBY_GEM\",\"RES_ATTUNEMENT_GEM\"]}}";

    private static string LegacyItem(int slot, string id) =>
        "{\"slot\":" + slot + ",\"lootId\":\"rapier\",\"amount\":1,\"instance\":" + LegacyInstance(id) + "}";

    private static void AssertLegacySockets(EquipmentInstance instance)
    {
        Assert.That(instance.Modifiers.Value.TryGetGemSocket(0, out var first), Is.True);
        Assert.That(first.GemLootId.Value, Is.EqualTo("RES_RUBY_GEM"));
        Assert.That(first.Instance.IsPresent, Is.False);
        Assert.That(instance.Modifiers.Value.TryGetGemSocket(1, out var second), Is.True);
        Assert.That(second.GemLootId.Value, Is.EqualTo("RES_ATTUNEMENT_GEM"));
    }

    [Test]
    public void V15Cache_WithLegacyPlaceholderGemsInstalledAndStacked_StillLoads()
    {
        string socketed = "{\"slot\":4,\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId +
            "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[\"RES_RUBY_GEM\",\"RES_ATTUNEMENT_GEM\"]}}}";
        string json = SaveJson(15, 3, "\"requiresEquipmentHydration\":false,\"loadout\":[{\"slot\":3,\"lootId\":\"RES_SAPPHIRE_GEM\",\"amount\":2}," + socketed + "]");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out string error), Is.True, error);
        Assert.That(snapshot.Loadout[0].Amount, Is.EqualTo(2));
        snapshot.Loadout[1].Instance.Modifiers.Value.TryGetGemSocket(0, out var socket);
        Assert.That(socket.GemLootId.Value, Is.EqualTo("RES_RUBY_GEM"));
        Assert.That(snapshot.RequiresEquipmentHydration, Is.True);
    }

    [Test]
    public void V15Cache_WithLegacySocketsInStashPreparedEquipmentAndReservation_LoadsLosslessAndRequiresHydration()
    {
        string prepared = "{\"weaponSlot1\":{\"lootId\":\"rapier\",\"instance\":" + LegacyInstance(WeaponB) + "}}";
        string reservedPrepared = "{\"weaponSlot1\":{\"lootId\":\"rapier\",\"instance\":" + LegacyInstance(WeaponC) + "}}";
        string json = SaveJson(15, 3, "\"requiresEquipmentHydration\":false,\"loadout\":[" + LegacyItem(4, WeaponId) + "],\"stash\":[" +
            LegacyItem(2, GemA) + "],\"preparedEquipment\":" + prepared + ",\"pendingReservation\":{\"reservationId\":\"r\",\"items\":[]," +
            "\"preparedEquipment\":" + reservedPrepared + "}");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out string error), Is.True, error);
        Assert.That(snapshot.RequiresEquipmentHydration, Is.True);
        AssertLegacySockets(snapshot.Loadout[0].Instance);
        AssertLegacySockets(snapshot.Stash[0].Instance);
        AssertLegacySockets(snapshot.PreparedEquipment.GetInstance(EquipmentSlot.WeaponSetAMainHand));
        AssertLegacySockets(snapshot.PendingReservation.PreparedEquipment.GetInstance(EquipmentSlot.WeaponSetAMainHand));
    }

    [Test]
    public void V15Cache_WithLegacySockets_SurvivesSaveAndReloadAsV16_ButGatesEquipmentOperations()
    {
        string json = SaveJson(15, 3, "\"requiresEquipmentHydration\":false,\"loadout\":[" + LegacyItem(4, WeaponId) + "]");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out string error), Is.True, error);
        string encoded = LocalProfileSaveCodec.Encode(snapshot);
        Assert.That(JObject.Parse(encoded).Value<bool>("requiresEquipmentHydration"), Is.True);
        Assert.That(LocalProfileSaveCodec.TryDecode(encoded, Profile, Catalog, out var again, out _, out error), Is.True, error);
        Assert.That(again.RequiresEquipmentHydration, Is.True);
        Assert.That(LocalProfileSaveCodec.Encode(again), Is.EqualTo(encoded));
        AssertLegacySockets(again.Loadout[0].Instance);

        var repository = new InMemoryLocalProfileRepository();
        repository.Initialize(Profile, Catalog);
        repository.TrySave(again, out _);
        var store = new LocalProfileStore(repository, Profile, Catalog);
        Assert.That(store.RequiresEquipmentHydration, Is.True);
        Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.WeaponSetBMainHand, new LootId("rapier")), Is.EqualTo(StashOperationResult.InvalidInventory));
        Assert.That(LocalProfileSaveCodec.Encode(repository.Snapshot), Is.EqualTo(encoded));
    }

    [Test]
    public void V15Cache_WithValidGemSocketsOnly_DoesNotRequireHydration()
    {
        string socketed = "{\"slot\":4,\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + WeaponId +
            "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[\"" + Fortitude + "\",null]}}}";
        string json = SaveJson(15, 3, "\"requiresEquipmentHydration\":false,\"loadout\":[" + socketed + "]");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out string error), Is.True, error);
        Assert.That(snapshot.RequiresEquipmentHydration, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void V16_V4Cache_WithLegacySocketId_IsStillRejected(bool flagged)
    {
        string json = SaveJson(16, 4, "\"requiresEquipmentHydration\":" + (flagged ? "true" : "false") + ",\"loadout\":[" + LegacyItem(4, WeaponId) + "]");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out _), Is.False);
        Assert.That(snapshot, Is.Null);
    }

    [Test]
    public void V16_V3Cache_WithLegacySocketId_IsRejectedWhenNotFlaggedForHydration()
    {
        string json = SaveJson(16, 3, "\"requiresEquipmentHydration\":false,\"loadout\":[" + LegacyItem(4, WeaponId) + "]");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out _), Is.False);
        Assert.That(snapshot, Is.Null);
    }

    [Test]
    public void V3Hydration_WithLegacySocketIds_AcceptsThemLosslessly()
    {
        string json = "{\"inventorySchemaVersion\":3,\"revision\":9,\"loadout\":[" + LegacyItem(4, WeaponId) + "],\"stash\":[" + LegacyItem(2, GemA) + "]}";
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RequiresEquipmentHydration = true };
        var data = JsonConvert.DeserializeObject<InventoryData>(json);
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, Catalog, null), Is.True);
        Assert.That(snapshot.InventorySchemaVersion, Is.EqualTo(3));
        Assert.That(snapshot.RequiresEquipmentHydration, Is.True);
        AssertLegacySockets(snapshot.Loadout[0].Instance);
        AssertLegacySockets(snapshot.Stash[0].Instance);
    }

    [Test]
    public void V4Hydration_WithLegacySocketId_IsRejected()
    {
        string json = "{\"inventorySchemaVersion\":4,\"revision\":9,\"loadout\":[" + LegacyItem(4, WeaponId) + "]}";
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RequiresEquipmentHydration = true };
        var data = JsonConvert.DeserializeObject<InventoryData>(json);
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, Catalog, null), Is.False);
    }

    // Legacy tolerance is exactly the retired placeholder gems; any other id in a socket stays invalid, even next to a legacy one.
    private static string SocketedItem(int slot, string id, string first, string second) =>
        "{\"slot\":" + slot + ",\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + id +
        "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[\"" + first + "\",\"" + second + "\"]}}}";

    private bool Hydrate(string inventoryJson)
    {
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RequiresEquipmentHydration = true };
        var data = JsonConvert.DeserializeObject<InventoryData>(inventoryJson);
        return ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, Catalog, null);
    }

    [Test]
    public void LegacyGemIds_AreExactlyTheRetiredPlaceholders_AndNeverSocketableCatalogGems()
    {
        Assert.That(GemCatalogRules.LegacyV3GemIds, Is.EquivalentTo(new[] { "RES_ATTUNEMENT_GEM", "RES_RUBY_GEM", "RES_SAPPHIRE_GEM" }));
        foreach (string id in GemCatalogRules.LegacyV3GemIds)
        {
            Assert.That(GemCatalogRules.IsLegacyV3GemId(id), Is.True, id);
            Assert.That(Catalog.TryGet(id, out LootDefinition definition) && definition.IsSocketableGem, Is.False, id);
        }
        foreach (string id in new[] { null, "", "RES_WITHERED_BONE", "GEM_UNKNOWN_X", "res_ruby_gem", Fortitude })
            Assert.That(GemCatalogRules.IsLegacyV3GemId(id), Is.False, id);
    }

    [TestCase("RES_WITHERED_BONE")]
    [TestCase("GEM_UNKNOWN_X")]
    public void V3Hydration_SocketOutsideTheLegacySet_IsRejected(string socketId)
    {
        Assert.That(Hydrate("{\"inventorySchemaVersion\":3,\"revision\":9,\"loadout\":[" + SocketedItem(4, WeaponId, socketId, socketId) + "]}"), Is.False);
    }

    [TestCase("RES_WITHERED_BONE")]
    [TestCase("GEM_UNKNOWN_X")]
    public void V3Hydration_SocketOutsideTheLegacySet_BesideALegacyGem_IsRejected(string socketId)
    {
        Assert.That(Hydrate("{\"inventorySchemaVersion\":3,\"revision\":9,\"loadout\":[" +
            SocketedItem(4, WeaponId, "RES_RUBY_GEM", socketId) + "]}"), Is.False, "same weapon");
        Assert.That(Hydrate("{\"inventorySchemaVersion\":3,\"revision\":9,\"loadout\":[" + LegacyItem(4, WeaponId) + "],\"stash\":[" +
            SocketedItem(2, GemA, socketId, socketId) + "]}"), Is.False, "another weapon");
        string prepared = "{\"weaponSlot1\":{\"lootId\":\"rapier\",\"instance\":" + LegacyInstance(WeaponB) + "},\"weaponSlot2\":{\"lootId\":\"rapier\",\"instance\":" +
            "{\"instanceId\":\"" + WeaponC + "\",\"modifiers\":{\"gemSocketCount\":1,\"gems\":[\"" + socketId + "\"]}}}}";
        Assert.That(Hydrate("{\"inventorySchemaVersion\":3,\"revision\":9,\"preparedEquipment\":" + prepared + "}"), Is.False, "prepared equipment");
    }

    [Test]
    public void V3Hydration_LegacyGemBesideAValidCatalogGem_StaysLossless()
    {
        string json = "{\"inventorySchemaVersion\":3,\"revision\":9,\"loadout\":[" + SocketedItem(4, WeaponId, "RES_RUBY_GEM", Fortitude) + "]}";
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RequiresEquipmentHydration = true };
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, JsonConvert.DeserializeObject<InventoryData>(json), null, Catalog, null), Is.True);
        Assert.That(snapshot.RequiresEquipmentHydration, Is.True);
        Assert.That(snapshot.Loadout[0].Instance.Modifiers.Value.TryGetGemSocket(0, out var legacy), Is.True);
        Assert.That(legacy.GemLootId.Value, Is.EqualTo("RES_RUBY_GEM"));
        Assert.That(snapshot.Loadout[0].Instance.Modifiers.Value.TryGetGemSocket(1, out var valid), Is.True);
        Assert.That(valid.GemLootId.Value, Is.EqualTo(Fortitude));
    }

    private static string SocketSave(int version, bool flagged, string weapon) =>
        SaveJson(version, 3, "\"requiresEquipmentHydration\":" + (flagged ? "true" : "false") + ",\"loadout\":[" + weapon + "]");

    [TestCase("RES_WITHERED_BONE", false)]
    [TestCase("RES_WITHERED_BONE", true)]
    [TestCase("GEM_UNKNOWN_X", false)]
    [TestCase("GEM_UNKNOWN_X", true)]
    public void V15Cache_SocketOutsideTheLegacySet_IsRejected(string socketId, bool flagged)
    {
        string json = SocketSave(15, flagged, SocketedItem(4, WeaponId, socketId, socketId));
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out _), Is.False);
        Assert.That(snapshot, Is.Null);
    }

    [TestCase("RES_WITHERED_BONE", false)]
    [TestCase("RES_WITHERED_BONE", true)]
    [TestCase("GEM_UNKNOWN_X", false)]
    [TestCase("GEM_UNKNOWN_X", true)]
    public void V15Cache_SocketOutsideTheLegacySet_BesideALegacyGem_IsRejected(string socketId, bool flagged)
    {
        string json = SaveJson(15, 3, "\"requiresEquipmentHydration\":" + (flagged ? "true" : "false") + ",\"loadout\":[" +
            SocketedItem(4, WeaponId, "RES_RUBY_GEM", socketId) + "],\"stash\":[" + LegacyItem(2, GemA) + "]");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out _), Is.False);
        Assert.That(snapshot, Is.Null);
    }

    private LocalProfileStore StoreWithPreparedWeapon(int saveVersion, int inventorySchema, string weaponInstance, bool gated)
    {
        string prepared = "{\"weaponSlot1\":{\"lootId\":\"rapier\",\"instance\":" + weaponInstance + "}}";
        string json = SaveJson(saveVersion, inventorySchema, "\"requiresEquipmentHydration\":false,\"preparedEquipment\":" + prepared);
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out string error), Is.True, error);
        Assert.That(snapshot.RequiresEquipmentHydration, Is.EqualTo(gated));
        Assert.That(CharacterAttributeState.TryCreate(5, 5, 10, 5, 5, 5, 0, out var attributes), Is.True);
        snapshot.CharacterAttributes = attributes;
        var repository = new InMemoryLocalProfileRepository();
        repository.Initialize(Profile, Catalog);
        Assert.That(repository.TrySave(snapshot, out error), Is.True, error);
        return new LocalProfileStore(repository, Profile, Catalog);
    }

    private static string ValidSocketInstance(string id, bool instanceGem) =>
        "{\"instanceId\":\"" + id + "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[" +
        (instanceGem
            ? "{\"instanceId\":\"" + GemB + "\",\"lootId\":\"" + Fortitude + "\",\"origin\":\"town\"}"
            : "\"" + Fortitude + "\"") + ",null]}}";

    [Test]
    public void GatedProfile_CannotPrepareExpeditionEquipment_OrCreateReservation_AndStateIsUntouched()
    {
        var store = StoreWithPreparedWeapon(15, 3, LegacyInstance(WeaponId), gated: true);
        int commits = 0;
        store.ProfileCommitted += _ => commits++;

        Assert.That(store.TryPrepareExpeditionEquipment(), Is.EqualTo(ExpeditionPreparationResult.ProfileUnavailable));
        Assert.That(store.TryCreateLoadoutReservation("gated-reservation", out var reservation), Is.EqualTo(StashOperationResult.InvalidInventory));

        Assert.That(reservation, Is.Null);
        Assert.That(store.PendingReservation, Is.Null);
        Assert.That(store.GetPreparedEquipment().WeaponSetAMainHand.Value, Is.EqualTo("rapier"));
        AssertLegacySockets(store.GetPreparedEquipment().GetInstance(EquipmentSlot.WeaponSetAMainHand));
        Assert.That(store.RequiresEquipmentHydration, Is.True);
        Assert.That(commits, Is.Zero);
    }

    [TestCase(15, 3)]
    [TestCase(16, 4)]
    public void NonGatedProfile_StillPreparesAndReservesExpeditionEquipment(int saveVersion, int inventorySchema)
    {
        var store = StoreWithPreparedWeapon(saveVersion, inventorySchema, ValidSocketInstance(WeaponId, inventorySchema >= 4), gated: false);

        Assert.That(store.TryPrepareExpeditionEquipment(), Is.EqualTo(ExpeditionPreparationResult.Success));
        Assert.That(store.TryCreateLoadoutReservation("ok-reservation", out var reservation), Is.EqualTo(StashOperationResult.Success));

        Assert.That(reservation.ReservationId, Is.EqualTo("ok-reservation"));
        Assert.That(store.PendingReservation.ReservationId, Is.EqualTo("ok-reservation"));
        Assert.That(store.GetPreparedEquipment().HasAnyWeapon, Is.False);
    }

    [Test]
    public async System.Threading.Tasks.Task GatedProfile_DoesNotSaveReservationToTheBackend()
    {
        var store = StoreWithPreparedWeapon(15, 3, LegacyInstance(WeaponId), gated: true);
        using var server = new LoopbackBackendServer(LoopbackBackendServer.Reply.Ok("{\"revision\":10}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, store);

        var result = await fixture.Service.SavePendingReservationAsync(
            new PendingLoadoutReservation("gated-reservation", new List<StashItem>(), default));

        Assert.That(result.success, Is.False);
        Assert.That(result.error.error, Is.EqualTo("INVENTORY_MIGRATION_REQUIRED"));
        Assert.That(server.Requests, Is.Empty);
        Assert.That(fixture.Delays, Is.Empty, "A gated save is final, not retried.");
        Assert.That(store.RemoteRevision, Is.EqualTo(0));
    }

    [Test]
    public void LegacySocketIds_DoNotBreakTooltipOrGemLookups()
    {
        string json = SaveJson(15, 3, "\"requiresEquipmentHydration\":false,\"loadout\":[" + LegacyItem(4, WeaponId) + "]");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out string error), Is.True, error);
        var modifiers = snapshot.Loadout[0].Instance.Modifiers.Value;
        Assert.That(WeaponGemLootLookup.TryValidateInstalledGems(modifiers, Catalog), Is.False);
        Assert.That(CharacterAttributeState.TryCreate(1, 1, 1, 1, 1, 1, 0, out var attributes), Is.True);
        Catalog.TryGet("rapier", out var rapier);
        EquipmentTooltipPresentation tooltip = default;
        Assert.DoesNotThrow(() => tooltip = EquipmentTooltipPresentationBuilder.Build(rapier, modifiers, attributes, Catalog));
        Assert.That(tooltip.Title, Is.Not.Null);
    }

    [Test]
    public void V15Cache_ClaimingBackendSchemaFour_IsRejected()
    {
        string json = SaveJson(15, 4, "\"loadout\":[]");
        Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, Catalog, out var snapshot, out _, out _), Is.False);
        Assert.That(snapshot, Is.Null);
    }

    [TestCase("loose-without-instance")]
    [TestCase("duplicate-id")]
    [TestCase("secondary-on-fragment")]
    [TestCase("invalid-origin")]
    public void V16_V4Cache_RejectsInvalidGemInstances(string invalid)
    {
        JObject save = JObject.Parse(LocalProfileSaveCodec.Encode(HydratedV4()));
        var loadout = (JArray)save["loadout"];
        JObject loose = (JObject)loadout[0];
        switch (invalid)
        {
            case "loose-without-instance": loose["instance"] = null; break;
            case "duplicate-id": ((JObject)save["stash"][0]["instance"])["instanceId"] = GemA; break;
            case "secondary-on-fragment": ((JObject)loose["instance"])["secondaryEffect"] = "MANA"; break;
            default: ((JObject)loose["instance"])["origin"] = "map-7"; break;
        }
        Assert.That(LocalProfileSaveCodec.TryDecode(save.ToString(), Profile, Catalog, out var snapshot, out _, out _), Is.False);
        Assert.That(snapshot, Is.Null);
    }

    [Test]
    public void GemUnitsNeverMerge_AndMoveAndSwapKeepIdentity()
    {
        var fortitude = new LootId(Fortitude);
        GemInstance Make(string id, GemOrigin origin)
        {
            Assert.That(GemInstance.TryCreate(id, origin, GemType.None, out var gem, out string error), Is.True, error);
            return gem;
        }
        var first = new StashItem(fortitude, 1, 7, null, null, null, Make(GemA, GemOrigin.Town));
        var second = new StashItem(fortitude, 1, -1, null, null, null, Make(GemB, GemOrigin.Dungeon));
        Assert.That(first.IsValid, Is.True);
        Assert.That(new StashItem(fortitude, 2, 7, null, null, null, Make(GemA, GemOrigin.Town)).IsValid, Is.False);
        Assert.That(ProfileInventoryRules.CanMerge(first, second), Is.False);

        var items = new List<StashItem> { first };
        Assert.That(ProfileInventoryRules.TryMerge(items, new[] { second }, 30), Is.True);
        Assert.That(items.Count, Is.EqualTo(2));
        Assert.That(items.All(item => item.Amount == 1), Is.True);
        Assert.That(items[0].GemInstance.InstanceId, Is.EqualTo(GemB));
        Assert.That(items[1].GemInstance.InstanceId, Is.EqualTo(GemA));

        Assert.That(ProfileInventoryRules.TryMove(items, 7, items, 0, fortitude, 30, 30), Is.True);
        Assert.That(items.Count, Is.EqualTo(2));
        Assert.That(items[0].GemInstance.InstanceId, Is.EqualTo(GemA));
        Assert.That(items[0].GemInstance.Origin, Is.EqualTo(GemOrigin.Town));
        Assert.That(items[1].GemInstance.InstanceId, Is.EqualTo(GemB));
        Assert.That(items[1].GemInstance.Origin, Is.EqualTo(GemOrigin.Dungeon));
    }

    [Test]
    public void StoreTransferKeepsGemInstance_AndSplitIsRejected()
    {
        var snapshot = HydratedV4();
        var repository = new InMemoryLocalProfileRepository();
        repository.Initialize(Profile, Catalog);
        Assert.That(repository.TrySave(snapshot, out _), Is.True);
        var store = new LocalProfileStore(repository, Profile, Catalog);

        Assert.That(store.TryTransfer(3, new LootId(Fortitude), 1, false), Is.EqualTo(StashOperationResult.Success));
        StashItem moved = store.GetStash().Single(item => item.LootId.Value == Fortitude);
        Assert.That(moved.GemInstance.InstanceId, Is.EqualTo(GemA));
        Assert.That(moved.GemInstance.Origin, Is.EqualTo(GemOrigin.Town));
        Assert.That(store.GetLoadout().Any(item => item.GemInstance.IsPresent), Is.False);

        string before = LocalProfileSaveCodec.Encode(repository.Snapshot);
        Assert.That(store.TrySplit(InventoryList.Stash, moved.Slot, 1, 20, new LootId(Fortitude)), Is.Not.EqualTo(StashOperationResult.Success));
        Assert.That(LocalProfileSaveCodec.Encode(repository.Snapshot), Is.EqualTo(before));
    }
}
#endif
