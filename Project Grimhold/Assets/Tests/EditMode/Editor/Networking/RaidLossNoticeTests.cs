using NUnit.Framework;
using UnityEditor;

public sealed class RaidLossNoticeTests
{
    private static readonly LootId Bone = new("RES_WITHERED_BONE");
    private static readonly LootId Sword = new("sword");
    private static readonly LootId Helmet = new("helmet");
    private static readonly LootId TrainingDagger = new("training_dagger");
    private static readonly LootId Resource = new("RES_ANCIENT_ROOT");
    private static readonly LootId CatalogHelmet = new("heavy_armor_helmet");

    private static LootDefinitionCatalog LoadCatalog()
    {
        var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        Assert.That(catalog, Is.Not.Null);
        Assert.That(catalog.TryGet(TrainingDagger.Value, out LootDefinition definition) && definition.IsTrainingWeapon, Is.True);
        return catalog;
    }

    private static PendingLoadoutReservation Reservation(
        StashItem[] items,
        PreparedEquipmentLoadout prepared = default) =>
        new("reservation-1", items, prepared);

    [Test]
    public void TryCreate_ListsReservedItemsAndPreparedEquipment()
    {
        PendingLoadoutReservation reservation = Reservation(
            new[] { new StashItem(Bone, 2, 0) },
            new PreparedEquipmentLoadout(Sword, default, helmet: Helmet));

        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.RaidStartFailed, reservation, out RaidLossNotice notice, out string error);

