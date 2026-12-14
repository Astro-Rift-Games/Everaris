#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-348 S1, S2, S5 (T2): backend inventory schema 6 carries the optional elemental <c>modifiers.imbue</c> on physical weapons,
/// shields and armor pieces. A document without it serializes exactly as before; the Raid transport and schema 5 or older
/// reject it explicitly instead of dropping it; the local profile save keeps it.
/// </summary>
public sealed class EquipmentImbuingPersistenceTests
{
    private const string FireJson = "{\"element\":\"FIRE\"}";
    private static readonly ProfileId Profile = new("49494949494949494949494949494949");

    private LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private LootDefinition Def(string id)
    {
        Assert.That(Catalog.TryGet(id, out LootDefinition definition), Is.True, id);
        return definition;
    }

    private static string Id(int n) => n.ToString("x").PadLeft(24, 'a');
    private static string Json(EquipmentInstanceData data) => JsonConvert.SerializeObject(data);
    private static string Modifiers(EquipmentInstance instance) => JObject.Parse(Json(EquipmentInstanceData.FromInstance(instance)))["modifiers"].ToString(Formatting.None);
    private static JToken ModifiersToken(EquipmentInstance instance) => JObject.Parse(Json(EquipmentInstanceData.FromInstance(instance)))["modifiers"];

    private static GemSocketSet Sockets(GemSocketPieceKind kind, int count)
    {
        Assert.That(GemSocketSet.TryCreate(kind, count, out GemSocketSet set, out string error), Is.True, error);
        return set;
    }

