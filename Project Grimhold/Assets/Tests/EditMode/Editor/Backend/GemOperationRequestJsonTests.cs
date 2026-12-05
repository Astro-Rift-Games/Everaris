#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>TASK-347 S1, S5, S6, S7: wire contract of the gem fusion, extraction and removal requests and results.</summary>
public sealed class GemOperationRequestJsonTests
{
    private const string PieceId = "0123456789abcdef01234567";
    private const string GemA = "1123456789abcdef01234567";
    private const string GemB = "2123456789abcdef01234567";
    private const string GemC = "3123456789abcdef01234567";
    private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";

    private static FuseGemsRequest Fusion(params string[] instanceIds)
    {
        var gems = new FuseGemsRequest.Gem[instanceIds.Length];
        for (int i = 0; i < gems.Length; i++)
            gems[i] = new FuseGemsRequest.Gem
            { list = i == 2 ? InventoryList.Stash : InventoryList.Loadout, slot = 3 + i, lootId = Fortitude, instanceId = instanceIds[i] };
        return new FuseGemsRequest { transactionId = "1767225600000_0123456789abcdef0123456789abcdef", expectedRevision = 7, gems = gems };
    }

    [Test]
    public void FuseGems_SerializesExactWireContract()
    {
        string json = InventoryRequestJson.Encode(Fusion(GemA, GemB, GemC));

        Assert.That(json, Is.EqualTo(
            "{\"transactionId\":\"1767225600000_0123456789abcdef0123456789abcdef\",\"expectedRevision\":7,\"gems\":[" +
            "{\"list\":\"loadout\",\"slot\":3,\"lootId\":\"" + Fortitude + "\",\"instanceId\":\"" + GemA + "\"}," +
            "{\"list\":\"loadout\",\"slot\":4,\"lootId\":\"" + Fortitude + "\",\"instanceId\":\"" + GemB + "\"}," +
            "{\"list\":\"stash\",\"slot\":5,\"lootId\":\"" + Fortitude + "\",\"instanceId\":\"" + GemC + "\"}]}"));
    }

    [Test]
    public void FuseGems_WithoutGems_SerializesAnEmptyArray_NeverNull()
    {
        string json = InventoryRequestJson.Encode(new FuseGemsRequest { transactionId = "t", expectedRevision = 1 });

        Assert.That(JObject.Parse(json)["gems"], Is.InstanceOf<JArray>());
        Assert.That(((JArray)JObject.Parse(json)["gems"]).Count, Is.EqualTo(0));
    }

    [Test]
    public void GemPieceOperation_SerializesExactWireContract()
    {
        string json = InventoryRequestJson.Encode(new GemPieceOperationRequest
        {
            transactionId = "extract-1", expectedRevision = 4, pieceList = InventoryList.Stash, pieceSlot = 9, instanceId = PieceId
        });

        Assert.That(json, Is.EqualTo("{\"transactionId\":\"extract-1\",\"expectedRevision\":4,\"pieceList\":\"stash\"," +
            "\"pieceSlot\":9,\"instanceId\":\"" + PieceId + "\"}"));
    }

    [TestCase(EquipmentSlot.WeaponSetAMainHand, "weaponSlot1")]
    [TestCase(EquipmentSlot.WeaponSetBMainHand, "weaponSlot2")]
    [TestCase(EquipmentSlot.Helmet, "helmet")]
    [TestCase(EquipmentSlot.Armor, "armor")]
    [TestCase(EquipmentSlot.Gloves, "gloves")]
    [TestCase(EquipmentSlot.Boots, "boots")]
    public void GemPieceOperation_OfAnEquippedPiece_AddressesItByEquipmentSlot_WithoutPieceSlot(EquipmentSlot slot, string name)
    {
        string json = InventoryRequestJson.Encode(new GemPieceOperationRequest
        {
            transactionId = "remove-1", expectedRevision = 4, equipped = true, equipmentSlot = slot, instanceId = PieceId,
            // Ignored for an equipped piece, even when left over from a stored one.
            pieceList = InventoryList.Loadout, pieceSlot = 8
        });

        Assert.That(json, Is.EqualTo("{\"transactionId\":\"remove-1\",\"expectedRevision\":4,\"pieceList\":\"equipment\"," +
            "\"equipmentSlot\":\"" + name + "\",\"instanceId\":\"" + PieceId + "\"}"));
    }