        Assert.That(created, Is.True, error);
        Assert.That(notice.Reason, Is.EqualTo(RaidLossNoticeReason.RaidStartFailed));
        Assert.That(notice.Lost.Kind, Is.EqualTo(RaidResultsLootKind.Lost));
        Assert.That(notice.Lost.Entries, Is.EquivalentTo(new[]
        {
            new RaidResultsLootEntry(Bone, 2),
            new RaidResultsLootEntry(Sword, 1),
            new RaidResultsLootEntry(Helmet, 1)
        }));
    }

    // TASK-344 T6a-5b (S13), deliberate change of TryCreate_FoldsEquipmentUnitsOfTheSameDefinitionIntoOneEntry: the three identical
    // swords used to fold into one entry of amount 3; the user ruled "Sí, pieza por pieza" (L17), so each is its own entry.
    [Test]
    public void TryCreate_ListsEquipmentUnitsOfTheSameDefinitionOneEntryPerPiece_NeverFolded()
    {
        var plain = new EquipmentInstance(null, default(WeaponInstanceModifiers));
        PendingLoadoutReservation reservation = Reservation(
            new[] { new StashItem(Sword, 1, 0, plain), new StashItem(Sword, 1, 1, plain) },
            new PreparedEquipmentLoadout(Sword, default));

        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.ConnectionLost, reservation, out RaidLossNotice notice, out string error);

        Assert.That(created, Is.True, error);
        Assert.That(notice.Lost.Entries, Is.EqualTo(new[]
        {
            new RaidResultsLootEntry(Sword, 1), new RaidResultsLootEntry(Sword, 1), new RaidResultsLootEntry(Sword, 1)
        }));
    }

    [Test]
    public void TryCreate_StillFoldsNonEquipmentIntoOneEntryWithItsAmount_AlongsideUnfoldedEquipment()
    {
        var plain = new EquipmentInstance(null, default(WeaponInstanceModifiers));
        PendingLoadoutReservation reservation = Reservation(
            new[] { new StashItem(Bone, 2, 0), new StashItem(Sword, 1, 1, plain), new StashItem(Bone, 3, 2) },
            new PreparedEquipmentLoadout(Sword, default));

        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.RaidStartFailed, reservation, out RaidLossNotice notice, out string error);

        Assert.That(created, Is.True, error);
        Assert.That(notice.Lost.Entries, Is.EquivalentTo(new[]
        {
            new RaidResultsLootEntry(Bone, 5), new RaidResultsLootEntry(Sword, 1), new RaidResultsLootEntry(Sword, 1)
        }));
    }

    [Test]
    public void TryCreate_WithCatalog_ListsALegacyEquipmentStackOfNAsNPieces_AndKeepsTheResourceAmount()
    {
        // A stash row with no instance and an amount above one can only be a legacy equipment stack: the catalog says
        // that the template is equipment, so it is listed piece by piece, while the resource keeps its amount.
        PendingLoadoutReservation reservation = Reservation(
            new[] { new StashItem(Resource, 2, 0), new StashItem(CatalogHelmet, 3, 1) });

        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.ConnectionLost, reservation, LoadCatalog(), out RaidLossNotice notice, out string error);

        Assert.That(created, Is.True, error);
        Assert.That(notice.Lost.Entries, Is.EquivalentTo(new[]
        {
            new RaidResultsLootEntry(Resource, 2),
            new RaidResultsLootEntry(CatalogHelmet, 1),
            new RaidResultsLootEntry(CatalogHelmet, 1),
            new RaidResultsLootEntry(CatalogHelmet, 1)
        }));
    }

    [Test]
    public void TryCreate_RejectsAnEmptyReservation_BecauseNothingWasLost()
    {
        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.ConnectionLost, Reservation(new StashItem[0]), out RaidLossNotice notice, out string error);

        Assert.That(created, Is.False);
        Assert.That(notice, Is.Null);
        Assert.That(error, Is.Not.Empty);
    }

    [Test]
    public void TryCreate_RejectsAMissingReservation()
    {
        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.ConnectionLost, null, out RaidLossNotice notice, out string error);

        Assert.That(created, Is.False);
        Assert.That(notice, Is.Null);
        Assert.That(error, Is.Not.Empty);
    }

    [Test]
    public void TryCreate_WithCatalog_OmitsTrainingWeaponsFromPreparedEquipmentAndReservedItems()
    {
        PendingLoadoutReservation reservation = Reservation(
            new[] { new StashItem(Bone, 2, 0), new StashItem(TrainingDagger, 1, 1) },
            new PreparedEquipmentLoadout(TrainingDagger, default, helmet: Helmet));

        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.ConnectionLost, reservation, LoadCatalog(), out RaidLossNotice notice, out string error);

        Assert.That(created, Is.True, error);
        Assert.That(notice.Lost.Entries, Is.EquivalentTo(new[]
        {
            new RaidResultsLootEntry(Bone, 2),
            new RaidResultsLootEntry(Helmet, 1)
        }));
    }

    [Test]
    public void TryCreate_WithCatalog_KeepsNonTrainingEquipmentUnchanged()
    {
        PendingLoadoutReservation reservation = Reservation(
            new[] { new StashItem(Bone, 2, 0) },
            new PreparedEquipmentLoadout(Sword, default, helmet: Helmet));

        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.RaidStartFailed, reservation, LoadCatalog(), out RaidLossNotice notice, out string error);

        Assert.That(created, Is.True, error);
        Assert.That(notice.Lost.Entries, Is.EquivalentTo(new[]
        {
            new RaidResultsLootEntry(Bone, 2),
            new RaidResultsLootEntry(Sword, 1),
            new RaidResultsLootEntry(Helmet, 1)
        }));
    }

    [Test]
    public void TryCreate_WithCatalog_RejectsAReservationThatOnlyCarriedTrainingWeapons()
    {
        PendingLoadoutReservation reservation = Reservation(
            new StashItem[0],
            new PreparedEquipmentLoadout(TrainingDagger, default));

        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.ConnectionLost, reservation, LoadCatalog(), out RaidLossNotice notice, out string error);

        Assert.That(created, Is.False);
        Assert.That(notice, Is.Null);
        Assert.That(error, Is.Not.Empty);
    }

    [Test]
    public void TryCreate_WithoutACatalog_IsRejectedInsteadOfListingTrainingWeapons()
    {
        PendingLoadoutReservation reservation = Reservation(
            new[] { new StashItem(Bone, 2, 0) },
            new PreparedEquipmentLoadout(TrainingDagger, default));

        bool created = RaidLossNotice.TryCreate(
            RaidLossNoticeReason.ConnectionLost, reservation, null, out RaidLossNotice notice, out string error);

        Assert.That(created, Is.False);
        Assert.That(notice, Is.Null);
        Assert.That(error, Is.Not.Empty);
    }
}
