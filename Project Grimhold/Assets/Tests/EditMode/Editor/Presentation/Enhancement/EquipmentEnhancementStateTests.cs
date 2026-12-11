#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Tests.EditMode.Equipment;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the state a viewer sees, decoded from the replicated Raid unit record through the
    /// real <see cref="EquipmentUnitNetworkData"/> decoders, and from the Town <see cref="EquipmentInstance"/>.
    /// </summary>
    public sealed class EquipmentEnhancementStateTests
    {
        private readonly List<Object> _created = new();
        private readonly List<LootDefinition> _definitions = new();
        private LootDefinitionCatalog _catalog;
        private LootDefinition _sword, _shield, _helmet, _chest, _gloves, _boots;

        [SetUp]
        public void SetUp()
        {
            _sword = Piece("PIECE_SWORD", LootCategory.Weapon, withWeapon: true);
            _shield = Piece("PIECE_SHIELD", LootCategory.Shield);
            _helmet = Piece("PIECE_HELMET", LootCategory.Helmet);
            _chest = Piece("PIECE_CHEST", LootCategory.Armor);
            _gloves = Piece("PIECE_GLOVES", LootCategory.Gloves);
            _boots = Piece("PIECE_BOOTS", LootCategory.Boots);
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                if (!GemCatalogRules.IsSocketable(entry.Type)) continue;
                LootDefinition loot = GemTestFactory.CreateLoot(entry.Type, entry.Size, out GemDefinition gem);
                _created.Add(loot);
                _created.Add(gem);
                _definitions.Add(loot);
            }

            _catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(_catalog);
            SetField(_catalog, "_definitions", _definitions);
        }

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
            _definitions.Clear();
        }

        [Test]
        public void Weapon_WithFireImbueGradeBAndTwoGems_YieldsExactlyThose()
        {
            EquipmentUnitNetworkData record = WeaponRecord(WeaponScalingGrade.B, ImbueElement.Fire,
                Gem(GemType.Mana), Gem(GemType.Fortitude));

            Assert.That(EquipmentEnhancementState.TryFrom(record, _sword, _catalog, out EquipmentEnhancementState state, out string error),
                Is.True, error);

            Assert.That(state.Imbue, Is.EqualTo(ImbueElement.Fire));
            Assert.That(state.WeaponGrade, Is.EqualTo(WeaponScalingGrade.B));
            Assert.That(state.ArmorUpgradeLevel, Is.Zero);
            Assert.That(state.SocketCount, Is.EqualTo(2));
            Assert.That(state.GetGem(0), Is.EqualTo(GemType.Mana));
            Assert.That(state.GetGem(1), Is.EqualTo(GemType.Fortitude));
            Assert.That(state.GetGem(2), Is.EqualTo(GemType.None));
            Assert.That(state.HasEnhancement, Is.True);
        }

        [Test]
        public void Weapon_KeepsSocketOrderAndTheEmptySocketBetweenGems()
        {
            EquipmentUnitNetworkData record = WeaponRecord(WeaponScalingGrade.None, ImbueElement.None,
                Gem(GemType.Mana), default, Gem(GemType.Agility));

            Assert.That(EquipmentEnhancementState.TryFrom(record, _sword, _catalog, out EquipmentEnhancementState state, out string error),
                Is.True, error);

            Assert.That(state.SocketCount, Is.EqualTo(3));
            Assert.That(state.GetGem(0), Is.EqualTo(GemType.Mana));
            Assert.That(state.GetGem(1), Is.EqualTo(GemType.None), "an empty socket stays empty and keeps the order");
            Assert.That(state.GetGem(2), Is.EqualTo(GemType.Agility));
            Assert.That(state.WeaponGrade, Is.EqualTo(WeaponScalingGrade.None));
        }

        [TestCase(GemSocketPieceKind.Helmet, 2, ImbueElement.Ice, GemType.Focus)]
        [TestCase(GemSocketPieceKind.Chest, 3, ImbueElement.Toxic, GemType.Guardian)]
        [TestCase(GemSocketPieceKind.Gloves, 1, ImbueElement.Lightning, GemType.Swiftness)]
        [TestCase(GemSocketPieceKind.Boots, 3, ImbueElement.None, GemType.Energy)]
        public void ArmorPiece_YieldsLevelSocketsAndImbue_WithoutWeaponGrade(
            GemSocketPieceKind kind, int level, ImbueElement imbue, GemType gem)
        {
            EquipmentUnitNetworkData record = PieceRecord(kind, level, imbue, Gem(gem));

            Assert.That(EquipmentEnhancementState.TryFrom(record, DefinitionOf(kind), _catalog,
                out EquipmentEnhancementState state, out string error), Is.True, error);

            Assert.That(state.ArmorUpgradeLevel, Is.EqualTo(level));
            Assert.That(state.Imbue, Is.EqualTo(imbue));
            Assert.That(state.SocketCount, Is.EqualTo(1));
            Assert.That(state.GetGem(0), Is.EqualTo(gem));
            Assert.That(state.WeaponGrade, Is.EqualTo(WeaponScalingGrade.None));
        }

        [Test]
        public void Shield_YieldsSocketsAndImbue_WithoutLevelOrGrade()
        {
            EquipmentUnitNetworkData record = PieceRecord(GemSocketPieceKind.Shield, 0, ImbueElement.Ice,
                Gem(GemType.PhysicalProtection), Gem(GemType.MagicProtection));

            Assert.That(EquipmentEnhancementState.TryFrom(record, _shield, _catalog, out EquipmentEnhancementState state, out string error),
                Is.True, error);

            Assert.That(state.Imbue, Is.EqualTo(ImbueElement.Ice));
            Assert.That(state.SocketCount, Is.EqualTo(2));
            Assert.That(state.GetGem(1), Is.EqualTo(GemType.MagicProtection));
            Assert.That(state.ArmorUpgradeLevel, Is.Zero);
            Assert.That(state.WeaponGrade, Is.EqualTo(WeaponScalingGrade.None));
        }

        [TestCase(GemSocketPieceKind.Weapon)]
        [TestCase(GemSocketPieceKind.Shield)]
        [TestCase(GemSocketPieceKind.Helmet)]
        [TestCase(GemSocketPieceKind.Chest)]
        [TestCase(GemSocketPieceKind.Gloves)]
        [TestCase(GemSocketPieceKind.Boots)]
        public void EmptyRecord_HasNoEnhancement(GemSocketPieceKind kind)
        {
            Assert.That(EquipmentEnhancementState.TryFrom(default, DefinitionOf(kind), _catalog,
                out EquipmentEnhancementState state, out string error), Is.True, error);

            Assert.That(state.HasEnhancement, Is.False);
            Assert.That(state.SocketCount, Is.Zero);
        }

        [Test]
        public void UnlockedButEmptySockets_AreNotAnEnhancement()
        {
            EquipmentUnitNetworkData record = PieceRecord(GemSocketPieceKind.Chest, 0, ImbueElement.None, default, default);

            Assert.That(EquipmentEnhancementState.TryFrom(record, _chest, _catalog, out EquipmentEnhancementState state, out string error),
                Is.True, error);

            Assert.That(state.SocketCount, Is.EqualTo(2));
            Assert.That(state.HasGems, Is.False);
            Assert.That(state.HasEnhancement, Is.False);
        }

        [Test]
        public void UndecodableRecord_ReportsAnErrorAndShowsNothing()
        {
            EquipmentUnitNetworkData reserved = EquipmentUnitNetworkData.FromWords(1 << 15, 0);

            bool decoded = EquipmentEnhancementState.TryFrom(reserved, _helmet, _catalog, out EquipmentEnhancementState state, out string error);

            Assert.That(decoded, Is.False);
            Assert.That(error, Does.Contain("reserved"));
            Assert.That(state.HasEnhancement, Is.False);
        }

        [Test]
        public void TownWeaponInstance_YieldsTheSameStateAsItsRaidRecord()
        {
            ImbueElement imbue = ImbueElement.Lightning;
            WeaponInstanceModifiers modifiers = Modifiers(WeaponScalingGrade.S, imbue, Gem(GemType.Focus), Gem(GemType.Healing));
            var instance = new EquipmentInstance("town-weapon", modifiers);
            EquipmentUnitNetworkData record = WeaponRecord(WeaponScalingGrade.S, imbue, Gem(GemType.Focus), Gem(GemType.Healing));
            Assert.That(EquipmentEnhancementState.TryFrom(record, _sword, _catalog, out EquipmentEnhancementState raid, out string error),
                Is.True, error);

            EquipmentEnhancementState town = EquipmentEnhancementState.From(instance, _catalog);

            AssertSame(raid, town);
            Assert.That(town.WeaponGrade, Is.EqualTo(WeaponScalingGrade.S));
            Assert.That(town.GetGem(1), Is.EqualTo(GemType.Healing));
        }

        [Test]
        public void TownArmorInstance_YieldsTheSameStateAsItsRaidRecord()
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { Gem(GemType.Guardian), default }, out GemSocketSet sockets, out string error),
                Is.True, error);
            var instance = new EquipmentInstance("town-chest", null, 2, sockets, new EquipmentImbue(ImbueElement.Toxic));
            EquipmentUnitNetworkData record = PieceRecord(GemSocketPieceKind.Chest, 2, ImbueElement.Toxic, Gem(GemType.Guardian), default);
            Assert.That(EquipmentEnhancementState.TryFrom(record, _chest, _catalog, out EquipmentEnhancementState raid, out error), Is.True, error);

            EquipmentEnhancementState town = EquipmentEnhancementState.From(instance, _catalog);

            AssertSame(raid, town);
            Assert.That(town.ArmorUpgradeLevel, Is.EqualTo(2));
            Assert.That(town.Imbue, Is.EqualTo(ImbueElement.Toxic));
        }

        [Test]
        public void TownPlainInstance_HasNoEnhancement()
        {
            Assert.That(EquipmentEnhancementState.From(new EquipmentInstance("plain"), _catalog).HasEnhancement, Is.False);
            Assert.That(EquipmentEnhancementState.From(null, _catalog).HasEnhancement, Is.False);
        }

        // ---- helpers ----------------------------------------------------------------------------------------------

        private static void AssertSame(EquipmentEnhancementState expected, EquipmentEnhancementState actual)
        {
            Assert.That(actual.Imbue, Is.EqualTo(expected.Imbue));
            Assert.That(actual.WeaponGrade, Is.EqualTo(expected.WeaponGrade));
            Assert.That(actual.ArmorUpgradeLevel, Is.EqualTo(expected.ArmorUpgradeLevel));
            Assert.That(actual.SocketCount, Is.EqualTo(expected.SocketCount));
            for (int index = 0; index < EquipmentEnhancementState.MaxSockets; index++)
                Assert.That(actual.GetGem(index), Is.EqualTo(expected.GetGem(index)), $"socket {index}");
        }

        private LootDefinition DefinitionOf(GemSocketPieceKind kind) => kind switch
        {
            GemSocketPieceKind.Weapon => _sword,
            GemSocketPieceKind.Shield => _shield,
            GemSocketPieceKind.Helmet => _helmet,
            GemSocketPieceKind.Chest => _chest,
            GemSocketPieceKind.Gloves => _gloves,
            _ => _boots
        };

        private static WeaponGemSocket Gem(GemType type)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, type is GemType.Stability or GemType.Healing or GemType.Recovery ? GemSize.Gem : GemSize.Fragment,
                out GemCatalogEntry entry), Is.True, type.ToString());
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), out WeaponGemSocket socket, out string error), Is.True, error);
            return socket;
        }

        private WeaponInstanceModifiers Modifiers(WeaponScalingGrade grade, ImbueElement imbue, params WeaponGemSocket[] sockets)
        {
            WeaponScalingModifier primary = default;
            if (grade != WeaponScalingGrade.None)
                Assert.That(WeaponScalingModifier.TryCreate(CharacterAttribute.Strength, grade, out primary, out string scalingError), Is.True, scalingError);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, sockets, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, CharacterAttribute.Strength, set, new EquipmentImbue(imbue),
                out WeaponInstanceModifiers modifiers, out error), Is.True, error);
            return modifiers;
        }

        private EquipmentUnitNetworkData WeaponRecord(WeaponScalingGrade grade, ImbueElement imbue, params WeaponGemSocket[] sockets)
        {
            WeaponInstanceModifiers modifiers = Modifiers(grade, imbue, sockets);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, _catalog,
                out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private EquipmentUnitNetworkData PieceRecord(GemSocketPieceKind kind, int level, ImbueElement imbue, params WeaponGemSocket[] sockets)
        {
            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, new EquipmentImbue(imbue), _catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private LootDefinition Piece(string id, LootCategory category, bool withWeapon = false)
        {
            LootDefinition loot = ScriptableObject.CreateInstance<LootDefinition>();
            _created.Add(loot);
            SetField(loot, "_id", id);
            SetField(loot, "_displayName", id);
            SetField(loot, "_category", category);
            if (withWeapon)
            {
                WeaponDefinition weapon = ScriptableObject.CreateInstance<WeaponDefinition>();
                _created.Add(weapon);
                SetField(loot, "_weaponDefinition", weapon);
            }

            _definitions.Add(loot);
            return loot;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }
    }
}
#endif
