#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Grimhold.Backend;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>TASK-283 T7f: extraction carries weapon instance modifiers end to end (ID-free).</summary>
public sealed class ExtractionPayloadModifiersTests
{
    private LootDefinitionCatalog _catalog;
    private int _sword;
    private int _bone;

    private WeaponInstanceModifiers _modifiers;
    private int _packed;

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        Assert.That(_catalog.TryGetIndex(new LootId("arming_sword"), out _sword), Is.True);
        Assert.That(_catalog.TryGetIndex(new LootId("bone"), out _bone), Is.True);
        _catalog.TryGetByIndex(_sword, out LootDefinition sword);
        CharacterAttribute natural = sword.WeaponDefinition.NaturalScalingAttribute;
        Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId("GEM_FORTITUDE_FRAGMENT"), out WeaponGemSocket ruby, out string error),
            Is.True, error);
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, natural, 1, ruby, default, out _modifiers, out error),
            Is.True, error);
        Assert.That(WeaponInstanceModifiersNetworkData.TryCreate(_modifiers, natural, _catalog,
            out WeaponInstanceModifiersNetworkData data, out error), Is.True, error);
        _packed = data.PackedValue;
        Assert.That(_packed, Is.Not.Zero);

    }

    // TASK-344 T6a-4 guard, until T6a-5 carries the records through extraction: the one-word extraction view reads only the
    // backpack words and the four hands, so a leveled or socketed armor piece in an armor slot would be extracted as plain,
    // silently losing its level and sockets. The capture must fail explicitly instead.
    private EquipmentUnitNetworkData ArmorRecord(string armorId, int sockets, int level)
    {
        Assert.That(_catalog.TryGet(armorId, out LootDefinition definition), Is.True, armorId);
        Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
        GemSocketSet set = default;
        if (sockets > 0) Assert.That(GemSocketSet.TryCreate(kind, sockets, out set, out string error), Is.True, error);
        Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, _catalog, out EquipmentUnitNetworkData record, out string create),
            Is.True, create);
        return record;
    }

    [TestCase("heavy_armor_breastplate", 0, 2)]
    [TestCase("heavy_armor_breastplate", 3, 0)]
    public void ArmorSlotGuard_RejectsALeveledOrSocketedArmorPieceInEveryArmorSlot_WithAnExplicitError(string armorId, int sockets, int level)
    {
        EquipmentUnitNetworkData record = ArmorRecord(armorId, sockets, level);
        var plain = default(EquipmentUnitNetworkData);
        for (int slot = 0; slot < 4; slot++)
        {
            var records = new[] { plain, plain, plain, plain };
            records[slot] = record;
            Assert.That(PlayerExtractionLootSaver.TryValidateArmorRecordsCarriable(records, out string error), Is.False, $"slot {slot}");
            Assert.That(error, Does.Contain("extraction"));
        }
    }

    [Test]
    public void ArmorSlotGuard_AdmitsPlainArmorInEverySlot()
    {
        var plain = default(EquipmentUnitNetworkData);
        Assert.That(PlayerExtractionLootSaver.TryValidateArmorRecordsCarriable(new[] { plain, plain, plain, plain }, out string error),
            Is.True, error);
        Assert.That(PlayerExtractionLootSaver.TryValidateArmorRecordsCarriable(null, out _), Is.False);
        Assert.That(PlayerExtractionLootSaver.TryValidateArmorRecordsCarriable(new[] { plain }, out _), Is.False);
    }

    [Test]
    public void Items_ExpandEquipmentIntoUnitsAndKeepModifiersOnTheModifiedOne()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new[] { _sword, _bone }, new[] { 3, 2 }, new[] { _sword }, new[] { _packed }, out List<StashItem> items), Is.True);

        Assert.That(items, Has.Count.EqualTo(4));
        Assert.That(items[0].Amount, Is.EqualTo(1));
        Assert.That(items[0].Instance, Is.Not.Null);
        Assert.That(items[0].Instance.HasIdentity, Is.False);
        Assert.That(items[0].Instance.Modifiers, Is.EqualTo(_modifiers.Normalize()));
        Assert.That(items[1].Amount, Is.EqualTo(1));
        Assert.That(items[1].Instance, Is.Null);
        Assert.That(items[2].Amount, Is.EqualTo(1));
        Assert.That(items[2].Instance, Is.Null);
        Assert.That(items[3].LootId.Value, Is.EqualTo("bone"));
        Assert.That(items[3].Amount, Is.EqualTo(2));
    }

    [Test]
    public void Items_RejectMoreModifiedUnitsThanTheAmount()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new[] { _sword }, new[] { 1 }, new[] { _sword, _sword }, new[] { _packed, _packed }, out _), Is.False);
    }

    [Test]
    public void Items_RejectModifiersOnNonEquipmentAndOrphanUnits()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new[] { _bone }, new[] { 1 }, new[] { _bone }, new[] { _packed }, out _), Is.False);
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new[] { _bone }, new[] { 1 }, new[] { _sword }, new[] { _packed }, out _), Is.False);
    }

    [Test]
    public void Prepared_CarriesHandModifiersAndOffHands()
    {
        int[] slots = { _sword, -1, -1, -1, -1, -1, _sword, -1 };
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, new[] { _packed, 0, 0, 0 },
            out PreparedEquipmentLoadout prepared), Is.True);

        Assert.That(prepared.Get(EquipmentSlot.WeaponSetAMainHand).Value, Is.EqualTo("arming_sword"));
        Assert.That(prepared.GetInstance(EquipmentSlot.WeaponSetAMainHand).Modifiers, Is.EqualTo(_modifiers.Normalize()));
        Assert.That(prepared.Get(EquipmentSlot.WeaponSetAOffHand).Value, Is.EqualTo("arming_sword"));
        Assert.That(prepared.GetInstance(EquipmentSlot.WeaponSetAOffHand), Is.Null);
    }

    [Test]
    public void Prepared_RejectsModifiersOnAnEmptySlot()
    {
        int[] slots = { -1, -1, -1, -1, -1, -1, -1, -1 };
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, new[] { _packed, 0, 0, 0 }, out _), Is.False);
    }

    [Test]
    public void PublishBody_IsIdFreeWithModifiersOnlyOnModifiedUnits()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new[] { _sword }, new[] { 2 }, new[] { _sword }, new[] { _packed }, out List<StashItem> items), Is.True);
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog,
            new[] { _sword, -1, -1, -1, -1, -1, -1, -1 }, new[] { _packed, 0, 0, 0 }, out PreparedEquipmentLoadout prepared), Is.True);
        var request = new PublishExtractionResultRequest
        {
            raidId = "raid", resultId = "raid:profile:1", resultSequence = 1, targetCharacterId = "profile",
            items = ToDto(items), preparedEquipment = PreparedEquipmentData.FromLoadout(prepared),
            experienceGranted = 0, issuedAt = "now", hostSignature = ""
        };

        JObject body = JObject.Parse(InventoryRequestJson.Encode(request));

        var jsonItems = (JArray)body["items"];
        Assert.That(jsonItems, Has.Count.EqualTo(2));
        Assert.That((int)jsonItems[0]["amount"], Is.EqualTo(1));
        Assert.That(jsonItems[0]["modifiers"]["gemSocketCount"].Value<int>(), Is.EqualTo(1));
        Assert.That(jsonItems[0]["modifiers"]["gems"][0].Value<string>(), Is.EqualTo("GEM_FORTITUDE_FRAGMENT"));
        Assert.That(jsonItems[0]["instanceId"], Is.Null);
        Assert.That((int)jsonItems[1]["amount"], Is.EqualTo(1));
        Assert.That(jsonItems[1]["modifiers"], Is.Null);
        JToken slot = body["preparedEquipment"]["weaponSlot1"];
        Assert.That(slot["lootId"].Value<string>(), Is.EqualTo("arming_sword"));
        Assert.That(slot["modifiers"]["gems"][0].Value<string>(), Is.EqualTo("GEM_FORTITUDE_FRAGMENT"));
        Assert.That(slot["instance"], Is.Null);
        Assert.That(body["preparedEquipment"]["weaponSlot2"].Type, Is.EqualTo(JTokenType.Null));
        Assert.That(body["preparedEquipment"]["offHand1"].Type, Is.EqualTo(JTokenType.Null));
    }

    [Test]
    public void CommitBodies_StayQuantityOnlyAndMergeUnitsOfOneTemplate()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new[] { _sword, _bone }, new[] { 3, 2 }, new[] { _sword }, new[] { _packed }, out List<StashItem> items), Is.True);

        JObject unified = JObject.Parse(InventoryRequestJson.Encode(
            new CommitExtractionUnifiedRequest { items = ToDto(items) }));

        var jsonItems = (JArray)unified["items"];
        Assert.That(jsonItems, Has.Count.EqualTo(2));
        Assert.That(jsonItems[0]["lootId"].Value<string>(), Is.EqualTo("arming_sword"));
        Assert.That((int)jsonItems[0]["amount"], Is.EqualTo(3));
        Assert.That(jsonItems[0]["modifiers"], Is.Null);
        Assert.That((int)jsonItems[1]["amount"], Is.EqualTo(2));
    }

    private static InventoryItemData[] ToDto(IReadOnlyList<StashItem> items)
    {
        var result = new InventoryItemData[items.Count];
        for (int index = 0; index < items.Count; index++)
        {
            result[index] = new InventoryItemData
            {
                lootId = items[index].LootId.Value,
                amount = items[index].Amount,
                instance = EquipmentInstanceData.FromInstance(items[index].Instance)
            };
        }

        return result;
    }
}
#endif
