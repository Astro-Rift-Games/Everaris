#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-350 S5 (Doc 25 section 13): the ObjectValue of a piece is the existing terms plus every installed gem at 100% of its own
/// ObjectValue. Two readers exist and must agree: the Town model (<see cref="NpcUpgradeRules.Preview"/>, whose gems are
/// instances and may carry a secondary effect) and the Raid record (<see cref="NpcUpgradeRules.TryGetInstanceObjectValue"/>, whose
/// gems are catalog indices, so a Perfecta counts by its size). Every other term of the formula keeps its previous value.
/// </summary>
public sealed class GemEconomyEquipmentValueTests
{
    private const string GemInstanceId = "aaaaaaaaaaaaaaaaaaaaaaa1";
    private static readonly EquipmentImbue ToxicImbue = new(ImbueElement.Toxic);

    private static readonly Dictionary<string, int> Plenty = new()
    {
        ["RES_RUNE_FRAGMENT"] = 99, ["RES_ETHER_DUST"] = 99, ["RES_BLACK_IRON"] = 99, ["RES_ANCIENT_ARMOR"] = 99
    };

    private LootDefinitionCatalog _catalog;

    [OneTimeSetUp]
    public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private LootDefinition Def(string id)
    {
        Assert.That(_catalog.TryGet(id, out LootDefinition definition), Is.True, id);
        return definition;
    }

