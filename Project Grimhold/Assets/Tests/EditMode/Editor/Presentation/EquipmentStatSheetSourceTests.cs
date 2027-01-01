using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Tests.PlayMode.Presentation.Enhancement;
using static Tests.PlayMode.Presentation.Enhancement.EnhancementItemFixture;

namespace Tests.EditMode.Presentation
{
    /// <summary>The numbers a cell is compared by are the ones the authoritative hit uses, whichever record the unit carries.</summary>
    public sealed class EquipmentStatSheetSourceTests
    {
        private const string SwordPath = "Assets/Scriptable Objects/Loot/Definitions/ArmingSword.asset";

        private EnhancementItemFixture _fixture;
        private CharacterAttributeState _attributes;
        private LootDefinition _sword;

        [SetUp]
        public void SetUp()
        {
            _fixture = new EnhancementItemFixture();
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 30, 20, 20, 20, 0, out _attributes), Is.True);
            _sword = Sword(0.55f);
        }

        [TearDown]
        public void TearDown() => _fixture.Dispose();

        [Test]
        public void PlainWeapon_UsesTheDamageOfItsHit_InTheInventoryAndEquipped() => AssertHitDamage(_sword, default);

        [Test]
        public void PlainWeaponWithoutTemplateScaling_UsesTheDamageOfItsHit() => AssertHitDamage(Sword(0f), default);

        [Test]
        public void WeaponWithOnlySockets_UsesTheDamageOfItsHit() =>
            AssertHitDamage(_sword, _fixture.WeaponRecord(WeaponScalingGrade.None, ImbueElement.None, Gem(GemType.Agility), default));

        [Test]
        public void GradedWeapon_UsesTheDamageOfItsHit() =>
            AssertHitDamage(_sword, _fixture.WeaponRecord(WeaponScalingGrade.S, ImbueElement.None));

        [TestCase(true, EquipmentStatTrend.Worse)]
        [TestCase(false, EquipmentStatTrend.Better)]
        public void PlainAndGradedWeapon_AreComparedByEffectiveDamage(bool candidateIsPlain, EquipmentStatTrend expected)
        {
            EquipmentUnitNetworkData graded = _fixture.WeaponRecord(WeaponScalingGrade.S, ImbueElement.None);
            EquipmentStatSheet candidate = Backpack(_sword, candidateIsPlain ? default : graded).Tooltip.Stats;
            EquipmentStatSheet equipped = Equipped(_sword, candidateIsPlain ? graded : default).Tooltip.Stats;

            EquipmentTooltipComparison comparison = EquipmentComparisonText.Build(candidate,
                slot => slot == EquipmentSlot.WeaponSetAMainHand ? equipped : null, WeaponSetSlot.SetA);

            Assert.That(comparison.Lines, Has.Count.EqualTo(1));
            Assert.That(comparison.Lines[0].Label, Is.EqualTo("Daño efectivo"));
            Assert.That(comparison.Lines[0].Trend, Is.EqualTo(expected));
        }

        [Test]
        public void SameSocketedUnit_HasTheSameTooltipInTheInventoryAndEquipped()
        {
            EquipmentUnitNetworkData record = _fixture.WeaponRecord(WeaponScalingGrade.B, ImbueElement.Toxic, Gem(GemType.Agility), default);

            Assert.That(Equipped(_sword, record).Tooltip.Details, Is.EqualTo(Backpack(_sword, record).Tooltip.Details));
            Assert.That(Equipped(_sword, record).Tooltip.Stats.Get(EquipmentStatId.Sockets), Is.EqualTo(2f));
        }

        private void AssertHitDamage(LootDefinition definition, EquipmentUnitNetworkData record)
        {
            Assert.That(PlayerWeaponEquipmentNetworkController.TryResolveWeaponHitDamage(
                definition.WeaponDefinition, record, _fixture.Catalog, _attributes, out float hit), Is.True);
            Assert.That(Backpack(definition, record).Tooltip.Stats.Get(EquipmentStatId.EffectiveDamage), Is.EqualTo(hit));
            Assert.That(Equipped(definition, record).Tooltip.Stats.Get(EquipmentStatId.EffectiveDamage), Is.EqualTo(hit));
        }

        private RaidInventorySlotData Backpack(LootDefinition definition, EquipmentUnitNetworkData record) =>
            RaidInventorySlotData.CreateInventorySlot(new LootEntry(definition.LootId, 1), definition, null, 0, 1,
                RaidLootOrigin.Dungeon, record, _attributes, _fixture.Catalog);

        private RaidInventorySlotData Equipped(LootDefinition definition, EquipmentUnitNetworkData record) =>
            RaidInventorySlotData.CreateEquipped(new LootEntry(definition.LootId, 1), definition, record, _attributes, _fixture.Catalog, null);

        // The shipped sword, with a template scaling when the case needs one: no shipped weapon authors it today.
        private LootDefinition Sword(float coefficient)
        {
            LootDefinition loot = _fixture.Own(Object.Instantiate(AssetDatabase.LoadAssetAtPath<LootDefinition>(SwordPath)));
            WeaponDefinition weapon = _fixture.Own(Object.Instantiate(loot.WeaponDefinition));
            SetField(weapon, "_offensiveScaling", new WeaponOffensiveScaling(CharacterAttribute.Strength, coefficient));
            SetField(loot, "_weaponDefinition", weapon);
            return loot;
        }

        private static void SetField(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    }
}
