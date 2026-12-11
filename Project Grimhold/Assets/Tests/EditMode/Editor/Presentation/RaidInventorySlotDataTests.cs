using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    public sealed class RaidInventorySlotDataTests
    {
        private Texture2D _texture;
        private Sprite _sprite;
        private LootDefinition _definition;

        [SetUp]
        public void SetUp()
        {
            _texture = new Texture2D(8, 8);
            _sprite = Sprite.Create(_texture, new Rect(0, 0, 8, 8), Vector2.zero);
            _definition = ScriptableObject.CreateInstance<LootDefinition>();
            SetField("_id", "coin");
            SetField("_displayName", "Coin");
            SetField("_icon", _sprite);
        }

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
            Object.DestroyImmediate(_definition);
            Object.DestroyImmediate(_sprite);
            Object.DestroyImmediate(_texture);
        }

        [Test]
        public void Create_ResolvedDefinitionUsesConfiguredMetadata()
        {
            RaidInventorySlotData data = RaidInventorySlotData.Create(
                new LootEntry(new LootId("coin"), 3),
                _definition,
                null);

            Assert.That(data.IsOccupied, Is.True);
            Assert.That(data.DisplayName, Is.EqualTo("Coin"));
            Assert.That(data.Icon, Is.SameAs(_sprite));
            Assert.That(data.Amount, Is.EqualTo(3));
            Assert.That(data.UsesFallback, Is.False);
            Assert.That(data.Tooltip.Title, Is.EqualTo("Coin"));
            Assert.That(
                data.Tooltip.Status,
                Is.EqualTo(EquipmentTooltipPresentationStatus.NoEquipmentStatistics));
        }

        [Test]
        public void Create_NullIconUsesPlaceholder()
        {
            SetField("_icon", null);

            RaidInventorySlotData data = RaidInventorySlotData.Create(
                new LootEntry(new LootId("coin"), 2),
                _definition,
                _sprite);

            Assert.That(data.Icon, Is.SameAs(_sprite));
            Assert.That(data.DisplayName, Is.EqualTo("Coin"));
            Assert.That(data.UsesFallback, Is.True);
        }

        [Test]
        public void Create_UnresolvedDefinitionDegradesOnlyThatSlot()
        {
            RaidInventorySlotData data = RaidInventorySlotData.Create(
                new LootEntry(new LootId("unknown_loot"), 7),
                null,
                _sprite);

            Assert.That(data.IsOccupied, Is.True);
            Assert.That(data.Icon, Is.SameAs(_sprite));
            Assert.That(data.DisplayName, Is.EqualTo("unknown_loot"));
            Assert.That(data.Amount, Is.EqualTo(7));
            Assert.That(data.UsesFallback, Is.True);
            Assert.That(data.Tooltip.CanShow, Is.False);
            Assert.That(RaidInventorySlotData.Empty.IsOccupied, Is.False);
        }

        [Test]
        public void InventorySlot_CopiesSelectedQuantityOriginAddressAndRevisionThroughRename()
        {
            Assert.That(RaidParticipantId.TryCreate(2, out RaidParticipantId participant), Is.True);
            Assert.That(RaidLootOrigin.TryCreatePlayer(participant, out RaidLootOrigin origin), Is.True);
            RaidInventorySlotData data = RaidInventorySlotData.CreateInventorySlot(
                new LootEntry(new LootId("coin"), 3), _definition, _sprite, 7, 19, origin);
            RaidInventorySlotData renamed = data.WithDisplayName("Selected stack");

            foreach (RaidInventorySlotData candidate in new[] { data, renamed })
            {
                Assert.That(candidate.IsOccupied, Is.True);
                Assert.That(candidate.LootId, Is.EqualTo(new LootId("coin")));
                Assert.That(candidate.Amount, Is.EqualTo(3));
                Assert.That(candidate.SourceInventorySlotIndex, Is.EqualTo(7));
                Assert.That(candidate.ExpectedInventoryRevision, Is.EqualTo(19));
                Assert.That(candidate.Origin, Is.EqualTo(origin));
                Assert.That(candidate.Icon, Is.SameAs(_sprite));
            }
            Assert.That(renamed.DisplayName, Is.EqualTo("Selected stack"));
            Assert.That(data.DisplayName, Is.EqualTo("Coin"));
        }

        [Test]
        public void Create_SingleUnitOfAnUnstackableDefinition_ShowsNoAmount()
        {
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(new LootId("coin"), 1), _definition, null);

            Assert.That(_definition.StackMax, Is.EqualTo(1));
            Assert.That(data.Amount, Is.EqualTo(1), "the quantity itself is unchanged");
            Assert.That(data.ShowsAmount, Is.False, "an item that cannot stack has no count to show");
        }

        [Test]
        public void Create_StackableDefinition_ShowsItsAmount_AlsoForOneUnit()
        {
            SetField("_stackMax", 20);

            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(new LootId("coin"), 1), _definition, null);

            Assert.That(data.ShowsAmount, Is.True);
        }

        [Test]
        public void Create_UnstackableDefinitionHoldingMoreThanOne_StillShowsItsAmount()
        {
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(new LootId("coin"), 3), _definition, null);

            Assert.That(data.ShowsAmount, Is.True, "a real count above one is never hidden");
        }

        [Test]
        public void Create_UnresolvedDefinition_ShowsItsAmount()
        {
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(new LootId("missing"), 1), null, _sprite);

            Assert.That(data.ShowsAmount, Is.True, "stackability is unknown without a definition");
        }

        [Test]
        public void EmptyData_ShowsNoAmount()
        {
            Assert.That(RaidInventorySlotData.Empty.ShowsAmount, Is.False);
            Assert.That(RaidInventorySlotData.EmptyInventorySlot(3, 5).ShowsAmount, Is.False);
        }

        [Test]
        public void InventorySlotAndContainerUnit_KeepTheAmountVisibilityThroughRename()
        {
            Assert.That(RaidParticipantId.TryCreate(2, out RaidParticipantId participant), Is.True);
            Assert.That(RaidLootOrigin.TryCreatePlayer(participant, out RaidLootOrigin origin), Is.True);

            RaidInventorySlotData single = RaidInventorySlotData.CreateInventorySlot(
                new LootEntry(new LootId("coin"), 1), _definition, _sprite, 7, 19, origin);
            RaidInventorySlotData unit = RaidInventorySlotData.CreateContainerUnit(_definition, _sprite, 0, default, null, null);
            Assert.That(single.IsOccupied && unit.IsOccupied, Is.True);
            Assert.That(single.ShowsAmount, Is.False);
            Assert.That(single.WithDisplayName("Renamed").ShowsAmount, Is.False);
            Assert.That(unit.ShowsAmount, Is.False);

            SetField("_stackMax", 20);
            RaidInventorySlotData stack = RaidInventorySlotData.CreateInventorySlot(
                new LootEntry(new LootId("coin"), 1), _definition, _sprite, 7, 19, origin);
            Assert.That(stack.ShowsAmount, Is.True);
            Assert.That(stack.WithDisplayName("Renamed").ShowsAmount, Is.True);
        }

        [TestCase(0)]
        [TestCase(19)]
        [TestCase(int.MinValue)]
        public void InventoryHole_RetainsItsPhysicalAddressAndRevisionWithoutInventingAnOrigin(int revision)
        {
            RaidInventorySlotData hole = RaidInventorySlotData.EmptyInventorySlot(29, revision);
            Assert.That(hole.IsOccupied, Is.False);
            Assert.That(hole.LootId.IsValid, Is.False);
            Assert.That(hole.Amount, Is.Zero);
            Assert.That(hole.SourceInventorySlotIndex, Is.EqualTo(29));
            Assert.That(hole.ExpectedInventoryRevision, Is.EqualTo(revision));
            Assert.That(hole.Origin, Is.Null);
        }

        [TestCase(-1, 19)]
        [TestCase(30, 19)]
        [TestCase(0, -1)]
        public void InventorySlot_InvalidAddressMetadataCannotBecomeAnActionableLegacySlot(int index, int revision)
        {
            RaidInventorySlotData data = RaidInventorySlotData.CreateInventorySlot(
                new LootEntry(new LootId("coin"), 3), _definition, _sprite, index, revision, RaidLootOrigin.Dungeon);
            Assert.That(data.IsOccupied, Is.False);
        }

        [Test]
        public void LegacyAndDefaultData_ContextAndDragRemainExplicitlyUnaddressed()
        {
            var entry = new LootEntry(new LootId("coin"), 3);
            RaidInventorySlotData legacy = RaidInventorySlotData.Create(entry, _definition, _sprite);
            foreach (RaidInventorySlotData data in new[] { legacy, legacy.WithDisplayName("Town"),
                RaidInventorySlotData.Empty, default(RaidInventorySlotData) })
            {
                Assert.That(data.SourceInventorySlotIndex, Is.EqualTo(-1));
                Assert.That(data.ExpectedInventoryRevision, Is.EqualTo(-1));
                Assert.That(data.Origin, Is.Null);
            }
            foreach (LootContextActionContext context in new[] { new LootContextActionContext(entry, _definition),
                default(LootContextActionContext) })
            {
                Assert.That(context.SourceInventorySlotIndex, Is.EqualTo(-1));
                Assert.That(context.ExpectedInventoryRevision, Is.EqualTo(-1));
            }
            foreach (DragPayload payload in new[] { DragPayload.Create(legacy, DragSlotLocation.Inventory, EquipmentSlot.None),
                new DragPayload(entry.LootId, DragSlotLocation.Container, EquipmentSlot.None, _sprite, 3,
                    LootCategory.Material, WeaponHandedness.OneHanded), DragPayload.Empty, default(DragPayload) })
            {
                Assert.That(payload.SourceInventorySlotIndex, Is.EqualTo(-1));
                Assert.That(payload.ExpectedInventoryRevision, Is.EqualTo(-1));
            }
        }

        [Test]
        public void AddressedContextAndDrag_PreserveCapturedMetadataInsteadOfAggregateIdentityOnly()
        {
            var entry = new LootEntry(new LootId("coin"), 3);
            var context = new LootContextActionContext(entry, _definition, 7, 19);
            RaidInventorySlotData data = RaidInventorySlotData.CreateInventorySlot(
                entry, _definition, _sprite, 7, 19, RaidLootOrigin.Dungeon);
            DragPayload payload = DragPayload.Create(data, DragSlotLocation.Inventory, EquipmentSlot.None);
            Assert.That(context.IsValid, Is.True);
            Assert.That(context.Entry, Is.EqualTo(entry));
            Assert.That(context.SourceInventorySlotIndex, Is.EqualTo(7));
            Assert.That(context.ExpectedInventoryRevision, Is.EqualTo(19));
            Assert.That(payload.IsValid, Is.True);
            Assert.That(payload.SourceInventorySlotIndex, Is.EqualTo(7));
            Assert.That(payload.ExpectedInventoryRevision, Is.EqualTo(19));
            Assert.That(payload.Amount, Is.EqualTo(3));
            Assert.That(payload.LootId, Is.EqualTo(entry.LootId));
        }

        // Gem audit P1 (S4 wiring): the slot data of a loose gem carries its effect lines into the tooltip.
        [Test]
        public void Create_TownPerfectGem_ShowsItsPrimaryAndSecondaryEffect()
        {
            LootDefinition perfect = CreateGem(GemType.Swiftness, GemSize.Perfect);
            Assert.That(GemInstance.TryCreate("0123456789abcdef01234567", GemOrigin.Town, GemType.Energy,
                out GemInstance identity, out string error), Is.True, error);

            RaidInventorySlotData data = RaidInventorySlotData.Create(
                new LootEntry(perfect.LootId, 1), perfect, _sprite, null, null, null, GemEffectTable.Default, identity);

            Assert.That(data.Tooltip.Details.Properties, Is.EqualTo(new[]
            {
                new EquipmentTooltipProperty("Categoría", "Ofensiva"),
                new EquipmentTooltipProperty("Efecto", "+10% velocidad de ataque (máx. 40% en total)"),
                new EquipmentTooltipProperty("Efecto secundario", "Energía")
            }));
        }

        [Test]
        public void Create_LooseGemWithoutIdentity_ShowsItsPrimaryEffectOnly()
        {
            LootDefinition perfect = CreateGem(GemType.Mana, GemSize.Perfect);

            RaidInventorySlotData data = RaidInventorySlotData.Create(
                new LootEntry(perfect.LootId, 1), perfect, _sprite, gemEffects: GemEffectTable.Default);

            Assert.That(data.Tooltip.Details.Properties, Is.EqualTo(new[]
            {
                new EquipmentTooltipProperty("Categoría", "Utilidad"),
                new EquipmentTooltipProperty("Efecto", "+60 Maná")
            }));
        }

        [Test]
        public void CreateInventorySlot_RaidLooseGem_ShowsItsPrimaryEffect_AndKeepsItsAddress()
        {
            LootDefinition fragment = CreateGem(GemType.Fortitude, GemSize.Fragment);

            RaidInventorySlotData data = RaidInventorySlotData.CreateInventorySlot(
                new LootEntry(fragment.LootId, 2), fragment, _sprite, 4, 9, RaidLootOrigin.Dungeon,
                gemEffects: GemEffectTable.Default);

            Assert.That(data.SourceInventorySlotIndex, Is.EqualTo(4));
            Assert.That(data.Amount, Is.EqualTo(2));
            Assert.That(data.Tooltip.Details.Properties, Is.EqualTo(new[]
            {
                new EquipmentTooltipProperty("Categoría", "Defensiva"),
                new EquipmentTooltipProperty("Efecto", "+10 HP")
            }));
        }

        [Test]
        public void Create_LooseGemWithoutATable_ShowsNoEffectLine()
        {
            LootDefinition fragment = CreateGem(GemType.Fortitude, GemSize.Fragment);

            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(fragment.LootId, 1), fragment, _sprite);

            Assert.That(data.Tooltip.Details.Properties, Is.EqualTo(new[] { new EquipmentTooltipProperty("Categoría", "Defensiva") }));
        }

        [Test]
        public void Create_EquipmentWithAnInstalledGem_KeepsItsGemLines_AndIgnoresALooseGemIdentity()
        {
            LootDefinition mana = CreateGem(GemType.Mana, GemSize.Perfect);
            LootDefinition armor = ScriptableObject.CreateInstance<LootDefinition>();
            _created.Add(armor);
            SetField(armor, "_id", "armor");
            SetField(armor, "_displayName", "Armor");
            SetField(armor, "_category", LootCategory.Armor);
            ArmorDefinition armorDefinition = ScriptableObject.CreateInstance<ArmorDefinition>();
            _created.Add(armorDefinition);
            SetField(armorDefinition, "_physicalDefense", 16);
            SetField(armorDefinition, "_magicalDefense", 4);
            SetField(armorDefinition, "_maximumResourceModifier", new MaximumResourceModifier(MaximumResourceType.Health, 5));
            SetField(armor, "_armorDefinition", armorDefinition);
            LootDefinitionCatalog catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(catalog);
            SetField(catalog, "_definitions", new System.Collections.Generic.List<LootDefinition> { armor, mana });
            Assert.That(WeaponGemSocket.TryCreateOccupied(mana.LootId, out WeaponGemSocket socket, out string error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { socket, default }, out GemSocketSet sockets, out error), Is.True, error);
            var piece = new EquipmentInstance(null, null, 0, sockets);
            Assert.That(GemInstance.TryCreate("0123456789abcdef01234567", GemOrigin.Town, GemType.Energy,
                out GemInstance identity, out error), Is.True, error);
            var attributes = (CharacterAttributeState?)null;

            RaidInventorySlotData without = RaidInventorySlotData.Create(new LootEntry(armor.LootId, 1), armor, _sprite,
                piece, attributes, catalog, GemEffectTable.Default);
            RaidInventorySlotData with = RaidInventorySlotData.Create(new LootEntry(armor.LootId, 1), armor, _sprite,
                piece, attributes, catalog, GemEffectTable.Default, identity);

            Assert.That(without.Tooltip.Body, Does.Contain("Gema Perfecta de Maná: +60 Maná"));
            Assert.That(with.Tooltip.Body, Is.EqualTo(without.Tooltip.Body));
            Assert.That(with.Tooltip.Body, Does.Not.Contain("Efecto secundario"));
        }

        private readonly System.Collections.Generic.List<Object> _created = new();

        private LootDefinition CreateGem(GemType type, GemSize size)
        {
            LootDefinition loot = Tests.EditMode.Equipment.GemTestFactory.CreateLoot(type, size, out GemDefinition gem);
            _created.Add(gem);
            _created.Add(loot);
            return loot;
        }

        private static void SetField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            field.SetValue(target, value);
        }

        private void SetField(string fieldName, object value)
        {
            FieldInfo field = typeof(LootDefinition).GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(_definition, value);
        }
    }
}
