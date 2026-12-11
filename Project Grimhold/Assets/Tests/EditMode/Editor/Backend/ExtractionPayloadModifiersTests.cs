#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Grimhold.Backend;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-283 T7f: extraction carries weapon instance modifiers end to end (ID-free). Since TASK-344 T6a-5 every equipment piece is
/// a staged unit with a two-word record (see <see cref="ExtractionSocketedUnitsTests"/> for the socketed forms and the pairing).
/// </summary>
public sealed class ExtractionPayloadModifiersTests
{
    private LootDefinitionCatalog _catalog;
    private int _sword;
    private int _bone;

    private WeaponInstanceModifiers _modifiers;
    private int[] _words;

    [SetUp]
    public void SetUp()
    {
        _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        Assert.That(_catalog.TryGetIndex(new LootId("arming_sword"), out _sword), Is.True);
        Assert.That(_catalog.TryGetIndex(new LootId("RES_WITHERED_BONE"), out _bone), Is.True);
        _catalog.TryGetByIndex(_sword, out LootDefinition sword);
        CharacterAttribute natural = sword.WeaponDefinition.NaturalScalingAttribute;
        Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId("GEM_FORTITUDE_FRAGMENT"), out WeaponGemSocket ruby, out string error),
            Is.True, error);
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, natural, 1, ruby, default, out _modifiers, out error),
            Is.True, error);
        Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(_modifiers, natural, _catalog, out EquipmentUnitNetworkData record, out error),
            Is.True, error);
        _words = new[] { record.Word0, record.Word1 };
        Assert.That(record.IsEmpty, Is.False);
    }

    private static int[] NoSlots() => new[] { -1, -1, -1, -1, -1, -1, -1, -1, -1 };
    private static int[] NoSlotWords() => new int[ExtractionPayloadBuilder.SlotWordCount];

    // TASK-344 T6a-5 replaces the T6a-4 guard (an extraction with a leveled or socketed armor piece failed explicitly): every armor
    // slot now extracts the piece whole. The same cases are driven through a real player in PlayerEquipmentPlayModeTests.
    [TestCase("heavy_armor_breastplate", 0, 2)]
    [TestCase("heavy_armor_breastplate", 3, 0)]
    [TestCase("heavy_armor_breastplate", 1, 3)]
    public void ArmorSlot_ALeveledOrSocketedPiece_ExtractsWholeInTheArmorSlot(string armorId, int sockets, int level)
    {
        Assert.That(_catalog.TryGet(armorId, out LootDefinition definition), Is.True, armorId);
        Assert.That(GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind), Is.True);
        GemSocketSet set = default;
        if (sockets > 0) Assert.That(GemSocketSet.TryCreate(kind, sockets, out set, out string error), Is.True, error);
        Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, _catalog, out EquipmentUnitNetworkData record, out string create),
            Is.True, create);
        Assert.That(_catalog.TryGetIndex(definition.LootId, out int armorIndex), Is.True);
        int armor = System.Array.IndexOf(ExtractionPayloadBuilder.SlotOrder, EquipmentSlot.Armor);
        int[] slots = NoSlots();
        int[] words = NoSlotWords();
        slots[armor] = armorIndex;
        words[armor * 2] = record.Word0;
        words[armor * 2 + 1] = record.Word1;

        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, words, out PreparedEquipmentLoadout prepared), Is.True);

        EquipmentInstance instance = prepared.GetInstance(EquipmentSlot.Armor);
        Assert.That(instance.ArmorUpgradeLevel, Is.EqualTo(level));
        Assert.That(instance.GemSocketCount, Is.EqualTo(sockets));
    }

    [Test]
    public void Items_StageEveryEquipmentPieceAsItsOwnUnit_AndKeepModifiersOnTheModifiedOne()
    {
        // Three swords (one modified) and a bone stack: the equipment never aggregates, only the bone does.
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new[] { _bone }, new[] { 2 }, new[] { _sword, _sword, _sword },
            new[] { _words[0], _words[1], 0, 0, 0, 0 }, out List<StashItem> items), Is.True);

        Assert.That(items, Has.Count.EqualTo(4));
        Assert.That(items[0].Amount, Is.EqualTo(1));
        Assert.That(items[0].Instance, Is.Not.Null);
        Assert.That(items[0].Instance.HasIdentity, Is.False);
        Assert.That(items[0].Instance.Modifiers, Is.EqualTo(_modifiers.Normalize()));
        Assert.That(items[1].Amount, Is.EqualTo(1));
        Assert.That(items[1].Instance, Is.Null);
        Assert.That(items[2].Amount, Is.EqualTo(1));
        Assert.That(items[2].Instance, Is.Null);
        Assert.That(items[3].LootId.Value, Is.EqualTo("RES_WITHERED_BONE"));
        Assert.That(items[3].Amount, Is.EqualTo(2));
    }

    [Test]
    public void Items_RejectAnEquipmentAmountInTheAggregate()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new[] { _sword }, new[] { 2 }, new int[0], new int[0], out _), Is.False);
    }

    [Test]
    public void Items_RejectARecordOnNonEquipmentAndMismatchedWordCounts()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new int[0], new int[0], new[] { _bone }, _words, out _), Is.False);
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new int[0], new int[0], new[] { _sword }, new[] { _words[0] }, out _), Is.False);
    }

    [Test]
    public void Prepared_CarriesHandModifiersAndOffHands()
    {
        int[] slots = { _sword, -1, -1, -1, -1, -1, _sword, -1, -1 };
        int[] words = NoSlotWords();
        words[0] = _words[0];
        words[1] = _words[1];
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, words, out PreparedEquipmentLoadout prepared), Is.True);

        Assert.That(prepared.Get(EquipmentSlot.WeaponSetAMainHand).Value, Is.EqualTo("arming_sword"));
        Assert.That(prepared.GetInstance(EquipmentSlot.WeaponSetAMainHand).Modifiers, Is.EqualTo(_modifiers.Normalize()));
        Assert.That(prepared.Get(EquipmentSlot.WeaponSetAOffHand).Value, Is.EqualTo("arming_sword"));
        Assert.That(prepared.GetInstance(EquipmentSlot.WeaponSetAOffHand), Is.Null);
    }

    [Test]
    public void Prepared_RejectsModifiersOnAnEmptySlot()
    {
        int[] words = NoSlotWords();
        words[0] = _words[0];
        words[1] = _words[1];
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, NoSlots(), words, out _), Is.False);
    }

    [Test]
    public void PublishBody_IsIdFreeWithModifiersOnlyOnModifiedUnits()
    {
        Assert.That(ExtractionPayloadBuilder.TryBuildItems(_catalog,
            new int[0], new int[0], new[] { _sword, _sword }, new[] { _words[0], _words[1], 0, 0 }, out List<StashItem> items), Is.True);
        int[] slots = NoSlots();
        int[] slotWords = NoSlotWords();
        slots[0] = _sword;
        slotWords[0] = _words[0];
        slotWords[1] = _words[1];
        Assert.That(ExtractionPayloadBuilder.TryBuildPrepared(_catalog, slots, slotWords, out PreparedEquipmentLoadout prepared), Is.True);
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
            new[] { _bone }, new[] { 2 }, new[] { _sword, _sword, _sword },
            new[] { _words[0], _words[1], 0, 0, 0, 0 }, out List<StashItem> items), Is.True);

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
