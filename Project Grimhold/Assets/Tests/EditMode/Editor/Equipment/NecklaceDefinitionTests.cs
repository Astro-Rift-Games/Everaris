#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// US-95 / TASK-368 T2: the Necklace (Doc 09 §18.1) as a catalog item type. The necklace exists as an item but is not
    /// equippable yet (no equipment slot), so these tests pin the category, the template type, the loot validation and the
    /// classification boundaries: it is equipment but never an armor piece, so the +1/+2/+3 armor level cannot open for it.
    /// </summary>
    public sealed class NecklaceDefinitionTests
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int NecklaceObjectValue = 60;

        private readonly List<Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            for (int index = 0; index < _created.Count; index++)
            {
                if (_created[index] != null) Object.DestroyImmediate(_created[index]);
            }

            _created.Clear();
        }

        // B1 ------------------------------------------------------------------------------------------------------------

        [Test]
        public void LootCategory_NecklaceIsTwelve_AndEveryExistingValueIsUnchanged()
        {
            Assert.That((int)LootCategory.Necklace, Is.EqualTo(12));
            Assert.That((int)LootCategory.None, Is.EqualTo(0));
            Assert.That((int)LootCategory.Resource, Is.EqualTo(1));
            Assert.That((int)LootCategory.Treasure, Is.EqualTo(2));
            Assert.That((int)LootCategory.Consumable, Is.EqualTo(3));
            Assert.That((int)LootCategory.Utility, Is.EqualTo(4));
            Assert.That((int)LootCategory.Weapon, Is.EqualTo(5));
            Assert.That((int)LootCategory.Helmet, Is.EqualTo(6));
            Assert.That((int)LootCategory.Armor, Is.EqualTo(7));
            Assert.That((int)LootCategory.Gloves, Is.EqualTo(8));
            Assert.That((int)LootCategory.Boots, Is.EqualTo(9));
            Assert.That((int)LootCategory.Shield, Is.EqualTo(10));
            Assert.That(Enum.IsDefined(typeof(LootCategory), 11), "11 stays reserved by the deprecated Quest alias.");
        }

        // B2 ------------------------------------------------------------------------------------------------------------

        [TestCase(NecklaceBonusType.MaximumHealth)]
        [TestCase(NecklaceBonusType.MaximumStamina)]
        [TestCase(NecklaceBonusType.MaximumMana)]
        [TestCase(NecklaceBonusType.PhysicalDefense)]
        [TestCase(NecklaceBonusType.MagicalDefense)]
        public void NecklaceDefinition_EveryBonusTypeWithAPositiveAmount_Validates(NecklaceBonusType type)
        {
            NecklaceDefinition definition = CreateNecklaceDefinition(type, 15);

            Assert.That(definition.TryValidate(out string error), Is.True, error);
            Assert.That(definition.BonusType, Is.EqualTo(type));
            Assert.That(definition.Amount, Is.EqualTo(15));
        }

        [Test]
        public void NecklaceDefinition_UnsetBonusType_IsRejected()
        {
            NecklaceDefinition definition = CreateNecklaceDefinition(NecklaceBonusType.None, 15);

            Assert.That(definition.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("bonus type"));
        }

        [Test]
        public void NecklaceDefinition_UndefinedBonusType_IsRejected()
        {
            NecklaceDefinition definition = CreateNecklaceDefinition((NecklaceBonusType)99, 15);

            Assert.That(definition.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("bonus type"));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void NecklaceDefinition_NonPositiveAmount_IsRejected(int amount)
        {
            NecklaceDefinition definition = CreateNecklaceDefinition(NecklaceBonusType.MaximumHealth, amount);

            Assert.That(definition.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("amount"));
        }

        [Test]
        public void NecklaceDefinition_CarriesOnlyItsBonusTypeAndAmount_NoRequirementsScalingSetOrUpgradeData()
        {
            string[] fields = typeof(NecklaceDefinition)
                .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Select(field => field.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            Assert.That(fields, Is.EqualTo(new[] { "_amount", "_bonusType" }));
        }

        // B3: LootDefinition validation ---------------------------------------------------------------------------------

        [Test]
        public void NecklaceLoot_Baseline_IsValid()
        {
            // Characterization: every negative test below changes exactly one fact of this baseline, so each rejection has one cause.
            LootDefinition loot = CreateNecklaceLoot();

            Assert.That(loot.TryValidate(out string error), Is.True, error);
            Assert.That(loot.NecklaceDefinition, Is.Not.Null);
        }

        [Test]
        public void NecklaceLoot_WithoutANecklaceDefinition_IsRejected()
        {
            LootDefinition loot = CreateNecklaceLoot();
            SetField(loot, "_necklaceDefinition", null);

            Assert.That(loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("NecklaceDefinition"));
            Assert.That(error, Does.Contain("test_necklace"));
        }

        [Test]
        public void NecklaceLoot_WithAnInvalidNecklaceDefinition_IsRejectedWithTheReason()
        {
            LootDefinition loot = CreateNecklaceLoot();
            SetField(loot.NecklaceDefinition, "_bonusType", NecklaceBonusType.None);

            Assert.That(loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("NecklaceDefinition"));
            Assert.That(error, Does.Contain("bonus type"));
        }

        [Test]
        public void NecklaceLoot_WithAWeaponDefinition_IsRejected()
        {
            // Characterization of the existing per-category chain, which already refuses a foreign definition.
            LootDefinition loot = CreateNecklaceLoot();
            SetField(loot, "_weaponDefinition", Track(ScriptableObject.CreateInstance<WeaponDefinition>()));

            Assert.That(loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("WeaponDefinition"));
        }

        [Test]
        public void NecklaceLoot_WithAShieldDefinition_IsRejected()
        {
            LootDefinition loot = CreateNecklaceLoot();
            SetField(loot, "_shieldDefinition", Track(ScriptableObject.CreateInstance<ShieldDefinition>()));

            Assert.That(loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("ShieldDefinition"));
        }

        [Test]
        public void NecklaceLoot_WithAnArmorDefinition_IsRejected()
        {
            LootDefinition loot = CreateNecklaceLoot();
            SetField(loot, "_armorDefinition", Track(ScriptableObject.CreateInstance<ArmorDefinition>()));

            Assert.That(loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("ArmorDefinition"));
        }

        [TestCase(LootCategory.Resource)]
        [TestCase(LootCategory.Treasure)]
        [TestCase(LootCategory.Consumable)]
        [TestCase(LootCategory.Utility)]
        [TestCase(LootCategory.Weapon)]
        [TestCase(LootCategory.Shield)]
        [TestCase(LootCategory.Helmet)]
        [TestCase(LootCategory.Armor)]
        [TestCase(LootCategory.Gloves)]
        [TestCase(LootCategory.Boots)]
        public void OtherCategories_RejectANecklaceDefinition(LootCategory category)
        {
            LootDefinition loot = CreateNecklaceLoot();
            SetField(loot, "_category", category);

            Assert.That(loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("NecklaceDefinition"));
            Assert.That(error, Does.Contain(category.ToString()));
        }

        [Test]
        public void NecklaceLoot_WithAStackMaxAboveOne_IsRejectedLikeEveryEquipment()
        {
            LootDefinition loot = CreateNecklaceLoot();
            SetField(loot, "_stackMax", 2);

            Assert.That(loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("StackMax must be 1"));
        }

        [Test]
        public void NecklaceLoot_WithADefaultPickupQuantityAboveOne_IsRejectedLikeEveryEquipment()
        {
            LootDefinition loot = CreateNecklaceLoot();
            SetField(loot, "_defaultPickupQuantity", 2);

            Assert.That(loot.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("DefaultPickupQuantity must be 1"));
        }

        // B3: classification --------------------------------------------------------------------------------------------

        [Test]
        public void NecklaceLoot_IsEquipment_ButNeverAnArmorPiece()
        {
            LootDefinition loot = CreateNecklaceLoot();

            Assert.That(EquipmentInstance.IsEquipment(loot), Is.True);
            Assert.That(EquipmentInstance.IsArmorPiece(loot), Is.False);
        }

        [Test]
        public void NecklaceLoot_IsNotEligibleForTheArmorLevel_InTheNpcUpgradeRules()
        {
            // Characterization through the existing rule that decides upgrade eligibility (NpcUpgradeRules).
            LootDefinition necklace = CreateNecklaceLoot();

            Assert.That(NpcUpgradeRules.UpgradingMerchant(necklace), Is.Null);
            foreach (TownMerchantType merchant in Enum.GetValues(typeof(TownMerchantType)))
            {
                Assert.That(NpcUpgradeRules.OperationsFor(merchant, necklace), Is.Empty, merchant.ToString());
                Assert.That(NpcUpgradeRules.IsUpgradableBy(merchant, necklace), Is.False, merchant.ToString());
            }
        }

        [Test]
        public void NecklaceLoot_ObjectValueIgnoresAnyArmorLevel_WhileTheSameValueOnAnArmorPieceGrows()
        {
            LootDefinition necklace = CreateNecklaceLoot();
            LootDefinition helmet = CreateNecklaceLoot();
            SetField(helmet, "_category", LootCategory.Helmet);
            SetField(helmet, "_necklaceDefinition", null);

            int necklaceValue = NpcUpgradeRules.GetObjectValue(new NpcUpgradeSubject(necklace, null, armorLevel: 3));
            int helmetValue = NpcUpgradeRules.GetObjectValue(new NpcUpgradeSubject(helmet, null, armorLevel: 3));

            Assert.That(necklaceValue, Is.EqualTo(NecklaceObjectValue));
            Assert.That(helmetValue, Is.GreaterThan(NecklaceObjectValue), "The control armor piece must receive the +3 value bonus.");
        }

        // Helpers -------------------------------------------------------------------------------------------------------

        private LootDefinition CreateNecklaceLoot()
        {
            var texture = Track(new Texture2D(2, 2));
            var sprite = Track(Sprite.Create(texture, new Rect(0f, 0f, 2f, 2f), Vector2.zero));
            LootDefinition loot = Track(ScriptableObject.CreateInstance<LootDefinition>());
            SetField(loot, "_id", "test_necklace");
            SetField(loot, "_displayName", "Test Necklace");
            SetField(loot, "_category", LootCategory.Necklace);
            SetField(loot, "_objectValue", NecklaceObjectValue);
            SetField(loot, "_worldSprite", sprite);
            SetField(loot, "_icon", sprite);
            SetField(loot, "_necklaceDefinition", CreateNecklaceDefinition(NecklaceBonusType.MaximumHealth, 15));
            return loot;
        }

        private NecklaceDefinition CreateNecklaceDefinition(NecklaceBonusType type, int amount)
        {
            NecklaceDefinition definition = Track(ScriptableObject.CreateInstance<NecklaceDefinition>());
            SetField(definition, "_bonusType", type);
            SetField(definition, "_amount", amount);
            return definition;
        }

        private T Track<T>(T instance) where T : Object
        {
            _created.Add(instance);
            return instance;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, PrivateInstance);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(target, value);
        }
    }
}
#endif
