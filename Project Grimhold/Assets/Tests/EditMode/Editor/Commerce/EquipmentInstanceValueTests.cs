#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-349 T1 (S4): the Altar measures a sacrificed piece by the ObjectValue the game already uses for an instance. The one
/// public function (<see cref="NpcUpgradeRules.TryGetInstanceObjectValue"/>) reads the value from the Raid unit record and must
/// equal the value the Town preview shows for the same piece, so these tests pin it against <see cref="NpcUpgradeRules.Preview"/>
/// (the existing projected value path) and never against a number derived here. Since TASK-350 the value includes the installed
/// gems; <c>GemEconomyEquipmentValueTests</c> covers the gem terms in depth.
/// </summary>
public sealed class EquipmentInstanceValueTests
{
    private static readonly EquipmentImbue ToxicImbue = new(ImbueElement.Toxic);
    private static readonly EquipmentImbue FireImbue = new(ImbueElement.Fire);

    private LootDefinitionCatalog _catalog;

    [OneTimeSetUp]
    public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private LootDefinition Def(string id)
    {
        Assert.That(_catalog.TryGet(id, out LootDefinition definition), Is.True, id);
        return definition;
    }

    private static readonly Dictionary<string, int> Plenty = new()
    {
        ["RES_RUNE_FRAGMENT"] = 99, ["RES_ETHER_DUST"] = 99, ["RES_BLACK_IRON"] = 99, ["RES_ANCIENT_ARMOR"] = 99
    };

    private static int Previewed(NpcUpgradeOperation operation, NpcUpgradeSubject subject) =>
        NpcUpgradeRules.Preview(TownMerchantType.Blacksmith, operation, subject, 9999, Plenty, new Dictionary<string, int>())
            .CurrentObjectValue;

