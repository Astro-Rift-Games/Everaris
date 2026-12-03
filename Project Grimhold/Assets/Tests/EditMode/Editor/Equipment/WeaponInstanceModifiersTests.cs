#if UNITY_INCLUDE_TESTS
using System.Reflection;
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    public sealed class WeaponInstanceModifiersTests
    {
        [TestCase(WeaponScalingGrade.E, 0.25f)]
        [TestCase(WeaponScalingGrade.D, 0.40f)]
        [TestCase(WeaponScalingGrade.C, 0.55f)]
        [TestCase(WeaponScalingGrade.B, 0.70f)]
        [TestCase(WeaponScalingGrade.A, 0.85f)]
        [TestCase(WeaponScalingGrade.S, 1.00f)]
        public void PresentModifier_ResolvesCanonicalCoefficient(
            WeaponScalingGrade grade,
            float expected)
        {
            Assert.That(
                WeaponScalingModifier.TryCreate(
                    CharacterAttribute.Strength,
                    grade,
                    out WeaponScalingModifier modifier,
                    out string error),
                Is.True,
                error);
            Assert.That(modifier.TryGetCoefficient(out float coefficient), Is.True);
            Assert.That(coefficient, Is.EqualTo(expected));
        }

        [Test]
        public void TryCreateModifier_WithNoneGrade_IsRejectedAsAbsent()
        {
            Assert.That(
                WeaponScalingModifier.TryCreate(
                    CharacterAttribute.Strength,
                    WeaponScalingGrade.None,
                    out WeaponScalingModifier modifier,
                    out string error),
                Is.False);
            Assert.That(modifier.IsPresent, Is.False);
            Assert.That(error, Does.Contain("E through S"));
        }

        [Test]
        public void Normalize_NoneGrade_DiscardsIgnoredAttribute()
        {
            WeaponScalingModifier serialized = CreateSerializedModifier(
                CharacterAttribute.Luck,
                WeaponScalingGrade.None);

            WeaponScalingModifier normalized = serialized.Normalize();

            Assert.That(normalized.IsPresent, Is.False);
            Assert.That(normalized.Attribute, Is.EqualTo(default(CharacterAttribute)));
        }

        [Test]
        public void TryCreate_WithMatchingPrimaryAndDistinctSecondary_IsValid()
        {
            WeaponScalingModifier primary = CreateModifier(CharacterAttribute.Strength, WeaponScalingGrade.B);
            WeaponScalingModifier secondary = CreateModifier(CharacterAttribute.Luck, WeaponScalingGrade.D);

            Assert.That(
                WeaponInstanceModifiers.TryCreate(
                    primary,
                    secondary,
                    CharacterAttribute.Strength,
                    out WeaponInstanceModifiers modifiers,
                    out string error),
                Is.True,
                error);
            Assert.That(modifiers.HasPrimary, Is.True);
            Assert.That(modifiers.HasSecondary, Is.True);
        }

        [TestCase(CharacterAttribute.Vitality)]
        [TestCase(CharacterAttribute.Resistance)]
        [TestCase(CharacterAttribute.Luck)]
        public void Resolver_TranslatesPrimaryAndSecondaryToRuntimeContributions(
            CharacterAttribute secondaryAttribute)
        {
            WeaponScalingModifier primary = CreateModifier(CharacterAttribute.Strength, WeaponScalingGrade.B);
            WeaponScalingModifier secondary = CreateModifier(secondaryAttribute, WeaponScalingGrade.D);
            Assert.That(WeaponInstanceModifiers.TryCreate(
                primary,
                secondary,
                CharacterAttribute.Strength,
                out WeaponInstanceModifiers modifiers,
                out string error), Is.True, error);

            Assert.That(WeaponScalingContributionsResolver.TryResolve(
                modifiers,
                CharacterAttribute.Strength,
                out WeaponScalingContributions contributions), Is.True);
            Assert.That(contributions.Primary.Attribute, Is.EqualTo(CharacterAttribute.Strength));
            Assert.That(contributions.Primary.Coefficient, Is.EqualTo(0.70f));
            Assert.That(contributions.Secondary.Attribute, Is.EqualTo(secondaryAttribute));
            Assert.That(contributions.Secondary.Coefficient, Is.EqualTo(0.40f));
        }

        [Test]
        public void TryCreate_WithPrimaryDifferentFromNaturalAttribute_IsRejected()
        {
            WeaponScalingModifier primary = CreateModifier(CharacterAttribute.Dexterity, WeaponScalingGrade.B);

            Assert.That(
                WeaponInstanceModifiers.TryCreate(
                    primary,
                    default,
                    CharacterAttribute.Strength,
                    out _,
                    out string error),
                Is.False);
            Assert.That(error, Does.Contain("must match natural attribute"));
        }

        [Test]
        public void TryValidate_WithSecondaryButNoPrimary_IsRejected()
        {
            WeaponScalingModifier secondary = CreateModifier(CharacterAttribute.Luck, WeaponScalingGrade.D);
            WeaponInstanceModifiers serialized = CreateSerializedModifiers(default, secondary);

            Assert.That(
                serialized.TryValidate(CharacterAttribute.Strength, out string error),
                Is.False);
            Assert.That(error, Does.Contain("without a primary"));
        }

        [Test]
        public void TryCreate_WithRepeatedAttribute_IsRejected()
        {
            WeaponScalingModifier primary = CreateModifier(CharacterAttribute.Strength, WeaponScalingGrade.B);
            WeaponScalingModifier secondary = CreateModifier(CharacterAttribute.Strength, WeaponScalingGrade.D);

            Assert.That(
                WeaponInstanceModifiers.TryCreate(
                    primary,
                    secondary,
                    CharacterAttribute.Strength,
                    out _,
                    out string error),
                Is.False);
            Assert.That(error, Does.Contain("same attribute"));
        }

        [Test]
        public void SerializedUnknownGrade_IsRejected()
        {
            WeaponScalingModifier primary = CreateSerializedModifier(
                CharacterAttribute.Strength,
                (WeaponScalingGrade)999);
            WeaponInstanceModifiers serialized = CreateSerializedModifiers(primary, default);

            Assert.That(
                serialized.TryValidate(CharacterAttribute.Strength, out string error),
                Is.False);
            Assert.That(error, Does.Contain("E through S"));
        }

        // TASK-344 T3b (S1): a weapon holds up to four sockets in Town data; the generation/Raid cap stays two.

        [Test]
        public void Weapon_HoldsFourSockets_FilledFromTheLowestEmptyOne()
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, 4, out GemSocketSet sockets, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, sockets,
                out WeaponInstanceModifiers weapon, out error), Is.True, error);
            Assert.That(weapon.GemSocketCount, Is.EqualTo(4));

            for (int index = 0; index < 4; index++)
            {
                LootDefinition gem = CreateGem("GEM_" + index);
                Assert.That(weapon.TryInstallGem(gem, out weapon, out WeaponGemInstallFailure failure), Is.True, failure.ToString());
            }

            for (int index = 0; index < 4; index++)
            {
                Assert.That(weapon.TryGetGemSocket(index, out WeaponGemSocket socket), Is.True);
                Assert.That(socket.GemLootId.Value, Is.EqualTo("GEM_" + index));
            }
            Assert.That(weapon.TryGetGemSocket(4, out _), Is.False);
            Assert.That(weapon.TryInstallGem(CreateGem("GEM_5"), out _, out WeaponGemInstallFailure full), Is.False);
            Assert.That(full, Is.EqualTo(WeaponGemInstallFailure.NoEmptyGemSocket));
            Assert.That(weapon.TryValidate(CharacterAttribute.Strength, out error), Is.True, error);
        }

        [Test]
        public void Weapon_WithAnotherPiecesSockets_IsRejected()
        {
            GemSocketSet.TryCreate(GemSocketPieceKind.Shield, 1, out GemSocketSet shield, out _);

            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, shield, out _, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void SixArgumentTryCreate_StillCapsAtTwoSockets_WhileTheSetOverloadReachesFour()
        {
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, 3, default, default, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("between 0 and 2"));
            Assert.That(WeaponInstanceModifiers.MaxGemSocketCount, Is.EqualTo(2));
            Assert.That(WeaponInstanceModifiers.PersistedMaxGemSocketCount, Is.EqualTo(4));
        }

        [Test]
        public void WeaponWithTwoSockets_KeepsItsPreviousSocketApi()
        {
            WeaponGemSocket.TryCreateOccupied(new LootId("GEM_X"), out WeaponGemSocket gem, out _);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, 2, default, gem,
                out WeaponInstanceModifiers weapon, out string error), Is.True, error);

            Assert.That(weapon.GemSocketCount, Is.EqualTo(2));
            Assert.That(weapon.TryGetGemSocket(0, out WeaponGemSocket first), Is.True);
            Assert.That(first.IsOccupied, Is.False);
            Assert.That(weapon.TryGetGemSocket(1, out WeaponGemSocket second), Is.True);
            Assert.That(second.GemLootId.Value, Is.EqualTo("GEM_X"));
            Assert.That(weapon.TryGetGemSocket(2, out _), Is.False);
            Assert.That(weapon.TryInstallGem(CreateGem("GEM_Y"), out WeaponInstanceModifiers installed, out _), Is.True);
            installed.TryGetGemSocket(0, out first);
            Assert.That(first.GemLootId.Value, Is.EqualTo("GEM_Y"));
        }

        private readonly System.Collections.Generic.List<UnityEngine.Object> _created = new();

        [TearDown]
        public void DestroyCreated()
        {
            foreach (UnityEngine.Object created in _created) UnityEngine.Object.DestroyImmediate(created);
            _created.Clear();
        }

        private LootDefinition CreateGem(string id)
        {
            GemDefinition gem = GemTestFactory.CreateDefinition(GemType.Fortitude, GemSize.Fragment);
            _created.Add(gem);
            LootDefinition loot = GemTestFactory.CreateLoot(id, id, gem);
            _created.Add(loot);
            return loot;
        }

        private static WeaponScalingModifier CreateModifier(
            CharacterAttribute attribute,
            WeaponScalingGrade grade)
        {
            Assert.That(
                WeaponScalingModifier.TryCreate(
                    attribute,
                    grade,
                    out WeaponScalingModifier modifier,
                    out string error),
                Is.True,
                error);
            return modifier;
        }

        private static WeaponScalingModifier CreateSerializedModifier(
            CharacterAttribute attribute,
            WeaponScalingGrade grade)
        {
            object boxed = default(WeaponScalingModifier);
            SetPrivateField(boxed, typeof(WeaponScalingModifier), "_attribute", attribute);
            SetPrivateField(boxed, typeof(WeaponScalingModifier), "_grade", grade);
            return (WeaponScalingModifier)boxed;
        }

        private static WeaponInstanceModifiers CreateSerializedModifiers(
            WeaponScalingModifier primary,
            WeaponScalingModifier secondary)
        {
            object boxed = default(WeaponInstanceModifiers);
            SetPrivateField(boxed, typeof(WeaponInstanceModifiers), "_primary", primary);
            SetPrivateField(boxed, typeof(WeaponInstanceModifiers), "_secondary", secondary);
            return (WeaponInstanceModifiers)boxed;
        }

        private static void SetPrivateField(
            object target,
            System.Type declaringType,
            string fieldName,
            object value)
        {
            FieldInfo field = declaringType.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Field {declaringType.Name}.{fieldName} was not found.");
            field.SetValue(target, value);
        }
    }
}
#endif
