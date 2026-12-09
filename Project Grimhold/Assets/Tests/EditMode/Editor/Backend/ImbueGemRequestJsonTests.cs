#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>TASK-348 S1, S2, S5, S6: wire contract of the Blacksmith imbuing request, its result and its error codes.</summary>
public sealed class ImbueGemRequestJsonTests
{
    private const string PieceId = "0123456789abcdef01234567";
    private const string GemId = "1123456789abcdef01234567";
    private const string FireGem = "GEM_FIRE_GEM";
    private const string TransactionId = "1767225600000_0123456789abcdef0123456789abcdef";

    private static ImbueGemRequest.Gem FireGemRef(InventoryList list = InventoryList.Loadout, int slot = 3) =>
        new() { list = list, slot = slot, lootId = FireGem, instanceId = GemId };

    private static ImbueGemRequest Request(InventoryList pieceList = InventoryList.Stash, int pieceSlot = 9) => new()
    {
        transactionId = TransactionId, expectedRevision = 7, pieceList = pieceList, pieceSlot = pieceSlot, instanceId = PieceId, gem = FireGemRef()
    };

    [TestCase(InventoryList.Stash, "stash")]
    [TestCase(InventoryList.Loadout, "loadout")]
    public void AStoredPiece_IsAddressedByListAndSlot_AndTheGemByItsOwnListSlotLootIdAndInstance(InventoryList list, string name)
    {
        string json = InventoryRequestJson.Encode(Request(list, 9));

        Assert.That(json, Is.EqualTo(
            "{\"transactionId\":\"" + TransactionId + "\",\"expectedRevision\":7,\"pieceList\":\"" + name + "\",\"pieceSlot\":9," +
            "\"instanceId\":\"" + PieceId + "\",\"gem\":{\"list\":\"loadout\",\"slot\":3,\"lootId\":\"" + FireGem +
            "\",\"instanceId\":\"" + GemId + "\"}}"));
    }

    [TestCase(EquipmentSlot.WeaponSetAMainHand, "weaponSlot1")]
    [TestCase(EquipmentSlot.WeaponSetBMainHand, "weaponSlot2")]
    [TestCase(EquipmentSlot.WeaponSetAOffHand, "offHand1")]
    [TestCase(EquipmentSlot.Helmet, "helmet")]
    [TestCase(EquipmentSlot.Armor, "armor")]
    [TestCase(EquipmentSlot.Gloves, "gloves")]
    [TestCase(EquipmentSlot.Boots, "boots")]
    public void AnEquippedPiece_IsAddressedByEquipmentSlot_WithoutPieceSlot(EquipmentSlot slot, string name)
    {
        ImbueGemRequest request = Request(InventoryList.Loadout, 8);
        request.equipped = true;
        request.equipmentSlot = slot;

        string json = InventoryRequestJson.Encode(request);

        Assert.That(json, Is.EqualTo(
            "{\"transactionId\":\"" + TransactionId + "\",\"expectedRevision\":7,\"pieceList\":\"equipment\",\"equipmentSlot\":\"" + name + "\"," +
            "\"instanceId\":\"" + PieceId + "\",\"gem\":{\"list\":\"loadout\",\"slot\":3,\"lootId\":\"" + FireGem + "\",\"instanceId\":\"" + GemId + "\"}}"));
        Assert.That(JObject.Parse(json)["pieceSlot"], Is.Null, "pieceSlot is ignored for an equipped piece, even when left over.");
    }

    [Test]
    public void TheGemMayComeFromTheStash()
    {
        ImbueGemRequest request = Request();
        request.gem = FireGemRef(InventoryList.Stash, 12);

        JObject gem = (JObject)JObject.Parse(InventoryRequestJson.Encode(request))["gem"];

        Assert.That(gem.Value<string>("list"), Is.EqualTo("stash"));
        Assert.That(gem.Value<int>("slot"), Is.EqualTo(12));
    }

    [Test]
    public void TheAddressingOfThePiece_MatchesTheOtherGemPieceOperations()
    {
        var imbue = JObject.Parse(InventoryRequestJson.Encode(Request(InventoryList.Loadout, 4)));
        var extract = JObject.Parse(InventoryRequestJson.Encode(new GemPieceOperationRequest
        {
            transactionId = TransactionId, expectedRevision = 7, pieceList = InventoryList.Loadout, pieceSlot = 4, instanceId = PieceId
        }));

        imbue.Remove("gem");

        Assert.That(JToken.DeepEquals(imbue, extract), Is.True, imbue + " != " + extract);
        Assert.That(imbue.ToString(Formatting.None), Is.EqualTo(extract.ToString(Formatting.None)), "Same keys in the same order.");
    }

    [Test]
    public async Task APieceOrGemWithoutBackendIdentity_IsRejectedBeforeSending()
    {
        ImbueGemRequest noPiece = Request();
        noPiece.instanceId = null;
        ImbueGemRequest badPiece = Request();
        badPiece.instanceId = "not-an-id";
        ImbueGemRequest noGem = Request();
        noGem.gem.instanceId = null;
        ImbueGemRequest badGem = Request();
        badGem.gem.instanceId = "xyz";

        foreach (ImbueGemRequest request in new[] { noPiece, badPiece })
        {
            var result = await InventoryClient.ImbueGemAsync(null, null, request);
            Assert.That(result.success, Is.False);
            Assert.That(result.error.error, Is.EqualTo("INSTANCE_MISMATCH"));
            Assert.That(result.data.stash, Is.Null);
        }

        foreach (ImbueGemRequest request in new[] { noGem, badGem })
        {
            var result = await InventoryClient.ImbueGemAsync(null, null, request);
            Assert.That(result.success, Is.False);
            Assert.That(result.error.error, Is.EqualTo("GEM_NOT_AVAILABLE"));
        }
    }

