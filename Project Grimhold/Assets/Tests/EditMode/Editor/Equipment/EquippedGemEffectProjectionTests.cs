#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-345 T2 (S2 Fortaleza/Energía/Maná, S3, S4): the gem totals of what a player has equipped, decoded from the
    /// replicated unit records, restricted to the active Weapon Set and cached by equipment revision and active set.
    /// </summary>
    public sealed class EquippedGemEffectProjectionTests
    {
        private const float Tolerance = 1e-5f;

        private readonly List<Object> _created = new();
        private readonly List<LootDefinition> _definitions = new();
        private LootDefinitionCatalog _catalog;
        private LootDefinition _helmet, _chest, _gloves, _boots, _sword, _otherSword, _shield, _necklace;
        private FakeSource _source;
        private EquippedGemEffectProjection _projection;

        [SetUp]
        public void SetUp()
        {
            _helmet = Piece("PIECE_HELMET", LootCategory.Helmet);
            _chest = Piece("PIECE_CHEST", LootCategory.Armor);
            _gloves = Piece("PIECE_GLOVES", LootCategory.Gloves);
            _boots = Piece("PIECE_BOOTS", LootCategory.Boots);
            _sword = Piece("PIECE_SWORD", LootCategory.Weapon, withWeapon: true);
            _otherSword = Piece("PIECE_SWORD_B", LootCategory.Weapon, withWeapon: true);
            _shield = Piece("PIECE_SHIELD", LootCategory.Shield);
            _necklace = Piece("PIECE_NECKLACE", LootCategory.Necklace);
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                if (entry.Type != GemType.Fortitude && entry.Type != GemType.Energy && entry.Type != GemType.Mana &&
                    entry.Type != GemType.Swiftness) continue;
                LootDefinition loot = GemTestFactory.CreateLoot(entry.Type, entry.Size, out GemDefinition gem);
                _created.Add(loot);
                _created.Add(gem);
                _definitions.Add(loot);
            }

            _catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(_catalog);
            SetField(_catalog, "_definitions", _definitions);
            _source = new FakeSource();
            _projection = new EquippedGemEffectProjection(GemEffectTable.Default);
        }

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
            _definitions.Clear();
        }

        [Test]
        public void NothingEquipped_HasNoGemEffect()
        {
            Assert.That(Project(1, WeaponSetSlot.None), Is.EqualTo(GemEffectTotals.None));
        }

        [Test]
        public void EquippedPiecesWithoutGems_HaveNoGemEffect()
        {
            _source.Equip(EquipmentSlot.Helmet, _helmet, default);
            _source.Equip(EquipmentSlot.WeaponSetAMainHand, _sword, default);

            Assert.That(Project(1, WeaponSetSlot.SetA), Is.EqualTo(GemEffectTotals.None));
        }

        [Test]
        public void ArmorGems_AlwaysCount_AndSumAcrossPieces()
        {
            _source.Equip(EquipmentSlot.Helmet, _helmet, Record(GemSocketPieceKind.Helmet, Gem(GemType.Fortitude, GemSize.Perfect)));
            _source.Equip(EquipmentSlot.Armor, _chest, Record(GemSocketPieceKind.Chest,
                Gem(GemType.Fortitude, GemSize.Fragment), Gem(GemType.Energy, GemSize.Gem), Gem(GemType.Mana, GemSize.Shard)));
            _source.Equip(EquipmentSlot.Gloves, _gloves, Record(GemSocketPieceKind.Gloves,
                Gem(GemType.Energy, GemSize.Fragment), Gem(GemType.Mana, GemSize.Perfect)));

            foreach (WeaponSetSlot set in new[] { WeaponSetSlot.None, WeaponSetSlot.SetA, WeaponSetSlot.SetB })
            {
                GemEffectTotals totals = Project(1, set);

                Assert.That(totals.MaxHealthBonus, Is.EqualTo(40f).Within(Tolerance), $"Fortaleza, set {set}");
                Assert.That(totals.MaxStaminaBonus, Is.EqualTo(35f).Within(Tolerance), $"Energía, set {set}");
                Assert.That(totals.MaxManaBonus, Is.EqualTo(96f).Within(Tolerance), $"Maná, set {set}");
            }
        }

        // US-95 K6: the necklace is always active while equipped, whatever the Weapon Set, and its gem leaves with it.
        [Test]
        public void NecklaceGem_CountsWithEitherSetOrNone_AndIsGoneOnceTheNecklaceIsUnequipped()
        {
            _source.Equip(EquipmentSlot.Necklace, _necklace, Record(GemSocketPieceKind.Necklace, Gem(GemType.Fortitude, GemSize.Perfect)));
            _source.Equip(EquipmentSlot.WeaponSetAMainHand, _sword, WeaponRecord(Gem(GemType.Mana, GemSize.Perfect)));
            _source.Equip(EquipmentSlot.WeaponSetBMainHand, _otherSword, default);

            foreach (WeaponSetSlot set in new[] { WeaponSetSlot.None, WeaponSetSlot.SetA, WeaponSetSlot.SetB })
                Assert.That(Project(1, set).MaxHealthBonus, Is.EqualTo(30f).Within(Tolerance), $"Fortaleza of the necklace, set {set}");

            _source.Unequip(EquipmentSlot.Necklace);
            Assert.That(Project(2, WeaponSetSlot.SetA).MaxHealthBonus, Is.Zero);
            Assert.That(Project(2, WeaponSetSlot.SetB).MaxHealthBonus, Is.Zero);
        }

        [Test]
        public void AnUndecodableNecklaceRecord_IsReportedWithItsSlot()
        {
            _source.Equip(EquipmentSlot.Necklace, _necklace, EquipmentUnitNetworkData.FromWords(1 << 15, 0));

            bool resolved = _projection.TryGet(_source, _catalog, 1, WeaponSetSlot.None, out _, out string error);

            Assert.That(resolved, Is.False);
            Assert.That(error, Does.Contain("Necklace"));
        }

        [Test]
        public void WeaponAndShieldGems_CountOnlyForTheActiveSet()
        {
            _source.Equip(EquipmentSlot.WeaponSetAMainHand, _sword, WeaponRecord(Gem(GemType.Fortitude, GemSize.Perfect)));
            _source.Equip(EquipmentSlot.WeaponSetAOffHand, _shield, Record(GemSocketPieceKind.Shield, Gem(GemType.Energy, GemSize.Gem)));
            _source.Equip(EquipmentSlot.WeaponSetBMainHand, _otherSword, WeaponRecord(Gem(GemType.Mana, GemSize.Perfect)));

            GemEffectTotals setA = Project(1, WeaponSetSlot.SetA);
            GemEffectTotals setB = Project(1, WeaponSetSlot.SetB);
            GemEffectTotals none = Project(1, WeaponSetSlot.None);

            Assert.That(setA.MaxHealthBonus, Is.EqualTo(30f).Within(Tolerance));
            Assert.That(setA.MaxStaminaBonus, Is.EqualTo(25f).Within(Tolerance));
            Assert.That(setA.MaxManaBonus, Is.Zero);
            Assert.That(setB.MaxHealthBonus, Is.Zero);
            Assert.That(setB.MaxStaminaBonus, Is.Zero);
            Assert.That(setB.MaxManaBonus, Is.EqualTo(60f).Within(Tolerance));
            Assert.That(none, Is.EqualTo(GemEffectTotals.None), "Without an active set no weapon or shield socket applies.");
        }

        [Test]
        public void ChangingTheActiveSet_RecomputesEvenWithTheSameRevision()
        {
            _source.Equip(EquipmentSlot.WeaponSetAMainHand, _sword, WeaponRecord(Gem(GemType.Fortitude, GemSize.Perfect)));
            _source.Equip(EquipmentSlot.WeaponSetBMainHand, _otherSword, WeaponRecord(Gem(GemType.Mana, GemSize.Perfect)));

            Assert.That(Project(7, WeaponSetSlot.SetA).MaxHealthBonus, Is.EqualTo(30f).Within(Tolerance));
            GemEffectTotals switched = Project(7, WeaponSetSlot.SetB);

            Assert.That(switched.MaxHealthBonus, Is.Zero, "Leaving the set removes its gem effect.");
            Assert.That(switched.MaxManaBonus, Is.EqualTo(60f).Within(Tolerance));
        }

        [Test]
        public void Unequipping_RemovesTheEffect_WhenTheRevisionAdvances()
        {
            _source.Equip(EquipmentSlot.Armor, _chest, Record(GemSocketPieceKind.Chest, Gem(GemType.Fortitude, GemSize.Gem)));
            Assert.That(Project(1, WeaponSetSlot.None).MaxHealthBonus, Is.EqualTo(25f).Within(Tolerance));

            _source.Unequip(EquipmentSlot.Armor);

            Assert.That(Project(2, WeaponSetSlot.None), Is.EqualTo(GemEffectTotals.None));
        }

        [Test]
        public void SameRevisionAndSet_ReusesTheCachedTotals_WithoutReadingTheSlotsAgain()
        {
            _source.Equip(EquipmentSlot.Armor, _chest, Record(GemSocketPieceKind.Chest, Gem(GemType.Mana, GemSize.Gem)));
            GemEffectTotals first = Project(3, WeaponSetSlot.SetA);
            int reads = _source.Reads;
            Assert.That(reads, Is.GreaterThan(0));

            GemEffectTotals second = Project(3, WeaponSetSlot.SetA);

            Assert.That(second, Is.EqualTo(first));
            Assert.That(_source.Reads, Is.EqualTo(reads), "A cache hit must not touch the replicated slots.");

            Project(4, WeaponSetSlot.SetA);
            Assert.That(_source.Reads, Is.GreaterThan(reads), "A new revision recomputes.");
        }

        [Test]
        public void ADifferentCatalog_InvalidatesTheCache()
        {
            _source.Equip(EquipmentSlot.Armor, _chest, Record(GemSocketPieceKind.Chest, Gem(GemType.Fortitude, GemSize.Gem)));
            Assert.That(Project(1, WeaponSetSlot.None).MaxHealthBonus, Is.EqualTo(25f).Within(Tolerance));
            LootDefinitionCatalog empty = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(empty);
            SetField(empty, "_definitions", new List<LootDefinition>());

            bool resolved = _projection.TryGet(_source, empty, 1, WeaponSetSlot.None, out GemEffectTotals totals, out string error);

            Assert.That(resolved, Is.False, "The totals cached for another catalog must not answer for this one.");
            Assert.That(totals, Is.EqualTo(GemEffectTotals.None));
            Assert.That(error, Does.Contain("Armor"), "The record cannot be decoded against a catalog that lacks its gem.");
        }

        [Test]
        public void TheValuesComeFromTheConfiguredTable_NotFromLiterals()
        {
            var values = new List<GemEffectValue>(GemEffectTable.Default.Values);
            int index = values.FindIndex(v => v.Type == GemType.Fortitude && v.Size == GemSize.Perfect);
            values[index] = new GemEffectValue(GemType.Fortitude, GemSize.Perfect, 77f);
            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out GemEffectTable tuned, out string error), Is.True, error);
            _projection = new EquippedGemEffectProjection(tuned);
            _source.Equip(EquipmentSlot.Helmet, _helmet, Record(GemSocketPieceKind.Helmet, Gem(GemType.Fortitude, GemSize.Perfect)));

            Assert.That(Project(1, WeaponSetSlot.None).MaxHealthBonus, Is.EqualTo(77f).Within(Tolerance));
        }

        [Test]
        public void ASocketedGemOfAnotherType_AddsNoResourceMaximum()
        {
            _source.Equip(EquipmentSlot.Armor, _chest, Record(GemSocketPieceKind.Chest, Gem(GemType.Swiftness, GemSize.Perfect)));

            GemEffectTotals totals = Project(1, WeaponSetSlot.None);

            Assert.That(totals.MaxHealthBonus, Is.Zero);
            Assert.That(totals.MaxStaminaBonus, Is.Zero);
            Assert.That(totals.MaxManaBonus, Is.Zero);
            Assert.That(totals.AttackSpeedBonus, Is.EqualTo(0.10f).Within(Tolerance), "Exposed for the attack interval unit.");
        }

        [Test]
        public void AnUndecodableRecord_IsReportedWithItsSlot_AndNeverCachedAsZero()
        {
            _source.Equip(EquipmentSlot.Helmet, _helmet, EquipmentUnitNetworkData.FromWords(1 << 15, 0));

            bool resolved = _projection.TryGet(_source, _catalog, 1, WeaponSetSlot.None, out GemEffectTotals totals, out string error);

            Assert.That(resolved, Is.False);
            Assert.That(totals, Is.EqualTo(GemEffectTotals.None));
            Assert.That(error, Does.Contain("Helmet").And.Contain("reserved"));

            _source.Equip(EquipmentSlot.Helmet, _helmet, Record(GemSocketPieceKind.Helmet, Gem(GemType.Fortitude, GemSize.Fragment)));
            Assert.That(Project(1, WeaponSetSlot.None).MaxHealthBonus, Is.EqualTo(10f).Within(Tolerance),
                "The failure must not be cached for the same revision.");
        }

        // ---- helpers ----------------------------------------------------------------------------------------------

        private GemEffectTotals Project(int revision, WeaponSetSlot set)
        {
            Assert.That(_projection.TryGet(_source, _catalog, revision, set, out GemEffectTotals totals, out string error), Is.True, error);
            return totals;
        }

        private WeaponGemSocket Gem(GemType type, GemSize size)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, size, out GemCatalogEntry entry), Is.True);
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), out WeaponGemSocket socket, out string error), Is.True, error);
            return socket;
        }

        private EquipmentUnitNetworkData Record(GemSocketPieceKind kind, params WeaponGemSocket[] sockets)
        {
            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, 0, _catalog, out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private EquipmentUnitNetworkData WeaponRecord(params WeaponGemSocket[] sockets)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, sockets, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, set,
                out WeaponInstanceModifiers modifiers, out error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, _catalog,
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

        private sealed class FakeSource : IEquippedUnitSource
        {
            private readonly Dictionary<EquipmentSlot, (LootDefinition Definition, EquipmentUnitNetworkData Record)> _slots = new();

            public int Reads { get; private set; }

            public void Equip(EquipmentSlot slot, LootDefinition definition, EquipmentUnitNetworkData record) =>
                _slots[slot] = (definition, record);

            public void Unequip(EquipmentSlot slot) => _slots.Remove(slot);

            public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition)
            {
                Reads++;
                bool found = _slots.TryGetValue(slot, out var entry);
                definition = found ? entry.Definition : null;
                return found;
            }

            public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record)
            {
                Reads++;
                record = _slots.TryGetValue(slot, out var entry) ? entry.Record : default;
                return EquipmentSlotRules.IsEquipmentSlot(slot);
            }
        }
    }
}
#endif
