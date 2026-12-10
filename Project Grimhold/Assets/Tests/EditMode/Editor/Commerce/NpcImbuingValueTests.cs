#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-348 S6, TASK-363 S3 (Doc 25 section 13): the Unity value mirror adds the fixed 180 ObjectValue of an imbuing to the instance
/// value, as the backend <c>objectValue(lootId, instance)</c> does. The imbuing has no level and the same value for every element, and
/// replacing it never accumulates. NPC upgrades keep the imbuing, so it shows in both the current and the projected value.
/// </summary>
public sealed class NpcImbuingValueTests
{
    private static readonly EquipmentImbue FireImbue = new(ImbueElement.Fire);
    private static readonly EquipmentImbue IceImbue = new(ImbueElement.Ice);
    private static readonly EquipmentImbue ToxicImbue = new(ImbueElement.Toxic);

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
    public void TheImbuingValue_IsTheFixedValue_WhateverTheElement()
    {
        Assert.That(NpcUpgradeRules.ImbueValue(default), Is.EqualTo(0));
        Assert.That(NpcUpgradeRules.ImbueValue(FireImbue), Is.EqualTo(180));
        Assert.That(NpcUpgradeRules.ImbueValue(IceImbue), Is.EqualTo(180));
        Assert.That(NpcUpgradeRules.ImbueValue(new EquipmentImbue(ImbueElement.Lightning)), Is.EqualTo(180));
        Assert.That(NpcUpgradeRules.ImbueValue(ToxicImbue), Is.EqualTo(180));
    }

    [Test]
    public void TheSubject_ReadsTheImbuingFromTheWeaponOrFromTheExplicitPiece()
    {
        Assert.That(new NpcUpgradeSubject(Def("rapier"), Weapon(ToxicImbue), 0).Imbue, Is.EqualTo(ToxicImbue));
        Assert.That(new NpcUpgradeSubject(Def("shield"), null, 0, imbue: IceImbue).Imbue, Is.EqualTo(IceImbue));
        Assert.That(new NpcUpgradeSubject(Def("shield"), null, 0).Imbue.IsPresent, Is.False);
    }

    [Test]
    public void AnImbuedShield_ReportsTheImbuingValueAndAShieldWithoutOneIsUnchanged()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.UnlockSocket, "shield", sockets: 1);
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.UnlockSocket, "shield", sockets: 1, imbue: ToxicImbue);

        Assert.That(plain.CurrentObjectValue, Is.EqualTo(Def("shield").ObjectValue));
        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(Def("shield").ObjectValue + 180));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 180));
    }

    [Test]
    public void AnImbuedArmor_AddsTheImbuingValueToTheCurrentAndTheProjectedValue()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 1);
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 1, imbue: ToxicImbue);

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 180));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 180));
        Assert.That(imbued.ProjectedObjectValue - imbued.CurrentObjectValue, Is.EqualTo(plain.ProjectedObjectValue - plain.CurrentObjectValue),
            "The upgrade itself keeps its own delta: the imbuing is preserved, not changed.");
    }

    [Test]
    public void AnImbuedArmorAtItsLimit_StillReportsTheValueWithTheImbuing()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 3);
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 3, imbue: FireImbue);

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 180));
    }

    [Test]
    public void AnImbuedWeapon_ReadsTheImbuingFromItsModifiers()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.PrimaryScaling, "rapier", weapon: Weapon(default));
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.PrimaryScaling, "rapier", weapon: Weapon(ToxicImbue));

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 180));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 180));
    }

    [Test]
    public void AnImbuedWeaponSocketUnlock_KeepsTheImbuingInTheCurrentAndTheProjectedValue()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.UnlockSocket, "rapier", sockets: 0, weapon: Weapon(default));
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.UnlockSocket, "rapier", sockets: 0, weapon: Weapon(FireImbue));

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 180));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 180));
    }

    [Test]
    public void AnImbuedShieldSocketUnlock_AddsTheImbuingValueFromTheExplicitImbuing()
    {
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.UnlockSocket, "shield", sockets: 0);
        NpcUpgradePreview imbued = Preview(NpcUpgradeOperation.UnlockSocket, "shield", sockets: 0, imbue: IceImbue);

        Assert.That(imbued.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 180));
        Assert.That(imbued.ProjectedObjectValue, Is.EqualTo(plain.ProjectedObjectValue + 180));
    }

    [Test]
    public void ReplacingTheImbuing_NeverAccumulates_TheValueIsOneImbuingOnly()
    {
        // Imbuing a Fire piece with an Ice gem leaves it valued as ONE imbuing, 180.
        NpcUpgradePreview before = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 0, imbue: FireImbue);
        NpcUpgradePreview replaced = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 0, imbue: IceImbue);
        NpcUpgradePreview plain = Preview(NpcUpgradeOperation.ArmorLevel, "heavy_armor_breastplate", armorLevel: 0);

        Assert.That(replaced.CurrentObjectValue, Is.EqualTo(before.CurrentObjectValue));
        Assert.That(replaced.CurrentObjectValue, Is.EqualTo(plain.CurrentObjectValue + 180));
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