    [Test]
    public void TheNewErrorCodes_MatchTheFrozenContract()
    {
        Assert.That(BackendErrorUtility.GemNotElemental, Is.EqualTo("GEM_NOT_ELEMENTAL"));
        Assert.That(BackendErrorUtility.ImbuePieceNotEligible, Is.EqualTo("IMBUE_PIECE_NOT_ELIGIBLE"));
    }

    [Test]
    public void TheResult_ParsesTheAuthoritativeListsAndTheOutcome()
    {
        const string body = "{\"stash\":[],\"loadout\":[],\"revision\":8,\"alreadySecured\":false," +
            "\"imbue\":{\"element\":\"FIRE\",\"level\":2},\"replacedImbue\":{\"element\":\"ICE\",\"level\":4}," +
            "\"consumedGemInstanceId\":\"" + GemId + "\",\"goldSpent\":150,\"currency\":350}";

        var result = JsonConvert.DeserializeObject<GemOperationResult>(body);

        Assert.That(result.revision, Is.EqualTo(8));
        Assert.That(result.alreadySecured, Is.False);
        Assert.That(result.goldSpent, Is.EqualTo(150));
        Assert.That(result.currency, Is.EqualTo(350));
        Assert.That(result.consumedGemInstanceId, Is.EqualTo(GemId));
        Assert.That(result.imbue.element, Is.EqualTo("FIRE"));
        Assert.That(result.imbue.level, Is.EqualTo(2));
        Assert.That(result.replacedImbue.element, Is.EqualTo("ICE"));
        Assert.That(result.replacedImbue.level, Is.EqualTo(4));
        Assert.That(result.imbue.TryToImbue(out EquipmentImbue applied, out string error), Is.True, error);
        Assert.That(applied, Is.EqualTo(new EquipmentImbue(ImbueElement.Fire, 2)));
    }

    [Test]
    public void TheResult_WithoutAReplacedImbuing_LeavesItNull_AndAReplayKeepsTheSameOutcome()
    {
        var first = JsonConvert.DeserializeObject<GemOperationResult>(
            "{\"stash\":[],\"loadout\":[],\"revision\":8,\"imbue\":{\"element\":\"TOXIC\",\"level\":1},\"consumedGemInstanceId\":\"" + GemId + "\"," +
            "\"goldSpent\":50,\"currency\":50}");
        var replay = JsonConvert.DeserializeObject<GemOperationResult>(
            "{\"stash\":[],\"loadout\":[],\"revision\":8,\"alreadySecured\":true,\"imbue\":{\"element\":\"TOXIC\",\"level\":1}," +
            "\"consumedGemInstanceId\":\"" + GemId + "\",\"goldSpent\":50,\"currency\":50}");

        Assert.That(first.replacedImbue, Is.Null);
        Assert.That(first.alreadySecured, Is.False);
        Assert.That(replay.alreadySecured, Is.True);
        Assert.That(replay.imbue.element, Is.EqualTo(first.imbue.element));
        Assert.That(replay.goldSpent, Is.EqualTo(first.goldSpent));
    }

    [Test]
    public void TheResultOfAnEquippedPiece_ParsesItsPreparedEquipmentWithTheImbuing()
    {
        var result = JsonConvert.DeserializeObject<GemOperationResult>(
            "{\"stash\":[],\"loadout\":[],\"revision\":5,\"imbue\":{\"element\":\"ICE\",\"level\":3},\"goldSpent\":350,\"currency\":10," +
            "\"preparedEquipment\":{\"weaponSlot1\":null,\"weaponSlot2\":null,\"helmet\":null,\"armor\":{\"lootId\":\"placeholder_armor\"," +
            "\"instance\":{\"instanceId\":\"" + PieceId + "\",\"modifiers\":{\"upgradeLevel\":0,\"imbue\":{\"element\":\"ICE\",\"level\":3}}}},\"gloves\":null,\"boots\":null}}");

        Assert.That(result.preparedEquipment.Get(EquipmentSlot.Armor), Is.EqualTo("placeholder_armor"));
        Assert.That(result.preparedEquipment.instances[EquipmentSlot.Armor].modifiers.imbue.element, Is.EqualTo("ICE"));
        Assert.That(result.preparedEquipment.instances[EquipmentSlot.Armor].modifiers.imbue.level, Is.EqualTo(3));
    }

    [Test]
    public void TheOtherGemOperationResults_StillParseWithoutImbuingFields()
    {
        var fusion = JsonConvert.DeserializeObject<GemOperationResult>("{\"stash\":[],\"loadout\":[],\"revision\":8,\"goldSpent\":50,\"currency\":450}");

        Assert.That(fusion.imbue, Is.Null);
        Assert.That(fusion.replacedImbue, Is.Null);
        Assert.That(fusion.consumedGemInstanceId, Is.Null);
        Assert.That(fusion.goldSpent, Is.EqualTo(50));
    }
}
#endif
