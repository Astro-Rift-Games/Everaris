#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-348 S4 and assumptions A2 and A3: a player's resistance to an element is what the equipped imbued pieces of that element
    /// give: Helmet, Armor, Gloves and Boots always, a shield only while its Weapon Set is the active one, a weapon never. The
    /// projection is cached by equipment revision and active set.
    /// </summary>
    public sealed class ElementalResistanceProjectionTests
    {
        private static LootDefinitionCatalog Catalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        private LootDefinition _helmet;
        private LootDefinition _armor;
        private LootDefinition _gloves;
        private LootDefinition _boots;
        private LootDefinition _shield;
        private LootDefinition _weapon;
        private FakeSource _source;
        private EquippedElementalResistanceProjection _projection;

        [SetUp]
        public void SetUp()
        {
            _helmet = EquipmentTestContent.CreateArmorDefinition("test_helmet", LootCategory.Helmet);
            _armor = EquipmentTestContent.CreateArmorDefinition("test_armor", LootCategory.Armor);
            _gloves = EquipmentTestContent.CreateArmorDefinition("test_gloves", LootCategory.Gloves);
            _boots = EquipmentTestContent.CreateArmorDefinition("test_boots", LootCategory.Boots);
            Assert.That(Catalog.TryGet("shield", out _shield), Is.True);
            Assert.That(Catalog.TryGet("arming_sword", out _weapon), Is.True);
            _source = new FakeSource();
            _projection = new EquippedElementalResistanceProjection();
        }

        [TearDown]
        public void TearDown() => EquipmentTestContent.Cleanup();

        private static EquipmentUnitNetworkData PieceRecord(GemSocketPieceKind kind, ImbueElement element)
        {
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, default, 0, new EquipmentImbue(element), Catalog,
                out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        private static EquipmentUnitNetworkData WeaponRecord(ImbueElement element)
        {
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, CharacterAttribute.Strength, default,
                new EquipmentImbue(element), out WeaponInstanceModifiers modifiers, out string error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, Catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private ElementalResistanceSet Project(WeaponSetSlot activeSet, int revision = 1)
        {
            Assert.That(_projection.TryGet(_source, revision, activeSet, out ElementalResistanceSet set, out string error), Is.True, error);
            return set;
        }

        [Test]
        public void WithoutEquipment_ThereIsNoResistance()
        {
            ElementalResistanceSet set = Project(WeaponSetSlot.SetA);

            foreach (ImbueElement element in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
                Assert.That(set.Get(element), Is.Zero, element.ToString());
        }

        [Test]
        public void PlainPieces_GiveNoResistance()
        {
            _source.Equip(EquipmentSlot.Helmet, _helmet, default);
            _source.Equip(EquipmentSlot.Armor, _armor, PieceRecord(GemSocketPieceKind.Chest, ImbueElement.None));
            _source.Equip(EquipmentSlot.WeaponSetAOffHand, _shield, default);

            Assert.That(Project(WeaponSetSlot.SetA).Get(ImbueElement.Fire), Is.Zero);
        }

        [TestCase(ImbueElement.Fire)]
        [TestCase(ImbueElement.Ice)]
        [TestCase(ImbueElement.Lightning)]
        [TestCase(ImbueElement.Toxic)]
        public void AnImbuedArmorPiece_GivesResistanceToItsElementOnly(ImbueElement element)
        {
            _source.Equip(EquipmentSlot.Helmet, _helmet, PieceRecord(GemSocketPieceKind.Helmet, element));

            ElementalResistanceSet set = Project(WeaponSetSlot.SetA);

            foreach (ImbueElement other in new[] { ImbueElement.Fire, ImbueElement.Ice, ImbueElement.Lightning, ImbueElement.Toxic })
                Assert.That(set.Get(other), other == element ? Is.EqualTo(0.15f).Within(0.00001f) : Is.EqualTo(0f), other.ToString());
        }

        // 1 - 0.85^n, written out (S4): each piece takes its 15% of what the previous ones left.
        [TestCase(1, 0.15f)]
        [TestCase(2, 0.2775f)]
        [TestCase(3, 0.385875f)]
        [TestCase(4, 0.47799375f)]
        [TestCase(5, 0.5562946875f)]
        public void OneToFivePieces_OfTheSameElement_CombineMultiplicatively(int pieces, float expected)
        {
            // Four armor pieces and the shield of the active set: five is the most a character can wear.
            var slots = new[] { EquipmentSlot.Helmet, EquipmentSlot.Armor, EquipmentSlot.Gloves, EquipmentSlot.Boots, EquipmentSlot.WeaponSetAOffHand };
            for (int index = 0; index < pieces; index++) EquipImbued(slots[index], ImbueElement.Fire);

            Assert.That(Project(WeaponSetSlot.SetA).Get(ImbueElement.Fire), Is.EqualTo(expected).Within(0.0001f));
        }

        [Test]
        public void MixedElements_EachCountOnlyForItsOwn()
        {
            EquipImbued(EquipmentSlot.Helmet, ImbueElement.Fire);
            EquipImbued(EquipmentSlot.Armor, ImbueElement.Fire);
            EquipImbued(EquipmentSlot.Gloves, ImbueElement.Ice);
            EquipImbued(EquipmentSlot.Boots, ImbueElement.Toxic);
            EquipImbued(EquipmentSlot.WeaponSetAOffHand, ImbueElement.Lightning);

            ElementalResistanceSet set = Project(WeaponSetSlot.SetA);

            Assert.That(set.Get(ImbueElement.Fire), Is.EqualTo(0.2775f).Within(0.0001f), "1 - 0.85 x 0.85");
            Assert.That(set.Get(ImbueElement.Ice), Is.EqualTo(0.15f).Within(0.0001f));
            Assert.That(set.Get(ImbueElement.Toxic), Is.EqualTo(0.15f).Within(0.0001f));
            Assert.That(set.Get(ImbueElement.Lightning), Is.EqualTo(0.15f).Within(0.0001f));
        }

        // ---- the shield counts only in the active Weapon Set (A3) ------------------------------------------------------------------

        [Test]
        public void AShield_CountsWhileItsSetIsActive_AndNotWhileTheOtherSetIs()
        {
            EquipImbued(EquipmentSlot.WeaponSetAOffHand, ImbueElement.Ice);
            EquipImbued(EquipmentSlot.Helmet, ImbueElement.Ice);

            Assert.That(Project(WeaponSetSlot.SetA, 1).Get(ImbueElement.Ice), Is.EqualTo(1f - 0.85f * 0.85f).Within(0.0001f), "Set A is active.");
            Assert.That(Project(WeaponSetSlot.SetB, 2).Get(ImbueElement.Ice), Is.EqualTo(0.15f).Within(0.0001f), "Only the helmet: Set B is active.");
            Assert.That(Project(WeaponSetSlot.None, 3).Get(ImbueElement.Ice), Is.EqualTo(0.15f).Within(0.0001f), "No active set: armor only.");
        }

        [Test]
        public void AShieldInTheOtherSet_BecomesActiveWithTheSwitch()
        {
            EquipImbued(EquipmentSlot.WeaponSetBOffHand, ImbueElement.Toxic);

            Assert.That(Project(WeaponSetSlot.SetA, 1).Get(ImbueElement.Toxic), Is.Zero);
            Assert.That(Project(WeaponSetSlot.SetB, 1).Get(ImbueElement.Toxic), Is.EqualTo(0.15f).Within(0.0001f),
                "The same revision with another active set is another key.");
        }

        [Test]
        public void AShieldInTheMainHand_IsStillTheShieldOfItsActiveSet()
        {
            // A shield is compatible with any hand slot, and the shield defense reads either hand of the active set.
            EquipImbued(EquipmentSlot.WeaponSetAMainHand, ImbueElement.Fire);

            Assert.That(Project(WeaponSetSlot.SetA).Get(ImbueElement.Fire), Is.EqualTo(0.15f).Within(0.0001f));
        }

        // ---- a weapon never gives resistance: its imbuing is damage ---------------------------------------------------------------------

        [Test]
        public void AnImbuedWeaponInTheMainHand_GivesNoResistance()
        {
            _source.Equip(EquipmentSlot.WeaponSetAMainHand, _weapon, WeaponRecord(ImbueElement.Fire));

            Assert.That(Project(WeaponSetSlot.SetA).Get(ImbueElement.Fire), Is.Zero);
        }

        [Test]
        public void AnImbuedOneHandedWeaponInTheOffHand_GivesNoResistance()
        {
            // Only a shield counts in the off hand: a one-handed weapon there is a second weapon, not a defense.
            _source.Equip(EquipmentSlot.WeaponSetAOffHand, _weapon, WeaponRecord(ImbueElement.Fire));

            Assert.That(Project(WeaponSetSlot.SetA).Get(ImbueElement.Fire), Is.Zero);
        }

        // ---- the cache -------------------------------------------------------------------------------------------------------------------

        [Test]
        public void ASteadyState_ReadsTheRecordsOnce_PerRevisionAndActiveSet()
        {
            EquipImbued(EquipmentSlot.Helmet, ImbueElement.Fire);
            Project(WeaponSetSlot.SetA, 7);
            int reads = _source.RecordReads;

            Project(WeaponSetSlot.SetA, 7);
            Project(WeaponSetSlot.SetA, 7);
            Assert.That(_source.RecordReads, Is.EqualTo(reads), "The same revision and set reuse the result.");

            Project(WeaponSetSlot.SetA, 8);
            Assert.That(_source.RecordReads, Is.GreaterThan(reads), "A new equipment revision rebuilds it.");
            reads = _source.RecordReads;

            Project(WeaponSetSlot.SetB, 8);
            Assert.That(_source.RecordReads, Is.GreaterThan(reads), "A new active set rebuilds it.");
        }

        [Test]
        public void ARebuild_SeesTheNewEquipment()
        {
            Assert.That(Project(WeaponSetSlot.SetA, 1).Get(ImbueElement.Fire), Is.Zero);

            EquipImbued(EquipmentSlot.Boots, ImbueElement.Fire);

            Assert.That(Project(WeaponSetSlot.SetA, 1).Get(ImbueElement.Fire), Is.Zero, "The old revision is still cached.");
            Assert.That(Project(WeaponSetSlot.SetA, 2).Get(ImbueElement.Fire), Is.EqualTo(0.15f).Within(0.0001f));
        }

        // ---- a record that cannot be read ------------------------------------------------------------------------------------------------

        [Test]
        public void ARecordWithAnInvalidImbuing_FailsExplicitly_NamesTheSlot_AndIsNeverCached()
        {
            // Bit 28 belongs to the removed imbuing level and stays reserved: a record no storing owner accepts.
            _source.Equip(EquipmentSlot.Gloves, _gloves, EquipmentUnitNetworkData.FromWords(0, 5 << 26));

            Assert.That(_projection.TryGet(_source, 1, WeaponSetSlot.SetA, out ElementalResistanceSet set, out string error), Is.False);
            Assert.That(error, Does.Contain("Gloves"));
            Assert.That(set.Get(ImbueElement.Fire), Is.Zero);

            int reads = _source.RecordReads;
            Assert.That(_projection.TryGet(_source, 1, WeaponSetSlot.SetA, out _, out _), Is.False, "A failure is not mistaken for no resistance.");
            Assert.That(_source.RecordReads, Is.GreaterThan(reads), "It is read again, not served from the cache.");
        }

        [Test]
        public void AnInvalidRecordOfAnInactiveShield_IsNotRead()
        {
            _source.Equip(EquipmentSlot.WeaponSetBOffHand, _shield, EquipmentUnitNetworkData.FromWords(0, 5 << 26));

            Assert.That(_projection.TryGet(_source, 1, WeaponSetSlot.SetA, out _, out string error), Is.True, error);
        }

        // ---- helpers ------------------------------------------------------------------------------------------------------------------------

        private void EquipImbued(EquipmentSlot slot, ImbueElement element)
        {
            switch (slot)
            {
                case EquipmentSlot.Helmet: _source.Equip(slot, _helmet, PieceRecord(GemSocketPieceKind.Helmet, element)); break;
                case EquipmentSlot.Armor: _source.Equip(slot, _armor, PieceRecord(GemSocketPieceKind.Chest, element)); break;
                case EquipmentSlot.Gloves: _source.Equip(slot, _gloves, PieceRecord(GemSocketPieceKind.Gloves, element)); break;
                case EquipmentSlot.Boots: _source.Equip(slot, _boots, PieceRecord(GemSocketPieceKind.Boots, element)); break;
                default: _source.Equip(slot, _shield, PieceRecord(GemSocketPieceKind.Shield, element)); break;
            }
        }

        private sealed class FakeSource : IEquippedUnitSource
        {
            private readonly Dictionary<EquipmentSlot, LootDefinition> _definitions = new();
            private readonly Dictionary<EquipmentSlot, EquipmentUnitNetworkData> _records = new();

            public int RecordReads { get; private set; }

            public void Equip(EquipmentSlot slot, LootDefinition definition, EquipmentUnitNetworkData record)
            {
                _definitions[slot] = definition;
                _records[slot] = record;
            }

            public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition) =>
                _definitions.TryGetValue(slot, out definition);

            public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record)
            {
                RecordReads++;
                _records.TryGetValue(slot, out record);
                return EquipmentSlotRules.IsEquipmentSlot(slot);
            }
        }
    }
}
#endif