    [Test]
    public async Task EquippedExtractAndRemove_WithoutBackendPieceId_AreRejectedBeforeSending()
    {
        var request = new GemPieceOperationRequest { transactionId = "t", equipped = true, equipmentSlot = EquipmentSlot.Armor };

        Assert.That((await InventoryClient.ExtractGemsAsync(null, null, request)).error.error, Is.EqualTo("INSTANCE_MISMATCH"));
        Assert.That((await InventoryClient.RemoveGemsAsync(null, null, request)).error.error, Is.EqualTo("INSTANCE_MISMATCH"));
    }

    [Test]
    public async Task FuseGems_WithoutThreeBackendIdentifiedGems_IsRejectedBeforeSending()
    {
        foreach (var request in new[]
        {
            new FuseGemsRequest { transactionId = "t", expectedRevision = 1 },
            Fusion(GemA, GemB),
            Fusion(GemA, GemB, GemC, "4123456789abcdef01234567"),
            Fusion(GemA, GemB, null),
            Fusion(GemA, GemB, "not-an-id")
        })
        {
            var result = await InventoryClient.FuseGemsAsync(null, null, request);

            Assert.That(result.success, Is.False);
            Assert.That(result.error.error, Is.EqualTo(BackendErrorUtility.GemFusionInvalidInput));
            Assert.That(result.data.stash, Is.Null);
        }
    }

    [Test]
    public async Task ExtractAndRemove_WithoutBackendPieceId_AreRejectedBeforeSending()
    {
        var request = new GemPieceOperationRequest { transactionId = "t", pieceList = InventoryList.Loadout, pieceSlot = 2 };

        var extract = await InventoryClient.ExtractGemsAsync(null, null, request);
        var remove = await InventoryClient.RemoveGemsAsync(null, null, request);

        Assert.That(extract.success, Is.False);
        Assert.That(extract.error.error, Is.EqualTo("INSTANCE_MISMATCH"));
        Assert.That(remove.success, Is.False);
        Assert.That(remove.error.error, Is.EqualTo("INSTANCE_MISMATCH"));
    }

    [Test]
    public void ErrorCodes_MatchTheFrozenContract()
    {
        Assert.That(BackendErrorUtility.GemFusionInvalidInput, Is.EqualTo("GEM_FUSION_INVALID_INPUT"));
        Assert.That(BackendErrorUtility.GemFusionMismatch, Is.EqualTo("GEM_FUSION_MISMATCH"));
        Assert.That(BackendErrorUtility.GemFusionMaxSize, Is.EqualTo("GEM_FUSION_MAX_SIZE"));
        Assert.That(BackendErrorUtility.NoGemsInstalled, Is.EqualTo("NO_GEMS_INSTALLED"));
        Assert.That(BackendErrorUtility.GemRemoveWrongMerchant, Is.EqualTo("GEM_REMOVE_WRONG_MERCHANT"));
    }

    [Test]
    public void FusionResult_ParsesTheAuthoritativeListsAndTheOutcome()
    {
        const string body = "{\"stash\":[],\"loadout\":[{\"slot\":3,\"lootId\":\"GEM_FORTITUDE_SHARD\",\"amount\":1," +
            "\"instance\":{\"instanceId\":\"" + GemA + "\",\"origin\":\"town\"}}],\"revision\":8,\"alreadySecured\":true," +
            "\"fusedGem\":{\"list\":\"loadout\",\"slot\":3,\"lootId\":\"GEM_FORTITUDE_SHARD\",\"instanceId\":\"" + GemA +
            "\",\"origin\":\"town\"},\"goldSpent\":50,\"currency\":450}";

        var result = JsonConvert.DeserializeObject<GemOperationResult>(body);

        Assert.That(result.revision, Is.EqualTo(8));
        Assert.That(result.alreadySecured, Is.True);
        Assert.That(result.goldSpent, Is.EqualTo(50));
        Assert.That(result.currency, Is.EqualTo(450));
        Assert.That(result.fusedGem.list, Is.EqualTo("loadout"));
        Assert.That(result.fusedGem.slot, Is.EqualTo(3));
        Assert.That(result.fusedGem.lootId, Is.EqualTo("GEM_FORTITUDE_SHARD"));
        Assert.That(result.fusedGem.instanceId, Is.EqualTo(GemA));
        Assert.That(result.fusedGem.origin, Is.EqualTo("town"));
        Assert.That(result.fusedGem.secondaryEffect, Is.Null);
        Assert.That(result.loadout, Has.Length.EqualTo(1));
        Assert.That(result.stash, Is.Empty);
        Assert.That(result.extractedGems, Is.Null);
        Assert.That(result.preparedEquipment.Get(EquipmentSlot.WeaponSetAMainHand), Is.Null, "A fusion carries no prepared equipment.");
    }

