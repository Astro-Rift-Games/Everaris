#if UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// Doc 25 section 8, Rapidez: "T_final = T_base / (1 + Rapidez total)" for the normal attack only. The interval is the only
    /// resolved attack parameter it may change (TASK-345 S2); weapon damage never depends on gems (S5).
    /// </summary>
    public sealed class GemAttackIntervalExecutionParametersTests
    {
        private const string Definitions = "Assets/Scriptable Objects/Loot/Definitions/";

        [TestCase("ArmingSwordWeaponDefinition")]
        [TestCase("LightCrossbowWeaponDefinition")]
        public void AttackSpeedBonus_ShortensTheInterval_AndChangesNothingElse(string weaponName)
        {
            WeaponDefinition weapon = Load(weaponName);

            AttackExecutionParameters plain = PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(weapon, 12.5f);
            AttackExecutionParameters swift = PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(weapon, 12.5f, 0.2f);

            Assert.That(plain.CooldownSeconds, Is.EqualTo(weapon.AttackIntervalSeconds));
            Assert.That(swift.CooldownSeconds, Is.EqualTo(weapon.AttackIntervalSeconds / 1.2f).Within(0.0001f));
            Assert.That(swift.CooldownSeconds, Is.LessThan(plain.CooldownSeconds));
            Assert.That(swift.Damage, Is.EqualTo(plain.Damage), "Rapidez must not change the weapon damage.");
            Assert.That(swift.DamageType, Is.EqualTo(plain.DamageType));
            Assert.That(swift.Range, Is.EqualTo(plain.Range));
            Assert.That(swift.KnockbackForce, Is.EqualTo(plain.KnockbackForce));
            Assert.That(swift.ReleaseDelaySeconds, Is.EqualTo(plain.ReleaseDelaySeconds));
            Assert.That(swift.HasProjectileSpawnDistance, Is.EqualTo(plain.HasProjectileSpawnDistance));
            Assert.That(swift.ProjectileSpawnDistance, Is.EqualTo(plain.ProjectileSpawnDistance));
            Assert.That(swift.TryValidate(out string error), Is.True, error);
        }

        [Test]
        public void TheCappedFortyPercent_DividesTheIntervalByOnePointFour()
        {
            WeaponDefinition weapon = Load("ArmingSwordWeaponDefinition");

            AttackExecutionParameters capped = PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(weapon, 10f, 0.4f);

            Assert.That(capped.CooldownSeconds, Is.EqualTo(weapon.AttackIntervalSeconds / 1.4f).Within(0.0001f));
        }

        [Test]
        public void NoAttackSpeedBonus_KeepsTheTemplateIntervalExactly()
        {
            WeaponDefinition weapon = Load("ArmingSwordWeaponDefinition");

            AttackExecutionParameters explicitZero = PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(weapon, 10f, 0f);

            Assert.That(explicitZero.CooldownSeconds, Is.EqualTo(weapon.AttackIntervalSeconds));
            Assert.That(explicitZero.Damage, Is.EqualTo(10f));
        }

        [Test]
        public void ReloadTime_IsNotPartOfTheNormalAttackInterval()
        {
            WeaponDefinition crossbow = Load("LightCrossbowWeaponDefinition");
            float reload = crossbow.ReloadSeconds;

            PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(crossbow, 10f, 0.4f);

            Assert.That(crossbow.ReloadSeconds, Is.EqualTo(reload));
            Assert.That(crossbow.AttackIntervalSeconds, Is.EqualTo(1.6f), "The template is never mutated.");
        }

        private static WeaponDefinition Load(string name)
        {
            WeaponDefinition asset = AssetDatabase.LoadAssetAtPath<WeaponDefinition>($"{Definitions}{name}.asset");
            Assert.That(asset, Is.Not.Null, name);
            return asset;
        }
    }
}
#endif
