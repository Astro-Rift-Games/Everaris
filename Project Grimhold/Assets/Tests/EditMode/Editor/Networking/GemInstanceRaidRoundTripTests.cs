#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using System.Text;
using Grimhold.Backend;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-343 T6c (S3/S5): the Raid boundary carries catalog indices only. A v4 profile with a loose and a socketed gem
/// is projected id-free into the admission, and the receipt-bound extraction acknowledgement hydrates new gem
/// instances with their Origin.
/// </summary>
public sealed class GemInstanceRaidRoundTripTests
{
    private const string WeaponId = "0123456789abcdef01234567";
    private const string Loose = "1123456789abcdef01234567";
    private const string Socketed = "2123456789abcdef01234567";
    private const string Fortitude = "GEM_FORTITUDE_FRAGMENT";
    private const string Mana = "GEM_MANA_FRAGMENT";
    private static readonly ProfileId Profile = new("49494949494949494949494949494949");

    private LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private static string Gem(int slot, string lootId, string id, string origin) =>
        "{\"slot\":" + slot + ",\"lootId\":\"" + lootId + "\",\"amount\":1,\"instance\":{\"instanceId\":\"" + id +
        "\",\"origin\":\"" + origin + "\"}}";

    private static string Weapon(int slot, string id, string socketed, string socketedId, string origin) =>
        "{\"slot\":" + slot + ",\"lootId\":\"rapier\",\"amount\":1,\"instance\":{\"instanceId\":\"" + id +
        "\",\"modifiers\":{\"gemSocketCount\":2,\"gems\":[{\"instanceId\":\"" + socketedId + "\",\"lootId\":\"" + socketed +
        "\",\"origin\":\"" + origin + "\"},null]}}}";

    private static InventoryItemData[] Items(params string[] entries) =>
        JsonConvert.DeserializeObject<InventoryItemData[]>("[" + string.Join(",", entries) + "]");