    private static WeaponGemSocket Gem(GemType type, GemSize size, GemType secondary = GemType.None, bool withIdentity = true)
    {
        Assert.That(GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry), Is.True, $"{type} {size}");
        GemInstance instance = default;
        if (withIdentity)
            Assert.That(GemInstance.TryCreate(GemInstanceId, GemOrigin.Town, secondary, out instance, out string identityError), Is.True, identityError);
        Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), instance, out WeaponGemSocket socket, out string error), Is.True, error);
        return socket;
    }

    private static GemSocketSet Sockets(GemSocketPieceKind kind, params WeaponGemSocket[] sockets)
    {
        Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
        return set;
    }

    private WeaponInstanceModifiers Weapon(string id, WeaponScalingGrade grade, GemSocketSet sockets, EquipmentImbue imbue = default)
    {
        CharacterAttribute natural = Def(id).WeaponDefinition.NaturalScalingAttribute;
        WeaponScalingModifier primary = default;
        if (grade != WeaponScalingGrade.None)
            Assert.That(WeaponScalingModifier.TryCreate(natural, grade, out primary, out string scalingError), Is.True, scalingError);
        Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, natural, sockets, imbue, out WeaponInstanceModifiers modifiers,
            out string error), Is.True, error);
        return modifiers;
    }

    private static NpcUpgradePreview Preview(NpcUpgradeOperation operation, NpcUpgradeSubject subject) =>
        NpcUpgradeRules.Preview(TownMerchantType.Blacksmith, operation, subject, 9999, Plenty, new Dictionary<string, int>());

    private int RaidValue(string id, EquipmentUnitNetworkData record)
    {
        Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(Def(id), record, _catalog, out int value), Is.True, id);
        return value;
    }

    private EquipmentUnitNetworkData WeaponRecord(string id, WeaponInstanceModifiers modifiers)
    {
        Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, Def(id).WeaponDefinition.NaturalScalingAttribute, _catalog,
            out EquipmentUnitNetworkData record, out string error), Is.True, error);
        return record;
    }

    private EquipmentUnitNetworkData PieceRecord(string id, GemSocketSet sockets, int armorLevel = 0, EquipmentImbue imbue = default)
    {
        Assert.That(GemSocketRules.TryGetPieceKind(Def(id).Category, out GemSocketPieceKind kind), Is.True);
        Assert.That(EquipmentUnitNetworkData.TryCreate(kind, sockets, armorLevel, imbue, _catalog, out EquipmentUnitNetworkData record,
            out string error), Is.True, error);
        return record;
    }

    // ---- a piece without gems keeps its value (S8 for the formula) ------------------------------------------------------------

    [Test]
    public void AWeaponWithScalingAndEmptySockets_KeepsItsPreviousValue()
    {
        WeaponInstanceModifiers modifiers = Weapon("rapier", WeaponScalingGrade.D, Sockets(GemSocketPieceKind.Weapon, default, default));
        int expected = Def("rapier").ObjectValue + 35 + 60; // template + grade D + the flat first-socket bonus

        Assert.That(Preview(NpcUpgradeOperation.PrimaryScaling, new NpcUpgradeSubject(Def("rapier"), modifiers, 0)).CurrentObjectValue,
            Is.EqualTo(expected));
        Assert.That(RaidValue("rapier", WeaponRecord("rapier", modifiers)), Is.EqualTo(expected));
    }

    [Test]
    public void AnArmorWithALevelAndAnImbuing_KeepsItsPreviousValue()
    {
        GemSocketSet empty = Sockets(GemSocketPieceKind.Chest, default, default);
        int expected = Def("heavy_armor_breastplate").ObjectValue + 35 + 180; // template + level 2 + imbuing

        Assert.That(Preview(NpcUpgradeOperation.ArmorLevel,
            new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 2, 2, imbue: ToxicImbue, pieceSockets: empty)).CurrentObjectValue,
            Is.EqualTo(expected));
        Assert.That(RaidValue("heavy_armor_breastplate", PieceRecord("heavy_armor_breastplate", empty, 2, ToxicImbue)), Is.EqualTo(expected));
    }

    // ---- the Town model: gems are instances (S5) ------------------------------------------------------------------------------

    [Test]
    public void TownPreview_OneInstalledGem_AddsExactlyItsObjectValue_ToCurrentAndProjected()
    {
        GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Fortitude, GemSize.Gem), default);
        var bare = new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 1, 2, pieceSockets: Sockets(GemSocketPieceKind.Chest, default, default));
        var withGem = new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 1, 2, pieceSockets: sockets);

        NpcUpgradePreview without = Preview(NpcUpgradeOperation.ArmorLevel, bare);
        NpcUpgradePreview with = Preview(NpcUpgradeOperation.ArmorLevel, withGem);

        Assert.That(with.CurrentObjectValue, Is.EqualTo(without.CurrentObjectValue + 180));
        Assert.That(with.ProjectedObjectValue, Is.EqualTo(without.ProjectedObjectValue + 180), "the upgrade keeps the gems");
    }

    [Test]
    public void TownPreview_SeveralInstalledGems_AddTheirSum()
    {
        GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Fortitude, GemSize.Gem), Gem(GemType.Focus, GemSize.Shard),
            Gem(GemType.Stability, GemSize.Gem));
        var withGems = new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 0, 3, pieceSockets: sockets);

        Assert.That(Preview(NpcUpgradeOperation.ArmorLevel, withGems).CurrentObjectValue,
            Is.EqualTo(Def("heavy_armor_breastplate").ObjectValue + 180 + 60 + 300));
    }

    [TestCase(GemType.None, 540)]
    [TestCase(GemType.Focus, 675)]
    [TestCase(GemType.Recovery, 840)]
    public void TownPreview_APerfectaAddsItsInstanceValue_ASpecialSecondaryAdds840(GemType secondary, int added)
    {
        GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Swiftness, GemSize.Perfect, secondary));
        var subject = new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 0, 1, pieceSockets: sockets);

        Assert.That(Preview(NpcUpgradeOperation.ArmorLevel, subject).CurrentObjectValue,
            Is.EqualTo(Def("heavy_armor_breastplate").ObjectValue + added));
    }

    [Test]
    public void TownPreview_AWeaponReadsItsInstalledGemsFromItsOwnModifiers_InEveryOperation()
    {
        WeaponInstanceModifiers modifiers = Weapon("rapier", WeaponScalingGrade.E,
            Sockets(GemSocketPieceKind.Weapon, Gem(GemType.Swiftness, GemSize.Shard), default));
        int expectedNow = Def("rapier").ObjectValue + 20 + 60 + 60;
        var subject = new NpcUpgradeSubject(Def("rapier"), modifiers, 0);

        NpcUpgradePreview scaling = Preview(NpcUpgradeOperation.PrimaryScaling, subject);
        Assert.That(scaling.CurrentObjectValue, Is.EqualTo(expectedNow));
        Assert.That(scaling.ProjectedObjectValue, Is.EqualTo(expectedNow + 15), "grade D replaces grade E (+20 to +35) and keeps the gem");

        NpcUpgradePreview unlock = Preview(NpcUpgradeOperation.UnlockSocket, subject);
        Assert.That(unlock.CurrentObjectValue, Is.EqualTo(expectedNow));
        Assert.That(unlock.ProjectedObjectValue, Is.EqualTo(expectedNow), "an empty socket adds no gem value");
    }

    [Test]
    public void TownPreview_AnImbuedPieceWithGems_AddsBothTerms()
    {
        GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Focus, GemSize.Shard), default);
        var subject = new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 3, 2, imbue: ToxicImbue, pieceSockets: sockets);

        Assert.That(Preview(NpcUpgradeOperation.ArmorLevel, subject).CurrentObjectValue,
            Is.EqualTo(Def("heavy_armor_breastplate").ObjectValue + 60 + 180 + 60));
    }

    [Test]
    public void TheSubject_SumsTheGemsOfTheWeaponOrOfTheExplicitSockets()
    {
        GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Fortitude, GemSize.Fragment));
        Assert.That(new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 0, 1, pieceSockets: sockets).InstalledGemValue, Is.EqualTo(20));
        Assert.That(new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 0).InstalledGemValue, Is.EqualTo(0));
        WeaponInstanceModifiers weapon = Weapon("rapier", WeaponScalingGrade.None, Sockets(GemSocketPieceKind.Weapon, Gem(GemType.Fortitude, GemSize.Gem)));
        Assert.That(new NpcUpgradeSubject(Def("rapier"), weapon, 0).InstalledGemValue, Is.EqualTo(180));
    }

    // ---- the Raid record: gems are catalog indices (S5) ------------------------------------------------------------------------

    [Test]
    public void RaidRecord_EveryInstalledGem_AddsItsSizeValue()
    {
        GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Fortitude, GemSize.Gem), Gem(GemType.Focus, GemSize.Shard),
            Gem(GemType.Stability, GemSize.Gem), Gem(GemType.Mana, GemSize.Fragment));

        Assert.That(RaidValue("heavy_armor_breastplate", PieceRecord("heavy_armor_breastplate", sockets, 1)),
            Is.EqualTo(Def("heavy_armor_breastplate").ObjectValue + 15 + 180 + 60 + 300 + 20)); // template + level 1 + the four gems by size
    }

    [Test]
    public void RaidRecord_AWeaponWithGems_AddsThem_AndCountsThemAsTheTownDoesWhenTheyCarryNoSecondary()
    {
        WeaponInstanceModifiers modifiers = Weapon("rapier", WeaponScalingGrade.C,
            Sockets(GemSocketPieceKind.Weapon, Gem(GemType.Swiftness, GemSize.Gem), Gem(GemType.Guardian, GemSize.Perfect)));

        int raid = RaidValue("rapier", WeaponRecord("rapier", modifiers));

        Assert.That(raid, Is.EqualTo(Def("rapier").ObjectValue + 50 + 60 + 180 + 540));
        Assert.That(raid, Is.EqualTo(Preview(NpcUpgradeOperation.PrimaryScaling, new NpcUpgradeSubject(Def("rapier"), modifiers, 0)).CurrentObjectValue));
    }

    [Test]
    public void RaidRecord_APerfectaWithASecondary_CountsBySize_BecauseTheRaidCarriesOnlyTheCatalogIndex()
    {
        // The limit is a consequence of the Raid transport (no instance, Origin or secondary crosses the Raid), not a rule of the economy.
        GemSocketSet sockets = Sockets(GemSocketPieceKind.Chest, Gem(GemType.Swiftness, GemSize.Perfect, GemType.Recovery));
        var town = new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 0, 1, pieceSockets: sockets);

        int townValue = Preview(NpcUpgradeOperation.ArmorLevel, town).CurrentObjectValue;
        int raidValue = RaidValue("heavy_armor_breastplate", PieceRecord("heavy_armor_breastplate", sockets));

        Assert.That(townValue, Is.EqualTo(Def("heavy_armor_breastplate").ObjectValue + 840));
        Assert.That(raidValue, Is.EqualTo(Def("heavy_armor_breastplate").ObjectValue + 540));
    }
}
#endif