    private static EquipmentInstance ImbuedWeapon(EquipmentImbue imbue, int sockets = 0)
    {
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, Sockets(GemSocketPieceKind.Weapon, sockets), imbue,
            out var weapon, out string error), Is.True, error);
        return new EquipmentInstance(Id(1), weapon);
    }

    private bool Parse(string lootId, string modifiers, bool pieceSockets, bool imbue, out EquipmentInstance instance, out string error)
    {
        string json = "{\"instanceId\":\"" + Id(1) + "\",\"modifiers\":" + modifiers + "}";
        var data = JsonConvert.DeserializeObject<EquipmentInstanceData>(json);
        return data.TryToInstance(Def(lootId), true, out instance, out error, Catalog, requireGemIdentity: true, pieceSockets: pieceSockets, imbue: imbue);
    }

    // ---- writing: the exact shapes -----------------------------------------------------------------------------------

    [Test]
    public void AnImbuedWeapon_WritesTheImbuingAfterItsSocketFields()
    {
        JObject modifiers = (JObject)ModifiersToken(ImbuedWeapon(new EquipmentImbue(ImbueElement.Fire), sockets: 2));

        Assert.That(string.Join(",", modifiers.Properties().Select(p => p.Name)), Is.EqualTo("primary,secondary,gemSocketCount,gems,imbue"));
        Assert.That(modifiers["imbue"].ToString(Formatting.None), Is.EqualTo(FireJson));
    }

    [Test]
    public void AnImbuedArmorWithoutSockets_WritesItsLevelEvenAtPlusZero_ThenTheImbuing()
    {
        var armor = new EquipmentInstance(Id(1), null, 0, default, new EquipmentImbue(ImbueElement.Ice), GemSocketPieceKind.Chest);

        Assert.That(Modifiers(armor), Is.EqualTo("{\"upgradeLevel\":0,\"imbue\":{\"element\":\"ICE\"}}"));
    }

    [Test]
    public void AnImbuedArmorWithSockets_WritesLevelSocketsThenTheImbuing()
    {
        var armor = new EquipmentInstance(Id(1), null, 2, Sockets(GemSocketPieceKind.Helmet, 1), new EquipmentImbue(ImbueElement.Toxic));

        Assert.That(Modifiers(armor), Is.EqualTo("{\"upgradeLevel\":2,\"gemSocketCount\":1,\"gems\":[null],\"imbue\":{\"element\":\"TOXIC\"}}"));
    }

    [Test]
    public void AnImbuedShieldWithoutSockets_WritesTheImbuingAlone()
    {
        var shield = new EquipmentInstance(Id(1), null, 0, default, new EquipmentImbue(ImbueElement.Lightning), GemSocketPieceKind.Shield);

        Assert.That(Modifiers(shield), Is.EqualTo("{\"imbue\":{\"element\":\"LIGHTNING\"}}"));
    }

    [Test]
    public void AnImbuedShieldWithSockets_WritesTheSocketFieldsThenTheImbuing()
    {
        var shield = new EquipmentInstance(Id(1), null, 0, Sockets(GemSocketPieceKind.Shield, 2), new EquipmentImbue(ImbueElement.Fire));

        Assert.That(Modifiers(shield), Is.EqualTo("{\"gemSocketCount\":2,\"gems\":[null,null],\"imbue\":{\"element\":\"FIRE\"}}"));
    }

    // ---- writing: a piece without an imbuing serializes exactly as before ---------------------------------------------

    [Test]
    public void WithoutAnImbuing_EveryPieceShapeSerializesExactlyAsBefore()
    {
        var weapon = (JObject)ModifiersToken(ImbuedWeapon(default, sockets: 2));
        Assert.That(string.Join(",", weapon.Properties().Select(p => p.Name)), Is.EqualTo("primary,secondary,gemSocketCount,gems"));
        Assert.That(Modifiers(new EquipmentInstance(Id(1), null, 2)), Is.EqualTo("{\"upgradeLevel\":2}"));
        Assert.That(Modifiers(new EquipmentInstance(Id(1), null, 0, Sockets(GemSocketPieceKind.Helmet, 1))),
            Is.EqualTo("{\"upgradeLevel\":0,\"gemSocketCount\":1,\"gems\":[null]}"));
        Assert.That(Modifiers(new EquipmentInstance(Id(1), null, 0, Sockets(GemSocketPieceKind.Shield, 2))),
            Is.EqualTo("{\"gemSocketCount\":2,\"gems\":[null,null]}"));
        Assert.That(ModifiersToken(new EquipmentInstance(Id(1)))?.Type ?? JTokenType.Null, Is.EqualTo(JTokenType.Null), "A plain piece has no modifiers.");
    }

    [Test]
    public void WithoutAnImbuing_NoWriterEmitsTheImbueKey()
    {
        var weapon = ImbuedWeapon(default, sockets: 1);
        var item = new StashItem(new LootId("rapier"), 1, 4, weapon);
        var loadout = default(PreparedEquipmentLoadout).With(EquipmentSlot.WeaponSetAMainHand, new LootId("rapier"), weapon);

        Assert.That(JsonConvert.SerializeObject(EquipmentInstanceData.FromItem(item)), Does.Not.Contain("imbue"));
        Assert.That(JsonConvert.SerializeObject(PreparedEquipmentData.FromLoadout(loadout)), Does.Not.Contain("imbue"));
        Assert.That(JsonConvert.SerializeObject(WeaponInstanceModifiersData.FromModifiers(weapon.Modifiers.Value)), Does.Not.Contain("imbue"));
        Assert.That(JsonConvert.SerializeObject(WeaponInstanceModifiersData.FromPieceSockets(Sockets(GemSocketPieceKind.Chest, 2), 1)), Does.Not.Contain("imbue"));
        Assert.That(JsonConvert.SerializeObject(WeaponInstanceModifiersData.FromArmorLevel(2)), Does.Not.Contain("imbue"));
    }

    [Test]
    public void TheLocalSave_OfAProfileWithoutImbuings_NeverWritesTheImbueKey()
    {
        LocalProfileSnapshot snapshot = Hydrate(V6Document(withImbue: false), out bool ok);
        Assert.That(ok, Is.True);

        Assert.That(LocalProfileSaveCodec.Encode(snapshot), Does.Not.Contain("imbue"));
    }

    // ---- round trips -------------------------------------------------------------------------------------------------

    [TestCase("rapier", GemSocketPieceKind.Weapon, 0)]
    [TestCase("rapier", GemSocketPieceKind.Weapon, 3)]
    [TestCase("shield", GemSocketPieceKind.Shield, 0)]
    [TestCase("shield", GemSocketPieceKind.Shield, 2)]
    [TestCase("placeholder_armor", GemSocketPieceKind.Chest, 0)]
    [TestCase("placeholder_armor", GemSocketPieceKind.Chest, 5)]
    [TestCase("placeholder_gloves", GemSocketPieceKind.Gloves, 0)]
    [TestCase("placeholder_helmet", GemSocketPieceKind.Helmet, 1)]
    [TestCase("placeholder_boots", GemSocketPieceKind.Boots, 0)]
    public void AnImbuedPiece_RoundTripsByteIdentical_ForEveryEligiblePieceKind(string lootId, GemSocketPieceKind kind, int sockets)
    {
        var imbue = new EquipmentImbue(ImbueElement.Lightning);
        EquipmentInstance original = kind == GemSocketPieceKind.Weapon
            ? ImbuedWeapon(imbue, sockets)
            : new EquipmentInstance(Id(1), null, kind == GemSocketPieceKind.Shield ? 0 : 1, sockets > 0 ? Sockets(kind, sockets) : default, imbue, kind);

        string first = Json(EquipmentInstanceData.FromInstance(original));
        var reloaded = JsonConvert.DeserializeObject<EquipmentInstanceData>(first);
        Assert.That(reloaded.TryToInstance(Def(lootId), true, out EquipmentInstance restored, out string error, Catalog,
            requireGemIdentity: true, pieceSockets: true, imbue: true), Is.True, error);

        Assert.That(restored.Imbue, Is.EqualTo(imbue));
        Assert.That(restored, Is.EqualTo(original));
        Assert.That(Json(EquipmentInstanceData.FromInstance(restored)), Is.EqualTo(first));
    }

    [TestCase("FIRE", ImbueElement.Fire)]
    [TestCase("ICE", ImbueElement.Ice)]
    [TestCase("LIGHTNING", ImbueElement.Lightning)]
    [TestCase("TOXIC", ImbueElement.Toxic)]
    public void EveryElementIsAccepted(string token, ImbueElement element)
    {
        string modifiers = "{\"upgradeLevel\":0,\"imbue\":{\"element\":\"" + token + "\"}}";

        Assert.That(Parse("placeholder_armor", modifiers, true, true, out EquipmentInstance instance, out string error), Is.True, error);
        Assert.That(instance.Imbue, Is.EqualTo(new EquipmentImbue(element)));
    }

    // ---- gating: schema 6 only, eligible pieces only -----------------------------------------------------------------

    [TestCase("rapier", "{\"gemSocketCount\":0,\"gems\":[],\"imbue\":" + FireJson + "}")]
    [TestCase("shield", "{\"imbue\":" + FireJson + "}")]
    [TestCase("shield", "{\"gemSocketCount\":1,\"gems\":[null],\"imbue\":" + FireJson + "}")]
    [TestCase("placeholder_armor", "{\"upgradeLevel\":0,\"imbue\":" + FireJson + "}")]
    [TestCase("placeholder_helmet", "{\"upgradeLevel\":1,\"gemSocketCount\":1,\"gems\":[null],\"imbue\":" + FireJson + "}")]
    public void BeforeSchema6_AnImbuingIsRejectedExplicitly_NeverDropped(string lootId, string modifiers)
    {
        Assert.That(Parse(lootId, modifiers, pieceSockets: true, imbue: false, out EquipmentInstance v5, out string v5Error), Is.False);
        Assert.That(v5, Is.Null);
        Assert.That(v5Error, Does.Contain("imbuing"));
        Assert.That(Parse(lootId, modifiers, pieceSockets: false, imbue: false, out EquipmentInstance v4, out _), Is.False);
        Assert.That(v4, Is.Null);
        Assert.That(Parse(lootId, modifiers, pieceSockets: true, imbue: true, out EquipmentInstance v6, out string error), Is.True, error);
        Assert.That(v6.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
    }

    [Test]
    public void ASchema4Armor_RejectsAnImbuing_AndTheRaidTransportContractsRejectItToo()
    {
        var armor = JsonConvert.DeserializeObject<WeaponInstanceModifiersData>("{\"upgradeLevel\":1,\"imbue\":" + FireJson + "}");
        var weapon = JsonConvert.DeserializeObject<WeaponInstanceModifiersData>("{\"gemSocketCount\":0,\"gems\":[],\"imbue\":" + FireJson + "}");
        var shield = JsonConvert.DeserializeObject<WeaponInstanceModifiersData>("{\"imbue\":" + FireJson + "}");

        Assert.That(armor.TryToArmorLevel(out _, out string levelError), Is.False);
        Assert.That(levelError, Does.Contain("imbuing"));
        Assert.That(armor.TryToArmorShape(GemSocketPieceKind.Chest, null, false, out _, out _, out string shapeError), Is.False);
        Assert.That(shapeError, Does.Contain("imbuing"));
        Assert.That(shield.TryToShieldSockets(null, false, out _, out string shieldError), Is.False);
        Assert.That(shieldError, Does.Contain("imbuing"));
        Assert.That(weapon.TryToTransportModifiers(out _, out string weaponError), Is.False);
        Assert.That(weaponError, Does.Contain("imbuing"));
        Assert.That(weapon.TryToTransportModifiers(out _, out _, extendedSockets: true), Is.False, "Extended sockets alone do not admit an imbuing.");
        Assert.That(EquipmentInstanceData.TryToTransportInstance(Id(1), shield, out _, out string transportError), Is.False);
        Assert.That(transportError, Does.Contain("imbuing"));
    }

    [TestCase("training_short_sword")]
    [TestCase("training_dagger")]
    [TestCase("training_wand")]
    public void ATrainingWeapon_CannotCarryAnImbuing_EvenAtSchema6(string lootId)
    {
        string modifiers = "{\"gemSocketCount\":0,\"gems\":[],\"imbue\":" + FireJson + "}";

        Assert.That(Parse(lootId, modifiers, true, true, out EquipmentInstance instance, out string error), Is.False, lootId);

        Assert.That(instance, Is.Null);
        Assert.That(error, Does.Contain("training weapon"));
        Assert.That(Parse(lootId, "{\"gemSocketCount\":0,\"gems\":[]}", true, true, out _, out error), Is.True, error + " (without an imbuing the weapon is valid)");
    }

    [Test]
    public void TheLocalSaveAndHydration_RejectAnImbuingOnATrainingWeapon()
    {
        string encoded = LocalProfileSaveCodec.Encode(Hydrate(V6Document(), out _));

        foreach (string lootId in new[] { "training_wand", "training_short_sword" })
        {
            string swapped = encoded.Replace("\"lootId\": \"rapier\"", "\"lootId\": \"" + lootId + "\"");
            Assert.That(swapped, Is.Not.EqualTo(encoded));
            Assert.That(LocalProfileSaveCodec.TryDecode(swapped, Profile, Catalog, out _, out _, out _), Is.False, lootId);

            Hydrate(V6Document().Replace("\"lootId\":\"rapier\"", "\"lootId\":\"" + lootId + "\""), out bool ok);
            Assert.That(ok, Is.False, lootId);
        }
    }

    [TestCase("{\"element\":\"fire\"}")]
    [TestCase("{\"element\":\"Fire\"}")]
    [TestCase("{\"element\":\"WIND\"}")]
    [TestCase("{\"element\":\"SWIFTNESS\"}")]
    [TestCase("{\"element\":\"GEM_FIRE_SHARD\"}")]
    [TestCase("{\"element\":\"\"}")]
    [TestCase("null")]
    public void AnInvalidImbuingValue_IsRejectedNeverCorrected(string imbue)
    {
        string modifiers = "{\"upgradeLevel\":0,\"imbue\":" + imbue + "}";

        Assert.That(Parse("placeholder_armor", modifiers, true, true, out EquipmentInstance instance, out string error), Is.False);

        Assert.That(instance, Is.Null);
        Assert.That(error, Is.Not.Empty);
    }

    [TestCase("{\"level\":2}")]
    [TestCase("{}")]
    [TestCase("{\"element\":\"FIRE\",\"level\":0}")]
    [TestCase("{\"element\":\"FIRE\",\"level\":2}")]
    [TestCase("{\"element\":\"FIRE\",\"level\":5}")]
    [TestCase("{\"element\":\"FIRE\",\"level\":-1}")]
    [TestCase("{\"element\":\"FIRE\",\"level\":1.5}")]
    [TestCase("{\"element\":\"FIRE\",\"level\":\"1\"}")]
    [TestCase("{\"element\":\"FIRE\",\"percent\":0.05}")]
    [TestCase("{\"element\":1}")]
    [TestCase("[\"FIRE\",1]")]
    [TestCase("\"FIRE\"")]
    public void AMalformedImbuingBlock_FailsTheDocumentRead_NeverCoercedOrIgnored(string imbue)
    {
        string json = "{\"instanceId\":\"" + Id(1) + "\",\"modifiers\":{\"upgradeLevel\":0,\"imbue\":" + imbue + "}}";

        Assert.Throws(Is.InstanceOf<JsonException>(), () => JsonConvert.DeserializeObject<EquipmentInstanceData>(json));
    }

    [Test]
    public void AnAbsentImbuingBlock_IsNotAnExplicitNull()
    {
        var absent = JsonConvert.DeserializeObject<EquipmentInstanceData>("{\"instanceId\":\"" + Id(1) + "\",\"modifiers\":{\"upgradeLevel\":1}}");

        Assert.That(absent.TryToInstance(Def("placeholder_armor"), true, out EquipmentInstance instance, out string error, Catalog, true, true, true), Is.True, error);
        Assert.That(instance.HasImbue, Is.False);
    }

    [Test]
    public void AnArmorImbuing_NeedsTheLevelField_AndAShieldOnlyImbuingNeedsNothingElse()
    {
        Assert.That(Parse("placeholder_armor", "{\"imbue\":" + FireJson + "}", true, true, out _, out _), Is.False, "Armor always keeps upgradeLevel.");
        Assert.That(Parse("shield", "{\"upgradeLevel\":0,\"imbue\":" + FireJson + "}", true, true, out _, out _), Is.False, "A shield never carries upgradeLevel.");
        Assert.That(Parse("shield", "{\"gemSocketCount\":1,\"imbue\":" + FireJson + "}", true, true, out _, out _), Is.False, "A lone socket field is never accepted.");
        Assert.That(Parse("shield", "{}", true, true, out _, out _), Is.False, "An empty shield block is not an imbuing.");
    }

    [Test]
    public void AShieldImbuingBlock_DoesNotHideAnInvalidSocketBlock()
    {
        Assert.That(Parse("shield", "{\"gemSocketCount\":2,\"gems\":[null],\"imbue\":" + FireJson + "}", true, true, out _, out _), Is.False);
        Assert.That(Parse("placeholder_armor", "{\"upgradeLevel\":1,\"gemSocketCount\":0,\"gems\":[],\"imbue\":" + FireJson + "}", true, true, out _, out _), Is.False);
    }

    // ---- transport without a definition (unknown loot ids in a local cache) -------------------------------------------

    [Test]
    public void TheTransportShape_CarriesTheImbuingOnlyWhenTheCacheSchemaAllowsIt()
    {
        string[] shapes =
        {
            "{\"gemSocketCount\":1,\"gems\":[null],\"imbue\":" + FireJson + "}",
            "{\"upgradeLevel\":1,\"imbue\":" + FireJson + "}",
            "{\"imbue\":" + FireJson + "}"
        };

        foreach (string shape in shapes)
        {
            var modifiers = JsonConvert.DeserializeObject<WeaponInstanceModifiersData>(shape);

            Assert.That(EquipmentInstanceData.TryToTransportInstance(Id(1), modifiers, out _, out _, pieceSockets: true), Is.False, shape);
            Assert.That(EquipmentInstanceData.TryToTransportInstance(Id(1), modifiers, out EquipmentInstance instance, out string error, pieceSockets: true, imbue: true),
                Is.True, error + " " + shape);
            Assert.That(instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)), shape);
            Assert.That(ModifiersToken(instance)["imbue"].ToString(Formatting.None), Is.EqualTo(FireJson), shape);
        }
    }

    // ---- hydration from a backend schema 6 document ------------------------------------------------------------------

    private static string V6Document(bool withImbue = true, int schema = 6)
    {
        string Imbue(string element) => withImbue ? ",\"imbue\":{\"element\":\"" + element + "\"}" : "";
        return "{\"inventorySchemaVersion\":" + schema + ",\"revision\":3,\"loadout\":[" +
            "{\"slot\":0,\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(1) + "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[null,null]" + Imbue("FIRE") + "}}}," +
            (withImbue ? "{\"slot\":1,\"lootId\":\"shield\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(2) + "\",\"modifiers\":{\"imbue\":{\"element\":\"ICE\"}}}}," : "") +
            "{\"slot\":2,\"lootId\":\"placeholder_armor\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(3) + "\",\"modifiers\":{\"upgradeLevel\":2,\"gemSocketCount\":1,\"gems\":[null]" + Imbue("LIGHTNING") + "}}}" +
            "],\"stash\":[" +
            "{\"slot\":3,\"lootId\":\"placeholder_helmet\",\"amount\":1,\"instance\":{\"instanceId\":\"" + Id(4) + "\",\"modifiers\":{\"upgradeLevel\":0" + Imbue("TOXIC") + "}}}" +
            "],\"preparedEquipment\":{\"weaponSlot1\":{\"lootId\":\"arming_sword\",\"instance\":{\"instanceId\":\"" + Id(5) + "\",\"modifiers\":{\"gemSocketCount\":0,\"gems\":[]" + Imbue("ICE") + "}}}," +
            "\"helmet\":{\"lootId\":\"placeholder_helmet\",\"instance\":{\"instanceId\":\"" + Id(6) + "\",\"modifiers\":{\"upgradeLevel\":1" + Imbue("FIRE") + "}}}}}";
    }

    private LocalProfileSnapshot Hydrate(string json, out bool ok)
    {
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RequiresEquipmentHydration = true };
        ok = ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, JsonConvert.DeserializeObject<InventoryData>(json), null, Catalog, null);
        return snapshot;
    }

    [Test]
    public void Schema6_IsTheImbueSchema_AndSchema8TheMaximumInventorySchema()
    {
        Assert.That(ApplicationStashServiceBootstrapper.ImbueSchemaVersion, Is.EqualTo(6));
        Assert.That(ApplicationStashServiceBootstrapper.MaxInventorySchemaVersion, Is.EqualTo(8), "Per-unit traceability (US-102) raised the maximum.");
        Assert.That(ApplicationStashServiceBootstrapper.IsInstanceSchema(6), Is.True);
        Assert.That(ApplicationStashServiceBootstrapper.SupportsSlots(6), Is.True);
        Assert.That(ApplicationStashServiceBootstrapper.IsInstanceSchema(7), Is.True);
        Assert.That(ApplicationStashServiceBootstrapper.IsInstanceSchema(8), Is.True);
        Assert.That(ApplicationStashServiceBootstrapper.IsInstanceSchema(9), Is.False);
        Assert.That(ApplicationStashServiceBootstrapper.GemSocketsSchemaVersion, Is.EqualTo(5), "The socket schema keeps its number.");
    }

    [Test]
    public void V6_Hydration_KeepsTheImbuingOnEveryPiece_StoredAndPrepared()
    {
        LocalProfileSnapshot snapshot = Hydrate(V6Document(), out bool ok);

        Assert.That(ok, Is.True);
        Assert.That(snapshot.InventorySchemaVersion, Is.EqualTo(6));
        Assert.That(snapshot.Loadout[0].Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
        Assert.That(snapshot.Loadout[0].Instance.Modifiers.Value.GemSocketCount, Is.EqualTo(2), "The imbuing uses no socket.");
        Assert.That(snapshot.Loadout[1].Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice)));
        Assert.That(snapshot.Loadout[1].Instance.PieceKind, Is.EqualTo(GemSocketPieceKind.Shield));
        Assert.That(snapshot.Loadout[2].Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Lightning)));
        Assert.That(snapshot.Loadout[2].Instance.ArmorUpgradeLevel, Is.EqualTo(2));
        Assert.That(snapshot.Stash[0].Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Toxic)));
        Assert.That(snapshot.PreparedEquipment.GetInstance(EquipmentSlot.WeaponSetAMainHand).Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice)));
        Assert.That(snapshot.PreparedEquipment.GetInstance(EquipmentSlot.Helmet).Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
    }

    [Test]
    public void V5AndFuture_HydrationRejectsADocumentThatHoldsAnImbuing()
    {
        Hydrate(V6Document(schema: 5), out bool v5);
        Hydrate(V6Document(schema: 9), out bool vFuture);

        Assert.That(v5, Is.False, "An imbuing before schema 6 is an invalid document, not a lost field.");
        Assert.That(vFuture, Is.False, "A newer schema than the client knows is not read.");
    }

    [Test]
    public void V5_Hydration_StillAcceptsADocumentWithoutImbuings()
    {
        Hydrate(V6Document(withImbue: false, schema: 5), out bool v5);
        LocalProfileSnapshot v6 = Hydrate(V6Document(withImbue: false, schema: 6), out bool v6Ok);

        Assert.That(v5, Is.True);
        Assert.That(v6Ok, Is.True);
        Assert.That(v6.Loadout[0].Instance.HasImbue, Is.False);
    }

    [Test]
    public void TryNormalizeItems_AcceptsAnImbuingAtSchema6Only()
    {
        var items = JsonConvert.DeserializeObject<InventoryData>(V6Document()).loadout;

        Assert.That(ApplicationStashServiceBootstrapper.TryNormalizeItems(items, Catalog, "loadout", out var v6, 6), Is.True);
        Assert.That(ApplicationStashServiceBootstrapper.TryNormalizeItems(items, Catalog, "loadout", out _, 5), Is.False);
        Assert.That(v6[0].Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
    }

    // ---- local profile save ------------------------------------------------------------------------------------------

    [Test]
    public void TheLocalSave_KeepsTheImbuingOnEveryPiece_AndRoundTripsByteIdentical()
    {
        LocalProfileSnapshot snapshot = Hydrate(V6Document(), out bool ok);
        Assert.That(ok, Is.True);

        string encoded = LocalProfileSaveCodec.Encode(snapshot);

        Assert.That(JObject.Parse(encoded).Value<int>("inventorySchemaVersion"), Is.EqualTo(6));
        Assert.That(LocalProfileSaveCodec.TryDecode(encoded, Profile, Catalog, out LocalProfileSnapshot loaded, out _, out string error), Is.True, error);
        Assert.That(loaded.InventorySchemaVersion, Is.EqualTo(6));
        Assert.That(loaded.Loadout, Is.EqualTo(snapshot.Loadout));
        Assert.That(loaded.Stash, Is.EqualTo(snapshot.Stash));
        Assert.That(loaded.Loadout[1].Instance.Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Ice)));
        Assert.That(loaded.PreparedEquipment.GetInstance(EquipmentSlot.Helmet).Imbue, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire)));
        Assert.That(LocalProfileSaveCodec.Encode(loaded), Is.EqualTo(encoded));
    }

    [Test]
    public void TheLocalSave_RejectsAnImbuingUnderAnOlderInventorySchema()
    {
        string encoded = LocalProfileSaveCodec.Encode(Hydrate(V6Document(), out _));
        string asV5 = encoded.Replace("\"inventorySchemaVersion\": 6", "\"inventorySchemaVersion\": 5");

        Assert.That(asV5, Is.Not.EqualTo(encoded));
        Assert.That(LocalProfileSaveCodec.TryDecode(asV5, Profile, Catalog, out _, out _, out _), Is.False);
    }

    [Test]
    public void AnImbuingNeedsALocalSaveOfSchema18OrNewer_AndASchema17SaveOfInventory5StillLoadsUnchanged()
    {
        string encoded = LocalProfileSaveCodec.Encode(Hydrate(V6Document(), out _));
        Assert.That(JObject.Parse(encoded).Value<int>("schemaVersion"), Is.EqualTo(LocalProfileSnapshot.CurrentSchemaVersion));
        Assert.That(LocalProfileSnapshot.CurrentSchemaVersion, Is.EqualTo(21), "US-102: the save that carries per-unit traceability (20 added necklaces).");
        Assert.That(LocalProfileSnapshot.ImbueSaveSchemaVersion, Is.EqualTo(18), "The first save schema that may hold an imbuing at all.");

        string asV17WithInventory6 = encoded.Replace($"\"schemaVersion\": {LocalProfileSnapshot.CurrentSchemaVersion}", "\"schemaVersion\": 17");
        string asV17WithInventory5 = asV17WithInventory6.Replace("\"inventorySchemaVersion\": 6", "\"inventorySchemaVersion\": 5");
        string plain = LocalProfileSaveCodec.Encode(Hydrate(V6Document(withImbue: false, schema: 5), out _)).Replace($"\"schemaVersion\": {LocalProfileSnapshot.CurrentSchemaVersion}", "\"schemaVersion\": 17");

        Assert.That(asV17WithInventory6, Is.Not.EqualTo(encoded));
        Assert.That(LocalProfileSaveCodec.TryDecode(asV17WithInventory6, Profile, Catalog, out _, out _, out _), Is.False,
            "A save of schema 17 cannot hold inventory schema 6.");
        Assert.That(LocalProfileSaveCodec.TryDecode(asV17WithInventory5, Profile, Catalog, out _, out _, out _), Is.False,
            "A save of schema 17 carrying an imbue block is rejected, never read without it.");
        Assert.That(LocalProfileSaveCodec.TryDecode(plain, Profile, Catalog, out LocalProfileSnapshot loaded, out _, out string error), Is.True, error);
        Assert.That(loaded.InventorySchemaVersion, Is.EqualTo(5));
        Assert.That(loaded.Loadout[0].Instance.HasImbue, Is.False);
    }

    [Test]
    public void TheLocalSave_RejectsAnInventorySchemaBeyondMaxSupported()
    {
        string encoded = LocalProfileSaveCodec.Encode(Hydrate(V6Document(), out _));
        string beyond = encoded.Replace("\"inventorySchemaVersion\": 6", $"\"inventorySchemaVersion\": {ApplicationStashServiceBootstrapper.MaxInventorySchemaVersion + 1}");

        Assert.That(beyond, Is.Not.EqualTo(encoded));
        Assert.That(LocalProfileSaveCodec.TryDecode(beyond, Profile, Catalog, out _, out _, out _), Is.False);
    }

    // ---- TASK-363: the imbuing has no level (S2, S7) -----------------------------------------------------------------

    [Test]
    public void TheWireBlock_IsExactlyAnElement_AndWritesNothingElse_S2()
    {
        var read = JsonConvert.DeserializeObject<EquipmentImbueData>("{\"element\":\"FIRE\"}");

        Assert.That(read.TryToImbue(out EquipmentImbue imbue, out string error), Is.True, error);
        Assert.That(imbue.Element, Is.EqualTo(ImbueElement.Fire));
        Assert.That(JsonConvert.SerializeObject(EquipmentImbueData.FromImbue(imbue)), Is.EqualTo("{\"element\":\"FIRE\"}"));
    }

    [TestCase("{\"element\":\"FIRE\",\"level\":3}")]
    [TestCase("{\"element\":\"ICE\",\"level\":1}")]
    [TestCase("{\"element\":\"FIRE\",\"percent\":0.12}")]
    public void AnImbuingBlockThatKeepsALevelOrAnyExtraKey_FailsTheDocumentRead_NeverStripped(string imbue)
    {
        string json = "{\"instanceId\":\"" + Id(1) + "\",\"modifiers\":{\"upgradeLevel\":0,\"imbue\":" + imbue + "}}";

        Assert.Throws(Is.InstanceOf<JsonException>(), () => JsonConvert.DeserializeObject<EquipmentInstanceData>(json));
    }

    [Test]
    public void AnImbuedPiece_WritesOnlyItsElement_ForEveryEligibleShape_S2()
    {
        var weapon = Modifiers(ImbuedWeapon(new EquipmentImbue(ImbueElement.Fire), sockets: 1));
        var shield = Modifiers(new EquipmentInstance(Id(1), null, 0, default, new EquipmentImbue(ImbueElement.Ice), GemSocketPieceKind.Shield));

        Assert.That(weapon, Does.Contain("\"imbue\":{\"element\":\"FIRE\"}"));
        Assert.That(shield, Is.EqualTo("{\"imbue\":{\"element\":\"ICE\"}}"));
        Assert.That(weapon + shield, Does.Not.Contain("level\":3").And.Not.Contain("\"level\":2"));
    }

    private static readonly (string element, int level, ImbueElement parsed)[] LegacyImbues =
    {
        ("FIRE", 1, ImbueElement.Fire), ("ICE", 2, ImbueElement.Ice), ("TOXIC", 4, ImbueElement.Toxic), ("LIGHTNING", 3, ImbueElement.Lightning)
    };

    /// <summary>A local save of schema 18 (the last one that wrote an imbuing level) built from a current save of plain pieces.</summary>
    private JObject LegacySchema18SaveWithLevels()
    {
        JObject save = JObject.Parse(LocalProfileSaveCodec.Encode(Hydrate(V6Document(withImbue: false), out bool ok)));
        Assert.That(ok, Is.True);
        save["schemaVersion"] = 18;
        void Imbue(JToken item, int index)
        {
            // A plain armor piece at +0 is saved without modifiers; an imbued one carries its upgrade level beside the imbuing.
            var modifiers = item["instance"]["modifiers"] as JObject;
            if (modifiers == null) item["instance"]["modifiers"] = modifiers = new JObject { ["upgradeLevel"] = 0 };
            modifiers["imbue"] = new JObject { ["element"] = LegacyImbues[index].element, ["level"] = LegacyImbues[index].level };
        }
        Imbue(save["loadout"][0], 0);
        Imbue(save["loadout"][1], 1);
        Imbue(save["stash"][0], 2);
        foreach (JObject modifiers in ((JContainer)save["preparedEquipment"]).Descendants().OfType<JProperty>()
            .Where(p => p.Name == "modifiers" && p.Value is JObject).Select(p => (JObject)p.Value).ToList())
            modifiers["imbue"] = new JObject { ["element"] = LegacyImbues[3].element, ["level"] = LegacyImbues[3].level };
        return save;
    }

    [Test]
    public void ASchema18SaveWithLevels_LoadsKeepingTheElements_AndResavesWithoutAnyLevel_S7()
    {
        JObject legacy = LegacySchema18SaveWithLevels();
        Assert.That(legacy.Descendants().OfType<JProperty>().Count(p => p.Name == "level" && p.Parent is JObject o && o.ContainsKey("element")),
            Is.GreaterThanOrEqualTo(4), "Control: the legacy save really holds levels.");

        Assert.That(LocalProfileSaveCodec.TryDecode(legacy.ToString(), Profile, Catalog, out LocalProfileSnapshot loaded, out _, out string error), Is.True, error);

        Assert.That(loaded.Loadout[0].Instance.Imbue.Element, Is.EqualTo(ImbueElement.Fire));
        Assert.That(loaded.Loadout[1].Instance.Imbue.Element, Is.EqualTo(ImbueElement.Ice));
        Assert.That(loaded.Stash[0].Instance.Imbue.Element, Is.EqualTo(ImbueElement.Toxic));
        Assert.That(loaded.PreparedEquipment.GetInstance(EquipmentSlot.Helmet).Imbue.Element, Is.EqualTo(ImbueElement.Lightning));
        Assert.That(loaded.SchemaVersion, Is.EqualTo(LocalProfileSnapshot.CurrentSchemaVersion));

        JObject resaved = JObject.Parse(LocalProfileSaveCodec.Encode(loaded));
        Assert.That(resaved.Value<int>("schemaVersion"), Is.EqualTo(LocalProfileSnapshot.CurrentSchemaVersion));
        var imbues = resaved.Descendants().OfType<JProperty>().Where(p => p.Name == "imbue").Select(p => (JObject)p.Value).ToList();
        Assert.That(imbues, Is.Not.Empty);
        Assert.That(imbues.Select(i => string.Join(",", i.Properties().Select(p => p.Name))), Has.All.EqualTo("element"));
        Assert.That(LocalProfileSaveCodec.TryDecode(resaved.ToString(), Profile, Catalog, out LocalProfileSnapshot again, out _, out error), Is.True, error);
        Assert.That(again.Loadout, Is.EqualTo(loaded.Loadout));
    }

    [Test]
    public void ASchema18SaveWithAnOutOfRangeLevel_IsStillRejected_NeverRepaired()
    {
        JObject legacy = LegacySchema18SaveWithLevels();
        legacy["loadout"][0]["instance"]["modifiers"]["imbue"]["level"] = 9;

        Assert.That(LocalProfileSaveCodec.TryDecode(legacy.ToString(), Profile, Catalog, out _, out _, out _), Is.False);
    }

    [Test]
    public void ASaveOfTheCurrentSchema_ThatStillHoldsALevel_IsRejected_NeverStripped()
    {
        JObject current = JObject.Parse(LocalProfileSaveCodec.Encode(Hydrate(V6Document(withImbue: false), out _)));
        ((JObject)current["loadout"][0]["instance"]["modifiers"])["imbue"] = new JObject { ["element"] = "FIRE", ["level"] = 2 };
        current["schemaVersion"] = LocalProfileSnapshot.CurrentSchemaVersion;

        Assert.That(LocalProfileSaveCodec.TryDecode(current.ToString(), Profile, Catalog, out _, out _, out _), Is.False);
    }

    // ---- pieces that differ only by their imbuing stay different pieces ------------------------------------------------

    [Test]
    public void TwoHydratedSnapshots_ThatDifferOnlyByAnImbuing_AreNotEqual()
    {
        LocalProfileSnapshot with = Hydrate(V6Document(), out _);
        LocalProfileSnapshot without = Hydrate(V6Document(withImbue: false), out _);

        Assert.That(with.Loadout[0].Instance, Is.Not.EqualTo(without.Loadout[0].Instance));
        Assert.That(with.Stash[0], Is.Not.EqualTo(without.Stash[0]));
    }
}
#endif