    [Test]
    public void FusionResult_KeepsTheSpontaneousSecondaryEffect()
    {
        var result = JsonConvert.DeserializeObject<GemOperationResult>(
            "{\"stash\":[],\"loadout\":[],\"revision\":8,\"fusedGem\":{\"list\":\"loadout\",\"slot\":0," +
            "\"lootId\":\"GEM_MANA_PERFECT\",\"instanceId\":\"" + GemA + "\",\"origin\":\"town\",\"secondaryEffect\":\"FOCUS\"},\"goldSpent\":350,\"currency\":150}");

        Assert.That(result.fusedGem.secondaryEffect, Is.EqualTo("FOCUS"));
        Assert.That(result.currency, Is.EqualTo(150));
    }

    [Test]
    public void ExtractionAndRemovalResults_ParseTheirOutcomeFields()
    {
        var extraction = JsonConvert.DeserializeObject<GemOperationResult>(
            "{\"stash\":[],\"loadout\":[],\"revision\":5,\"destroyedInstanceId\":\"" + PieceId + "\"," +
            "\"extractedGems\":[{\"slot\":1,\"lootId\":\"" + Fortitude + "\",\"instanceId\":\"" + GemA + "\"}," +
            "{\"slot\":2,\"lootId\":\"" + Fortitude + "\",\"instanceId\":\"" + GemB + "\"}]}");
        var removal = JsonConvert.DeserializeObject<GemOperationResult>(
            "{\"stash\":[],\"loadout\":[],\"revision\":5,\"destroyedGemCount\":2}");

        Assert.That(extraction.destroyedInstanceId, Is.EqualTo(PieceId));
        Assert.That(extraction.extractedGems, Has.Length.EqualTo(2));
        Assert.That(extraction.extractedGems[1].instanceId, Is.EqualTo(GemB));
        Assert.That(extraction.extractedGems[1].slot, Is.EqualTo(2));
        Assert.That(removal.destroyedGemCount, Is.EqualTo(2));
        Assert.That(removal.extractedGems, Is.Null);
    }

    [Test]
    public void EquippedExtractionResult_ParsesAnEmptiedEquipmentSlotAsNull()
    {
        var result = JsonConvert.DeserializeObject<GemOperationResult>(
            "{\"stash\":[],\"loadout\":[],\"revision\":5,\"alreadySecured\":false,\"extractedGems\":[]," +
            "\"destroyedInstanceId\":\"" + PieceId + "\",\"preparedEquipment\":{\"weaponSlot1\":null,\"weaponSlot2\":null," +
            "\"helmet\":null,\"armor\":{\"lootId\":\"placeholder_armor\",\"instance\":{\"instanceId\":\"" + GemC + "\"," +
            "\"modifiers\":{\"gemSocketCount\":3,\"gems\":[null,null,null]}}},\"gloves\":null,\"boots\":null}}");

        Assert.That(result.preparedEquipment.Get(EquipmentSlot.WeaponSetAMainHand), Is.Null);
        Assert.That(result.preparedEquipment.Get(EquipmentSlot.Armor), Is.EqualTo("placeholder_armor"));
        Assert.That(result.preparedEquipment.instances[EquipmentSlot.Armor].instanceId, Is.EqualTo(GemC));
        Assert.That(result.destroyedInstanceId, Is.EqualTo(PieceId));
    }

    [Test]
    public void ToMoveItemResult_KeepsTheListsAndRevision()
    {
        var result = JsonConvert.DeserializeObject<GemOperationResult>("{\"stash\":[],\"loadout\":[],\"revision\":6}");

        MoveItemResult move = result.ToMoveItemResult();

        Assert.That(move.revision, Is.EqualTo(6));
        Assert.That(move.stash, Is.SameAs(result.stash));
        Assert.That(move.loadout, Is.SameAs(result.loadout));
    }
}
#endif
