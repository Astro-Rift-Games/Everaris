using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    public sealed class EquipmentComparisonTextTests
    {
        private readonly Dictionary<EquipmentSlot, EquipmentStatSheet> _equipped = new();

        [TearDown]
        public void TearDown()
        {
            _equipped.Clear();
            EquipmentTestContent.Cleanup();
        }

        [Test]
        public void Weapon_NamesTheEquippedPiece_AndSaysWhatImprovesAndWhatDoesNot()
        {
            _equipped[EquipmentSlot.WeaponSetAMainHand] = Weapon("Espada", damage: 10f, interval: 1f, stamina: 5f);

            EquipmentTooltipComparison comparison = Compare(Weapon("Hacha", damage: 14.5f, interval: 1.2f, stamina: 4f));

            Assert.That(comparison.Heading, Is.EqualTo("Comparado con Espada (Set A / Mano principal)"));
            Assert.That(Text(comparison), Is.EqualTo(new[]
            {
                "Daño base: +4,5 (mejor)", "Intervalo: +0,2 s (peor)", "Costo de Stamina: -1 (mejor)"
            }));
        }

        [Test]
        public void Weapon_ComparesWithTheActiveSet_AndWithSetAWhenThereIsNone()
        {
            _equipped[EquipmentSlot.WeaponSetAMainHand] = Weapon("Espada", 10f);
            _equipped[EquipmentSlot.WeaponSetBMainHand] = Weapon("Daga", 6f);

            Assert.That(Compare(Weapon("Hacha", 8f), WeaponSetSlot.SetB).Heading, Does.Contain("Daga (Set B / Mano principal)"));
            Assert.That(Compare(Weapon("Hacha", 8f), WeaponSetSlot.None).Heading, Does.Contain("Espada (Set A / Mano principal)"));
        }

        [Test]
        public void EmptySlot_IsNamed_AndEveryAdditiveStatisticCountsFromZero()
        {
            LootDefinition helmet = EquipmentTestContent.CreateArmorDefinition("Yelmo", LootCategory.Helmet, 8, 3, MaximumResourceType.Mana, 5);

            EquipmentTooltipComparison comparison = Compare(EquipmentStatSheetFactory.Create(helmet, null, null, 0, 0));

            Assert.That(comparison.Heading, Is.EqualTo("Comparado con slot vacío (Casco)"));
            Assert.That(Text(comparison), Is.EqualTo(new[]
            {
                "Defensa Física: +8 (mejor)", "Defensa Mágica: +3 (mejor)", "Mana máximo: +5 (mejor)"
            }));
        }

        [Test]
        public void EmptyHand_HasNothingToSubtract() =>
            Assert.That(Text(Compare(Weapon("Hacha", 8f))), Is.Empty);

        [Test]
        public void TwoHandedWeapon_SaysWhichOffHandPieceItAlsoRemoves()
        {
            _equipped[EquipmentSlot.WeaponSetAMainHand] = Weapon("Espada", 10f);
            _equipped[EquipmentSlot.WeaponSetAOffHand] = Shield("Escudo de madera", 0.4f);
            EquipmentStatSheet greatsword = Weapon("Mandoble", 20f);
            greatsword.IsTwoHanded = true;

            Assert.That(Text(Compare(greatsword)).Last(), Is.EqualTo("Ocupa dos manos: también quita Escudo de madera"));
        }

        [Test]
        public void Shield_ComparesAsAPercentage_AndSaysWhenATwoHandedWeaponHoldsTheHand()
        {
            _equipped[EquipmentSlot.WeaponSetAOffHand] = Shield("Escudo de madera", 0.4f);
            Assert.That(Text(Compare(Shield("Escudo de hierro", 0.55f))), Is.EqualTo(new[] { "Reducción al defender: +15% (mejor)" }));

            _equipped.Clear();
            _equipped[EquipmentSlot.WeaponSetAMainHand] = Weapon("Mandoble", 20f);
            _equipped[EquipmentSlot.WeaponSetAMainHand].IsTwoHanded = true;
            Assert.That(Text(Compare(Shield("Escudo de hierro", 0.55f))), Is.EqualTo(new[] { "Mano ocupada por Mandoble (dos manos)" }));
        }

        [Test]
        public void DifferentDamageType_IsNeitherBetterNorWorse()
        {
            _equipped[EquipmentSlot.WeaponSetAMainHand] = Weapon("Espada", 10f);
            EquipmentStatSheet staff = Weapon("Bastón", 12f);
            staff.DamageType = DamageType.Magical;

            Assert.That(Text(Compare(staff)), Is.EqualTo(new[] { "Daño base: +2 (otro tipo de daño)" }));
        }

        [Test]
        public void IdenticalPiece_SaysThereIsNoDifference()
        {
            _equipped[EquipmentSlot.WeaponSetAMainHand] = Weapon("Espada", 10f);
            Assert.That(Text(Compare(Weapon("Espada", 10f))), Is.EqualTo(new[] { "Sin diferencias" }));
        }

        [Test]
        public void ItemThatIsNotEquipment_HasNoComparison()
        {
            LootDefinition material = EquipmentTestContent.CreateNonEquippableDefinition("Hueso");
            Assert.That(EquipmentStatSheetFactory.Create(material, null, null, 0, 0), Is.Null);
            Assert.That(Compare(null), Is.Null);
        }

        [Test]
        public void ArmorUpgrade_CountsTowardsTheDefense()
        {
            LootDefinition helmet = EquipmentTestContent.CreateArmorDefinition("Yelmo", LootCategory.Helmet, 100, 40);
            _equipped[EquipmentSlot.Helmet] = EquipmentStatSheetFactory.Create(helmet, null, null, 0, 0);

            Assert.That(Text(Compare(EquipmentStatSheetFactory.Create(helmet, null, null, 3, 2))), Is.EqualTo(new[]
            {
                "Defensa Física: +15 (mejor)", "Defensa Mágica: +6 (mejor)", "Ranuras: +2 (mejor)"
            }));
        }

        private EquipmentTooltipComparison Compare(EquipmentStatSheet candidate, WeaponSetSlot set = WeaponSetSlot.SetA) =>
            EquipmentComparisonText.Build(candidate, slot => _equipped.TryGetValue(slot, out EquipmentStatSheet sheet) ? sheet : null, set);

        private static string[] Text(EquipmentTooltipComparison comparison) =>
            comparison.Lines.Select(line => line.Label.Length == 0 ? line.Value : $"{line.Label}: {line.Value}").ToArray();

        private static EquipmentStatSheet Weapon(string name, float damage, float interval = 1f, float stamina = 5f)
        {
            var sheet = new EquipmentStatSheet { Name = name, Category = LootCategory.Weapon, DamageType = DamageType.Physical };
            sheet.Set(EquipmentStatId.BaseDamage, damage);
            sheet.Set(EquipmentStatId.AttackInterval, interval);
            sheet.Set(EquipmentStatId.StaminaCost, stamina);
            return sheet;
        }

        private static EquipmentStatSheet Shield(string name, float reduction)
        {
            var sheet = new EquipmentStatSheet { Name = name, Category = LootCategory.Shield };
            sheet.Set(EquipmentStatId.DamageReduction, reduction);
            return sheet;
        }
    }
}
