#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// FIX-104: the admission ticket carries the provenance of every carried stackable (inventory schema 7). Unity tolerates the
/// fields (the signature covers the whole payload), consumes them without ever granting eligibility, and keeps them next to the
/// folded loadout so extraction can map surviving carried units back.
/// </summary>
public sealed class RaidAdmissionProvenanceTests
{
    private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private const string Attributes = "\"characterAttributes\":{\"vitality\":5,\"resistance\":5,\"strength\":5,\"dexterity\":5,\"intelligence\":5,\"luck\":5,\"availablePoints\":0},\"preparedAbilities\":{}";
    private const string ReservationId = "0123456789abcdef0123456789abcdef";
    private const string Weapon = "\"weaponSlot1\":{\"lootId\":\"arming_sword\"}";

    private static string RawTicket(string items)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string json = "{\"characterId\":\"profile\",\"raidCode\":\"123456\",\"reservationId\":\"" + ReservationId + "\"," +
            "\"issuedAt\":" + now + ",\"expiresAt\":" + (now + 600) + ",\"snapshot\":{\"level\":1,\"experience\":0," + Attributes +
            ",\"items\":[" + items + "],\"preparedEquipment\":{" + Weapon + "}}}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + new string('0', 64);
    }

    private static string Stack(string lootId, int amount, string origin, string expeditionId) =>
        "{\"lootId\":\"" + lootId + "\",\"amount\":" + amount +
        (origin != null ? ",\"origin\":\"" + origin + "\"" : "") +
        (expeditionId != null ? ",\"expeditionId\":\"" + expeditionId + "\"" : "") + "}";

    private static AuthoritativeRaidAdmissionTicket Decode(string items)
    {
        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(RawTicket(items), out var ticket), Is.True);
        return ticket;
    }

    private static (string, string, string, int)[] Describe(System.Collections.Generic.IEnumerable<AdmittedProvenanceEntry> entries) =>
        entries.Select(e => (e.LootId.Value, e.Origin, e.ExpeditionId, e.Amount)).ToArray();

    [Test]
    public void Ticket_ConsumesTheProvenanceOfCarriedStackables_AndStillFoldsTheLoadoutByLootId()
    {
        var ticket = Decode(Stack("RES_BLACK_IRON", 2, "town", "") + "," +
            Stack("RES_BLACK_IRON", 1, "dungeon", "raid-000101") + "," + Stack("RES_WITHERED_BONE", 1, "town", ""));

        Assert.That(Describe(ticket.CarriedProvenance), Is.EqualTo(new[]
        {
            ("RES_BLACK_IRON", "Town", "", 2), ("RES_BLACK_IRON", "Dungeon", "raid-000101", 1), ("RES_WITHERED_BONE", "Town", "", 1)
        }));

        Assert.That(ticket.TryToRaidAdmissionData(out RaidAdmissionData admission, default, Catalog), Is.True);
        Assert.That(admission.ReservedLoadout.Single(e => e.LootId.Value == "RES_BLACK_IRON").Amount, Is.EqualTo(3),
            "The reserved loadout stays one entry per loot id; the provenance travels beside it.");
        Assert.That(Describe(admission.CarriedProvenance), Is.EqualTo(Describe(ticket.CarriedProvenance)));
    }

    [Test]
    public void Ticket_WithoutProvenanceFields_CarriesNone_AndEveryCarriedUnitIsTown()
    {
        var ticket = Decode(Stack("RES_BLACK_IRON", 2, null, null));

        Assert.That(ticket.CarriedProvenance, Is.Empty);
        Assert.That(ticket.TryToRaidAdmissionData(out RaidAdmissionData admission, default, Catalog), Is.True);
        Assert.That(admission.CarriedProvenance, Is.Empty);
    }

    [Test]
    public void Ticket_IncompleteOrUnknownProvenance_FailsClosedToTown()
    {
        var ticket = Decode(Stack("RES_BLACK_IRON", 1, "dungeon", "") + "," + Stack("RES_BLACK_IRON", 1, "dungeon", null) + "," +
            Stack("RES_BLACK_IRON", 1, "lava", "raid-1") + "," + Stack("RES_BLACK_IRON", 1, "town", "raid-1"));

        Assert.That(ticket.CarriedProvenance.Select(e => (e.Origin, e.ExpeditionId)),
            Is.All.EqualTo(("Town", "")), "A dungeon origin without an expedition (or any other unknown shape) is never eligible.");
    }

    [Test]
    public void Ticket_ToleratesUnknownFutureFields()
    {
        string item = "{\"lootId\":\"RES_BLACK_IRON\",\"amount\":2,\"origin\":\"town\",\"expeditionId\":\"\",\"acquiredBy\":\"someone\"}";

        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(RawTicket(item), out var ticket), Is.True);
        Assert.That(ticket.CarriedProvenance.Single().Amount, Is.EqualTo(2));
    }

    [Test]
    public void Provenance_SurvivesEveryRebuildOfTheAdmission()
    {
        var ticket = Decode(Stack("RES_BLACK_IRON", 1, "dungeon", "raid-000101"));
        Assert.That(ticket.WithCharacterName("Hero").CarriedProvenance.Single().ExpeditionId, Is.EqualTo("raid-000101"));

        Assert.That(ticket.TryToRaidAdmissionData(out RaidAdmissionData admission, default, Catalog), Is.True);
        Assert.That(admission.WithDisplayName("Hero").CarriedProvenance.Single().ExpeditionId, Is.EqualTo("raid-000101"));
        Assert.That(admission.TryNormalizeEquipmentUnits(Catalog, out RaidAdmissionData normalized, out string error), Is.True, error);
        Assert.That(normalized.CarriedProvenance.Single().ExpeditionId, Is.EqualTo("raid-000101"));
    }

    [Test]
    public void FromStashItems_ListsStackablesInSlotOrder_AndSkipsUniqueInstances()
    {
        var iron = new LootId("RES_BLACK_IRON");
        var items = new[]
        {
            new StashItem(iron, 4, 5, null, "raid-000102", "Dungeon"),
            new StashItem(new LootId("rapier"), 1, 1, new EquipmentInstance(null, default(WeaponInstanceModifiers))),
            new StashItem(iron, 2, 0, null, "", "Town"),
            new StashItem(iron, 1, 3, null, "raid-000101", "")
        };

        Assert.That(Describe(AdmittedProvenanceEntry.FromStashItems(items)), Is.EqualTo(new[]
        {
            ("RES_BLACK_IRON", "Town", "", 2), ("RES_BLACK_IRON", "Town", "", 1), ("RES_BLACK_IRON", "Dungeon", "raid-000102", 4)
        }));
    }
}
#endif
