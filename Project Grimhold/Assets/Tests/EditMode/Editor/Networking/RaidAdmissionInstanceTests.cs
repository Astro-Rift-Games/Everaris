#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using System.Text;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

public sealed class RaidAdmissionInstanceTests
{
    private LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    [Test]
    public void LocalReservation_ProjectsDistinctUnitsAndPreparedReferencesWithoutDurableIds()
    {
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, 2,
            default, default, out var sockets, out _);
        var sword = new LootId("arming_sword");
        var first = new EquipmentInstance("000000000000000000000001", sockets);
        var second = new EquipmentInstance("000000000000000000000002", default(WeaponInstanceModifiers));
        var prepared = default(PreparedEquipmentLoadout).With(EquipmentSlot.WeaponSetAMainHand, sword, first)
            .With(EquipmentSlot.WeaponSetBMainHand, sword, second);
        var reservation = new PendingLoadoutReservation("0123456789abcdef0123456789abcdef", new[] {
            new StashItem(sword, 1, 9, first), new StashItem(sword, 1, 2, second),
            new StashItem(new LootId("RES_WITHERED_BONE"), 3, 4), new StashItem(new LootId("RES_WITHERED_BONE"), 2, 7) }, prepared);
        RaidCode.TryParse("123456", out var code);
        Assert.That(RaidAdmissionData.TryCreate(code, new ProfileId("profile"), reservation,
            ProgressionBalanceDefaults.InitialCharacterAttributeState, 1, 0, 0, out var admission), Is.True);
        Assert.That(admission.ReservedLoadout.Count, Is.EqualTo(5));
        Assert.That(admission.ReservedLoadout.Count(e => e.LootId == sword && e.Amount == 1), Is.EqualTo(4));
        Assert.That(admission.ReservedLoadout.Single(e => e.LootId == new LootId("RES_WITHERED_BONE")).Amount, Is.EqualTo(5));
        Assert.That(admission.WeaponSetAMainHandEntryIndexPlusOne, Is.Not.EqualTo(admission.WeaponSetBMainHandEntryIndexPlusOne));
        Assert.That(RaidAdmissionDataCodec.TryEncode(admission, out var bytes), Is.True);
        Assert.That(RaidAdmissionDataCodec.TryDecode(bytes, out var decoded), Is.True);
        Assert.That(decoded.ReservedLoadout, Is.EqualTo(admission.ReservedLoadout));
        Assert.That(Encoding.UTF8.GetString(bytes), Does.Not.Contain(first.InstanceId).And.Not.Contain(second.InstanceId));
        Assert.That(reservation.Items.Count, Is.EqualTo(4));
        Assert.That(reservation.Items[0].Instance, Is.SameAs(first));
        Assert.That(reservation.PreparedEquipment.GetInstance(EquipmentSlot.WeaponSetBMainHand), Is.SameAs(second));
    }

    [Test]
    public void SignedMaximumCapacitySnapshot_DecodesThirtyInventoryAndFourPreparedWeapons()
    {
        var payload = RaidAdmissionPayloadChunkingTests.CreateMaximumCapacityTicket();
        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(payload, out var ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out var admission), Is.True);
        Assert.That(admission.ReservedLoadout.Count, Is.EqualTo(34));
        Assert.That(admission.ReservedLoadout.All(e => e.Amount == 1), Is.True);
        Assert.That(admission.EntryIndicesPlusOne.Where(i => i > 0).Distinct().Count(), Is.EqualTo(4));
        Assert.That(RaidAdmissionDataCodec.TryEncode(admission, out var bytes), Is.True);
        Assert.That(RaidAdmissionDataCodec.TryDecode(bytes, out var decoded), Is.True);
        Assert.That(decoded.ReservedLoadout, Is.EqualTo(admission.ReservedLoadout));
    }

    [TestCase("bad-grade")]
    [TestCase("bad-sockets")]
    [TestCase("instance-id")]
    public void SignedSnapshot_RejectsMalformedModifierOrDurableIdentity(string mutation)
    {
        string raw = Encoding.UTF8.GetString(RaidAdmissionPayloadChunkingTests.CreateMaximumCapacityTicket());
        string body = raw.Split('.')[0].Replace('-', '+').Replace('_', '/');
        body = body.PadRight((body.Length + 3) / 4 * 4, '=');
        var json = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(body)));
        var item = json["snapshot"]["items"][0];
        if (mutation == "bad-grade") item["modifiers"]["primary"]["grade"] = "Z";
        if (mutation == "bad-sockets") item["modifiers"]["gemSocketCount"] = 3;
        if (mutation == "instance-id") item["instanceId"] = "000000000000000000000001";
        string changed = Convert.ToBase64String(Encoding.UTF8.GetBytes(json.ToString(Newtonsoft.Json.Formatting.None)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + new string('0', 64);
        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(changed, out _), Is.False);
    }

    // TASK-344 T6a-4: the Raid carries every socket of every piece (weapon 4, shield 4, chest 5, gloves 2, helmet 1, boots 2) and
    // the armor level. Whatever a piece cannot hold is rejected explicitly instead of being dropped.

    private const string SocketAttributes = "\"characterAttributes\":{\"vitality\":5,\"resistance\":5,\"strength\":5,\"dexterity\":5,\"intelligence\":5,\"luck\":5,\"availablePoints\":0},\"preparedAbilities\":{}";
    private const string OneSocket = "{\"gemSocketCount\":1,\"gems\":[null]}";
    private const string TwoSockets = "{\"gemSocketCount\":2,\"gems\":[null,null]}";

    private static AuthoritativeRaidAdmissionSnapshotDto Snapshot(string items, string prepared) =>
        JsonConvert.DeserializeObject<AuthoritativeRaidAdmissionSnapshotDto>(
            "{\"level\":1,\"experience\":0," + SocketAttributes + ",\"items\":[" + items + "],\"preparedEquipment\":{" + prepared + "}}");

    private static string Slot(string key, string lootId, string modifiers) =>
        "\"" + key + "\":{\"lootId\":\"" + lootId + "\",\"modifiers\":" + modifiers + "}";

    private static string Item(string lootId, string modifiers) =>
        "{\"lootId\":\"" + lootId + "\",\"amount\":1,\"modifiers\":" + modifiers + "}";

    [Test]
    public void Mapper_ArmorSlot_RejectsAWeaponShapedSocketBlock_ButCarriesArmorSocketsAndLevel()
    {
        Assert.That(RaidAdmissionSnapshotMapper.TryProject(Snapshot("", Slot("armor", "placeholder_armor", OneSocket)),
            out _, out _, out _, out _), Is.False);
        Assert.That(RaidAdmissionSnapshotMapper.TryProject(Snapshot("", Slot("helmet", "placeholder_helmet",
            "{\"upgradeLevel\":1,\"gemSocketCount\":1,\"gems\":[null]}")), out _, out _, out _, out var equipment), Is.True);
        EquipmentInstance helmet = equipment.GetInstance(EquipmentSlot.Helmet);
        Assert.That(helmet.ArmorUpgradeLevel, Is.EqualTo(1));
        Assert.That(helmet.GemSockets.Count, Is.EqualTo(1));
    }

    [Test]
    public void Mapper_ArmorWithoutSockets_StillProjects()
    {
        Assert.That(RaidAdmissionSnapshotMapper.TryProject(Snapshot(Item("placeholder_armor", "{\"upgradeLevel\":2}"),
            Slot("armor", "placeholder_armor", "{\"upgradeLevel\":1}")), out _, out _, out var items, out var equipment), Is.True);
        Assert.That(items[0].Modifiers, Is.Null);
        Assert.That(equipment.Get(EquipmentSlot.Armor).Value, Is.EqualTo("placeholder_armor"));
    }

    [Test]
    public void Mapper_WithTheCatalog_CarriesTheSocketsOfAShield_InAnOffHandSlotAndAsAnItem()
    {
        Assert.That(RaidAdmissionSnapshotMapper.TryProject(Snapshot(Item("shield", OneSocket), Slot("offHand1", "shield", TwoSockets)),
            out _, out _, out var items, out var equipment, Catalog), Is.True);
        Assert.That(items[0].GemSockets.Count, Is.EqualTo(1));
        Assert.That(items[0].GemSockets.Kind, Is.EqualTo(GemSocketPieceKind.Shield));
        Assert.That(items[0].IsEquipmentUnit, Is.True);
        EquipmentInstance shield = equipment.GetInstance(EquipmentSlot.WeaponSetAOffHand);
        Assert.That(shield.GemSockets.Count, Is.EqualTo(2));
        Assert.That(shield.GemSockets.Kind, Is.EqualTo(GemSocketPieceKind.Shield));
    }

    [Test]
    public void Mapper_WithTheCatalog_RejectsMoreSocketsThanThePieceHolds()
    {
        string five = "{\"upgradeLevel\":0,\"gemSocketCount\":2,\"gems\":[null,null]}";
        Assert.That(RaidAdmissionSnapshotMapper.TryProject(Snapshot("", Slot("helmet", "placeholder_helmet", five)),
            out _, out _, out _, out _, Catalog), Is.False, "a helmet holds one socket");
    }

    [Test]
    public void Mapper_WithTheCatalog_StillAdmitsAWeaponWithTwoSockets_AndPlainShields()
    {
        string prepared = Slot("weaponSlot1", "rapier", TwoSockets) + ",\"offHand1\":\"shield\"";
        Assert.That(RaidAdmissionSnapshotMapper.TryProject(Snapshot(Item("rapier", TwoSockets), prepared),
            out _, out _, out var items, out var equipment, Catalog), Is.True);
        Assert.That(items[0].Modifiers.Value.GemSocketCount, Is.EqualTo(2));
        Assert.That(equipment.GetInstance(EquipmentSlot.WeaponSetAMainHand).Modifiers.Value.GemSocketCount, Is.EqualTo(2));
        Assert.That(equipment.Get(EquipmentSlot.WeaponSetAOffHand).Value, Is.EqualTo("shield"));
    }

    [Test]
    public void Mapper_WithTheCatalog_RejectsAnArmorShapedBlockOnAWeaponItem()
    {
        Assert.That(RaidAdmissionSnapshotMapper.TryProject(Snapshot(Item("rapier", "{\"upgradeLevel\":1}"), ""),
            out _, out _, out _, out _, Catalog), Is.False);
    }

    [Test]
    public void TestTicket_CarriesPieceSocketsLevelAndFourWeaponSockets()
    {
        GemSocketSet.TryCreate(GemSocketPieceKind.Shield, 1, out GemSocketSet shield, out _);
        GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 4, out GemSocketSet four, out _);
        GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 5, out GemSocketSet chest, out _);
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, four, out var big, out _);
        RaidCode.TryParse("123456", out var code);
        EquipmentInstance Decode(EquipmentSlot slot, string lootId, EquipmentInstance instance)
        {
            string ticket = AuthoritativeRaidAdmissionTicketCodec.CreateTestTicket(
                new ProfileId("profile"), code, "0123456789abcdef0123456789abcdef", 1, 0,
                ProgressionBalanceDefaults.InitialCharacterAttributeState, default, new LootEntry[0],
                default(PreparedEquipmentLoadout).With(slot, new LootId(lootId), instance));
            Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(ticket, out var decoded), Is.True);
            return decoded.PreparedEquipment.GetInstance(slot);
        }

        Assert.That(Decode(EquipmentSlot.WeaponSetAOffHand, "shield", new EquipmentInstance(null, null, 0, shield)).GemSocketCount, Is.EqualTo(1));
        Assert.That(Decode(EquipmentSlot.WeaponSetAMainHand, "rapier", new EquipmentInstance(null, big)).Modifiers.Value.GemSocketCount, Is.EqualTo(4));
        EquipmentInstance armor = Decode(EquipmentSlot.Armor, "placeholder_armor", new EquipmentInstance(null, null, 2, chest));
        Assert.That(armor.GemSockets.Count, Is.EqualTo(5));
        Assert.That(armor.ArmorUpgradeLevel, Is.EqualTo(2));
        Assert.That(Decode(EquipmentSlot.Helmet, "placeholder_helmet", new EquipmentInstance(null, null, 3)).ArmorUpgradeLevel, Is.EqualTo(3));
    }

    [Test]
    public void LoadoutValidation_AdmitsAShieldCarryingSockets_ButRejectsAShieldCarryingWeaponScaling()
    {
        WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, 2, default, default, out var sockets, out _);
        WeaponScalingModifier.TryCreate(CharacterAttribute.Strength, WeaponScalingGrade.E, out var scaling, out _);
        WeaponInstanceModifiers.TryCreate(scaling, default, CharacterAttribute.Strength, 1, default, default, out var scaled, out _);
        RaidCode.TryParse("123456", out var code);
        RaidAdmissionData Admission(WeaponInstanceModifiers modifiers)
        {
            string ticket = AuthoritativeRaidAdmissionTicketCodec.CreateTestTicket(new ProfileId("profile"), code,
                "0123456789abcdef0123456789abcdef", 1, 0, ProgressionBalanceDefaults.InitialCharacterAttributeState, default, new LootEntry[0],
                default(PreparedEquipmentLoadout).With(EquipmentSlot.WeaponSetAOffHand, new LootId("shield"), new EquipmentInstance(null, modifiers)));
            Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(ticket, out var decoded), Is.True);
            Assert.That(decoded.TryToRaidAdmissionData(out var admission, default), Is.True);
            return admission;
        }

        Assert.That(RaidLoadoutRules.TryValidate(Admission(sockets).ReservedLoadout, Catalog, RaidLoadoutRules.MaximumEntries, out string error),
            Is.True, error);
        Assert.That(RaidLoadoutRules.TryValidate(Admission(scaled).ReservedLoadout, Catalog, RaidLoadoutRules.MaximumEntries, out error), Is.False);
        Assert.That(error, Does.Contain("require a weapon"));
    }

    private static string RawTicket(string items, string prepared)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string json = "{\"characterId\":\"profile\",\"raidCode\":\"123456\",\"reservationId\":\"0123456789abcdef0123456789abcdef\"," +
            "\"issuedAt\":" + now + ",\"expiresAt\":" + (now + 600) + ",\"snapshot\":{\"level\":1,\"experience\":0," + SocketAttributes +
            ",\"items\":[" + items + "],\"preparedEquipment\":{" + prepared + "}}}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + new string('0', 64);
    }

    [TestCase("armorItem")]
    [TestCase("both")]
    public void SignedSnapshot_WithAWeaponShapedBlockOnArmor_DecodesWithoutACatalog_ButTheFirstCatalogAwareStepRejectsIt(string which)
    {
        string items = Item("placeholder_armor", OneSocket);
        string prepared = which == "armorItem" ? "\"weaponSlot1\":\"rapier\"" : Slot("offHand1", "shield", TwoSockets);

        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(RawTicket(items, prepared), out var ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out _, default, Catalog), Is.False);
    }

    [Test]
    public void SignedSnapshot_WithSocketsOnAShieldAndArmor_ProjectsWholeIntoTheLoadout()
    {
        string items = Item("placeholder_armor", "{\"upgradeLevel\":2,\"gemSocketCount\":2,\"gems\":[null,null]}");
        string prepared = Slot("offHand1", "shield", TwoSockets) + ",\"weaponSlot1\":\"rapier\"";

        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(RawTicket(items, prepared), out var ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out var admission, default, Catalog), Is.True);
        Assert.That(admission.TryProjectLoadout(Catalog, 30, out var backpack, out var equipment, out string error), Is.True, error);
        Assert.That(backpack, Has.Length.EqualTo(1));
        Assert.That(backpack[0].ArmorUpgradeLevel, Is.EqualTo(2));
        Assert.That(backpack[0].GemSockets.Count, Is.EqualTo(2));
        Assert.That(equipment.Single(e => e.LootId.Value == "shield").TryToUnitRecord(Catalog.TryGet("shield", out var shield) ? shield : null,
            Catalog, out var shieldRecord, out error), Is.True, error);
        Assert.That(shieldRecord.IsEmpty, Is.False);
    }

    [TestCase("slot")]
    [TestCase("item")]
    public void SignedSnapshot_WithAWeaponOfThreeSockets_IsDecodedWhole(string where)
    {
        string three = "{\"gemSocketCount\":3,\"gems\":[null,null,null]}";
        string ticket = where == "slot" ? RawTicket("", Slot("weaponSlot1", "rapier", three)) : RawTicket(Item("rapier", three), "");

        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(ticket, out var decoded), Is.True);
        int count = where == "slot" ? decoded.PreparedEquipment.GetInstance(EquipmentSlot.WeaponSetAMainHand).Modifiers.Value.GemSocketCount
            : decoded.ReservedItems[0].Modifiers.Value.GemSocketCount;
        Assert.That(count, Is.EqualTo(3));
    }

    [Test]
    public void SignedSnapshot_WithAWeaponOfFiveSockets_IsNotDecoded()
    {
        string five = "{\"gemSocketCount\":5,\"gems\":[null,null,null,null,null]}";
        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(RawTicket(Item("rapier", five), ""), out _), Is.False);
    }
}
#endif
