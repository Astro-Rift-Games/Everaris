#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    public sealed class EquipmentTooltipPresentationBuilderTests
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
        public void StashPresenter_ConfirmedInstancesReachStashLoadoutAndPreparedEquipment()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            SetPrivateField(loot, "_id", "sword");
            LootDefinition gem = CreateGemLoot("GEM_FORTITUDE_FRAGMENT", "Ruby");
            LootDefinitionCatalog catalog = CreateCatalog(loot, gem);
            var modifiers = CreateInstance(CharacterAttribute.Strength, WeaponScalingGrade.S,
                CharacterAttribute.Strength, WeaponScalingGrade.None, 1, CreateGemSocket("GEM_FORTITUDE_FRAGMENT"), default);
            var instance = new EquipmentInstance("0123456789abcdef01234567", modifiers);
            var profile = new ProfileId("11111111111111111111111111111111");
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(profile, catalog), Is.True);
            LocalProfileSnapshot snapshot = repository.Snapshot.Clone();
            snapshot.InventorySchemaVersion = 3;
            snapshot.CharacterAttributes = CreateAttributes(20, 0);
            snapshot.Stash.Add(new StashItem(loot.LootId, 1, 2,
                new EquipmentInstance("0123456789abcdef01234568", modifiers)));
            snapshot.Loadout.Add(new StashItem(loot.LootId, 1, 7,
                new EquipmentInstance("0123456789abcdef01234569", modifiers)));
            snapshot.PreparedEquipment = new PreparedEquipmentLoadout(loot.LootId, default, mainAInstance: instance);
            Assert.That(repository.TrySave(snapshot, out _), Is.True);
            var store = new LocalProfileStore(repository, profile, catalog);
            var contextObject = new GameObject("Stash instance test context");
            var context = contextObject.AddComponent<ApplicationStashContext>();
            var stash = contextObject.AddComponent<InMemoryPlayerStashService>();
            stash.Initialize(store);
            var loadout = contextObject.AddComponent<InMemoryPlayerLoadoutService>();
            loadout.Initialize(store);
            context.Initialize(store, stash, loadout, null, null);
            var parent = new GameObject("Stash instance test");
            parent.SetActive(false);
            LocalProfileProvider.SetRemoteCharacterId(profile);
            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/UI/StashInventory.prefab");
                Assert.That(prefab, Is.Not.Null);
                var screen = Object.Instantiate(prefab, parent.transform);
                var presenter = screen.GetComponent<LobbyStashPresenter>();
                SetPrivateField(presenter, "_lootCatalog", catalog);
                parent.SetActive(true);
                screen.SetActive(true);
                var ui = screen.GetComponent<LobbyStashUI>();
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                // EditMode does not run ordinary MonoBehaviour lifecycle callbacks.
                typeof(LobbyStashUI).GetMethod("Awake", flags).Invoke(ui, null);
                typeof(LobbyStashPresenter).GetMethod("OnEnable", flags).Invoke(presenter, null);
                var stashPanel = (RaidLootPanelView)typeof(LobbyStashUI).GetField("_stashPanel", flags).GetValue(ui);
                var loadoutPanel = (RaidLootPanelView)typeof(LobbyStashUI).GetField("_loadoutPanel", flags).GetValue(ui);
                var prepared = (RaidInventorySlotView)typeof(LobbyStashUI).GetField("_weaponSetAMainHandView", flags).GetValue(ui);
                var cells = new[] { stashPanel.GetComponentsInChildren<RaidInventorySlotView>(true)[2],
                    loadoutPanel.GetComponentsInChildren<RaidInventorySlotView>(true)[7], prepared };
                foreach (var cell in cells)
                {
                    EquipmentTooltipPresentation shown = default;
                    cell.TooltipRequested += (tooltip, _) => shown = tooltip;
                    cell.OnPointerEnter(null);
                    Assert.That(shown.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
                    Assert.That(shown.Body, Does.Contain("Ranuras: 1/4 (0 libres: Ruby)"));
                    Assert.That(shown.Body, Does.Contain("Ruby: +10 HP"), "the prefab's GemEffectConfig reaches the tooltip");
                    Assert.That(shown.Body, Does.Contain("Daño efectivo: 36"));
                    cell.OnPointerExit(null);
                }
                Assert.That(store.GetStash()[0], Is.EqualTo(snapshot.Stash[0]));
                Assert.That(store.GetLoadout()[0], Is.EqualTo(snapshot.Loadout[0]));
                Assert.That(store.GetPreparedEquipment(), Is.EqualTo(snapshot.PreparedEquipment));
                Assert.That(store.RemoteRevision, Is.EqualTo(snapshot.RemoteRevision));
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(contextObject);
                LocalProfileProvider.ClearRemoteCharacterId();
            }
        }

        [Test]
        public void TownSlot_KeepsInstanceAndTooltipThroughRenameWithoutInventingRaidMetadata()
        {
            var loot = CreateWeaponLoot("Sword", 0f);
            SetPrivateField(loot, "_id", "sword");
            var modifiers = CreateInstance(CharacterAttribute.Strength, WeaponScalingGrade.S,
                CharacterAttribute.Strength, WeaponScalingGrade.None, 0, default, default);
            var instance = new EquipmentInstance("0123456789abcdef01234567", modifiers);
            var data = RaidInventorySlotData.Create(new LootEntry(loot.LootId, 1), loot, null,
                instance, CreateAttributes(20, 0), null);
            var renamed = data.WithDisplayName("Selected Sword");
            Assert.That(data.Instance, Is.SameAs(instance));
            Assert.That(renamed.Instance, Is.SameAs(instance));
            Assert.That(renamed.Tooltip, Is.EqualTo(data.Tooltip));
            Assert.That(renamed.Tooltip.Body, Does.Contain("Daño efectivo: 36"));
            Assert.That(renamed.HasInventorySlotAddress, Is.False);
            Assert.That(renamed.Origin, Is.Null);
            Assert.That(renamed.Amount, Is.EqualTo(1));
        }

        [Test]
        public void TownSlot_WithoutConfirmedAttributesDoesNotInventEffectiveDamage()
        {
            var loot = CreateWeaponLoot("Sword", 0f);
            SetPrivateField(loot, "_id", "sword");
            var instance = EquipmentInstance.PlainCache(loot);
            var data = RaidInventorySlotData.Create(new LootEntry(loot.LootId, 1), loot, null, instance);
            Assert.That(data.Instance, Is.SameAs(instance));
            Assert.That(data.Tooltip.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration));
            Assert.That(data.Tooltip.Body, Does.Not.Contain("Daño efectivo"));
        }

        [Test]
        public void Build_DefinitionOnlyMerchantOfferStillHasNoInstanceDamageOrSockets()
        {
            var loot = CreateWeaponLoot("Oferta", 0.70f);
            var offer = EquipmentTooltipPresentationBuilder.Build(loot);
            Assert.That(offer.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(offer.Body, Does.Contain("Escalado: FUE B"));
            Assert.That(offer.Body, Does.Not.Contain("Daño efectivo"));
            Assert.That(offer.Body, Does.Not.Contain("Ranuras"));
        }

        [TestCase(0.25f, "FUE E")]
        [TestCase(0.40f, "FUE D")]
        [TestCase(0.55f, "FUE C")]
        [TestCase(0.70f, "FUE B")]
        [TestCase(0.85f, "FUE A")]
        [TestCase(1.00f, "FUE S")]
        public void Build_ExactLegacyCoefficientUsesCanonicalGrade(float coefficient, string expected)
        {
            LootDefinition loot = CreateWeaponLoot("Espada", coefficient);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Title, Is.EqualTo("Espada"));
            Assert.That(presentation.Body, Does.Contain($"Escalado: {expected}"));
        }

        [Test]
        public void Build_NonCanonicalLegacyCoefficientPreservesNumericValue()
        {
            LootDefinition loot = CreateWeaponLoot("Espada irregular", 0.63f);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Body, Does.Contain("Escalado: FUE ×0,63"));
            Assert.That(presentation.Body, Does.Not.Contain("FUE B"));
            Assert.That(presentation.Body, Does.Not.Contain("FUE C"));
        }

        [Test]
        public void Build_WeaponIncludesDefinitionOwnedFunctionalStatistics()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            WeaponDefinition weapon = loot.WeaponDefinition;
            SetPrivateField(weapon, "_attributeRequirements", new WeaponAttributeRequirements(10, 0, 5));

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Body, Does.Contain("Daño base: 30 (Físico)"));
            Assert.That(presentation.Body, Does.Contain("Intervalo: 0,75 s"));
            Assert.That(presentation.Body, Does.Contain("Alcance: 1,5"));
            Assert.That(presentation.Body, Does.Contain("Costo de Stamina: 8"));
            Assert.That(presentation.Body, Does.Contain("Manos: 1"));
            Assert.That(presentation.Body, Does.Contain("Requisito: FUE 10 · INT 5"));
            Assert.That(
                presentation.Body,
                Does.Contain($"Requisito: FUE 10 · INT 5{System.Environment.NewLine}Escalado: Sin escalado"));
            Assert.That(presentation.Body, Does.Contain("Escalado: Sin escalado"));
        }

        [TestCase(MaximumResourceType.Health, "Bono: +5 Vida máxima")]
        [TestCase(MaximumResourceType.Stamina, "Bono: +5 Stamina máxima")]
        [TestCase(MaximumResourceType.Mana, "Bono: +5 Mana máximo")]
        public void Build_ArmorIncludesDefenseAndDirectResourceBonus(
            MaximumResourceType resource,
            string expectedBonus)
        {
            ArmorDefinition armor = Create<ArmorDefinition>();
            SetPrivateField(armor, "_physicalDefense", 16);
            SetPrivateField(armor, "_magicalDefense", 4);
            SetPrivateField(armor, "_maximumResourceModifier", new MaximumResourceModifier(resource, 5));
            LootDefinition loot = CreateLoot("Casco", LootCategory.Helmet);
            SetPrivateField(loot, "_armorDefinition", armor);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Body, Does.Contain("Defensa Física: 16"));
            Assert.That(presentation.Body, Does.Contain("Defensa Mágica: 4"));
            Assert.That(presentation.Body, Does.Contain(expectedBonus));
            Assert.That(
                presentation.Body,
                Does.Contain($"Defensa Mágica: 4{System.Environment.NewLine}{expectedBonus}"),
                "the resource bonus is its own line, not glued to the magical defense");
        }

        [Test]
        public void Build_CurrentNonEquipmentCategoryShowsNoStatisticsMessage()
        {
            LootDefinition loot = CreateLoot("Mineral", LootCategory.Material);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Title, Is.EqualTo("Mineral"));
            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.NoEquipmentStatistics));
            Assert.That(presentation.Body, Is.EqualTo("Sin estadísticas de equipamiento"));
        }

        [TestCase(LootCategory.Weapon)]
        [TestCase(LootCategory.Shield)]
        [TestCase(LootCategory.Armor)]
        [TestCase(LootCategory.Necklace)]
        public void Build_MissingFunctionalDefinitionKeepsTitleAndReportsInvalidConfiguration(
            LootCategory category)
        {
            LootDefinition loot = CreateLoot("Objeto roto", category);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Title, Is.EqualTo("Objeto roto"));
            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration));
            Assert.That(presentation.Body, Is.EqualTo("Estadísticas no disponibles por configuración inválida"));
        }

        [Test]
        public void Build_ShieldShowsReductionAndDefensiveCone()
        {
            ShieldDefinition shield = Create<ShieldDefinition>();
            LootDefinition loot = CreateLoot("Escudo de entrenamiento", LootCategory.Shield);
            SetPrivateField(loot, "_shieldDefinition", shield);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Body, Does.Contain("Reducción al defender: 50%"));
            Assert.That(presentation.Body, Does.Contain("Cono frontal: 120°"));
            Assert.That(
                presentation.Body,
                Does.Contain($"Reducción al defender: 50%{System.Environment.NewLine}Cono frontal: 120°"),
                "the cone line is its own line, not glued to the damage reduction");
        }

        [Test]
        public void Build_UnresolvedDefinitionCannotShowTooltip()
        {
            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(null);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.UnresolvedDefinition));
            Assert.That(presentation.CanShow, Is.False);
            Assert.That(presentation.Title, Is.Empty);
        }

        [Test]
        public void BuildInstance_ShowsDualScalingGemSocketsAndEffectiveDamage()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            WeaponInstanceModifiers instance = CreateInstance(
                CharacterAttribute.Strength,
                WeaponScalingGrade.A,
                CharacterAttribute.Vitality,
                WeaponScalingGrade.D,
                2,
                default,
                default);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot, instance, CreateAttributes(strength: 20, vitality: 10), null);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Title, Is.EqualTo("Espada"));
            Assert.That(presentation.Body, Does.Contain("Daño base: 30 (Físico)"));
            Assert.That(
                presentation.Body,
                Does.Contain(
                    $"Escalado: FUE A · VIT D{System.Environment.NewLine}" +
                    $"Ranuras: 2/4 (2 libres){System.Environment.NewLine}" +
                    "Daño efectivo: 36"));
        }

        [Test]
        public void BuildInstance_WithoutModifiers_UsesBaseDamageAndIgnoresLegacyScaling()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0.70f);
            WeaponInstanceModifiers instance = CreateInstance(
                CharacterAttribute.Strength,
                WeaponScalingGrade.None,
                CharacterAttribute.Strength,
                WeaponScalingGrade.None,
                0,
                default,
                default);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot, instance, CreateAttributes(strength: 30, vitality: 0), null);

            Assert.That(presentation.Body, Does.Contain("Escalado: Sin escalado"));
            Assert.That(presentation.Body, Does.Contain("Ranuras: 0/4"));
            Assert.That(presentation.Body, Does.Contain("Daño efectivo: 30"));
            Assert.That(presentation.Body, Does.Not.Contain("FUE B"));
            Assert.That(presentation.Body, Does.Not.Contain("Bono de gemas"));
        }

        [TestCase(1, true, false, "Ranuras: 1/4 (0 libres: Attunement Gem)")]
        [TestCase(1, false, false, "Ranuras: 1/4 (1 libre)")]
        [TestCase(2, false, false, "Ranuras: 2/4 (2 libres)")]
        [TestCase(2, true, false, "Ranuras: 2/4 (1 libre: Attunement Gem, vacía)")]
        [TestCase(2, true, true, "Ranuras: 2/4 (0 libres: Attunement Gem, Attunement Gem)")]
        public void BuildInstance_ShowsGemSocketOccupancy(
            int socketCount,
            bool firstOccupied,
            bool secondOccupied,
            string expected)
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            WeaponInstanceModifiers instance = CreateInstance(
                CharacterAttribute.Strength,
                WeaponScalingGrade.C,
                CharacterAttribute.Strength,
                WeaponScalingGrade.None,
                socketCount,
                firstOccupied ? CreateGemSocket() : default,
                secondOccupied ? CreateGemSocket() : default);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(
                    loot,
                    instance,
                    CreateAttributes(strength: 0, vitality: 0),
                    CreateCatalog(CreateGemLoot("GEM_AGILITY_FRAGMENT", "Attunement Gem")));

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Body, Does.Contain(expected));
        }

        [Test]
        public void BuildInstance_WithInstalledGems_ShowsGemNamesAndLeavesEffectiveDamageUnchanged()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            WeaponInstanceModifiers withGems = CreateInstance(
                CharacterAttribute.Strength,
                WeaponScalingGrade.A,
                CharacterAttribute.Strength,
                WeaponScalingGrade.None,
                2,
                CreateGemSocket("GEM_FORTITUDE_FRAGMENT"),
                CreateGemSocket("GEM_MANA_FRAGMENT"));
            WeaponInstanceModifiers withoutGems = CreateInstance(
                CharacterAttribute.Strength,
                WeaponScalingGrade.A,
                CharacterAttribute.Strength,
                WeaponScalingGrade.None,
                2,
                default,
                default);
            LootDefinitionCatalog catalog = CreateCatalog(
                CreateGemLoot("GEM_FORTITUDE_FRAGMENT", "Ruby Gem"),
                CreateGemLoot("GEM_MANA_FRAGMENT", "Sapphire Gem"));
            CharacterAttributeState attributes = CreateAttributes(strength: 20, vitality: 0);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot, withGems, attributes, catalog);
            EquipmentTooltipPresentation plain =
                EquipmentTooltipPresentationBuilder.Build(loot, withoutGems, attributes, catalog);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(
                presentation.Body,
                Does.Contain(
                    $"Escalado: FUE A{System.Environment.NewLine}" +
                    $"Ranuras: 2/4 (0 libres: Ruby Gem, Sapphire Gem){System.Environment.NewLine}" +
                    "Daño efectivo: 35"));
            Assert.That(presentation.Body, Does.Not.Contain("Bono de gemas"));
            Assert.That(plain.Body, Does.Contain("Daño efectivo: 35"));
        }

        [Test]
        public void BuildInstance_WithUnresolvableInstalledGem_ReportsInvalidConfiguration()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            WeaponInstanceModifiers instance = CreateInstance(
                CharacterAttribute.Strength,
                WeaponScalingGrade.None,
                CharacterAttribute.Strength,
                WeaponScalingGrade.None,
                1,
                CreateGemSocket("GEM_FORTITUDE_FRAGMENT"),
                default);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(
                    loot, instance, CreateAttributes(strength: 0, vitality: 0), null);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration));
            Assert.That(presentation.Body, Is.EqualTo("Estadísticas no disponibles por configuración inválida"));
        }

        [Test]
        public void BuildInstance_WithPrimaryOutsideNaturalAttribute_ReportsInvalidConfiguration()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            WeaponInstanceModifiers instance = CreateInstance(
                CharacterAttribute.Dexterity,
                WeaponScalingGrade.B,
                CharacterAttribute.Dexterity,
                WeaponScalingGrade.None,
                0,
                default,
                default);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot, instance, CreateAttributes(strength: 10, vitality: 0), null);

            Assert.That(presentation.Title, Is.EqualTo("Espada"));
            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration));
            Assert.That(presentation.Body, Is.EqualTo("Estadísticas no disponibles por configuración inválida"));
        }

        [Test]
        public void BuildInstance_NonWeaponDefinition_MatchesDefinitionOnlyPresentation()
        {
            LootDefinition loot = CreateLoot("Mineral", LootCategory.Resource);

            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(loot, default, CreateAttributes(strength: 0, vitality: 0), null);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.NoEquipmentStatistics));
            Assert.That(presentation.Body, Is.EqualTo("Sin estadísticas de equipamiento"));
        }

        [Test]
        public void BuildInstance_NullDefinition_CannotShowTooltip()
        {
            EquipmentTooltipPresentation presentation =
                EquipmentTooltipPresentationBuilder.Build(null, default, CreateAttributes(strength: 0, vitality: 0), null);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.UnresolvedDefinition));
        }

        // TASK-344 T5: a socketed shield or armor piece shows its sockets in the same format as a weapon.
        [TestCase(LootCategory.Armor, GemSocketPieceKind.Chest, 2, true, "Ranuras: 2/5 (1 libre: Ruby Gem, vacía)")]
        [TestCase(LootCategory.Helmet, GemSocketPieceKind.Helmet, 1, false, "Ranuras: 1/1 (1 libre)")]
        [TestCase(LootCategory.Boots, GemSocketPieceKind.Boots, 2, false, "Ranuras: 2/2 (2 libres)")]
        [TestCase(LootCategory.Gloves, GemSocketPieceKind.Gloves, 1, true, "Ranuras: 1/2 (0 libres: Ruby Gem)")]
        [TestCase(LootCategory.Shield, GemSocketPieceKind.Shield, 4, true, "Ranuras: 4/4 (3 libres: Ruby Gem, vacía, vacía, vacía)")]
        public void BuildInstance_SocketedNonWeaponPiece_ShowsItsSocketsAfterTheDefinitionStatistics(
            LootCategory category, GemSocketPieceKind kind, int sockets, bool firstOccupied, string expected)
        {
            LootDefinition loot = CreateSocketablePiece(category);
            EquipmentInstance instance = CreatePiece(kind, sockets, firstOccupied);
            LootDefinitionCatalog catalog = CreateCatalog(CreateGemLoot("GEM_FORTITUDE_FRAGMENT", "Ruby Gem"));
            EquipmentTooltipPresentation definitionOnly = EquipmentTooltipPresentationBuilder.Build(loot);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, instance, CreateAttributes(strength: 0, vitality: 0), catalog);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Title, Is.EqualTo(definitionOnly.Title));
            Assert.That(presentation.Body, Is.EqualTo(definitionOnly.Body + System.Environment.NewLine + expected));
        }

        [Test]
        public void BuildInstance_NonWeaponPieceWithoutSockets_KeepsTheDefinitionOnlyPresentation()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Armor);
            EquipmentTooltipPresentation definitionOnly = EquipmentTooltipPresentationBuilder.Build(loot);

            EquipmentTooltipPresentation withInstance = EquipmentTooltipPresentationBuilder.Build(
                loot, new EquipmentInstance(null, null, 2), CreateAttributes(strength: 0, vitality: 0), null);
            EquipmentTooltipPresentation withoutInstance = EquipmentTooltipPresentationBuilder.Build(
                loot, (EquipmentInstance)null, CreateAttributes(strength: 0, vitality: 0), null);

            Assert.That(withInstance.Body, Is.EqualTo(definitionOnly.Body));
            Assert.That(withoutInstance.Body, Is.EqualTo(definitionOnly.Body));
            Assert.That(withInstance.Body, Does.Not.Contain("Ranuras"));
        }

        [Test]
        public void BuildInstance_NonWeaponPieceWithUnresolvableInstalledGem_ReportsInvalidConfiguration()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Armor);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Chest, 2, true), CreateAttributes(strength: 0, vitality: 0), null);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration));
            Assert.That(presentation.Body, Is.EqualTo("Estadísticas no disponibles por configuración inválida"));
        }

        // TASK-345 T5 (S6): the equipment description shows what each installed conventional gem does.
        [Test]
        public void BuildInstance_WeaponWithConventionalGems_ListsTheEffectOfEachGemBeforeTheEffectiveDamage()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            LootDefinition fortitude = CreateConventionalGemLoot(GemType.Fortitude, GemSize.Gem);
            LootDefinition swiftness = CreateConventionalGemLoot(GemType.Swiftness, GemSize.Shard);
            WeaponInstanceModifiers instance = CreateInstance(
                CharacterAttribute.Strength, WeaponScalingGrade.A, CharacterAttribute.Strength, WeaponScalingGrade.None,
                2, CreateGemSocket(fortitude.Id), CreateGemSocket(swiftness.Id));

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, instance, CreateAttributes(strength: 20, vitality: 0), CreateCatalog(fortitude, swiftness), GemEffectTable.Default);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Body, Does.Contain(
                $"Ranuras: 2/4 (0 libres: Gema de Fortaleza, Esquirla de Rapidez){System.Environment.NewLine}" +
                $"Gema de Fortaleza: +25 HP{System.Environment.NewLine}" +
                $"Esquirla de Rapidez: +7% velocidad de ataque (máx. 40% en total){System.Environment.NewLine}" +
                "Daño efectivo: 35"));
        }

        [Test]
        public void BuildInstance_WeaponGemEffects_FollowTheConfiguredTable()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            LootDefinition fortitude = CreateConventionalGemLoot(GemType.Fortitude, GemSize.Gem);
            GemEffectValue[] values = GemEffectTable.CreateDefaultValues();
            for (int index = 0; index < values.Length; index++)
            {
                if (values[index].Type == GemType.Fortitude && values[index].Size == GemSize.Gem)
                    values[index] = new GemEffectValue(GemType.Fortitude, GemSize.Gem, 55f);
            }

            Assert.That(GemEffectTable.TryCreate(values, GemEffectCaps.Default, out GemEffectTable tuned, out string error), Is.True, error);
            WeaponInstanceModifiers instance = CreateInstance(
                CharacterAttribute.Strength, WeaponScalingGrade.A, CharacterAttribute.Strength, WeaponScalingGrade.None,
                1, CreateGemSocket(fortitude.Id), default);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, instance, CreateAttributes(strength: 20, vitality: 0), CreateCatalog(fortitude), tuned);

            Assert.That(presentation.Body, Does.Contain("Gema de Fortaleza: +55 HP"));
            Assert.That(presentation.Body, Does.Not.Contain("+25 HP"));
        }

        [Test]
        public void BuildInstance_WeaponWithoutAGemEffectTable_KeepsTheSocketLineOnly()
        {
            LootDefinition loot = CreateWeaponLoot("Espada", 0f);
            LootDefinition fortitude = CreateConventionalGemLoot(GemType.Fortitude, GemSize.Gem);
            WeaponInstanceModifiers instance = CreateInstance(
                CharacterAttribute.Strength, WeaponScalingGrade.A, CharacterAttribute.Strength, WeaponScalingGrade.None,
                1, CreateGemSocket(fortitude.Id), default);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, instance, CreateAttributes(strength: 20, vitality: 0), CreateCatalog(fortitude));

            Assert.That(presentation.Body, Does.Contain($"Ranuras: 1/4 (0 libres: Gema de Fortaleza){System.Environment.NewLine}Daño efectivo: 35"));
            Assert.That(presentation.Body, Does.Not.Contain("HP"));
        }

        [Test]
        public void BuildInstance_ArmorPieceWithConventionalGems_ListsOneEffectLinePerInstalledGem()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Armor);
            LootDefinition mana = CreateConventionalGemLoot(GemType.Mana, GemSize.Perfect);
            LootDefinition protection = CreateConventionalGemLoot(GemType.PhysicalProtection, GemSize.Fragment);
            LootDefinition focus = CreateConventionalGemLoot(GemType.Focus, GemSize.Fragment);
            EquipmentTooltipPresentation definitionOnly = EquipmentTooltipPresentationBuilder.Build(loot);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Chest, 4, mana.Id, protection.Id, focus.Id),
                CreateAttributes(strength: 0, vitality: 0), CreateCatalog(mana, protection, focus), GemEffectTable.Default);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Body, Is.EqualTo(
                definitionOnly.Body + System.Environment.NewLine +
                "Ranuras: 4/5 (1 libre: Gema Perfecta de Maná, Fragmento de Protección Física, Fragmento de Concentración, vacía)" +
                System.Environment.NewLine + "Gema Perfecta de Maná: +60 Maná" +
                System.Environment.NewLine + "Fragmento de Protección Física: +2% protección física" +
                System.Environment.NewLine + "Fragmento de Concentración: −3% costo de Maná (máx. 40% en total)"));
        }

        [Test]
        public void BuildInstance_ShieldWithGuardianGem_ShowsTheBlockCostReduction()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Shield);
            LootDefinition guardian = CreateConventionalGemLoot(GemType.Guardian, GemSize.Perfect);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Shield, 2, guardian.Id),
                CreateAttributes(strength: 0, vitality: 0), CreateCatalog(guardian), GemEffectTable.Default);

            Assert.That(presentation.Body, Does.EndWith(
                $"Ranuras: 2/4 (1 libre: Gema Perfecta de Guardián, vacía){System.Environment.NewLine}" +
                "Gema Perfecta de Guardián: −8% costo de Stamina al bloquear (máx. 40% en total)"));
        }

        // TASK-346 S4: a socketed special gem lists its effect like a conventional one; empty sockets add nothing.
        [Test]
        public void BuildInstance_SpecialGemAndEmptySocket_ListsTheSpecialEffectLineOnly()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Armor);
            LootDefinition stability = CreateConventionalGemLoot(GemType.Stability, GemSize.Gem);
            EquipmentTooltipPresentation definitionOnly = EquipmentTooltipPresentationBuilder.Build(loot);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Chest, 2, stability.Id),
                CreateAttributes(strength: 0, vitality: 0), CreateCatalog(stability), GemEffectTable.Default);

            Assert.That(presentation.Body, Is.EqualTo(
                definitionOnly.Body + System.Environment.NewLine + "Ranuras: 2/5 (1 libre: Gema de Estabilidad, vacía)" +
                System.Environment.NewLine + "Gema de Estabilidad: −25% desplazamiento por empuje (máx. 75% en total)"));
        }

        [Test]
        public void BuildInstance_ArmorWithConventionalAndSpecialGems_ListsEachEffectInSocketOrderAndKeepsTheConventionalLines()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Armor);
            LootDefinition fortitude = CreateConventionalGemLoot(GemType.Fortitude, GemSize.Gem);
            LootDefinition healing = CreateConventionalGemLoot(GemType.Healing, GemSize.Gem);
            LootDefinition recovery = CreateConventionalGemLoot(GemType.Recovery, GemSize.Gem);
            EquipmentTooltipPresentation definitionOnly = EquipmentTooltipPresentationBuilder.Build(loot);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Chest, 3, fortitude.Id, healing.Id, recovery.Id),
                CreateAttributes(strength: 0, vitality: 0), CreateCatalog(fortitude, healing, recovery), GemEffectTable.Default);

            Assert.That(presentation.Body, Is.EqualTo(
                definitionOnly.Body + System.Environment.NewLine +
                "Ranuras: 3/5 (0 libres: Gema de Fortaleza, Gema de Sanación, Gema de Recuperación)" + System.Environment.NewLine +
                "Gema de Fortaleza: +25 HP" + System.Environment.NewLine +
                "Gema de Sanación: +25% curación recibida (máx. 50% en total)" + System.Environment.NewLine +
                "Gema de Recuperación: +25% Stamina de consumibles (máx. 50% en total)"));
        }

        [Test]
        public void BuildInstance_SpecialGemEffects_FollowTheConfiguredTable()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Armor);
            LootDefinition stability = CreateConventionalGemLoot(GemType.Stability, GemSize.Gem);
            LootDefinition healing = CreateConventionalGemLoot(GemType.Healing, GemSize.Gem);
            LootDefinition recovery = CreateConventionalGemLoot(GemType.Recovery, GemSize.Gem);
            var special = new GemSpecialEffectValues(stability: 0.3f, healing: 0.125f, recovery: 0.4f);
            Assert.That(GemEffectTable.TryCreate(GemEffectTable.CreateDefaultValues(), GemEffectCaps.Default, special, out GemEffectTable tuned, out string error), Is.True, error);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Chest, 3, stability.Id, healing.Id, recovery.Id),
                CreateAttributes(strength: 0, vitality: 0), CreateCatalog(stability, healing, recovery), tuned);

            Assert.That(presentation.Body, Does.Contain("Gema de Estabilidad: −30% desplazamiento por empuje"));
            Assert.That(presentation.Body, Does.Contain("Gema de Sanación: +12,5% curación recibida"));
            Assert.That(presentation.Body, Does.Contain("Gema de Recuperación: +40% Stamina de consumibles"));
        }

        [Test]
        public void BuildInstance_SpecialGemWithoutAGemEffectTable_KeepsTheSocketLineOnly()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Armor);
            LootDefinition healing = CreateConventionalGemLoot(GemType.Healing, GemSize.Gem);
            EquipmentTooltipPresentation definitionOnly = EquipmentTooltipPresentationBuilder.Build(loot);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Chest, 1, healing.Id),
                CreateAttributes(strength: 0, vitality: 0), CreateCatalog(healing), null);

            Assert.That(presentation.Body, Is.EqualTo(
                definitionOnly.Body + System.Environment.NewLine + "Ranuras: 1/5 (0 libres: Gema de Sanación)"));
        }

        [Test]
        public void BuildInstance_PieceWithOnlyEmptySockets_WithATable_KeepsTheSocketLineOnly()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Helmet);
            EquipmentTooltipPresentation definitionOnly = EquipmentTooltipPresentationBuilder.Build(loot);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Helmet, 1), CreateAttributes(strength: 0, vitality: 0),
                CreateCatalog(), GemEffectTable.Default);

            Assert.That(presentation.Body, Is.EqualTo(definitionOnly.Body + System.Environment.NewLine + "Ranuras: 1/1 (1 libre)"));
        }

        // Gem audit P1 (S4): a loose gem says what it is, what it does and whether it can be socketed.
        [TestCase(GemType.Swiftness, GemSize.Fragment, "Gema convencional · Fragmento", "Ofensiva", "+4% velocidad de ataque (máx. 40% en total)")]
        [TestCase(GemType.Fortitude, GemSize.Shard, "Gema convencional · Esquirla", "Defensiva", "+18 HP")]
        [TestCase(GemType.Mana, GemSize.Perfect, "Gema convencional · Perfecta", "Utilidad", "+60 Maná")]
        [TestCase(GemType.Healing, GemSize.Gem, "Gema especial", "Defensiva", "+25% curación recibida (máx. 50% en total)")]
        public void Build_LooseSocketableGem_ShowsFamilySizeCategoryAndEffect(
            GemType type, GemSize size, string subtitle, string category, string effect)
        {
            LootDefinition gem = CreateConventionalGemLoot(type, size);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                gem, (EquipmentInstance)null, null, CreateCatalog(gem), GemEffectTable.Default);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Body, Is.Not.EqualTo("Sin estadísticas de equipamiento"));
            Assert.That(presentation.Details.Subtitle, Is.EqualTo(subtitle));
            Assert.That(presentation.Details.Properties, Is.EqualTo(new[]
            {
                new EquipmentTooltipProperty("Categoría", category),
                new EquipmentTooltipProperty("Efecto", effect)
            }));
            Assert.That(presentation.Body, Is.EqualTo($"Categoría: {category}{System.Environment.NewLine}Efecto: {effect}"));
        }

        [Test]
        public void Build_LooseSocketableGemWithoutAnEffectTable_ShowsTheCategoryAndNoEffect()
        {
            LootDefinition gem = CreateConventionalGemLoot(GemType.Fortitude, GemSize.Gem);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(gem);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Details.Subtitle, Is.EqualTo("Gema convencional · Gema"));
            Assert.That(presentation.Details.Properties, Is.EqualTo(new[] { new EquipmentTooltipProperty("Categoría", "Defensiva") }));
        }

        [TestCase(GemType.Fire)]
        [TestCase(GemType.Ice)]
        [TestCase(GemType.Lightning)]
        [TestCase(GemType.Toxic)]
        public void Build_LooseElementalGem_SaysItIsNotSocketedAndTheBlacksmithImbuesWithIt(GemType type)
        {
            LootDefinition gem = CreateConventionalGemLoot(type, GemSize.Gem);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                gem, (EquipmentInstance)null, null, CreateCatalog(gem), GemEffectTable.Default);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Details.Subtitle, Is.EqualTo("Gema elemental"));
            Assert.That(presentation.Details.Properties, Is.EqualTo(new[]
            {
                new EquipmentTooltipProperty("No se engarza", "el Herrero la usa para imbuir equipamiento.")
            }));
            Assert.That(presentation.Body, Is.EqualTo("No se engarza: el Herrero la usa para imbuir equipamiento."));
        }

        [Test]
        public void Build_PerfectGemWithASecondaryEffect_NamesItAfterThePrimaryEffect()
        {
            LootDefinition perfect = CreateConventionalGemLoot(GemType.Swiftness, GemSize.Perfect);
            Assert.That(GemInstance.TryCreate("0123456789abcdef01234567", GemOrigin.Town, GemType.Energy, out GemInstance identity, out string error),
                Is.True, error);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(perfect, identity, GemEffectTable.Default);

            Assert.That(presentation.Details.Subtitle, Is.EqualTo("Gema convencional · Perfecta"));
            Assert.That(presentation.Details.Properties, Is.EqualTo(new[]
            {
                new EquipmentTooltipProperty("Categoría", "Ofensiva"),
                new EquipmentTooltipProperty("Efecto", "+10% velocidad de ataque (máx. 40% en total)"),
                new EquipmentTooltipProperty("Efecto secundario", "Energía")
            }));
        }

        [Test]
        public void BuildInstance_InstalledPerfectGemWithASecondaryEffect_ShowsItBesideItsPrimaryLine()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Armor);
            LootDefinition perfect = CreateConventionalGemLoot(GemType.Swiftness, GemSize.Perfect);
            Assert.That(GemInstance.TryCreate("0123456789abcdef01234567", GemOrigin.Town, GemType.Energy, out GemInstance identity, out string error),
                Is.True, error);
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(perfect.Id), identity, out WeaponGemSocket socket, out error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { socket, default }, out GemSocketSet set, out error), Is.True, error);
            LootDefinition definitionOnlyLoot = loot;
            EquipmentTooltipPresentation definitionOnly = EquipmentTooltipPresentationBuilder.Build(definitionOnlyLoot);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, new EquipmentInstance(null, null, 0, set), CreateAttributes(strength: 0, vitality: 0), CreateCatalog(perfect), GemEffectTable.Default);

            Assert.That(presentation.Body, Is.EqualTo(
                definitionOnly.Body + System.Environment.NewLine + "Ranuras: 2/5 (1 libre: Gema Perfecta de Rapidez, vacía)" +
                System.Environment.NewLine + "Gema Perfecta de Rapidez: +10% velocidad de ataque (máx. 40% en total)" +
                System.Environment.NewLine + "Gema Perfecta de Rapidez (secundario): Energía"));
        }

        [Test]
        public void BuildInstance_InstalledGemWithoutAnIdentity_ShowsNoSecondaryLine()
        {
            LootDefinition loot = CreateSocketablePiece(LootCategory.Armor);
            LootDefinition perfect = CreateConventionalGemLoot(GemType.Swiftness, GemSize.Perfect);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Chest, 2, perfect.Id), CreateAttributes(strength: 0, vitality: 0),
                CreateCatalog(perfect), GemEffectTable.Default);

            Assert.That(presentation.Body, Does.Not.Contain("secundario"));
        }

        [Test]
        public void Build_PerfectGemWithoutASecondaryEffect_ShowsNoSecondaryLine()
        {
            LootDefinition perfect = CreateConventionalGemLoot(GemType.Swiftness, GemSize.Perfect);
            Assert.That(GemInstance.TryCreate("0123456789abcdef01234567", GemOrigin.Town, GemType.None, out GemInstance identity, out string error),
                Is.True, error);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(perfect, identity, GemEffectTable.Default);

            Assert.That(presentation.Details.Properties.Select(p => p.Label), Is.EqualTo(new[] { "Categoría", "Efecto" }));
        }

        [Test]
        public void GemEffectText_TypeName_MatchesTheCatalogDisplayNames()
        {
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                if (entry.Size != GemSize.Gem) continue;
                Assert.That(entry.DisplayName, Is.EqualTo($"Gema de {GemEffectText.TypeName(entry.Type)}"), entry.Id);
            }
        }

        [Test]
        public void Build_LooseGem_KeepsTheValueFooter()
        {
            LootDefinition gem = CreateConventionalGemLoot(GemType.Energy, GemSize.Shard);
            SetPrivateField(gem, "_objectValue", 60);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(gem);

            Assert.That(presentation.Details.Value, Is.EqualTo("60"));
        }

        private LootDefinition CreateConventionalGemLoot(GemType type, GemSize size)
        {
            LootDefinition loot = Tests.EditMode.Equipment.GemTestFactory.CreateLoot(type, size, out GemDefinition gem);
            _createdObjects.Add(gem);
            _createdObjects.Add(loot);
            return loot;
        }

        private static EquipmentInstance CreatePiece(GemSocketPieceKind kind, int sockets, params string[] gemIds)
        {
            WeaponGemSocket[] entries = new WeaponGemSocket[sockets];
            for (int index = 0; index < gemIds.Length; index++) entries[index] = CreateGemSocket(gemIds[index]);
            Assert.That(GemSocketSet.TryCreate(kind, entries, out GemSocketSet set, out string error), Is.True, error);
            return new EquipmentInstance(null, null, 0, set);
        }

        private LootDefinition CreateSocketablePiece(LootCategory category)
        {
            LootDefinition loot = CreateLoot("Pieza", category);
            if (category == LootCategory.Shield)
            {
                ShieldDefinition shield = Create<ShieldDefinition>();
                SetPrivateField(shield, "_physicalAbsorption", 0.5f);
                SetPrivateField(shield, "_defensiveConeDegrees", 90f);
                SetPrivateField(loot, "_shieldDefinition", shield);
                return loot;
            }

            ArmorDefinition armor = Create<ArmorDefinition>();
            SetPrivateField(armor, "_physicalDefense", 16);
            SetPrivateField(armor, "_magicalDefense", 4);
            SetPrivateField(armor, "_maximumResourceModifier", new MaximumResourceModifier(MaximumResourceType.Health, 5));
            SetPrivateField(loot, "_armorDefinition", armor);
            return loot;
        }

        private static EquipmentInstance CreatePiece(GemSocketPieceKind kind, int sockets, bool firstOccupied)
        {
            WeaponGemSocket[] entries = new WeaponGemSocket[sockets];
            if (firstOccupied) entries[0] = CreateGemSocket("GEM_FORTITUDE_FRAGMENT");
            Assert.That(GemSocketSet.TryCreate(kind, entries, out GemSocketSet set, out string error), Is.True, error);
            return new EquipmentInstance(null, null, 0, set);
        }

        private static WeaponInstanceModifiers CreateInstance(
            CharacterAttribute primaryAttribute,
            WeaponScalingGrade primaryGrade,
            CharacterAttribute secondaryAttribute,
            WeaponScalingGrade secondaryGrade,
            int socketCount,
            WeaponGemSocket first,
            WeaponGemSocket second)
        {
            WeaponScalingModifier primary = default;
            WeaponScalingModifier secondary = default;
            if (primaryGrade != WeaponScalingGrade.None)
            {
                Assert.That(WeaponScalingModifier.TryCreate(primaryAttribute, primaryGrade, out primary, out _), Is.True);
            }

            if (secondaryGrade != WeaponScalingGrade.None)
            {
                Assert.That(WeaponScalingModifier.TryCreate(secondaryAttribute, secondaryGrade, out secondary, out _), Is.True);
            }

            Assert.That(
                WeaponInstanceModifiers.TryCreate(
                    primary,
                    secondary,
                    primaryAttribute,
                    socketCount,
                    first,
                    second,
                    out WeaponInstanceModifiers modifiers,
                    out string error),
                Is.True,
                error);
            return modifiers;
        }

        private static WeaponGemSocket CreateGemSocket(string gemId = "GEM_AGILITY_FRAGMENT")
        {
            Assert.That(
                WeaponGemSocket.TryCreateOccupied(new LootId(gemId), out WeaponGemSocket socket, out string error),
                Is.True,
                error);
            return socket;
        }

        private LootDefinition CreateGemLoot(string id, string displayName)
        {
            GemDefinition gem = Tests.EditMode.Equipment.GemTestFactory.CreateDefinition(GemType.Fortitude, GemSize.Fragment);
            _createdObjects.Add(gem);

            LootDefinition loot = CreateLoot(displayName, LootCategory.Resource);
            SetPrivateField(loot, "_id", id);
            SetPrivateField(loot, "_gemDefinition", gem);
            return loot;
        }

        private LootDefinitionCatalog CreateCatalog(params LootDefinition[] definitions)
        {
            LootDefinitionCatalog catalog = Create<LootDefinitionCatalog>();
            SetPrivateField(catalog, "_definitions", new List<LootDefinition>(definitions));
            SetPrivateField(catalog, "_isCacheDirty", true);
            return catalog;
        }

        private static CharacterAttributeState CreateAttributes(int strength, int vitality)
        {
            Assert.That(
                CharacterAttributeState.TryCreate(vitality, 0, strength, 0, 0, 0, 0, out CharacterAttributeState state),
                Is.True);
            return state;
        }

        private LootDefinition CreateWeaponLoot(string displayName, float coefficient)
        {
            MeleeAttackConfig attack = Create<MeleeAttackConfig>();
            SetPrivateField(attack, "_radius", 0.5f);
            SetPrivateField(attack, "_maximumTargets", 1);
            SetPrivateField(attack, "_targetLayerMask", new LayerMask { value = 1 });

            WeaponDefinition weapon = Create<WeaponDefinition>();
            SetPrivateField(weapon, "_baseDamage", 30f);
            SetPrivateField(weapon, "_attackIntervalSeconds", 0.75f);
            SetPrivateField(weapon, "_range", 1.5f);
            SetPrivateField(weapon, "_staminaCost", 8f);
            SetPrivateField(weapon, "_damageType", DamageType.Physical);
            SetPrivateField(weapon, "_knockbackForce", 0f);
            SetPrivateField(weapon, "_handedness", WeaponHandedness.OneHanded);
            SetPrivateField(weapon, "_primaryAttack", attack);
            SetPrivateField(weapon, "_naturalScalingAttribute", CharacterAttribute.Strength);
            SetPrivateField(
                weapon,
                "_offensiveScaling",
                new WeaponOffensiveScaling(CharacterAttribute.Strength, coefficient));

            LootDefinition loot = CreateLoot(displayName, LootCategory.Weapon);
            SetPrivateField(loot, "_weaponDefinition", weapon);
            return loot;
        }

        // ---- US-95 T8 (U4): the necklace tooltip --------------------------------------------------------------------------

        private LootDefinition CreateNecklaceLoot(NecklaceBonusType bonus, int amount)
        {
            NecklaceDefinition definition = Create<NecklaceDefinition>();
            SetPrivateField(definition, "_bonusType", bonus);
            SetPrivateField(definition, "_amount", amount);
            LootDefinition loot = CreateLoot("Collar de prueba", LootCategory.Necklace);
            SetPrivateField(loot, "_necklaceDefinition", definition);
            return loot;
        }

        [TestCase(NecklaceBonusType.MaximumHealth, 15, "+15 Vida máxima")]
        [TestCase(NecklaceBonusType.MaximumStamina, 12, "+12 Stamina máxima")]
        [TestCase(NecklaceBonusType.MaximumMana, 9, "+9 Mana máximo")]
        [TestCase(NecklaceBonusType.PhysicalDefense, 10, "+10 Defensa Física")]
        [TestCase(NecklaceBonusType.MagicalDefense, 7, "+7 Defensa Mágica")]
        public void Build_Necklace_ShowsItsTypeAndExactlyOneBonusLineWithItsExactAmount(NecklaceBonusType bonus, int amount, string expected)
        {
            LootDefinition loot = CreateNecklaceLoot(bonus, amount);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Title, Is.EqualTo("Collar de prueba"));
            Assert.That(presentation.Details.Subtitle, Is.EqualTo("Collar"));
            Assert.That(presentation.Body, Is.EqualTo("Bono: " + expected), "one line: no armor defenses, no scaling, no requirements");
            Assert.That(presentation.Details.Properties, Is.EqualTo(new[] { new EquipmentTooltipProperty("Bono", expected) }));
        }

        [TestCase("vitality_necklace", "Bono: +15 Vida máxima")]
        [TestCase("endurance_necklace", "Bono: +15 Stamina máxima")]
        [TestCase("arcane_necklace", "Bono: +15 Mana máximo")]
        [TestCase("protection_necklace", "Bono: +10 Defensa Física")]
        [TestCase("mystic_necklace", "Bono: +10 Defensa Mágica")]
        public void Build_EachShippedNecklace_ShowsItsDocumentedBonus(string id, string expected)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(catalog.TryGet(id, out LootDefinition loot), Is.True, id);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.FunctionalStatistics));
            Assert.That(presentation.Body, Is.EqualTo(expected));
            Assert.That(presentation.Details.Subtitle, Is.EqualTo("Collar"));
        }

        [Test]
        public void Build_NecklaceWithAnInvalidDefinition_DegradesLikeAnInvalidArmorPiece()
        {
            LootDefinition loot = CreateNecklaceLoot(NecklaceBonusType.None, 0);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(loot);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration));
            Assert.That(presentation.Title, Is.EqualTo("Collar de prueba"));
            Assert.That(presentation.Body, Is.EqualTo("Estadísticas no disponibles por configuración inválida"));
            Assert.That(presentation.Details.Subtitle, Is.EqualTo("Collar"));
        }

        [Test]
        public void BuildInstance_NecklaceWithASocket_ShowsTheSameSocketLineAsAnArmorPiece()
        {
            LootDefinition loot = CreateNecklaceLoot(NecklaceBonusType.MaximumHealth, 15);
            string definitionOnly = EquipmentTooltipPresentationBuilder.Build(loot).Body;

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Necklace, 1), CreateAttributes(strength: 0, vitality: 0), null);

            Assert.That(presentation.Body, Is.EqualTo(definitionOnly + System.Environment.NewLine + "Ranuras: 1/1 (1 libre)"));
        }

        [Test]
        public void BuildInstance_SocketlessImbuedNecklace_ShowsTheDefensiveImbueLine()
        {
            LootDefinition loot = CreateNecklaceLoot(NecklaceBonusType.PhysicalDefense, 10);
            string definitionOnly = EquipmentTooltipPresentationBuilder.Build(loot).Body;
            var instance = new EquipmentInstance("0123456789abcdef01234567", null, 0, default, new EquipmentImbue(ImbueElement.Fire), GemSocketPieceKind.Necklace);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, instance, CreateAttributes(strength: 0, vitality: 0), null);

            Assert.That(presentation.Body, Is.EqualTo(definitionOnly + System.Environment.NewLine + "Imbución: Fuego (+15% de resistencia a Fuego)"));
            Assert.That(presentation.Body, Does.Not.Contain("Ranuras"));
        }

        [Test]
        public void BuildInstance_NecklaceWithGemAndImbue_AppendsSocketGemEffectAndImbueExactlyAsAnArmorPieceDoes()
        {
            LootDefinition mana = CreateConventionalGemLoot(GemType.Mana, GemSize.Perfect);
            LootDefinitionCatalog catalog = CreateCatalog(mana);
            LootDefinition necklace = CreateNecklaceLoot(NecklaceBonusType.MaximumMana, 15);
            LootDefinition helmet = CreateSocketablePiece(LootCategory.Helmet);
            EquipmentInstance NecklaceUnit() => PieceWithGemAndImbue(GemSocketPieceKind.Necklace, mana.Id, ImbueElement.Ice);
            EquipmentInstance HelmetUnit() => PieceWithGemAndImbue(GemSocketPieceKind.Helmet, mana.Id, ImbueElement.Ice);
            CharacterAttributeState attributes = CreateAttributes(strength: 0, vitality: 0);

            EquipmentTooltipPresentation forNecklace = EquipmentTooltipPresentationBuilder.Build(necklace, NecklaceUnit(), attributes, catalog, GemEffectTable.Default);
            EquipmentTooltipPresentation forHelmet = EquipmentTooltipPresentationBuilder.Build(helmet, HelmetUnit(), attributes, catalog, GemEffectTable.Default);

            string necklaceDefinition = EquipmentTooltipPresentationBuilder.Build(necklace).Body;
            string helmetDefinition = EquipmentTooltipPresentationBuilder.Build(helmet).Body;
            string expectedTail = System.Environment.NewLine + "Ranuras: 1/1 (0 libres: Gema Perfecta de Maná)" +
                System.Environment.NewLine + "Gema Perfecta de Maná: +60 Maná" +
                System.Environment.NewLine + "Imbución: Hielo (+15% de resistencia a Hielo)";
            Assert.That(forNecklace.Body, Is.EqualTo(necklaceDefinition + expectedTail));
            Assert.That(forHelmet.Body, Is.EqualTo(helmetDefinition + expectedTail), "the same tail an armor piece shows");
            Assert.That(forNecklace.Details.Properties.Skip(1), Is.EqualTo(forHelmet.Details.Properties.Skip(3)),
                "structured details: after the definition properties, the same lines");
        }

        [Test]
        public void BuildInstance_NecklaceWithAnUnresolvableInstalledGem_ReportsInvalidConfigurationLikeArmor()
        {
            LootDefinition loot = CreateNecklaceLoot(NecklaceBonusType.MaximumHealth, 15);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, CreatePiece(GemSocketPieceKind.Necklace, 1, "GEM_FORTITUDE_FRAGMENT"), CreateAttributes(strength: 0, vitality: 0), null);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration));
            Assert.That(presentation.Body, Is.EqualTo("Estadísticas no disponibles por configuración inválida"));
        }

        [Test]
        public void BuildInstance_ImbuedNecklaceWithAnInvalidDefinition_NeverAppendsLinesToTheInvalidMessage()
        {
            LootDefinition loot = CreateNecklaceLoot(NecklaceBonusType.None, 0);
            var instance = new EquipmentInstance("0123456789abcdef01234567", null, 0, default, new EquipmentImbue(ImbueElement.Fire), GemSocketPieceKind.Necklace);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                loot, instance, CreateAttributes(strength: 0, vitality: 0), null);

            Assert.That(presentation.Status, Is.EqualTo(EquipmentTooltipPresentationStatus.InvalidEquipmentConfiguration));
            Assert.That(presentation.Body, Is.EqualTo("Estadísticas no disponibles por configuración inválida"));
        }

        private static EquipmentInstance PieceWithGemAndImbue(GemSocketPieceKind kind, string gemId, ImbueElement element)
        {
            Assert.That(GemSocketSet.TryCreate(kind, new[] { CreateGemSocket(gemId) }, out GemSocketSet set, out string error), Is.True, error);
            return new EquipmentInstance("0123456789abcdef01234567", null, 0, set, new EquipmentImbue(element), kind);
        }

        private LootDefinition CreateLoot(string displayName, LootCategory category)
        {
            LootDefinition loot = Create<LootDefinition>();
            SetPrivateField(loot, "_displayName", displayName);
            SetPrivateField(loot, "_category", category);
            return loot;
        }

        private T Create<T>() where T : ScriptableObject
        {
            T instance = ScriptableObject.CreateInstance<T>();
            _createdObjects.Add(instance);
            return instance;
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            System.Type type = target.GetType();
            FieldInfo field = null;
            while (type != null && field == null)
            {
                field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
                type = type.BaseType;
            }

            Assert.That(field, Is.Not.Null, fieldName);
            field.SetValue(target, value);
        }
    }
}
#endif
