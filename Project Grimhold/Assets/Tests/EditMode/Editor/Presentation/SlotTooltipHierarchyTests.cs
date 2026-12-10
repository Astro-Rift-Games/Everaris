#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Slot tooltip hierarchy (inventory polish U6): name, type, properties, requirements, description and value read at
    /// different levels (Game Design "UI - Auditoría Funcional de Interfaces MVP" section 5.5, UiDesignSystemArchitecture.md
    /// typography and colour roles). Every case goes through the public <see cref="EquipmentTooltipView.Show"/> path.
    /// </summary>
    public sealed class SlotTooltipHierarchyTests
    {
        private const string InventoryScreenPrefab = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";
        private const string StashPrefab = "Assets/Prefabs/UI/StashInventory.prefab";
        private const string Atlas = "Assets/Art/UI/Charcoal/grimhold-ui-charcoal.png";

        // UiDesignSystemArchitecture.md: alagard is authored at 16 and used at its integer multiples only.
        private const float NativeFontSize = 16f;
        private const float Epsilon = 0.51f;

        private static readonly Color Primary = new Color32(0xF0, 0xDE, 0xB0, 255);   // Text primary
        private static readonly Color Secondary = new Color32(0xCD, 0xA1, 0x60, 255); // Text secondary
        private static readonly Color Gold = new(1f, 0.85f, 0.2f, 1f);                // the "Valor:" label of the inventory panel

        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object item in _owned) if (item != null) Object.DestroyImmediate(item);
            _owned.Clear();
        }

        [TestCase(InventoryScreenPrefab, true)]
        [TestCase(InventoryScreenPrefab, false)]
        [TestCase(StashPrefab, true)]
        [TestCase(StashPrefab, false)]
        public void TitleIsLargerThanTheBodyAndEverySizeIsAnIntegerMultipleOfTheNativeSize(string prefab, bool weapon)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);
            LootDefinition item = weapon ? Weapon() : Armor();

            Assert.That(view.Show(EquipmentTooltipPresentationBuilder.Build(item), anchor), Is.True);

            Assert.That(view.TitleText.fontSize, Is.EqualTo(2f * NativeFontSize), "the title is the next integer multiple of the native size");
            foreach (TMP_Text body in new[] { view.SubtitleText, view.PropertiesText, view.RequirementsText, view.DescriptionText, view.FooterText })
            {
                if (!weapon && body == view.RequirementsText) continue; // the armor has no attribute requirement
                Assert.That(body.gameObject.activeSelf, Is.True, body.name);
                Assert.That(body.fontSize, Is.EqualTo(NativeFontSize), $"{body.name} stays at the native size");
                Assert.That(view.TitleText.fontSize, Is.GreaterThan(body.fontSize), body.name);
            }

            foreach (TMP_Text text in All(view))
            {
                Assert.That(text.fontSize % NativeFontSize, Is.EqualTo(0f), text.name);
                Assert.That(text.font.name, Is.EqualTo("alagard SDF"), text.name);
                Assert.That(text.enableAutoSizing, Is.False, text.name);
            }
        }

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void SubtitleAndDescriptionUseTheSecondaryColourAndValuesThePrimaryColour(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);

            view.Show(EquipmentTooltipPresentationBuilder.Build(Weapon()), anchor);

            AssertColour(view.TitleText.color, Primary, "title");
            AssertColour(view.SubtitleText.color, Secondary, "subtitle");
            AssertColour(view.DescriptionText.color, Secondary, "description");
            AssertColour(view.PropertiesText.color, Secondary, "property labels");
            AssertColour(view.RequirementsText.color, Secondary, "requirements header");
            Assert.That(view.SubtitleText.text, Is.EqualTo("Arma · 1 mano"));
            Assert.That(view.DescriptionText.text, Is.EqualTo("Una hoja de prueba para el tooltip."));
            Assert.That(view.PropertiesText.text, Does.Match("Daño base: <color=#F0DEB0>[^<]+</color>"), "values take the primary colour");
            Assert.That(view.PropertiesText.text, Does.Not.Contain("<color=#F0DEB0>Daño base"), "labels keep the secondary colour");
            Assert.That(view.RequirementsText.text, Is.EqualTo("Requisitos\n<color=#F0DEB0>FUE 10 · INT 5</color>"));
            Assert.That(view.PropertiesText.text, Does.Not.Contain("Requisito"), "requirements are their own section");
            Assert.That(view.PropertiesText.text, Does.Not.Contain("Tipo").And.Not.Contain("Valor"));
        }

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void DividerSitsUnderTheTitleBlockAndUsesTheThinCharcoalRule(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);

            view.Show(EquipmentTooltipPresentationBuilder.Build(Armor()), anchor);

            Image divider = view.Divider;
            Assert.That(divider.gameObject.activeSelf, Is.True);
            Assert.That(AssetDatabase.GetAssetPath(divider.sprite), Is.EqualTo(Atlas));
            Assert.That(divider.sprite.name, Is.EqualTo("divider_horizontal"));
            Assert.That(divider.raycastTarget, Is.False);
            Rect rule = RectIn(canvas, divider.rectTransform);
            Assert.That(rule.height, Is.EqualTo(divider.sprite.rect.height).Within(Epsilon), "as thin as its sprite");
            Assert.That(RectIn(canvas, view.SubtitleText.rectTransform).yMin, Is.GreaterThanOrEqualTo(rule.yMax - Epsilon), "under the subtitle");
            Assert.That(RectIn(canvas, view.PropertiesText.rectTransform).yMax, Is.LessThanOrEqualTo(rule.yMin + Epsilon), "above the properties");
        }

        [TestCase(InventoryScreenPrefab)]
        public void ValueFooter_ReadsValorByDefault_AndValorDeObjetoWhereAMerchantHostSetsIt(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);
            Assert.That(view.ValueLabel, Is.EqualTo("Valor"));

            view.ValueLabel = EquipmentTooltipView.ObjectValueLabel;
            view.Show(EquipmentTooltipPresentationBuilder.Build(Weapon()), anchor);

            Assert.That(view.FooterText.text, Is.EqualTo("Valor de objeto: 120"));
        }

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void ValueFooterIsGoldAndLast(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);

            view.Show(EquipmentTooltipPresentationBuilder.Build(Weapon()), anchor);

            Assert.That(view.FooterText.text, Is.EqualTo("Valor: 120"));
            AssertColour(view.FooterText.color, Gold, "value footer");
            float footerTop = RectIn(canvas, view.FooterText.rectTransform).yMax;
            foreach (TMP_Text other in All(view).Where(text => text != view.FooterText && text.gameObject.activeSelf))
            {
                Assert.That(RectIn(canvas, other.rectTransform).yMin, Is.GreaterThanOrEqualTo(footerTop - Epsilon), $"{other.name} is above the footer");
            }
        }

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void StateTooltipsShowOnlyTheTitleAndTheStateText(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);

            view.Show(State("Casco", "Vacío"), anchor);
            Assert.That(view.TitleText.text, Is.EqualTo("Casco"));
            Assert.That(view.SubtitleText.text, Is.EqualTo("Vacío"));
            AssertOnlyTitleAndStateVisible(view);

            view.Show(State("Quick Slot 2", "Vacío"), anchor);
            Assert.That(view.SubtitleText.text, Is.EqualTo("Vacío"));
            AssertOnlyTitleAndStateVisible(view);

            view.Show(State("Set A / Mano secundaria", "Reservado por el mismo equipamiento: Mandoble de prueba"), anchor);
            Assert.That(view.TitleText.text, Is.EqualTo("Set A / Mano secundaria"));
            Assert.That(view.SubtitleText.text, Is.EqualTo("Reservado por el mismo equipamiento: Mandoble de prueba"));
            AssertOnlyTitleAndStateVisible(view);
        }

        // A presentation without structure (any flat producer) still shows: the flat text is the one properties block.
        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void AFlatPresentationShowsItsTextAsOneBlockUnderTheTitle(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);

            view.Show(new EquipmentTooltipPresentation(EquipmentTooltipPresentationStatus.FunctionalStatistics, "Plano", "Linea uno\nLinea dos"), anchor);

            Assert.That(view.TitleText.text, Is.EqualTo("Plano"));
            Assert.That(view.PropertiesText.text, Is.EqualTo("Linea uno\nLinea dos"));
            Assert.That(view.SubtitleText.gameObject.activeSelf, Is.False);
            Assert.That(view.FooterText.gameObject.activeSelf, Is.False);
        }

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void GemEffectLinesAreProperties(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);

            view.Show(new EquipmentTooltipPresentation(EquipmentTooltipPresentationStatus.FunctionalStatistics, "Escudo de prueba",
                "flat", new EquipmentTooltipDetails("Escudo", new[]
                {
                    new EquipmentTooltipProperty("Reducción al defender", "50%"),
                    new EquipmentTooltipProperty("Ranuras", "2/4 (1 libre: Gema Perfecta de Guardián, vacía)"),
                    new EquipmentTooltipProperty("Gema Perfecta de Guardián", "−8% costo de Stamina al bloquear")
                })), anchor);

            Assert.That(view.SubtitleText.text, Is.EqualTo("Escudo"));
            Assert.That(view.PropertiesText.text, Does.Contain("Ranuras: <color=#F0DEB0>2/4 (1 libre: Gema Perfecta de Guardián, vacía)</color>"));
            Assert.That(view.PropertiesText.text, Does.Contain("Gema Perfecta de Guardián: <color=#F0DEB0>−8% costo de Stamina al bloquear</color>"));
        }

        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void ALongSpanishTitleWrapsInsideTheWidthCap(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);
            float cap = new SerializedObject(view).FindProperty("_maxWidth").floatValue;

            view.Show(new EquipmentTooltipPresentation(EquipmentTooltipPresentationStatus.NoEquipmentStatistics,
                "Espada ancestral de los guardianes del abismo", "Arma · 1 mano", new EquipmentTooltipDetails("Arma · 1 mano")), anchor);

            Rect root = RectIn(canvas, (RectTransform)new SerializedObject(view).FindProperty("_tooltipRoot").objectReferenceValue);
            Assert.That(root.width, Is.LessThanOrEqualTo(cap + Epsilon));
            float oneLine = view.TitleText.GetPreferredValues("Espada", 10000f, 0f).y;
            Assert.That(view.TitleText.rectTransform.rect.height, Is.GreaterThan(oneLine * 1.5f), "the title wraps instead of widening the box");
            Assert.That(view.TitleText.GetPreferredValues(view.TitleText.text, view.TitleText.rectTransform.rect.width, 0f).y,
                Is.LessThanOrEqualTo(view.TitleText.rectTransform.rect.height + Epsilon), "the wrapped title is not clipped");
        }

        // Hosts that show one text block (Merchant, Raid preparation) read Body: it stays the flat statistics text, and the
        // structure rides next to it.
        [Test]
        public void BuildKeepsTheFlatTextAndCarriesTheStructuredFieldsNextToIt()
        {
            LootDefinition weapon = Weapon();

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(weapon);

            Assert.That(presentation.Body, Does.StartWith("Daño base: "));
            Assert.That(presentation.Body, Does.Contain("Requisito: FUE 10 · INT 5"));
            Assert.That(presentation.Body, Does.Not.Contain("Tipo").And.Not.Contain("Descripción").And.Not.Contain("Valor"));
            Assert.That(presentation.HasDetails, Is.True);
            EquipmentTooltipDetails details = presentation.Details;
            Assert.That(details.Subtitle, Is.EqualTo("Arma · 1 mano"));
            Assert.That(details.Properties.Select(p => p.Label), Is.EqualTo(new[]
            {
                "Daño base", "Intervalo", "Alcance", "Costo de Stamina", "Manos", "Escalado"
            }));
            Assert.That(details.Properties.All(p => !string.IsNullOrEmpty(p.Value)), Is.True);
            Assert.That(details.Requirements, Is.EqualTo("FUE 10 · INT 5"));
            Assert.That(details.Description, Is.EqualTo("Una hoja de prueba para el tooltip."));
            Assert.That(details.Value, Is.EqualTo("120"));
            Assert.That(details.Properties.Select(p => p.Label), Does.Not.Contain("Requisito"), "requirements are their own field");
        }

        // The structure is explicit, so a property can carry any label without being routed to another section.
        [TestCase(InventoryScreenPrefab)]
        [TestCase(StashPrefab)]
        public void PropertiesNamedLikeSectionsStayProperties(string prefab)
        {
            (EquipmentTooltipView view, RectTransform canvas) = Tooltip(prefab);
            RectTransform anchor = Anchor(canvas);

            view.Show(new EquipmentTooltipPresentation(EquipmentTooltipPresentationStatus.FunctionalStatistics, "Reliquia", "flat",
                new EquipmentTooltipDetails("Objeto", new[]
                {
                    new EquipmentTooltipProperty("Tipo", "Raro"),
                    new EquipmentTooltipProperty("Valor", "3"),
                    new EquipmentTooltipProperty("Requisito", "Ninguno"),
                    new EquipmentTooltipProperty("Descripción", "Sin texto")
                })), anchor);

            Assert.That(view.PropertiesText.text, Does.Contain("Tipo: <color=#F0DEB0>Raro</color>").And.Contain("Valor: <color=#F0DEB0>3</color>")
                .And.Contain("Requisito: <color=#F0DEB0>Ninguno</color>").And.Contain("Descripción: <color=#F0DEB0>Sin texto</color>"));
            Assert.That(view.FooterText.gameObject.activeSelf, Is.False);
            Assert.That(view.RequirementsText.gameObject.activeSelf, Is.False);
            Assert.That(view.DescriptionText.gameObject.activeSelf, Is.False);
        }

        [Test]
        public void ArmorBuildCarriesItsDefenseLinesAsProperties()
        {
            LootDefinition armor = Armor();

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(armor);

            Assert.That(presentation.Details.Subtitle, Is.EqualTo("Armadura"));
            Assert.That(presentation.Details.Properties.Select(p => p.Label), Is.EqualTo(new[] { "Defensa Física", "Defensa Mágica", "Bono" }));
            Assert.That(presentation.Details.Requirements, Is.Empty);
            Assert.That(presentation.Details.Value, Is.EqualTo("80"));
        }

        [Test]
        public void ItemsWithoutEquipmentStatisticsHaveATypeAndNoPropertiesAndKeepTheFlatMessage()
        {
            LootDefinition material = Definition(LootCategory.Resource, "Mineral", string.Empty, 0);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(material);

            Assert.That(presentation.Body, Is.EqualTo("Sin estadísticas de equipamiento"));
            Assert.That(presentation.Details.Subtitle, Is.EqualTo("Recurso"));
            Assert.That(presentation.Details.Properties, Is.Empty);
            Assert.That(presentation.Details.Value, Is.Empty, "no value, no footer");
            Assert.That(presentation.Details.Description, Is.Empty);
            Assert.That(EquipmentTooltipPresentationBuilder.Build((LootDefinition)null).CanShow, Is.False);
            Assert.That(EquipmentTooltipPresentationBuilder.Build((LootDefinition)null).HasDetails, Is.False);
        }

        [Test]
        public void GemEffectLinesOfARealSocketedItemAreProperties()
        {
            LootDefinition armor = Armor();
            LootDefinition[] all = AssetDatabase.FindAssets("t:LootDefinition")
                .Select(guid => AssetDatabase.LoadAssetAtPath<LootDefinition>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(definition => definition != null).ToArray();
            LootDefinition gem = all.First(definition => definition.GemDefinition != null &&
                GemEffectText.TryDescribeWithCap(definition.GemDefinition, GemEffectTable.Default, out _));
            Assert.That(GemEffectText.TryDescribeWithCap(gem.GemDefinition, GemEffectTable.Default, out string effect), Is.True);
            LootDefinitionCatalog catalog = AssetDatabase.FindAssets("t:LootDefinitionCatalog")
                .Select(guid => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(AssetDatabase.GUIDToAssetPath(guid))).First();
            var sockets = new WeaponGemSocket[2];
            Assert.That(WeaponGemSocket.TryCreateOccupied(gem.LootId, out sockets[0], out string socketError), Is.True, socketError);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, sockets, out GemSocketSet set, out string setError), Is.True, setError);

            EquipmentTooltipPresentation presentation = EquipmentTooltipPresentationBuilder.Build(
                armor, new EquipmentInstance(null, null, 0, set), null, catalog, GemEffectTable.Default);

            Assert.That(presentation.Details.Properties.Select(p => p.Label), Does.Contain("Ranuras"));
            Assert.That(presentation.Details.Properties.Any(p => p.Label == gem.DisplayName && p.Value == effect), Is.True,
                "one property per installed conventional gem, named after the gem");
            Assert.That(presentation.Body, Does.Contain($"{gem.DisplayName}: {effect}"), "the flat text carries the same line");
        }

        // Every slot cell takes its tooltip from RaidInventorySlotData.Create, so the structure reaches grid, Stash, container and equipment cells.
        [Test]
        public void SlotDataAndCellsCarryTheStructuredTooltip()
        {
            LootDefinition armor = Armor();
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(armor.LootId, 1), armor, null);
            RaidInventorySlotView cell = Own(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/UI/RaidInventorySlot.prefab")))
                .GetComponent<RaidInventorySlotView>();
            var requested = new List<EquipmentTooltipPresentation>();
            cell.TooltipRequested += (tooltip, _) => requested.Add(tooltip);

            cell.Present(in data);
            cell.OnPointerEnter(null);

            Assert.That(data.Tooltip.HasDetails, Is.True);
            Assert.That(requested, Has.Count.EqualTo(1));
            Assert.That(requested[0].Details.Subtitle, Is.EqualTo("Armadura"));
            Assert.That(requested[0].Details.Value, Is.EqualTo("80"));
            Assert.That(requested[0].Details.Description, Is.EqualTo("Tela encantada de prueba."));
        }

        [Test]
        public void EmptyReservedAndQuickSlotTooltipsAreBuiltStructured()
        {
            LootDefinition weapon = Weapon();
            RaidInventorySlotData data = RaidInventorySlotData.Create(new LootEntry(weapon.LootId, 1), weapon, null);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/UI/RaidInventorySlot.prefab");
            var requested = new List<EquipmentTooltipPresentation>();

            RaidInventorySlotView helmet = Own(Object.Instantiate(prefab)).GetComponent<RaidInventorySlotView>();
            helmet.TooltipRequested += (tooltip, _) => requested.Add(tooltip);
            helmet.PresentEquipmentSlot(EquipmentSlot.Helmet, default, false, true);
            helmet.OnPointerEnter(null);

            RaidInventorySlotView offHand = Own(Object.Instantiate(prefab)).GetComponent<RaidInventorySlotView>();
            offHand.TooltipRequested += (tooltip, _) => requested.Add(tooltip);
            offHand.PresentEquipmentSlot(EquipmentSlot.WeaponSetAOffHand, in data, true, false, isBlocked: true);
            offHand.OnPointerEnter(null);

            RaidInventorySlotView quick = Own(Object.Instantiate(prefab)).GetComponent<RaidInventorySlotView>();
            quick.TooltipRequested += (tooltip, _) => requested.Add(tooltip);
            quick.PresentQuickSlot(0, true, weapon.LootId, null, weapon.DisplayName, 1, true, EquipmentTooltipPresentationBuilder.Build(weapon));
            quick.OnPointerEnter(null);

            Assert.That(requested, Has.Count.EqualTo(3));
            Assert.That(requested[0].Details.Subtitle, Is.EqualTo("Vacío"));
            Assert.That(requested[0].Details.Properties, Is.Empty);
            Assert.That(requested[1].Details.Subtitle, Is.EqualTo("Reservado por el mismo equipamiento: " + weapon.DisplayName));
            Assert.That(requested[1].Details.Properties, Is.Empty);
            Assert.That(requested[2].Details.Subtitle, Is.EqualTo("Quick Slot 1 · Arma · 1 mano"));
            Assert.That(requested[2].Details.Properties.First().Label, Is.EqualTo("Daño base"));
            Assert.That(requested[2].Details.Value, Is.EqualTo("120"));
        }

        private static EquipmentTooltipPresentation State(string title, string state) =>
            new(EquipmentTooltipPresentationStatus.NoEquipmentStatistics, title, state, new EquipmentTooltipDetails(state));

        private static void AssertOnlyTitleAndStateVisible(EquipmentTooltipView view)
        {
            Assert.That(view.PropertiesText.gameObject.activeSelf, Is.False);
            Assert.That(view.RequirementsText.gameObject.activeSelf, Is.False);
            Assert.That(view.DescriptionText.gameObject.activeSelf, Is.False);
            Assert.That(view.FooterText.gameObject.activeSelf, Is.False);
            Assert.That(view.Divider.gameObject.activeSelf, Is.False, "nothing follows the subtitle, so no rule");
        }

        private static void AssertColour(Color actual, Color expected, string what)
        {
            Assert.That(actual.r, Is.EqualTo(expected.r).Within(0.005f), what);
            Assert.That(actual.g, Is.EqualTo(expected.g).Within(0.005f), what);
            Assert.That(actual.b, Is.EqualTo(expected.b).Within(0.005f), what);
        }

        private static IEnumerable<TMP_Text> All(EquipmentTooltipView view) => new[]
        {
            view.TitleText, view.SubtitleText, view.PropertiesText, view.RequirementsText, view.DescriptionText, view.FooterText
        };

        /// <summary>A copy of a shipped weapon, with the requirement, description and value the tooltip sections need.</summary>
        private LootDefinition Weapon()
        {
            LootDefinition source = Shipped(LootCategory.Weapon, definition =>
                definition.WeaponDefinition != null && definition.WeaponDefinition.TryValidate(out _) &&
                definition.WeaponDefinition.Handedness == WeaponHandedness.OneHanded);
            WeaponDefinition weapon = Own(Object.Instantiate(source.WeaponDefinition));
            SetField(weapon, "_attributeRequirements", new WeaponAttributeRequirements(10, 0, 5));
            LootDefinition loot = Own(Object.Instantiate(source));
            SetField(loot, "_weaponDefinition", weapon);
            SetDetails(loot, "Una hoja de prueba para el tooltip.", 120);
            return loot;
        }

        private LootDefinition Armor()
        {
            LootDefinition source = Shipped(LootCategory.Armor, definition =>
                definition.ArmorDefinition != null && definition.ArmorDefinition.TryValidate(out _));
            LootDefinition loot = Own(Object.Instantiate(source));
            SetDetails(loot, "Tela encantada de prueba.", 80);
            return loot;
        }

        private LootDefinition Definition(LootCategory category, string name, string description, int value)
        {
            LootDefinition loot = Own(ScriptableObject.CreateInstance<LootDefinition>());
            SetField(loot, "_id", name.ToLowerInvariant());
            SetField(loot, "_displayName", name);
            SetField(loot, "_category", category);
            SetDetails(loot, description, value);
            return loot;
        }

        private static void SetDetails(LootDefinition loot, string description, int value)
        {
            SetField(loot, "_description", description);
            SetField(loot, "_objectValue", value);
        }

        private static LootDefinition Shipped(LootCategory category, System.Func<LootDefinition, bool> usable)
        {
            LootDefinition found = AssetDatabase.FindAssets("t:LootDefinition")
                .Select(guid => AssetDatabase.LoadAssetAtPath<LootDefinition>(AssetDatabase.GUIDToAssetPath(guid)))
                .FirstOrDefault(definition => definition != null && definition.Category == category && usable(definition));
            Assert.That(found, Is.Not.Null, $"a shipped {category} definition");
            return found;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }

        private T Own<T>(T item) where T : Object
        {
            _owned.Add(item);
            return item;
        }

        private (EquipmentTooltipView View, RectTransform Canvas) Tooltip(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            GameObject instance = Own(Object.Instantiate(prefab));
            var view = instance.GetComponentInChildren<EquipmentTooltipView>(true);
            Assert.That(view, Is.Not.Null, path);
            var canvas = (RectTransform)new SerializedObject(view).FindProperty("_canvasRoot").objectReferenceValue;
            canvas.anchorMin = canvas.anchorMax = canvas.pivot = new Vector2(0.5f, 0.5f);
            canvas.anchoredPosition = Vector2.zero;
            canvas.sizeDelta = new Vector2(1580f, 880f);
            return (view, canvas);
        }

        private RectTransform Anchor(RectTransform canvas)
        {
            var anchor = Own(new GameObject("Anchor", typeof(RectTransform))).GetComponent<RectTransform>();
            anchor.SetParent(canvas, false);
            anchor.anchorMin = anchor.anchorMax = anchor.pivot = new Vector2(0.5f, 0.5f);
            anchor.anchoredPosition = new Vector2(-600f, 100f);
            anchor.sizeDelta = new Vector2(96f, 96f);
            return anchor;
        }

        // Presentations are compared by value (StashDisplayOrderTests compares a projected tooltip with the original one), so the
        // details object must not fall back to reference equality.
        [Test]
        public void TooltipDetails_AreEqualByContent_AndDifferWhenAnySectionDiffers()
        {
            EquipmentTooltipDetails Build(string subtitle = "Arma", string label = "Daño", string value = "12", string requirements = "Fuerza 5",
                string description = "Una espada.", string gold = "Valor: 60") =>
                new(subtitle, new List<EquipmentTooltipProperty> { new(label, value), new("", "Nota") }, requirements, description, gold);

            EquipmentTooltipDetails a = Build();
            EquipmentTooltipDetails b = Build();
            Assert.That(ReferenceEquals(a, b), Is.False);
            Assert.That(a, Is.EqualTo(b));
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
            Assert.That(new EquipmentTooltipPresentation(EquipmentTooltipPresentationStatus.FunctionalStatistics, "T", "B", a),
                Is.EqualTo(new EquipmentTooltipPresentation(EquipmentTooltipPresentationStatus.FunctionalStatistics, "T", "B", b)));

            Assert.That(a, Is.Not.EqualTo(Build(subtitle: "Escudo")));
            Assert.That(a, Is.Not.EqualTo(Build(label: "Peso")));
            Assert.That(a, Is.Not.EqualTo(Build(value: "13")));
            Assert.That(a, Is.Not.EqualTo(Build(requirements: "Fuerza 6")));
            Assert.That(a, Is.Not.EqualTo(Build(description: "Otra.")));
            Assert.That(a, Is.Not.EqualTo(Build(gold: "Valor: 61")));
            Assert.That(a, Is.Not.EqualTo(new EquipmentTooltipDetails("Arma", new List<EquipmentTooltipProperty> { new("Daño", "12") },
                "Fuerza 5", "Una espada.", "Valor: 60")), "a shorter property list differs");
            Assert.That(a.Equals(null), Is.False);
        }

        private static Rect RectIn(RectTransform canvas, RectTransform target)
        {
            var corners = new Vector3[4];
            target.GetWorldCorners(corners);
            Vector3 min = canvas.InverseTransformPoint(corners[0]);
            Vector3 max = canvas.InverseTransformPoint(corners[2]);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }
    }
}
#endif
