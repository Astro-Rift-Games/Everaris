#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-348 S6 (Doc 25 section 13): the Unity value mirror adds the ObjectValue of the imbuing level to the instance value, as the
/// backend <c>objectValue(lootId, instance)</c> does. The imbuing is valued by level, independently of the element, and
/// replacing it never accumulates. NPC upgrades keep the imbuing, so it shows in both the current and the projected value.
/// </summary>
public sealed class NpcImbuingValueTests
{
    private static readonly EquipmentImbue Fire1 = new(ImbueElement.Fire, 1);
    private static readonly EquipmentImbue Ice1 = new(ImbueElement.Ice, 1);
    private static readonly EquipmentImbue Toxic4 = new(ImbueElement.Toxic, 4);

    private LootDefinitionCatalog _catalog;

    [OneTimeSetUp]
    public void LoadCatalog() => _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
        "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

    private LootDefinition Def(string id)
    {
        Assert.That(_catalog.TryGet(id, out var definition), Is.True, id);
        return definition;
    }

    private NpcUpgradePreview Preview(NpcUpgradeOperation operation, string id, int armorLevel = 0, int sockets = 0,
        EquipmentImbue imbue = default, WeaponInstanceModifiers? weapon = null)
    {
        var subject = new NpcUpgradeSubject(Def(id), weapon, armorLevel, sockets, imbue: imbue);
        return NpcUpgradeRules.Preview(TownMerchantType.Blacksmith, operation, subject, 9999,
            new Dictionary<string, int> { ["RES_RUNE_FRAGMENT"] = 99, ["RES_ETHER_DUST"] = 99, ["RES_BLACK_IRON"] = 99, ["RES_ANCIENT_ARMOR"] = 99 },
            new Dictionary<string, int>());
    }

    private static WeaponInstanceModifiers Weapon(EquipmentImbue imbue)
    {
        Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 0, out GemSocketSet none, out string error), Is.True, error);
        Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, none, imbue, out var weapon, out error), Is.True, error);
        return weapon;
    }

    [Test]
    public void TheImbuingValue_IsTheValueOfItsLevel_WhateverTheElement()
    {
        Assert.That(NpcUpgradeRules.ImbueValue(default), Is.EqualTo(0));
        Assert.That(NpcUpgradeRules.ImbueValue(Fire1), Is.EqualTo(20));
        Assert.That(NpcUpgradeRules.ImbueValue(Ice1), Is.EqualTo(NpcUpgradeRules.ImbueValue(Fire1)));
        Assert.That(NpcUpgradeRules.ImbueValue(new EquipmentImbue(ImbueElement.Lightning, 2)), Is.EqualTo(60));
        Assert.That(NpcUpgradeRules.ImbueValue(new EquipmentImbue(ImbueElement.Toxic, 3)), Is.EqualTo(180));
        Assert.That(NpcUpgradeRules.ImbueValue(Toxic4), Is.EqualTo(540));
    }

    [Test]
    public void TheSubject_ReadsTheImbuingFromTheWeaponOrFromTheExplicitPiece()
    {
        Assert.That(new NpcUpgradeSubject(Def("rapier"), Weapon(Toxic4), 0).Imbue, Is.EqualTo(Toxic4));
        Assert.That(new NpcUpgradeSubject(Def("shield"), null, 0, imbue: Ice1).Imbue, Is.EqualTo(Ice1));
        Assert.That(new NpcUpgradeSubject(Def("shield"), null, 0).Imbue.IsPresent, Is.False);
    }

    [Test]
    public void AnImbuedShield_ReportsTheImbuingValueAndAShieldWithoutOneIsUnchanged()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.UnlockSocket, "shield", sockets: 1);
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.UnlockSocket, "shield", sockets: 1, imbue: Toxic4);

        Assert.That(plain.CurrentObjectValue, Is.EqualTo(Def("shield").ObjectValue));
        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(Def("shield").ObjectValue + 540));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 540));
    }

    [Test]
    public void AnImbuedArmor_AddsTheImbuingValueToTheCurrentAndTheProjectedValue()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 1);
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 1, imbue: Toxic4);

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 540));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 540));
        Assert.That(imbued.ProjectedObjectValue - imbued.CurrentObjectValue, Is.EqualTo(plain.ProjectedObjectValue - plain.CurrentObjectValue),
            "The upgrade itself keeps its own delta: the imbuing is preserved, not changed.");
    }

    [Test]
    public void AnImbuedArmorAtItsLimit_StillReportsTheValueWithTheImbuing()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 3);
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 3, imbue: Fire1);

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 20));
    }

    [Test]
    public void AnImbuedWeapon_ReadsTheImbuingFromItsModifiers()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.PrimaryScaling, "rapier", weapon: Weapon(default));
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.PrimaryScaling, "rapier", weapon: Weapon(Toxic4));

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 540));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 540));
    }

    [Test]
    public void AnImbuedWeaponSocketUnlock_KeepsTheImbuingInTheCurrentAndTheProjectedValue()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.UnlockSocket, "rapier", sockets: 0, weapon: Weapon(default));
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.UnlockSocket, "rapier", sockets: 0, weapon: Weapon(Fire1));

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 20));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 20));
    }

    [Test]
    public void AnImbuedShieldSocketUnlock_AddsTheImbuingValueFromTheExplicitImbuing()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.UnlockSocket, "shield", sockets: 0);
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.UnlockSocket, "shield", sockets: 0, imbue: Ice1);

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 20));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 20));
    }

    [Test]
    public void ReplacingTheImbuing_NeverAccumulates_TheValueIsOneLevelOnly()
    {
        // Imbuing a Fire level 1 piece with an Ice level 1 gem leaves it valued as ONE level 1 imbuing.
        NpcUpgradePreview before = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 0, imbue: Fire1);
        NpcUpgradePreview replaced = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 0, imbue: Ice1);
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 0);

        Assert.That(replaced.CurrentObjectValue, Is.EqualTo(before.CurrentObjectValue));
        Assert.That(replaced.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 20));
    }

    [Test]
    public void APieceWithoutAnImbuing_KeepsExactlyThePreviousValues()
    {
        NpcUpgradePreview armor = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 0);
        NpcUpgradePreview weapon = Preview(NpcUpgradeOperation.PrimaryScaling, "rapier", weapon: Weapon(default));

        Assert.That(armor.CurrentObjectValue, Is.EqualTo(Def("heavy_armor_breastplate").ObjectValue));
        Assert.That(armor.ProjectedObjectValue, Is.EqualTo(Def("heavy_armor_breastplate").ObjectValue + 15));
        Assert.That(weapon.CurrentObjectValue, Is.EqualTo(Def("rapier").ObjectValue));
    }
}
#endif
