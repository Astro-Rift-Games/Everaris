#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

public sealed class RaidAdmissionLoadoutMatcherTests
{
    private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
    private static readonly LootId Sword = new LootId("arming_sword");
    private static readonly LootId Bone = new LootId("RES_WITHERED_BONE");

    private sealed class Confirmation
    {
        public RaidAdmissionData Expected;
        public LootEntry[] Combined;
        public List<ExpeditionEquipmentUnit> Units = new();
        public LootEntry?[] Slots = new LootEntry?[EquipmentSlotRules.AllSlots.Length];
        public EquipmentUnitNetworkData[] Modifiers = new EquipmentUnitNetworkData[EquipmentSlotRules.AllSlots.Length];
        public WeaponSetSlot ActiveSet = WeaponSetSlot.SetA;
        public bool Matches() => RaidAdmissionLoadoutMatcher.Matches(Expected, Combined, Units, Slots, Modifiers, ActiveSet, Catalog);
    }

    private static readonly LootId Potion = new LootId("CON_HEALTH_POTION");

    private static Confirmation Create(bool ticket, string reservedPotionId = null)
    {
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength,
            1, default, default, out var first, out _), Is.True);
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength,
            2, default, default, out var second, out _), Is.True);
        var prepared = default(PreparedEquipmentLoadout)
            .With(EquipmentSlot.WeaponSetAMainHand, Sword, new EquipmentInstance(null, first))
            .With(EquipmentSlot.WeaponSetBMainHand, Sword, new EquipmentInstance(null, second));
        var inventory = new[]
        {
            new StashItem(Sword, 1, 0, new EquipmentInstance(null, first)),
            new StashItem(Sword, 1, 1, new EquipmentInstance(null, default(WeaponInstanceModifiers))),
            new StashItem(Bone, 3, 2), new StashItem(Bone, 2, 3)
        };
        if (reservedPotionId != null)
            inventory = new List<StashItem>(inventory) { new StashItem(new LootId(reservedPotionId), 2, 4) }.ToArray();
        var reservation = new PendingLoadoutReservation("reservation", inventory, prepared);
        RaidCode.TryParse("123456", out var code);
        var profile = new ProfileId("isolated-confirmation");
        Assert.That(RaidAdmissionData.TryCreate(code, profile, reservation,
            ProgressionBalanceDefaults.InitialCharacterAttributeState, 1, 0, 0, out var expected), Is.True);
        if (ticket)
        {
            Assert.That(ProfileInventoryRules.TryAggregate(inventory, out var entries), Is.True);
            var authoritative = new AuthoritativeRaidAdmissionTicket("isolated-ticket", profile, code,
                reservation.ReservationId, 1, 0, ProgressionBalanceDefaults.InitialCharacterAttributeState,
                default, entries.ToArray(), prepared, 0, long.MaxValue);
            Assert.That(authoritative.TryToRaidAdmissionData(out expected, catalog: Catalog), Is.True);
        }
        var result = new Confirmation { Expected = expected,
            Combined = reservedPotionId == null
                ? new[] { new LootEntry(Sword, 4), new LootEntry(Bone, 5) }
                : new[] { new LootEntry(Sword, 4), new LootEntry(Bone, 5), new LootEntry(Potion, 2) } };
        Assert.That(Catalog.TryGet(Sword.Value, out var definition), Is.True);
        Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(first,
            definition.WeaponDefinition.NaturalScalingAttribute, Catalog, out var firstPacked, out _), Is.True);
        Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(second,
            definition.WeaponDefinition.NaturalScalingAttribute, Catalog, out var secondPacked, out _), Is.True);
        int a = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand);
        int b = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetBMainHand);
        result.Slots[a] = result.Slots[b] = new LootEntry(Sword, 1);
        result.Modifiers[a] = firstPacked;
        result.Modifiers[b] = secondPacked;
        // Every equipment unit is listed, the plain one included (TASK-344 S13): two prepared, two in the backpack.
        result.Units.Add(new ExpeditionEquipmentUnit(Sword, RaidLootOrigin.Dungeon, firstPacked));
        result.Units.Add(new ExpeditionEquipmentUnit(Sword, RaidLootOrigin.Dungeon, secondPacked));
        result.Units.Add(new ExpeditionEquipmentUnit(Sword, RaidLootOrigin.Dungeon, firstPacked));
        result.Units.Add(new ExpeditionEquipmentUnit(Sword, RaidLootOrigin.Dungeon, default));
        return result;
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Confirmation_CountsEquippedUnitsOnceAndPreservesRepeatedTemplateModifiers(bool ticket)
    {
        var confirmation = Create(ticket);
        Assert.That(confirmation.Matches(), Is.True);
        confirmation.Units.Reverse();
        Assert.That(confirmation.Matches(), Is.True, "Unit order is not ownership identity.");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Confirmation_AdmitsLegacyReservedAliasMaterializedAsCanonicalId(bool ticket)
    {
        Assert.That(Catalog.TryGet("healthpotion", out var resolved), Is.True, "The catalog must alias the legacy id.");
        Assert.That(resolved.LootId, Is.EqualTo(Potion));
        var confirmation = Create(ticket, "healthpotion");
        Assert.That(confirmation.Matches(), Is.True);
    }

    [TestCase(false, "quantity")]
    [TestCase(true, "quantity")]
    [TestCase(false, "different-item")]
    [TestCase(true, "different-item")]
    public void Confirmation_RejectsLegacyReservedAliasWhenOwnershipDiffers(bool ticket, string mutation)
    {
        var c = Create(ticket, "healthpotion");
        if (mutation == "quantity") c.Combined[2] = new LootEntry(Potion, 3);
        else c.Combined[2] = new LootEntry(new LootId("rapier"), 2);
        Assert.That(c.Matches(), Is.False);
    }

    [Test]
    public void Confirmation_RejectsUnknownReservedIdEvenWhenMaterializedIdMatchesRawText()
    {
        var c = Create(false, "healthpotion_unknown");
        c.Combined[2] = new LootEntry(new LootId("healthpotion_unknown"), 2);
        Assert.That(c.Matches(), Is.False);
    }

    private static IEnumerable<TestCaseData> Rejections()
    {
        foreach (bool ticket in new[] { false, true })
            foreach (string mutation in new[] { "missing", "extra", "double-counted", "modifier", "missing-modifier",
                "swapped-slots", "wrong-equipment", "empty-slot", "unexpected-slot", "active-set", "invalid-ownership" })
                yield return new TestCaseData(ticket, mutation);
    }

    [TestCaseSource(nameof(Rejections))]
    public void Confirmation_RejectsChangedOwnershipOrPreparationWithoutMutatingInputs(bool ticket, string mutation)
    {
        var c = Create(ticket);
        int a = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand);
        int b = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetBMainHand);
        switch (mutation)
        {
            case "missing": c.Combined[1] = new LootEntry(Bone, 4); break;
            case "extra": c.Combined[1] = new LootEntry(Bone, 6); break;
            case "double-counted": c.Combined[0] = new LootEntry(Sword, 6); break;
            case "modifier": c.Units[0] = c.Units[1]; break;
            case "missing-modifier": c.Units.RemoveAt(0); break;
            case "swapped-slots": (c.Modifiers[a], c.Modifiers[b]) = (c.Modifiers[b], c.Modifiers[a]); break;
            case "wrong-equipment": c.Slots[a] = new LootEntry(new LootId("rapier"), 1); break;
            case "empty-slot": c.Slots[a] = null; break;
            case "unexpected-slot": c.Slots[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.Helmet)] = new LootEntry(Sword, 1); break;
            case "active-set": c.ActiveSet = WeaponSetSlot.SetB; break;
            case "invalid-ownership": c.Combined[0] = default; break;
        }
        var totals = (LootEntry[])c.Combined.Clone();
        var units = c.Units.ToArray();
        var slots = (LootEntry?[])c.Slots.Clone();
        var modifiers = (EquipmentUnitNetworkData[])c.Modifiers.Clone();
        Assert.That(c.Matches(), Is.False);
        Assert.That(c.Combined, Is.EqualTo(totals));
        Assert.That(c.Units, Is.EqualTo(units));
        Assert.That(c.Slots, Is.EqualTo(slots));
        Assert.That(c.Modifiers, Is.EqualTo(modifiers));
    }

    [TestCase("training_short_sword")]
    [TestCase("training_dagger")]
    [TestCase("training_wand")]
    public void TrainingAcknowledgement_MatchesIdentityFreeBackendTicket(string id)
    {
        var profile = new ProfileId("training-admission");
        var repository = new InMemoryLocalProfileRepository();
        Assert.That(repository.Initialize(profile, Catalog), Is.True);
        var initial = repository.Snapshot.Clone();
        initial.InventorySchemaVersion = 3;
        Assert.That(repository.TrySave(initial, out _), Is.True);
        var store = new LocalProfileStore(repository, profile, Catalog);
        Assert.That(Catalog.TryGet(id, out var definition), Is.True);
        var localEquipment = default(PreparedEquipmentLoadout).With(EquipmentSlot.WeaponSetAMainHand,
            new LootId(id), new EquipmentInstance("111111111111111111111111", EquipmentInstance.PlainCache(definition).Modifiers));
        Assert.That(store.ApplyConfirmedTrainingWeapon(new Grimhold.Backend.TrainingWeaponResult
        {
            preparedEquipment = Grimhold.Backend.PreparedEquipmentData.FromLoadout(localEquipment), revision = 1,
            stash = Array.Empty<Grimhold.Backend.InventoryItemData>(), loadout = Array.Empty<Grimhold.Backend.InventoryItemData>()
        }, 0), Is.EqualTo(StashOperationResult.Success));
        Assert.That(AuthoritativeRaidAdmissionTicketCodec.TryDecode(TrainingWeaponAdmissionTicketTests.CreateTicket(id, true), out var ticket), Is.True);
        Assert.That(ticket.TryToRaidAdmissionData(out var expected, catalog: Catalog), Is.True);
        var prepared = store.GetPreparedEquipment();
        Assert.That(prepared.GetInstance(EquipmentSlot.WeaponSetAMainHand).HasIdentity, Is.True);
        Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(prepared.GetInstance(EquipmentSlot.WeaponSetAMainHand).Modifiers.Value,
            definition.WeaponDefinition.NaturalScalingAttribute, Catalog, out var packed, out _), Is.True);
        var slots = new LootEntry?[EquipmentSlotRules.AllSlots.Length];
        var modifiers = new EquipmentUnitNetworkData[slots.Length];
        int a = Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand);
        slots[a] = new LootEntry(new LootId(id), 1);
        modifiers[a] = packed;
        var units = new List<ExpeditionEquipmentUnit> { new ExpeditionEquipmentUnit(new LootId(id), RaidLootOrigin.Dungeon, packed) };
        Assert.That(RaidAdmissionLoadoutMatcher.Matches(expected, new[] { new LootEntry(new LootId(id), 1) },
            units, slots, modifiers, WeaponSetSlot.SetA, Catalog), Is.True);
    }

    public static bool MatchesInventory(IReadOnlyList<StashItem> inventory, IReadOnlyList<LootEntry> actual)
    {
        var prepared = default(PreparedEquipmentLoadout).With(EquipmentSlot.WeaponSetAMainHand,
            Sword, new EquipmentInstance(null, default(WeaponInstanceModifiers)));
        RaidCode.TryParse("123456", out var code);
        Assert.That(RaidAdmissionData.TryCreate(code, new ProfileId("isolated-resource"),
            new PendingLoadoutReservation("reservation", inventory, prepared),
            ProgressionBalanceDefaults.InitialCharacterAttributeState, 1, 0, 0, out var expected), Is.True);
        var combined = new List<StashItem>();
        foreach (var item in actual) combined.Add(new StashItem(item.LootId, item.Amount, combined.Count));
        combined.Add(new StashItem(Sword, 1, combined.Count));
        Assert.That(ProfileInventoryRules.TryAggregate(combined, out var totals), Is.True);
        var slots = new LootEntry?[EquipmentSlotRules.AllSlots.Length];
        slots[Array.IndexOf(EquipmentSlotRules.AllSlots, EquipmentSlot.WeaponSetAMainHand)] = new LootEntry(Sword, 1);
        // Every equipment unit is listed (TASK-344 S13): the backpack units that carry an instance plus the prepared sword.
        var units = new List<ExpeditionEquipmentUnit> { new ExpeditionEquipmentUnit(Sword, RaidLootOrigin.Dungeon, default) };
        foreach (var item in inventory)
            if (item.Instance != null) units.Add(new ExpeditionEquipmentUnit(item.LootId, RaidLootOrigin.Dungeon, default));
        return RaidAdmissionLoadoutMatcher.Matches(expected, totals, units, slots,
            new EquipmentUnitNetworkData[slots.Length], WeaponSetSlot.SetA, Catalog);
    }
}
#endif
