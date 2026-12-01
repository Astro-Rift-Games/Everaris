#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    public sealed class WeaponGemInstallationTests
    {
        private readonly List<Object> _createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            for (int index = _createdObjects.Count - 1; index >= 0; index--)
            {
                Object.DestroyImmediate(_createdObjects[index]);
            }

            _createdObjects.Clear();
        }

        [Test]
        public void TryInstallGem_WithEmptySocket_OccupiesItWithTheGemLootId()
        {
            LootDefinition ruby = CreateGem("GEM_FORTITUDE_FRAGMENT");
            WeaponInstanceModifiers weapon = CreateWeapon(1, default, default);

            bool installed = weapon.TryInstallGem(
                ruby,
                out WeaponInstanceModifiers result,
                out WeaponGemInstallFailure failure);

            Assert.That(installed, Is.True);
            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.None));
            Assert.That(result.GemSocketCount, Is.EqualTo(1));
            Assert.That(result.TryGetGemSocket(0, out WeaponGemSocket socket), Is.True);
            Assert.That(socket.GemLootId, Is.EqualTo(new LootId("GEM_FORTITUDE_FRAGMENT")));
            Assert.That(result.TryValidate(CharacterAttribute.Strength, out string error), Is.True, error);
        }

        [Test]
        public void TryInstallGem_WithFirstSocketOccupied_UsesTheNextEmptySocket()
        {
            LootDefinition sapphire = CreateGem("GEM_MANA_FRAGMENT");
            WeaponInstanceModifiers weapon = CreateWeapon(2, CreateSocket("GEM_FORTITUDE_FRAGMENT"), default);

            Assert.That(weapon.TryInstallGem(sapphire, out WeaponInstanceModifiers result, out _), Is.True);

            Assert.That(result.TryGetGemSocket(0, out WeaponGemSocket first), Is.True);
            Assert.That(result.TryGetGemSocket(1, out WeaponGemSocket second), Is.True);
            Assert.That(first.GemLootId, Is.EqualTo(new LootId("GEM_FORTITUDE_FRAGMENT")));
            Assert.That(second.GemLootId, Is.EqualTo(new LootId("GEM_MANA_FRAGMENT")));
        }

        [Test]
        public void TryInstallGem_WithGemInstance_KeepsIdOriginAndSecondaryInTheSocket()
        {
            LootDefinition perfect = CreateGem("GEM_FORTITUDE_PERFECT", GemType.Fortitude, GemSize.Perfect);
            Assert.That(GemInstance.TryCreate("2123456789abcdef01234567", GemOrigin.Dungeon, GemType.Mana,
                out GemInstance unit, out string identityError), Is.True, identityError);

            Assert.That(CreateWeapon(2, default, default).TryInstallGem(perfect, unit,
                out WeaponInstanceModifiers result, out WeaponGemInstallFailure failure), Is.True);

            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.None));
            Assert.That(result.TryGetGemSocket(0, out WeaponGemSocket socket), Is.True);
            Assert.That(socket.GemLootId, Is.EqualTo(new LootId("GEM_FORTITUDE_PERFECT")));
            Assert.That(socket.Instance, Is.EqualTo(unit));
            Assert.That(socket.Instance.Origin, Is.EqualTo(GemOrigin.Dungeon));
            Assert.That(socket.Instance.SecondaryEffect, Is.EqualTo(GemType.Mana));
            Assert.That(result.TryGetGemSocket(1, out WeaponGemSocket second), Is.True);
            Assert.That(second.IsOccupied, Is.False);
        }

        [Test]
        public void TryInstallGem_WithGemInstance_RejectsNonSocketableGemAndFullWeaponWithoutChange()
        {
            Assert.That(GemInstance.TryCreate("2123456789abcdef01234567", GemOrigin.Town, GemType.None,
                out GemInstance unit, out string identityError), Is.True, identityError);
            WeaponInstanceModifiers weapon = CreateWeapon(1, CreateSocket("GEM_FORTITUDE_FRAGMENT"), default);

            Assert.That(weapon.TryInstallGem(CreateGem("GEM_FIRE_FRAGMENT", GemType.Fire), unit,
                out WeaponInstanceModifiers elemental, out WeaponGemInstallFailure notAGem), Is.False);
            Assert.That(notAGem, Is.EqualTo(WeaponGemInstallFailure.NotAGem));
            Assert.That(elemental, Is.EqualTo(weapon));

            Assert.That(weapon.TryInstallGem(CreateGem("GEM_MANA_FRAGMENT", GemType.Mana), unit,
                out WeaponInstanceModifiers full, out WeaponGemInstallFailure noSocket), Is.False);
            Assert.That(noSocket, Is.EqualTo(WeaponGemInstallFailure.NoEmptyGemSocket));
            Assert.That(full, Is.EqualTo(weapon));
        }

        [Test]
        public void TryInstallGem_InstallationPreservesScalingModifiers()
        {
            LootDefinition ruby = CreateGem("GEM_FORTITUDE_FRAGMENT");
            Assert.That(
                WeaponScalingModifier.TryCreate(
                    CharacterAttribute.Strength, WeaponScalingGrade.A, out WeaponScalingModifier primary, out _),
                Is.True);
            Assert.That(
                WeaponInstanceModifiers.TryCreate(
                    primary, default, CharacterAttribute.Strength, 1, default, default,
                    out WeaponInstanceModifiers weapon, out string error),
                Is.True,
                error);

            Assert.That(weapon.TryInstallGem(ruby, out WeaponInstanceModifiers result, out _), Is.True);

            Assert.That(result.Primary, Is.EqualTo(primary));
            Assert.That(result.HasSecondary, Is.False);
        }

        [Test]
        public void TryInstallGem_WithAllSocketsOccupied_IsRejectedWithoutChangingTheWeapon()
        {
            LootDefinition ruby = CreateGem("GEM_FORTITUDE_FRAGMENT");
            WeaponInstanceModifiers weapon = CreateWeapon(
                2,
                CreateSocket("GEM_AGILITY_FRAGMENT"),
                CreateSocket("GEM_MANA_FRAGMENT"));
            WeaponInstanceModifiers original = weapon;

            bool installed = weapon.TryInstallGem(
                ruby,
                out WeaponInstanceModifiers result,
                out WeaponGemInstallFailure failure);

            Assert.That(installed, Is.False);
            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NoEmptyGemSocket));
            AssertSameSockets(weapon, original);
            AssertSameSockets(result, original);
        }

        [Test]
        public void TryInstallGem_OnWeaponWithoutSockets_IsRejected()
        {
            LootDefinition ruby = CreateGem("GEM_FORTITUDE_FRAGMENT");
            WeaponInstanceModifiers weapon = CreateWeapon(0, default, default);

            bool installed = weapon.TryInstallGem(
                ruby,
                out WeaponInstanceModifiers result,
                out WeaponGemInstallFailure failure);

            Assert.That(installed, Is.False);
            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NoGemSockets));
            Assert.That(result.GemSocketCount, Is.EqualTo(0));
        }

        [Test]
        public void TryInstallGem_WithLootThatIsNotAGem_IsRejected()
        {
            LootDefinition ore = Create<LootDefinition>();
            SetPrivateField(ore, "_id", "RES_BLACK_IRON");
            SetPrivateField(ore, "_category", LootCategory.Resource);
            WeaponInstanceModifiers weapon = CreateWeapon(1, default, default);

            bool installed = weapon.TryInstallGem(
                ore,
                out WeaponInstanceModifiers result,
                out WeaponGemInstallFailure failure);

            Assert.That(installed, Is.False);
            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NotAGem));
            Assert.That(result.TryGetGemSocket(0, out WeaponGemSocket socket), Is.True);
            Assert.That(socket.IsOccupied, Is.False);
        }

        [Test]
        public void TryInstallGem_WithNullGem_IsRejected()
        {
            WeaponInstanceModifiers weapon = CreateWeapon(1, default, default);

            Assert.That(
                weapon.TryInstallGem(null, out _, out WeaponGemInstallFailure failure),
                Is.False);
            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NotAGem));
        }

        [TestCase(GemType.Swiftness, GemSize.Fragment)]
        [TestCase(GemType.PhysicalProtection, GemSize.Perfect)]
        [TestCase(GemType.Stability, GemSize.Gem)]
        [TestCase(GemType.Recovery, GemSize.Gem)]
        public void TryInstallGem_WithSocketableGem_InstallsConventionalAndSpecialGems(GemType type, GemSize size)
        {
            LootDefinition gem = GemTestFactory.CreateLoot(type, size, out GemDefinition definition);
            _createdObjects.Add(definition);
            _createdObjects.Add(gem);
            WeaponInstanceModifiers weapon = CreateWeapon(1, default, default);

            Assert.That(weapon.TryInstallGem(gem, out WeaponInstanceModifiers result, out WeaponGemInstallFailure failure), Is.True);

            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.None));
            Assert.That(result.TryGetGemSocket(0, out WeaponGemSocket socket), Is.True);
            Assert.That(socket.GemLootId, Is.EqualTo(gem.LootId));
        }

        [TestCase(GemType.Fire, GemSize.Fragment)]
        [TestCase(GemType.Ice, GemSize.Shard)]
        [TestCase(GemType.Lightning, GemSize.Gem)]
        [TestCase(GemType.Toxic, GemSize.Perfect)]
        public void TryInstallGem_WithElementalGem_IsRejectedWithoutChangingTheWeapon(GemType type, GemSize size)
        {
            LootDefinition gem = GemTestFactory.CreateLoot(type, size, out GemDefinition definition);
            _createdObjects.Add(definition);
            _createdObjects.Add(gem);
            WeaponInstanceModifiers weapon = CreateWeapon(2, default, default);

            bool installed = weapon.TryInstallGem(gem, out WeaponInstanceModifiers result, out WeaponGemInstallFailure failure);

            Assert.That(installed, Is.False);
            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NotAGem));
            AssertSameSockets(result, weapon);
            Assert.That(result.TryGetGemSocket(0, out WeaponGemSocket socket), Is.True);
            Assert.That(socket.IsOccupied, Is.False);
        }

        [TestCase("RES_ATTUNEMENT_GEM")]
        [TestCase("RES_RUNE_FRAGMENT")]
        public void TryInstallGem_WithSlotUnlockMaterial_IsRejected(string id)
        {
            LootDefinition material = Create<LootDefinition>();
            SetPrivateField(material, "_id", id);
            SetPrivateField(material, "_category", LootCategory.Resource);
            WeaponInstanceModifiers weapon = CreateWeapon(1, default, default);

            bool installed = weapon.TryInstallGem(material, out _, out WeaponGemInstallFailure failure);

            Assert.That(installed, Is.False);
            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NotAGem));
        }

        [Test]
        public void TryInstallGem_WithGemConfiguredWithoutTypeAndSize_IsRejected()
        {
            LootDefinition gem = CreateGem("GEM_UNCONFIGURED", GemType.None, GemSize.None);
            WeaponInstanceModifiers weapon = CreateWeapon(1, default, default);

            Assert.That(weapon.TryInstallGem(gem, out _, out WeaponGemInstallFailure failure), Is.False);
            Assert.That(failure, Is.EqualTo(WeaponGemInstallFailure.NotAGem));
        }

        [Test]
        public void GemLootLookup_ResolvesOnlyCatalogSocketableGems()
        {
            LootDefinition conventional = CreateGem("GEM_FORTITUDE_FRAGMENT");
            LootDefinition elemental = CreateGem("GEM_FIRE_FRAGMENT", GemType.Fire, GemSize.Fragment);
            LootDefinitionCatalog catalog = CreateCatalog(conventional, elemental);

            Assert.That(WeaponGemLootLookup.TryGetGemLoot(conventional.LootId, catalog, out LootDefinition found), Is.True);
            Assert.That(found, Is.SameAs(conventional));
            Assert.That(WeaponGemLootLookup.TryGetGemLoot(elemental.LootId, catalog, out _), Is.False);
            Assert.That(WeaponGemLootLookup.TryGetGemLoot(new LootId("GEM_MANA_FRAGMENT"), catalog, out _), Is.False);
            Assert.That(WeaponGemLootLookup.TryGetGemLoot(conventional.LootId, null, out _), Is.False);
        }

        private static void AssertSameSockets(in WeaponInstanceModifiers actual, in WeaponInstanceModifiers expected)
        {
            Assert.That(actual.GemSocketCount, Is.EqualTo(expected.GemSocketCount));
            for (int index = 0; index < expected.GemSocketCount; index++)
            {
                Assert.That(actual.TryGetGemSocket(index, out WeaponGemSocket actualSocket), Is.True);
                Assert.That(expected.TryGetGemSocket(index, out WeaponGemSocket expectedSocket), Is.True);
                Assert.That(actualSocket.GemLootId, Is.EqualTo(expectedSocket.GemLootId));
            }
        }

        private static WeaponInstanceModifiers CreateWeapon(
            int socketCount,
            WeaponGemSocket first,
            WeaponGemSocket second)
        {
            Assert.That(
                WeaponInstanceModifiers.TryCreate(
                    default, default, CharacterAttribute.Strength, socketCount, first, second,
                    out WeaponInstanceModifiers modifiers, out string error),
                Is.True,
                error);
            return modifiers;
        }

        private static WeaponGemSocket CreateSocket(string gemId)
        {
            Assert.That(
                WeaponGemSocket.TryCreateOccupied(new LootId(gemId), out WeaponGemSocket socket, out string error),
                Is.True,
                error);
            return socket;
        }

        private LootDefinition CreateGem(string id, GemType type = GemType.Fortitude, GemSize size = GemSize.Fragment)
        {
            GemDefinition gem = GemTestFactory.CreateDefinition(type, size);
            _createdObjects.Add(gem);
            LootDefinition loot = GemTestFactory.CreateLoot(id, id, gem);
            _createdObjects.Add(loot);
            return loot;
        }

        private LootDefinitionCatalog CreateCatalog(params LootDefinition[] definitions)
        {
            LootDefinitionCatalog catalog = Create<LootDefinitionCatalog>();
            SetPrivateField(catalog, "_definitions", new List<LootDefinition>(definitions));
            SetPrivateField(catalog, "_isCacheDirty", true);
            return catalog;
        }

        private T Create<T>() where T : ScriptableObject
        {
            T instance = ScriptableObject.CreateInstance<T>();
            _createdObjects.Add(instance);
            return instance;
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Field {target.GetType().Name}.{fieldName} was not found.");
            field.SetValue(target, value);
        }
    }
}
#endif
