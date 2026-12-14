#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-344 T3b (S1): backend inventory schema 5 and local save schema 17 (18 since TASK-348) persist gem sockets on every equipment piece, up
/// to the Doc 25 section 6 maximum. Schema 4 data stays strict, and the Raid transport stays capped at two weapon sockets
/// (T6 extends it) with an explicit rejection instead of a silent truncation.
/// </summary>
public sealed class SocketSchemaV5PersistenceTests
{
    private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
    private const string Swiftness = "GEM_SWIFTNESS_PERFECT";
    private static readonly ProfileId Profile = new("49494949494949494949494949494949");
    // The encoded save header of the current local schema, rewritten by the tests below to simulate older saves.
    private static readonly string CurrentSchemaField = $"\"schemaVersion\": {LocalProfileSnapshot.CurrentSchemaVersion}";

    private LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private LootDefinition Def(string id)
    {
        Assert.That(Catalog.TryGet(id, out LootDefinition definition), Is.True, id);
        return definition;
    }

    private static string Id(int n) => n.ToString("x").PadLeft(24, 'a');

    private static WeaponGemSocket Gem(int n, string lootId = Fortitude, GemOrigin origin = GemOrigin.Town)
    {
        Assert.That(GemInstance.TryCreate(Id(n), origin, GemType.None, out GemInstance unit, out string error), Is.True, error);
        Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(lootId), unit, out WeaponGemSocket socket, out error), Is.True, error);
        return socket;
    }

    private static GemSocketSet FullSet(GemSocketPieceKind kind, int idBase)
    {
        int count = GemSocketRules.MaxSockets(kind);
        var sockets = Enumerable.Range(0, count).Select(i => Gem(idBase + i)).ToArray();
        Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
        return set;
    }

    private static EquipmentInstance FullInstance(string lootId, GemSocketPieceKind kind)
    {
        string id = Id(1);
        GemSocketSet sockets = FullSet(kind, 100);
        if (kind == GemSocketPieceKind.Weapon)
        {
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, sockets, out var weapon, out string error), Is.True, error);
            return new EquipmentInstance(id, weapon);
        }
        return new EquipmentInstance(id, null, kind == GemSocketPieceKind.Shield ? 0 : 2, sockets);
    }

    private static string Json(EquipmentInstanceData data) => JsonConvert.SerializeObject(data);

    private bool Parse(string lootId, string modifiers, bool pieceSockets, out EquipmentInstance instance, out string error)
    {
        string json = "{\"instanceId\":\"" + Id(1) + "\",\"modifiers\":" + modifiers + "}";
        var data = JsonConvert.DeserializeObject<EquipmentInstanceData>(json);
        return data.TryToInstance(Def(lootId), true, out instance, out error, Catalog, requireGemIdentity: true, pieceSockets: pieceSockets);
    }

    private static string Gems(int count, int idBase = 200) =>
        "[" + string.Join(",", Enumerable.Range(0, count).Select(i =>
            "{\"instanceId\":\"" + Id(idBase + i) + "\",\"lootId\":\"" + Fortitude + "\",\"origin\":\"town\"}")) + "]";

    private static string Empty(int count) => "[" + string.Join(",", Enumerable.Repeat("null", count)) + "]";

    // --- DTO round trip -------------------------------------------------------------------------------------------

    [TestCase("rapier", GemSocketPieceKind.Weapon)]
    [TestCase("shield", GemSocketPieceKind.Shield)]
    [TestCase("placeholder_armor", GemSocketPieceKind.Chest)]
    [TestCase("placeholder_gloves", GemSocketPieceKind.Gloves)]
    [TestCase("placeholder_helmet", GemSocketPieceKind.Helmet)]
    [TestCase("placeholder_boots", GemSocketPieceKind.Boots)]
    public void V5_FullSockets_RoundTripByteIdentical_ForEveryPiece(string lootId, GemSocketPieceKind kind)
    {
        EquipmentInstance original = FullInstance(lootId, kind);

        string first = Json(EquipmentInstanceData.FromInstance(original));
        var reloaded = JsonConvert.DeserializeObject<EquipmentInstanceData>(first);
        Assert.That(reloaded.TryToInstance(Def(lootId), true, out EquipmentInstance restored, out string error, Catalog,
            requireGemIdentity: true, pieceSockets: true), Is.True, error);

        Assert.That(restored, Is.EqualTo(original));
        Assert.That(Json(EquipmentInstanceData.FromInstance(restored)), Is.EqualTo(first));
        Assert.That(restored.GemSocketCount, Is.EqualTo(GemSocketRules.MaxSockets(kind)));
    }

    [Test]
    public void V5_ArmorWithoutSockets_SerializesExactlyAsV4()
    {
        JObject upgraded = JObject.Parse(Json(EquipmentInstanceData.FromInstance(new EquipmentInstance(Id(1), null, 2))));
        Assert.That(upgraded["modifiers"].ToString(Formatting.None), Is.EqualTo("{\"upgradeLevel\":2}"));
        JObject plain = JObject.Parse(Json(EquipmentInstanceData.FromInstance(new EquipmentInstance(Id(1)))));
        Assert.That(plain["modifiers"]?.Type ?? JTokenType.Null, Is.EqualTo(JTokenType.Null));
    }

    [Test]
    public void V5_ArmorWithSockets_WritesUpgradeLevelFirst_EvenAtPlusZero()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Helmet, 1, out GemSocketSet helmet, out _);
        var instance = new EquipmentInstance(Id(1), null, 0, helmet);

        JObject json = JObject.Parse(Json(EquipmentInstanceData.FromInstance(instance)));

        Assert.That(json["modifiers"].ToString(Formatting.None), Is.EqualTo("{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}"));
    }

    [Test]
    public void V5_ShieldSockets_WriteTheSocketFieldsOnly_AndAnEmptyShieldWritesNoModifiers()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Shield, 2, out GemSocketSet sockets, out _);

        JObject withSockets = JObject.Parse(Json(EquipmentInstanceData.FromInstance(new EquipmentInstance(Id(1), null, 0, sockets))));
        JObject none = JObject.Parse(Json(EquipmentInstanceData.FromInstance(new EquipmentInstance(Id(1)))));

        Assert.That(withSockets["modifiers"].ToString(Formatting.None), Is.EqualTo("{\"gemSocketCount\":2,\"gems\":[null,null]}"));
        Assert.That(none["modifiers"]?.Type ?? JTokenType.Null, Is.EqualTo(JTokenType.Null));
    }

    [Test]
    public void V5_WeaponWithTwoSockets_KeepsTheV4KeySetAndOrder()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet sockets, out _);
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, sockets, out var weapon, out _);

        JObject json = JObject.Parse(Json(EquipmentInstanceData.FromInstance(new EquipmentInstance(Id(1), weapon))));

        Assert.That(string.Join(",", ((JObject)json["modifiers"]).Properties().Select(p => p.Name)), Is.EqualTo("primary,secondary,gemSocketCount,gems"));
    }

    // --- Parsing: v5 accepts up to the piece maximum --------------------------------------------------------------

    [TestCase("rapier", 4)]
    [TestCase("shield", 4)]
    [TestCase("placeholder_armor", 5)]
    [TestCase("placeholder_gloves", 2)]
    [TestCase("placeholder_helmet", 1)]
    [TestCase("placeholder_boots", 2)]
    public void V5_AcceptsTheMaximum_AndRejectsOneMore(string lootId, int max)
    {
        bool armor = lootId.StartsWith("placeholder_");
        string Wrap(int count) => (armor ? "{\"upgradeLevel\":1,\"gemSocketCount\":" : "{\"gemSocketCount\":") + count + ",\"gems\":" + Gems(count) + "}";

        Assert.That(Parse(lootId, Wrap(max), true, out EquipmentInstance instance, out string error), Is.True, error);
        Assert.That(instance.GemSocketCount, Is.EqualTo(max));
        Assert.That(Parse(lootId, Wrap(max + 1), true, out EquipmentInstance rejected, out string rejection), Is.False);
        Assert.That(rejected, Is.Null);
        Assert.That(rejection, Is.Not.Empty);
    }

    [TestCase("placeholder_armor", "{\"upgradeLevel\":1,\"gemSocketCount\":0,\"gems\":[]}")]
    [TestCase("placeholder_armor", "{\"gemSocketCount\":1,\"gems\":[null]}")]
    [TestCase("placeholder_armor", "{\"upgradeLevel\":1,\"gemSocketCount\":2,\"gems\":[null]}")]
    [TestCase("placeholder_armor", "{\"upgradeLevel\":4,\"gemSocketCount\":1,\"gems\":[null]}")]
    [TestCase("shield", "{\"gemSocketCount\":0,\"gems\":[]}")]
    [TestCase("shield", "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}")]
    [TestCase("shield", "{\"gemSocketCount\":2,\"gems\":[null]}")]
    [TestCase("rapier", "{\"upgradeLevel\":1,\"gemSocketCount\":1,\"gems\":[null]}")]
    [TestCase("rapier", "{\"gemSocketCount\":5,\"gems\":[null,null,null,null,null]}")]
    public void V5_RejectsNonCanonicalOrInconsistentShapes(string lootId, string modifiers)
    {
        Assert.That(Parse(lootId, modifiers, true, out EquipmentInstance instance, out _), Is.False);
        Assert.That(instance, Is.Null);
    }

    // One canonical form for non-weapon socket fields: both present with a count in 1..max, or both absent. A lone field or an
    // explicit zero/null is rejected, never silently read as a plain piece.
    [TestCase("placeholder_armor", "{\"upgradeLevel\":1,\"gemSocketCount\":0}")]
    [TestCase("placeholder_armor", "{\"upgradeLevel\":1,\"gems\":null}")]
    [TestCase("placeholder_armor", "{\"upgradeLevel\":1,\"gems\":[]}")]
    [TestCase("placeholder_armor", "{\"upgradeLevel\":1,\"gemSocketCount\":0,\"gems\":null}")]
    [TestCase("placeholder_armor", "{\"upgradeLevel\":1,\"gemSocketCount\":1}")]
    [TestCase("placeholder_helmet", "{\"upgradeLevel\":0,\"gemSocketCount\":null,\"gems\":null}")]
    [TestCase("shield", "{\"gemSocketCount\":1}")]
    [TestCase("shield", "{\"gems\":[null]}")]
    public void LoneOrZeroSocketFields_OnANonWeaponPiece_AreRejected_AtSchemaFiveAndBefore(string lootId, string modifiers)
    {
        Assert.That(Parse(lootId, modifiers, true, out EquipmentInstance v5, out _), Is.False);
        Assert.That(v5, Is.Null);
        Assert.That(Parse(lootId, modifiers, false, out EquipmentInstance v4, out _), Is.False);
        Assert.That(v4, Is.Null);
    }

    [Test]
    public void PlainArmor_WithoutSocketFields_StaysAcceptedAndByteIdentical()
    {
        Assert.That(Parse("placeholder_armor", "{\"upgradeLevel\":2}", true, out EquipmentInstance v5, out string error), Is.True, error);
        Assert.That(Parse("placeholder_armor", "{\"upgradeLevel\":2}", false, out EquipmentInstance v4, out error), Is.True, error);

        Assert.That(v5, Is.EqualTo(v4));
        Assert.That(JObject.Parse(Json(EquipmentInstanceData.FromInstance(v5)))["modifiers"].ToString(Formatting.None), Is.EqualTo("{\"upgradeLevel\":2}"));
    }

    [Test]
    public void V5_RejectsAnInstalledGemWithoutIdentity()
    {
        Assert.That(Parse("placeholder_helmet", "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[\"" + Fortitude + "\"]}", true, out _, out _), Is.False);
    }

    // --- Schema 4 stays strict (regression pins on behavior that existed before this unit) -------------------------

    [TestCase("placeholder_armor", "{\"upgradeLevel\":1,\"gemSocketCount\":1,\"gems\":[null]}")]
    [TestCase("placeholder_helmet", "{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}")]
    [TestCase("shield", "{\"gemSocketCount\":1,\"gems\":[null]}")]
    [TestCase("rapier", "{\"gemSocketCount\":3,\"gems\":[null,null,null]}")]
    [TestCase("rapier", "{\"gemSocketCount\":4,\"gems\":[null,null,null,null]}")]
    public void V4_RejectsArmorOrShieldSocketsAndMoreThanTwoWeaponSockets(string lootId, string modifiers)
    {
        Assert.That(Parse(lootId, modifiers, false, out EquipmentInstance instance, out _), Is.False);
        Assert.That(instance, Is.Null);
    }

    [Test]
    public void V4_StillAcceptsAWeaponWithTwoSockets_AndArmorLevelAlone()
    {
        Assert.That(Parse("rapier", "{\"gemSocketCount\":2,\"gems\":" + Gems(2) + "}", false, out EquipmentInstance weapon, out string error), Is.True, error);
        Assert.That(weapon.GemSocketCount, Is.EqualTo(2));
        Assert.That(Parse("placeholder_armor", "{\"upgradeLevel\":3}", false, out EquipmentInstance armor, out error), Is.True, error);
        Assert.That(armor.ArmorUpgradeLevel, Is.EqualTo(3));
    }

    [Test]
    public void V5Weapon_WithThreeSockets_IsAcceptedOnlyUnderTheExtendedSchema()
    {
        string modifiers = "{\"gemSocketCount\":3,\"gems\":" + Gems(3) + "}";

        Assert.That(Parse("rapier", modifiers, true, out EquipmentInstance weapon, out string error), Is.True, error);
        Assert.That(weapon.GemSocketCount, Is.EqualTo(3));
        Assert.That(Parse("rapier", modifiers, false, out _, out _), Is.False);
    }

    // --- Hydration from a backend v5 document ---------------------------------------------------------------------

    private static string V5Document(string extraStash = "") =>
        "{\"inventorySchemaVersion\":5,\"revision\":3,\"loadout\":[" +
        "{\"slot\":0,\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(1) + "\",\"modifiers\":{\"gemSocketCount\":3,\"gems\":" + Gems(3, 300) + "}}}," +
        "{\"slot\":1,\"lootId\":\"shield\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(2) + "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":" + Empty(2) + "}}}," +
        "{\"slot\":2,\"lootId\":\"placeholder_armor\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(3) + "\",\"modifiers\":{\"upgradeLevel\":2,\"gemSocketCount\":5,\"gems\":" + Gems(5, 400) + "}}}" +
        "],\"stash\":[" +
        "{\"slot\":3,\"lootId\":\"placeholder_helmet\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(4) + "\",\"modifiers\":{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":" + Gems(1, 500) + "}}}" +
        extraStash + "]}";

    private LocalProfileSnapshot Hydrate(string json, out bool ok)
    {
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RequiresEquipmentHydration = true };
        ok = ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, JsonConvert.DeserializeObject<InventoryData>(json), null, Catalog, null);
        return snapshot;
    }

    [Test]
    public void V5_Hydration_KeepsSocketsOnEveryPiece()
    {
        LocalProfileSnapshot snapshot = Hydrate(V5Document(), out bool ok);

        Assert.That(ok, Is.True);
        Assert.That(snapshot.InventorySchemaVersion, Is.EqualTo(5));
        Assert.That(snapshot.Loadout[0].Instance.Modifiers.Value.GemSocketCount, Is.EqualTo(3));
        Assert.That(snapshot.Loadout[1].Instance.GemSockets.Kind, Is.EqualTo(GemSocketPieceKind.Shield));
        Assert.That(snapshot.Loadout[1].Instance.GemSocketCount, Is.EqualTo(2));
        Assert.That(snapshot.Loadout[2].Instance.GemSocketCount, Is.EqualTo(5));
        Assert.That(snapshot.Loadout[2].Instance.ArmorUpgradeLevel, Is.EqualTo(2));
        Assert.That(snapshot.Stash[0].Instance.GemSocketCount, Is.EqualTo(1));
    }

    [Test]
    public void V5_Hydration_RejectsAGemIdSharedBetweenAPieceSocketAndALooseGem()
    {
        string loose = ",{\"slot\":4,\"lootId\":\"" + Fortitude + "\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(500) + "\",\"origin\":\"town\"}}";

        Hydrate(V5Document(loose), out bool ok);

        Assert.That(ok, Is.False);
    }

    [Test]
    public void V4_Hydration_RejectsASocketedArmor_AndAFutureSchemaIsUnsupported()
    {
        string v4 = V5Document().Replace("\"inventorySchemaVersion\":5", "\"inventorySchemaVersion\":4");
        string v9 = V5Document().Replace("\"inventorySchemaVersion\":5", "\"inventorySchemaVersion\":9");

        Hydrate(v4, out bool v4Ok);
        Hydrate(v9, out bool v9Ok);

        Assert.That(v4Ok, Is.False);
        Assert.That(v9Ok, Is.False);
    }

    // --- Local save schema 17 (schema 18 raises the inventory schema bound to 6, TASK-348) ---------------------------

    [Test]
    public void LocalSave_Schema17_CarriesInventorySchema5_AndStillLoadsUnchanged()
    {
        LocalProfileSnapshot snapshot = Hydrate(V5Document(), out bool ok);
        Assert.That(ok, Is.True);

        string encoded = LocalProfileSaveCodec.Encode(snapshot);
        string asV17 = encoded.Replace(CurrentSchemaField, "\"schemaVersion\": 17");

        Assert.That(LocalProfileSnapshot.CurrentSchemaVersion, Is.EqualTo(21));
        Assert.That(JObject.Parse(encoded).Value<int>("schemaVersion"), Is.EqualTo(21));
        Assert.That(JObject.Parse(encoded).Value<int>("inventorySchemaVersion"), Is.EqualTo(5));
        Assert.That(asV17, Is.Not.EqualTo(encoded));
        Assert.That(LocalProfileSaveCodec.TryDecode(asV17, Profile, Catalog, out LocalProfileSnapshot loaded, out _, out string error), Is.True, error);
        Assert.That(loaded.InventorySchemaVersion, Is.EqualTo(5));
        Assert.That(loaded.Loadout, Is.EqualTo(snapshot.Loadout));
        Assert.That(loaded.Stash, Is.EqualTo(snapshot.Stash));
        Assert.That(LocalProfileSaveCodec.Encode(loaded), Is.EqualTo(encoded), "A 17 save is rewritten as the current schema without changing its content.");
    }

    [Test]
    public void LocalSave_Schema16_CannotClaimInventorySchema5()
    {
        string encoded = LocalProfileSaveCodec.Encode(Hydrate(V5Document(), out _));
        string asV16 = encoded.Replace(CurrentSchemaField, "\"schemaVersion\": 16");

        Assert.That(asV16, Is.Not.EqualTo(encoded));
        Assert.That(LocalProfileSaveCodec.TryDecode(asV16, Profile, Catalog, out _, out _, out string error), Is.False);
        Assert.That(error, Does.Contain("inventory schema"));
    }

    [Test]
    public void LocalSave_Schema17_RejectsAnInventorySchemaBeyondFive()
    {
        string encoded = LocalProfileSaveCodec.Encode(Hydrate(V5Document(), out _));
        string beyond = encoded.Replace(CurrentSchemaField, "\"schemaVersion\": 17").Replace("\"inventorySchemaVersion\": 5", "\"inventorySchemaVersion\": 6");

        Assert.That(beyond, Is.Not.EqualTo(encoded));
        Assert.That(LocalProfileSaveCodec.TryDecode(beyond, Profile, Catalog, out _, out _, out _), Is.False);
    }

    [Test]
    public void LocalSave_Schema18_RejectsAnInventorySchemaBeyondMaxSupported()
    {
        string encoded = LocalProfileSaveCodec.Encode(Hydrate(V5Document(), out _));
        string beyond = encoded.Replace("\"inventorySchemaVersion\": 5", $"\"inventorySchemaVersion\": {ApplicationStashServiceBootstrapper.MaxInventorySchemaVersion + 1}");

        Assert.That(beyond, Is.Not.EqualTo(encoded));
        Assert.That(LocalProfileSaveCodec.TryDecode(beyond, Profile, Catalog, out _, out _, out _), Is.False);
    }

    [Test]
    public void LocalSave_Schema16_WithInventorySchema4_StillLoads()
    {
        string v4 = "{\"inventorySchemaVersion\":4,\"revision\":1,\"loadout\":[{\"slot\":0,\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(1) +
            "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":" + Gems(2, 600) + "}}}]}";
        LocalProfileSnapshot snapshot = Hydrate(v4, out bool ok);
        Assert.That(ok, Is.True);
        string asV16 = LocalProfileSaveCodec.Encode(snapshot).Replace(CurrentSchemaField, "\"schemaVersion\": 16");

        Assert.That(LocalProfileSaveCodec.TryDecode(asV16, Profile, Catalog, out LocalProfileSnapshot loaded, out _, out string error), Is.True, error);
        Assert.That(loaded.InventorySchemaVersion, Is.EqualTo(4));
        Assert.That(loaded.Loadout[0].Instance.GemSocketCount, Is.EqualTo(2));
    }

    // --- Extraction of socketed pieces (TASK-344 T6a-5) ---------------------------------------------------------------

    private static WeaponGemSocket[] RaidGems(int count)
    {
        var sockets = new WeaponGemSocket[count];
        for (int i = 0; i < count; i++)
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(i % 2 == 0 ? Fortitude : Swiftness), out sockets[i], out string error), Is.True, error);
        return sockets;
    }

    private static EquipmentInstance RaidPiece(GemSocketPieceKind kind, int sockets, int level)
    {
        Assert.That(GemSocketSet.TryCreate(kind, RaidGems(sockets), out GemSocketSet set, out string error), Is.True, error);
        return new EquipmentInstance(null, null, kind == GemSocketPieceKind.Shield ? 0 : level, set);
    }

    private (LocalProfileStore store, InMemoryLocalProfileRepository repository) StoreOnSchema(int schema)
    {
        var repository = new InMemoryLocalProfileRepository();
        Assert.That(repository.Initialize(Profile, Catalog), Is.True);
        var store = new LocalProfileStore(repository, Profile, Catalog);
        Assert.That(store.ReconcileRemoteState(new InventoryData
        {
            inventorySchemaVersion = schema, stash = new InventoryItemData[0], loadout = new InventoryItemData[0], revision = 1
        }, null, Catalog, null), Is.EqualTo(StashOperationResult.Success));
        return (store, repository);
    }

    // The pending extraction is the durable retry record of the commit. It is saved with the pieces the Raid returned (ID-less, the
    // gems carry their lootId only) and read back on the next login, so its reader must accept the same schema 5 forms as the
    // loadout and the prepared equipment do.
    [Test]
    public void PendingExtraction_WithSocketedPieces_SurvivesTheLocalSaveRoundTrip()
    {
        var (store, repository) = StoreOnSchema(5);
        var receipt = new ExtractionReceipt("raid_t6a5", Profile, 1);
        var items = new[]
        {
            new StashItem(new LootId("shield"), 1, -1, RaidPiece(GemSocketPieceKind.Shield, 2, 0)),
            new StashItem(new LootId("placeholder_armor"), 1, -1, RaidPiece(GemSocketPieceKind.Chest, 5, 2)),
            new StashItem(new LootId("placeholder_helmet"), 1, -1, RaidPiece(GemSocketPieceKind.Helmet, 0, 3)),
        };
        PreparedEquipmentLoadout prepared = default;
        prepared = prepared.With(EquipmentSlot.Gloves, new LootId("placeholder_gloves"), RaidPiece(GemSocketPieceKind.Gloves, 2, 1));
        Assert.That(store.TryCommitExtraction(receipt, items, prepared, 0, 1, 0), Is.EqualTo(StashOperationResult.Success));

        string encoded = LocalProfileSaveCodec.Encode(repository.Snapshot);
        bool decoded = LocalProfileSaveCodec.TryDecode(encoded, Profile, Catalog, out LocalProfileSnapshot loaded, out _, out string error);

        Assert.That(decoded, Is.True, error);
        PendingExtractionCommit pending = loaded.PendingExtractionCommit;
        Assert.That(pending, Is.Not.Null);
        Assert.That(pending.Items.Select(item => item.Instance?.GemSocketCount ?? 0), Is.EqualTo(new[] { 2, 5, 0 }));
        Assert.That(pending.Items[1].Instance.ArmorUpgradeLevel, Is.EqualTo(2));
        Assert.That(pending.Items[2].Instance.ArmorUpgradeLevel, Is.EqualTo(3));
        Assert.That(pending.PreparedEquipment.GetInstance(EquipmentSlot.Gloves).GemSocketCount, Is.EqualTo(2));
        Assert.That(pending.PreparedEquipment.GetInstance(EquipmentSlot.Gloves).ArmorUpgradeLevel, Is.EqualTo(1));
        Assert.That(LocalProfileSaveCodec.Encode(loaded), Is.EqualTo(encoded), "The pending commit round-trips byte for byte.");
    }

    [Test]
    public void PendingExtraction_WithAWeaponOfFourSockets_SurvivesTheLocalSaveRoundTrip()
    {
        var (store, repository) = StoreOnSchema(5);
        var receipt = new ExtractionReceipt("raid_t6a5_weapon", Profile, 1);
        Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, RaidGems(4), out GemSocketSet set, out string error), Is.True, error);
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set, out var weapon, out error), Is.True, error);
        var items = new[] { new StashItem(new LootId("rapier"), 1, -1, new EquipmentInstance(null, weapon)) };
        Assert.That(store.TryCommitExtraction(receipt, items, default, 0, 1, 0), Is.EqualTo(StashOperationResult.Success));

        string encoded = LocalProfileSaveCodec.Encode(repository.Snapshot);

        Assert.That(LocalProfileSaveCodec.TryDecode(encoded, Profile, Catalog, out LocalProfileSnapshot loaded, out _, out error), Is.True, error);
        Assert.That(loaded.PendingExtractionCommit.Items[0].Instance.GemSocketCount, Is.EqualTo(4));
    }

    [Test]
    public void PendingExtraction_OfAWeaponWithTwoSockets_AndALeveledPiece_StillRoundTripsOnSchemaFour()
    {
        var (store, repository) = StoreOnSchema(4);
        var receipt = new ExtractionReceipt("raid_t6a5_old", Profile, 1);
        Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, RaidGems(2), out GemSocketSet set, out string error), Is.True, error);
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set, out var weapon, out error), Is.True, error);
        var items = new[]
        {
            new StashItem(new LootId("rapier"), 1, -1, new EquipmentInstance(null, weapon)),
            new StashItem(new LootId("placeholder_armor"), 1, -1, new EquipmentInstance(null, null, 2)),
        };
        Assert.That(store.TryCommitExtraction(receipt, items, default, 0, 1, 0), Is.EqualTo(StashOperationResult.Success));

        string encoded = LocalProfileSaveCodec.Encode(repository.Snapshot);

        Assert.That(LocalProfileSaveCodec.TryDecode(encoded, Profile, Catalog, out LocalProfileSnapshot loaded, out _, out error), Is.True, error);
        Assert.That(loaded.PendingExtractionCommit.Items[0].Instance.GemSocketCount, Is.EqualTo(2));
        Assert.That(loaded.PendingExtractionCommit.Items[1].Instance.ArmorUpgradeLevel, Is.EqualTo(2));
    }

    // --- Raid transport stays capped at two weapon sockets; anything else is an explicit error --------------------

    private LootDefinitionCatalog _raidCatalog;

    /// <summary>A small catalog (the Raid word needs fewer than 256 entries); the packed weapons here have no gems.</summary>
    private LootDefinitionCatalog RaidCatalog
    {
        get
        {
            if (_raidCatalog != null) return _raidCatalog;
            _raidCatalog = UnityEngine.ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            Set(_raidCatalog, "_definitions", new System.Collections.Generic.List<LootDefinition>());
            Set(_raidCatalog, "_isCacheDirty", true);
            return _raidCatalog;
        }
    }

    [TearDown]
    public void DestroyRaidCatalog()
    {
        if (_raidCatalog != null) UnityEngine.Object.DestroyImmediate(_raidCatalog);
        _raidCatalog = null;
    }

    private static void Set(object target, string name, object value)
    {
        var field = target.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, name);
        field.SetValue(target, value);
    }

    [TestCase(3)]
    [TestCase(4)]
    public void RaidPacking_RejectsAWeaponWithMoreThanTwoSockets_WithAnExplicitError(int count)
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, count, out GemSocketSet sockets, out _);
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, sockets, out var weapon, out string createError);
        Assert.That(createError, Is.Null);

        Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(weapon, CharacterAttribute.Strength, RaidCatalog, out var data, out string error), Is.False);

        Assert.That(error, Does.Contain("Raid"));
        Assert.That(data.IsEmpty, Is.True);
    }

    [Test]
    public void RaidWord_WithASocketCountAboveTwo_IsRejectedOnResolve()
    {
        var word = WeaponInstanceModifiersNetworkData.FromPacked(3 << 12);

        Assert.That(word.TryResolve(RaidCatalog, CharacterAttribute.Strength, out _, out string error), Is.False);
        Assert.That(error, Is.Not.Empty);
    }

    [Test]
    public void RaidPacking_StillPacksAWeaponWithTwoSockets()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet sockets, out _);
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, sockets, out var weapon, out _);

        Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(weapon, CharacterAttribute.Strength, RaidCatalog, out var data, out string error), Is.True, error);
        Assert.That(data.TryResolve(RaidCatalog, CharacterAttribute.Strength, out var resolved, out error), Is.True, error);
        Assert.That(resolved.GemSocketCount, Is.EqualTo(2));
    }

    // TASK-344 T6a-4 (deliberate change): the Raid record carries every piece up to its maximum, so the transport gate admits
    // sockets on every piece and four on a weapon. It still names the Raid when a set cannot be represented.
    [TestCase(GemSocketPieceKind.Shield)]
    [TestCase(GemSocketPieceKind.Chest)]
    [TestCase(GemSocketPieceKind.Gloves)]
    [TestCase(GemSocketPieceKind.Helmet)]
    [TestCase(GemSocketPieceKind.Boots)]
    public void RaidTransport_AdmitsAnyPieceWithItsSockets(GemSocketPieceKind kind)
    {
        GemSocketSet.TryCreate(kind, 1, out GemSocketSet sockets, out _);
        var instance = new EquipmentInstance(Id(1), null, 0, sockets);

        Assert.That(instance.TryValidateRaidTransport(out string error), Is.True, error);
    }

    [Test]
    public void RaidTransport_AdmitsPiecesWithoutSockets_AndWeaponsUpToFour()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 2, out GemSocketSet two, out _);
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, two, out var weapon, out _);
        GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 4, out GemSocketSet four, out _);
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, four, out var big, out _);

        Assert.That(new EquipmentInstance(Id(1), null, 3).TryValidateRaidTransport(out _), Is.True);
        Assert.That(new EquipmentInstance(Id(1), weapon).TryValidateRaidTransport(out _), Is.True);
        Assert.That(new EquipmentInstance(Id(1), big).TryValidateRaidTransport(out string error), Is.True, error);
    }

    [Test]
    public void RaidAdmissionDto_RejectsMoreThanTwoWeaponSockets_AndArmorSockets_WithExplicitErrors()
    {
        var weapon = JsonConvert.DeserializeObject<WeaponInstanceModifiersData>("{\"gemSocketCount\":3,\"gems\":" + Empty(3) + "}");
        var armor = JsonConvert.DeserializeObject<WeaponInstanceModifiersData>("{\"upgradeLevel\":1,\"gemSocketCount\":1,\"gems\":[null]}");

        Assert.That(weapon.TryToTransportModifiers(out _, out string weaponError), Is.False);
        Assert.That(weaponError, Does.Contain("Raid"));
        Assert.That(armor.TryToArmorLevel(out _, out string armorError), Is.False);
        Assert.That(armorError, Does.Contain("Raid"));
    }

    [Test]
    public void RaidAdmissionDto_StillAcceptsTwoWeaponSockets()
    {
        var weapon = JsonConvert.DeserializeObject<WeaponInstanceModifiersData>("{\"gemSocketCount\":2,\"gems\":" + Empty(2) + "}");

        Assert.That(weapon.TryToTransportModifiers(out var parsed, out string error), Is.True, error);
        Assert.That(parsed.GemSocketCount, Is.EqualTo(2));
    }

    // --- Remaining wire writers never drop sockets ----------------------------------------------------------------

    [Test]
    public void PublishBody_KeepsArmorSocketsIdFree_InsteadOfDroppingThem()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Helmet, new[] { Gem(700) }, out GemSocketSet helmet, out _);
        var request = new PublishExtractionResultRequest
        {
            raidId = "raid", resultId = "raid:profile:1", resultSequence = 1, targetCharacterId = "profile",
            items = new[]
            {
                new InventoryItemData { lootId = "placeholder_helmet", amount = 1, instance = EquipmentInstanceData.FromInstance(new EquipmentInstance(null, null, 1, helmet)) }
            },
            preparedEquipment = PreparedEquipmentData.FromLoadout(default),
            experienceGranted = 0, issuedAt = "now", hostSignature = ""
        };

        JObject body = JObject.Parse(InventoryRequestJson.Encode(request));

        Assert.That(body["items"][0]["modifiers"].ToString(Formatting.None),
            Is.EqualTo("{\"upgradeLevel\":1,\"gemSocketCount\":1,\"gems\":[\"" + Fortitude + "\"]}"));
    }

    // --- Equipment instance identity ------------------------------------------------------------------------------

    [Test]
    public void EquipmentInstance_PieceSockets_TakePartInEquality()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Boots, 1, out GemSocketSet one, out _);
        GemSocketSet.TryCreate(GemSocketPieceKind.Boots, 2, out GemSocketSet two, out _);

        Assert.That(new EquipmentInstance(Id(1), null, 1, one), Is.EqualTo(new EquipmentInstance(Id(1), null, 1, one)));
        Assert.That(new EquipmentInstance(Id(1), null, 1, one), Is.Not.EqualTo(new EquipmentInstance(Id(1), null, 1, two)));
        Assert.That(new EquipmentInstance(Id(1), null, 1, one), Is.Not.EqualTo(new EquipmentInstance(Id(1), null, 1)));
    }

    [Test]
    public void EquipmentInstance_RejectsInconsistentSocketOwnership()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 1, out GemSocketSet weaponSockets, out _);
        GemSocketSet.TryCreate(GemSocketPieceKind.Shield, 1, out GemSocketSet shield, out _);
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, weaponSockets, out var weapon, out _);

        Assert.Throws<ArgumentException>(() => new EquipmentInstance(Id(1), weapon, 0, shield));
        Assert.Throws<ArgumentException>(() => new EquipmentInstance(Id(1), null, 0, weaponSockets));
        Assert.Throws<ArgumentException>(() => new EquipmentInstance(Id(1), null, 2, shield));
    }
}
#endif