    [Test]
    public void V4Profile_ProjectsAnIdFreeRaidAdmission_ForLooseAndSocketedGems()
    {
        var snapshot = new LocalProfileSnapshot { ProfileId = Profile, RemoteRevision = 2, RequiresEquipmentHydration = true };
        var data = new InventoryData
        {
            inventorySchemaVersion = 4, revision = 9, stash = Items(),
            loadout = Items(Gem(3, Mana, Loose, "town"), Weapon(4, WeaponId, Fortitude, Socketed, "dungeon"))
        };
        Assert.That(ApplicationStashServiceBootstrapper.HydrateSnapshot(Profile, snapshot, data, null, Catalog, null), Is.True);
        Assert.That(snapshot.Loadout.Single(i => i.LootId.Value == Mana).GemInstance.InstanceId, Is.EqualTo(Loose), "Town keeps identity.");
        var weapon = snapshot.Loadout.Single(i => i.LootId.Value == "rapier");
        var prepared = default(PreparedEquipmentLoadout).With(EquipmentSlot.WeaponSetAMainHand, weapon.LootId, weapon.Instance);
        var reservation = new PendingLoadoutReservation("fedcba9876543210fedcba9876543210",
            snapshot.Loadout.Where(i => i.LootId.Value == Mana).ToArray(), prepared);
        RaidCode.TryParse("123456", out var code);

        Assert.That(RaidAdmissionData.TryCreate(code, Profile, reservation,
            ProgressionBalanceDefaults.InitialCharacterAttributeState, 1, 0, 0, out var admission), Is.True);

        Assert.That(RaidAdmissionDataCodec.TryEncode(admission, out var bytes), Is.True);
        string wire = Encoding.UTF8.GetString(bytes);
        Assert.That(wire, Does.Not.Contain(Loose).And.Not.Contain(Socketed).And.Not.Contain(WeaponId).And.Not.Contain("origin"));
        Assert.That(RaidAdmissionDataCodec.TryDecode(bytes, out var decoded), Is.True);
        Assert.That(decoded.ReservedLoadout.Select(e => (e.LootId, e.Amount)), Is.EqualTo(admission.ReservedLoadout.Select(e => (e.LootId, e.Amount))));
        decoded.ReservedLoadout.Single(e => e.LootId.Value == "rapier").Modifiers.Value.TryGetGemSocket(0, out var decodedSocket);
        Assert.That(decodedSocket.GemLootId.Value, Is.EqualTo(Fortitude));
        Assert.That(decodedSocket.Instance.IsPresent, Is.False, "The wire carries no gem identity.");

        // The backend ticket lists loose items; prepared weapon units travel in preparedEquipment.
        string ticket = AuthoritativeRaidAdmissionTicketCodec.CreateTestTicket(Profile, code, reservation.ReservationId, 1, 0,
            ProgressionBalanceDefaults.InitialCharacterAttributeState, default,
            admission.ReservedLoadout.Where(e => !e.IsEquipmentUnit).ToArray(), prepared);
        string payload = ticket.Split('.')[0].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
        var json = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
        Assert.That(json["snapshot"]["items"].Single().ToString(Formatting.None),
            Is.EqualTo("{\"lootId\":\"" + Mana + "\",\"amount\":1}"));
        string body = json.ToString(Formatting.None);
        Assert.That(body, Does.Contain("\"gems\":[\"" + Fortitude + "\",null]"));
        Assert.That(body, Does.Not.Contain(Loose).And.Not.Contain(Socketed).And.Not.Contain(WeaponId).And.Not.Contain("origin"));

        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(ticket, out var admitted), Is.True);
        Assert.That(admitted.TryToRaidAdmissionData(out var fromTicket), Is.True);
        Assert.That(fromTicket.ReservedLoadout.Single(e => e.LootId.Value == Mana).Amount, Is.EqualTo(1));
        fromTicket.ReservedLoadout.Single(e => e.LootId.Value == "rapier").Modifiers.Value.TryGetGemSocket(0, out var socket);
        Assert.That(socket.GemLootId.Value, Is.EqualTo(Fortitude));
        Assert.That(socket.Instance.IsPresent, Is.False, "Raid state has no gem identity.");
    }

    [Test]
    public void V4ExtractionAcknowledgement_HydratesNewGemInstances_WithTheirOrigin()
    {
        var repository = new InMemoryLocalProfileRepository();
        Assert.That(repository.Initialize(Profile, Catalog), Is.True);
        var store = new LocalProfileStore(repository, Profile, Catalog);
        var empty = new InventoryData
        { inventorySchemaVersion = 4, revision = 7, currency = 10, stash = Items(), loadout = Items() };
        Assert.That(store.ReconcileRemoteState(empty, null, Catalog, null), Is.EqualTo(StashOperationResult.Success));
        Catalog.TryGet("rapier", out var rapier);
        Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(Fortitude), out var idFreeSocket, out string socketError), Is.True, socketError);
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, rapier.WeaponDefinition.NaturalScalingAttribute,
            2, idFreeSocket, default, out var modifiers, out string error), Is.True, error);
        var receipt = new ExtractionReceipt("raid-gems", Profile, 1);
        Assert.That(store.TryCommitExtraction(receipt, new[]
            {
                new StashItem(new LootId(Mana), 1, 0),
                new StashItem(new LootId("rapier"), 1, 1, new EquipmentInstance(null, modifiers))
            }, default, 0, 1, 0), Is.EqualTo(StashOperationResult.Success));
        var authoritative = new InventoryData
        {
            inventorySchemaVersion = 4, revision = 8, currency = 10, stash = Items(),
            loadout = Items(Gem(0, Mana, Loose, "town"), Weapon(1, WeaponId, Fortitude, Socketed, "dungeon")),
            lastAppliedExtractionReceipt = new ExtractionReceiptData { raidId = receipt.RaidId, resultSequence = 1 }
        };
        var progression = new ProgressionData
        {
            revision = 8, level = 1, experience = 0, lastAppliedProgressionResultSequence = 1,
            characterAttributes = new CharacterAttributesData { vitality = 10, resistance = 10, strength = 10, dexterity = 10, intelligence = 10, luck = 10 }
        };

        Assert.That(store.TryCompleteExtractionCommit(receipt, 8, authoritative, progression), Is.EqualTo(StashOperationResult.Success));

        Assert.That(store.PendingExtractionCommit, Is.Null);
        Assert.That(store.InventorySchemaVersion, Is.EqualTo(4));
        var loadout = store.GetLoadout();
        var gem = loadout.Single(i => i.LootId.Value == Mana);
        Assert.That((gem.GemInstance.InstanceId, gem.GemInstance.Origin), Is.EqualTo((Loose, GemOrigin.Town)));
        var weapon = loadout.Single(i => i.LootId.Value == "rapier");
        weapon.Instance.Modifiers.Value.TryGetGemSocket(0, out var socket);
        Assert.That((socket.Instance.InstanceId, socket.Instance.Origin), Is.EqualTo((Socketed, GemOrigin.Dungeon)));
    }
}
#endif