    private GemSocketSet Sockets(GemSocketPieceKind kind, int count, bool fillFirst = false)
    {
        var list = new List<WeaponGemSocket>();
        for (int index = 0; index < count; index++)
        {
            WeaponGemSocket socket = default;
            if (fillFirst && index == 0)
            {
                Assert.That(GemCatalogRules.TryGetEntry(GemType.Fortitude, GemSize.Fragment, out GemCatalogEntry entry), Is.True);
                Assert.That(_catalog.TryGet(entry.Id, out _), Is.True, entry.Id);
                Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), out socket, out _), Is.True);
            }

            list.Add(socket);
        }

        Assert.That(GemSocketSet.TryCreate(kind, list, out GemSocketSet set, out string error), Is.True, error);
        return set;
    }

    private WeaponInstanceModifiers Weapon(string id, WeaponScalingGrade grade, GemSocketSet sockets, EquipmentImbue imbue)
    {
        CharacterAttribute natural = Def(id).WeaponDefinition.NaturalScalingAttribute;
        WeaponScalingModifier primary = default;
        if (grade != WeaponScalingGrade.None)
            Assert.That(WeaponScalingModifier.TryCreate(natural, grade, out primary, out string scalingError), Is.True, scalingError);
        Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, natural, sockets, imbue, out WeaponInstanceModifiers modifiers,
            out string error), Is.True, error);
        return modifiers;
    }

    private EquipmentUnitNetworkData WeaponRecord(string id, WeaponInstanceModifiers modifiers)
    {
        Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, Def(id).WeaponDefinition.NaturalScalingAttribute, _catalog,
            out EquipmentUnitNetworkData record, out string error), Is.True, error);
        return record;
    }

    private EquipmentUnitNetworkData PieceRecord(string id, GemSocketSet sockets, int armorLevel, EquipmentImbue imbue)
    {
        Assert.That(GemSocketRules.TryGetPieceKind(Def(id).Category, out GemSocketPieceKind kind), Is.True);
        Assert.That(EquipmentUnitNetworkData.TryCreate(kind, sockets, armorLevel, imbue, _catalog, out EquipmentUnitNetworkData record,
            out string error), Is.True, error);
        return record;
    }

    private int ValueOf(string id, EquipmentUnitNetworkData record)
    {
        Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(Def(id), record, _catalog, out int value), Is.True, id);
        return value;
    }

    [TestCase(WeaponScalingGrade.None, 0)]
    [TestCase(WeaponScalingGrade.E, 1)]
    [TestCase(WeaponScalingGrade.D, 2)]
    [TestCase(WeaponScalingGrade.C, 2)]
    public void AWeaponWithScalingAndSockets_EqualsTheValueTheTownPreviewShows(WeaponScalingGrade grade, int sockets)
    {
        WeaponInstanceModifiers modifiers = Weapon("rapier", grade, Sockets(GemSocketPieceKind.Weapon, sockets), default);

        int value = ValueOf("rapier", WeaponRecord("rapier", modifiers));

        Assert.That(value, Is.EqualTo(Previewed(NpcUpgradeOperation.PrimaryScaling, new NpcUpgradeSubject(Def("rapier"), modifiers, 0))));
    }

    [Test]
    public void AWeaponWithSockets_IsWorthMoreThanTheSameWeaponWithout_AsTheTownPreviewDoes()
    {
        WeaponInstanceModifiers plain = Weapon("rapier", WeaponScalingGrade.E, default, default);
        WeaponInstanceModifiers socketed = Weapon("rapier", WeaponScalingGrade.E, Sockets(GemSocketPieceKind.Weapon, 3), default);

        Assert.That(ValueOf("rapier", WeaponRecord("rapier", socketed)), Is.GreaterThan(ValueOf("rapier", WeaponRecord("rapier", plain))));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void AnArmorWithALevel_EqualsTheValueTheTownPreviewShows(int level)
    {
        EquipmentUnitNetworkData record = PieceRecord("heavy_armor_breastplate", default, level, default);

        int value = ValueOf("heavy_armor_breastplate", record);

        Assert.That(value, Is.EqualTo(Previewed(NpcUpgradeOperation.ArmorLevel,
            new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, level))));
    }

    [Test]
    public void AnImbuedArmor_EqualsTheValueTheTownPreviewShows()
    {
        EquipmentUnitNetworkData record = PieceRecord("heavy_armor_breastplate", Sockets(GemSocketPieceKind.Chest, 2), 2, ToxicImbue);

        int value = ValueOf("heavy_armor_breastplate", record);

        Assert.That(value, Is.EqualTo(Previewed(NpcUpgradeOperation.ArmorLevel,
            new NpcUpgradeSubject(Def("heavy_armor_breastplate"), null, 2, 2, imbue: ToxicImbue))));
    }

    [Test]
    public void AnImbuedWeapon_EqualsTheValueTheTownPreviewShows()
    {
        WeaponInstanceModifiers modifiers = Weapon("rapier", WeaponScalingGrade.D, Sockets(GemSocketPieceKind.Weapon, 1), ToxicImbue);

        int value = ValueOf("rapier", WeaponRecord("rapier", modifiers));

        Assert.That(value, Is.EqualTo(Previewed(NpcUpgradeOperation.PrimaryScaling, new NpcUpgradeSubject(Def("rapier"), modifiers, 0))));
    }

    [Test]
    public void AnImbuedShield_EqualsTheValueTheTownPreviewShows()
    {
        EquipmentUnitNetworkData record = PieceRecord("shield", Sockets(GemSocketPieceKind.Shield, 1), 0, FireImbue);

        int value = ValueOf("shield", record);

        Assert.That(value, Is.EqualTo(Previewed(NpcUpgradeOperation.UnlockSocket,
            new NpcUpgradeSubject(Def("shield"), null, 0, 1, imbue: FireImbue))));
    }

    [Test]
    public void ASocketedGem_AddsItsObjectValue_TheBackendCountsInstalledGemsAtOneHundredPercent()
    {
        // TASK-350 S5 (Doc 25 section 13) deliberately reverses the TASK-349 pin that installed gems were not counted: the backend
        // objectValue() now adds every installed gem at 100% of its ObjectValue, and so does this reader. The gem is a Fragmento (20).
        EquipmentUnitNetworkData empty = PieceRecord("heavy_armor_breastplate", Sockets(GemSocketPieceKind.Chest, 2), 1, default);
        EquipmentUnitNetworkData withGem = PieceRecord("heavy_armor_breastplate", Sockets(GemSocketPieceKind.Chest, 2, fillFirst: true), 1, default);

        Assert.That(ValueOf("heavy_armor_breastplate", withGem), Is.EqualTo(ValueOf("heavy_armor_breastplate", empty) + 20));
    }

    [Test]
    public void APlainUnitRecord_IsWorthTheTemplateValue()
    {
        Assert.That(ValueOf("rapier", default), Is.EqualTo(Def("rapier").ObjectValue));
        Assert.That(ValueOf("heavy_armor_breastplate", default), Is.EqualTo(Def("heavy_armor_breastplate").ObjectValue));
    }

    [Test]
    public void ARecordThatDoesNotDecode_HasNoValue()
    {
        // Bit 15 of word 0 is reserved, so the record is not a valid unit of any piece.
        Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(Def("heavy_armor_breastplate"), EquipmentUnitNetworkData.FromWords(1 << 15, 0),
            _catalog, out int value), Is.False);
        Assert.That(value, Is.EqualTo(0));
    }

    [Test]
    public void ADefinitionThatIsNotEquipmentOrIsMissing_HasNoValue()
    {
        Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(Def("RES_RUNE_FRAGMENT"), default, _catalog, out int resource), Is.False);
        Assert.That(resource, Is.EqualTo(0));
        Assert.That(NpcUpgradeRules.TryGetInstanceObjectValue(null, default, _catalog, out int missing), Is.False);
        Assert.That(missing, Is.EqualTo(0));
    }
}
#endif
