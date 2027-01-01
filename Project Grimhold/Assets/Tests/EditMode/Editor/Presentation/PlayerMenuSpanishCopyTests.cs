#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Player menu copy (Inventory, Attributes, Abilities and Options tabs plus the shared inventory screen) is neutral
    /// Spanish, uses the Game Design terms (08 attributes and resources, 09 and GD-12 equipment, 11 abilities, 25 gems) and
    /// the section headers of every tab share one casing and size. Established game terms such as "Quick Slot",
    /// "Set A / Mano principal", "Stamina", "Mana" and "Cooldown" are kept as the design documents write them.
    /// </summary>
    public sealed class PlayerMenuSpanishCopyTests
    {
        private const string MenuPrefab = "Assets/Prefabs/UI/PlayerUI/TownPlayerMenu.prefab";
        private const string InventoryPrefab = "Assets/Prefabs/UI/PlayerUI/RaidInventoryUI.prefab";
        private const string AttributesPrefab = "Assets/Prefabs/TownAttributeAssignmentView.prefab";
        private const string AbilitiesPrefab = "Assets/Prefabs/UI/PlayerUI/TownAbilities.prefab";
        private const string OptionsPrefab = "Assets/Prefabs/UI/PlayerUI/TownOptions.prefab";
        private const string SocialPlayerPrefab = "Assets/Prefabs/SocialPlayer.prefab";
        private const string GameplayHudPrefab = "Assets/Prefabs/UI/PlayerUI/LocalGameplayHud.prefab";

        // The reference header of the Attributes and Abilities tabs (Alagard 26, upper case).
        private const float HeaderFontSize = 26f;

        private readonly List<Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object item in _owned) if (item != null) Object.DestroyImmediate(item);
            _owned.Clear();
        }

        private static GameObject Load(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, path);
            return prefab;
        }

        private static TMP_Text Text(GameObject root, string path)
        {
            Transform child = root.transform.Find(path);
            Assert.That(child, Is.Not.Null, $"{root.name}/{path}");
            var text = child.GetComponent<TMP_Text>();
            Assert.That(text, Is.Not.Null, $"{root.name}/{path} has no TMP_Text");
            return text;
        }

        private static TMP_Text Named(GameObject root, string name)
        {
            TMP_Text[] matches = root.GetComponentsInChildren<TMP_Text>(true).Where(text => text.name == name).ToArray();
            Assert.That(matches, Has.Length.EqualTo(1), name);
            return matches[0];
        }

        /// <summary>What the player reads: a header can be authored in capitals or rendered through the UpperCase style.</summary>
        private static string Displayed(TMP_Text text) =>
            (text.fontStyle & FontStyles.UpperCase) != 0 ? text.text.ToUpperInvariant() : text.text;

        [TestCase(TownMenuTabIds.Inventory, "Inventario")]
        [TestCase(TownMenuTabIds.Attributes, "Atributos")]
        [TestCase(TownMenuTabIds.Abilities, "Habilidades")]
        [TestCase(TownMenuTabIds.Options, "Opciones")]
        public void MenuTabLabels_AreSpanish(string tabId, string expected)
        {
            Assert.That(TownPlayerMenuLabels.For(tabId), Is.EqualTo(expected));
        }

        [Test]
        public void MenuWindow_ShowsTheSpanishTabLabelsAndTheSelectedTabAsTitle()
        {
            var view = Object.Instantiate(Load(MenuPrefab)).GetComponent<TownPlayerMenuView>();
            _owned.Add(view.gameObject);
            view.SetTabs(TownMenuTabIds.All
                .Select(id => new KeyValuePair<string, string>(id, TownPlayerMenuLabels.For(id))).ToList());

            view.SetSelected(TownMenuTabIds.Attributes);

            string[] tabLabels = TownMenuTabIds.All
                .Select(id => view.transform.Find($"Window/Frame/TabBar/Tab_{id}").GetComponentInChildren<TMP_Text>(true).text)
                .ToArray();
            Assert.That(tabLabels, Is.EqualTo(new[] { "Inventario", "Atributos", "Habilidades", "Opciones" }));
            Assert.That(Text(view.gameObject, "Window/Frame/Header/Title").text, Is.EqualTo("Atributos"));
        }

        [Test]
        public void SectionHeaders_ShareOneSpanishCasingAndSizeAcrossTheTabs()
        {
            GameObject attributes = Load(AttributesPrefab);
            GameObject abilities = Load(AbilitiesPrefab);
            GameObject inventory = Load(InventoryPrefab);

            TMP_Text[] headers =
            {
                Text(attributes, "Content/AttributesColumn/Title"),
                Text(attributes, "Content/EquipmentColumn/Title"),
                Text(attributes, "Content/StatisticsColumn/Title"),
                Text(abilities, "Content/ListColumn/Title"),
                Text(abilities, "Content/DetailsColumn/Title"),
                Text(abilities, "Content/LoadoutColumn/Title"),
                Named(inventory, "RaidEquipmentTitle"),
                Named(inventory, "RaidInventoryTitle"),
                Named(inventory, "ContainerHeader")
            };

            Assert.That(headers.Select(Displayed), Is.EqualTo(new[]
            {
                "ATRIBUTOS", "EQUIPAMIENTO", "ESTADÍSTICAS",
                "HABILIDADES DESBLOQUEADAS", "DETALLE DE HABILIDAD", "HABILIDADES EQUIPADAS",
                "EQUIPAMIENTO", "INVENTARIO", "CONTENEDOR"
            }));
            Assert.That(headers.Select(header => header.fontSize), Is.All.EqualTo(HeaderFontSize));
            Assert.That(headers.Select(header => header.enableAutoSizing), Is.All.False);
        }

        [Test]
        public void InventoryScreen_KeepsItsSpanishActionsAndValueLabel()
        {
            GameObject inventory = Load(InventoryPrefab);

            Assert.That(Displayed(inventory.GetComponentsInChildren<TMP_Text>(true)
                .Single(text => text.transform.parent.name == "SortButton")), Is.EqualTo("ORDENAR"));
            Assert.That(Named(inventory, "LootTotalValue").text, Does.StartWith("Valor: "));
            Assert.That(Named(inventory, "ContainerEmptyLabel").text, Is.EqualTo("Contenedor vacío"));
            Assert.That(Named(inventory, "UnavailableLabel").text, Is.EqualTo("Inventario no disponible"));
        }

        [Test]
        public void ConsumeRejections_AreSpanish()
        {
            Assert.That(RaidInventoryPresenter.ConsumeRejectionMessage(ConsumableFailureReason.Downed), Is.EqualTo("Estás abatido."));
            Assert.That(RaidInventoryPresenter.ConsumeRejectionMessage(ConsumableFailureReason.Stunned), Is.EqualTo("Estás aturdido."));
            Assert.That(
                RaidInventoryPresenter.ConsumeRejectionMessage(ConsumableFailureReason.AbilityInProgress),
                Is.EqualTo("Hay una habilidad en curso."));
            Assert.That(
                RaidInventoryPresenter.ConsumeRejectionMessage(ConsumableFailureReason.ConsumptionInProgress),
                Is.EqualTo("Ya estás consumiendo un objeto."));
            Assert.That(
                RaidInventoryPresenter.ConsumeRejectionMessage(ConsumableFailureReason.Interrupted),
                Is.EqualTo("Consumo interrumpido."));
        }

        [Test]
        public void AttributeRows_UseTheGameDesignAttributeNames()
        {
            var view = Load(AttributesPrefab).GetComponent<TownAttributeAssignmentView>();
            var names = view.Rows.ToDictionary(row => row.Attribute, row => row.LabelText.text);

            Assert.That(names, Is.EqualTo(new Dictionary<CharacterAttribute, string>
            {
                { CharacterAttribute.Vitality, "Vitalidad" },
                { CharacterAttribute.Resistance, "Resistencia" },
                { CharacterAttribute.Strength, "Fuerza" },
                { CharacterAttribute.Dexterity, "Destreza" },
                { CharacterAttribute.Intelligence, "Inteligencia" },
                { CharacterAttribute.Luck, "Suerte" }
            }));
        }

        // L8: the cells draw no text; the hidden slot labels still carry the same names as the inventory screen.
        [Test]
        public void AttributesEquipmentCells_KeepTheSlotNamesOfTheInventoryScreenInTheirHiddenLabels()
        {
            var labels = Load(AttributesPrefab).GetComponentsInChildren<TownEquipmentSlotView>(true)
                .ToDictionary(slot => slot.Slot, slot => slot.transform.Find("SlotLabel").GetComponent<TMP_Text>().text);

            Assert.That(labels, Is.EqualTo(new Dictionary<EquipmentSlot, string>
            {
                { EquipmentSlot.Helmet, "Casco" },
                { EquipmentSlot.Armor, "Armadura" },
                { EquipmentSlot.Gloves, "Guantes" },
                { EquipmentSlot.Boots, "Botas" },
                { EquipmentSlot.WeaponSetAMainHand, "Set A / Mano principal" },
                { EquipmentSlot.WeaponSetAOffHand, "Set A / Mano secundaria" },
                { EquipmentSlot.WeaponSetBMainHand, "Set B / Mano principal" },
                { EquipmentSlot.WeaponSetBOffHand, "Set B / Mano secundaria" },
                { EquipmentSlot.Necklace, "Collar" }
            }));
        }

        [Test]
        public void AvailablePoints_ReadInSpanishWhenOpenLockedAndUnavailable()
        {
            var view = Object.Instantiate(Load(AttributesPrefab)).GetComponent<TownAttributeAssignmentView>();
            _owned.Add(view.gameObject);
            Assert.That(CharacterAttributeState.TryCreate(10, 5, 5, 5, 5, 5, 3, out var state), Is.True);
            int maximum = ProgressionBalanceDefaults.InitialMaximumAttributeValue;

            Assert.That(TownAttributeAssignmentPresentation.TryCreate(state, maximum, out var open), Is.True);
            view.Present(open);
            Assert.That(view.AvailablePointsText.text, Is.EqualTo("Puntos disponibles: 3"));

            Assert.That(TownAttributeAssignmentPresentation.TryCreate(state, maximum, out var locked, canMutate: false), Is.True);
            view.Present(locked);
            Assert.That(view.AvailablePointsText.text, Is.EqualTo("Puntos disponibles: 3 — Bloqueado mientras estás Listo"));

            view.PresentUnavailable();
            Assert.That(view.AvailablePointsText.text, Is.EqualTo("Puntos disponibles: —"));
        }

        [Test]
        public void Statistics_UseTheGameDesignResourceDefenseAndGemNames()
        {
            var effects = new GemEffectTotals(0f, 0f, 0f, 0.10f, 0.045f, 0.05f, 0.035f, 0.08f, 0.065f);
            var weapon = new TownWeaponStatistics(
                EquipmentSlot.WeaponSetAMainHand, new LootId("arming_sword"), "Espada corta", DamageType.Physical, 30f, 34f);
            var statistics = new TownCharacterStatisticsPresentation(
                new TownStatBreakdown(125, 20), new TownStatBreakdown(100, 0), new TownStatBreakdown(100, 0),
                100, 30, 50f, 23.1f, 12.5f, new[] { weapon }, new TownEquipmentSlotEntry[0], effects);

            IReadOnlyList<TownStatLine> lines = TownCharacterStatisticsLines.Build(statistics);

            Assert.That(lines.Select(line => line.Label), Is.EqualTo(new[]
            {
                "Recursos", "Vida máxima", "Stamina máxima", "Mana máximo",
                "Defensa", "Defensa física", "Defensa mágica",
                "Protección física", "Protección mágica", "Reducción de costo de bloqueo",
                "Armas", "Espada corta", "Velocidad de ataque",
                "Utilidad", "Velocidad de sprint", "Reducción de costo de Mana", "Bonus de Loot"
            }));
            Assert.That(lines.Single(line => line.Label == "Vida máxima").Detail, Is.EqualTo("+20 por equipamiento"));
            Assert.That(lines.Single(line => line.Label == "Defensa física").Detail, Is.EqualTo("50% de reducción"));
            Assert.That(lines.Single(line => line.Label == "Espada corta").Detail, Is.EqualTo("Set A / Mano principal · Físico · base 30"));
            Assert.That(lines.Single(line => line.Label == "Velocidad de ataque").Detail, Is.EqualTo("por gemas"));
        }

        [Test]
        public void Statistics_WithoutWeaponsShowTheSpanishNote()
        {
            var statistics = new TownCharacterStatisticsPresentation(
                new TownStatBreakdown(125, 0), new TownStatBreakdown(100, 0), new TownStatBreakdown(100, 0),
                0, 0, 0f, 0f, 0f, new TownWeaponStatistics[0], new TownEquipmentSlotEntry[0]);

            Assert.That(
                TownCharacterStatisticsLines.Build(statistics).Single(line => line.Kind == TownStatLineKind.Note).Label,
                Is.EqualTo("Sin armas equipadas"));
        }

        [Test]
        public void AbilityText_UsesGameDesignAbbreviationsAndSpanishPhrases()
        {
            Assert.That(
                new[]
                {
                    CharacterAttribute.Vitality, CharacterAttribute.Resistance, CharacterAttribute.Strength,
                    CharacterAttribute.Dexterity, CharacterAttribute.Intelligence, CharacterAttribute.Luck
                }.Select(TownAbilityText.AttributeCode),
                Is.EqualTo(new[] { "VIT", "RES", "FUE", "DES", "INT", "SUE" }));
            Assert.That(TownAbilityText.Cooldown(1f), Is.EqualTo("1 segundo"));
            Assert.That(TownAbilityText.Cooldown(2.5f), Is.EqualTo("2.5 segundos"));
            Assert.That(TownAbilityText.StateBadge(TownAbilityEntryState.Available), Is.EqualTo("Desbloqueada"));
            Assert.That(TownAbilityText.StateBadge(TownAbilityEntryState.Equipped), Is.EqualTo("Equipada"));
            Assert.That(TownAbilityText.StateBadge(TownAbilityEntryState.RequirementsNotMet), Is.EqualTo("Faltan requisitos"));
            Assert.That(TownAbilityText.EquipLabel(UniversalAbilitySlot.Slot1, false), Is.EqualTo("Equipar en Slot 1"));
            Assert.That(TownAbilityText.EquipLabel(UniversalAbilitySlot.Slot2, true), Is.EqualTo("Equipada en Slot 2"));
            Assert.That(
                TownAbilityText.Resource(AbilityResourceType.Stamina) + " | " + TownAbilityText.Resource(AbilityResourceType.Mana),
                Is.EqualTo("Stamina | Mana"));
        }

        [Test]
        public void AbilitiesTab_StaticCopyIsSpanishAndKeepsItsQuickKeys()
        {
            GameObject abilities = Load(AbilitiesPrefab);

            Assert.That(Displayed(Text(abilities, "Content/LoadoutColumn/RequirementTitle")), Is.EqualTo("REQUISITOS DE ATRIBUTOS"));
            Assert.That(Displayed(Text(abilities, "Content/LoadoutColumn/RulesTitle")), Is.EqualTo("REGLAS DE PREPARACIÓN"));
            Assert.That(Displayed(Text(abilities, "Content/LoadoutColumn/PreviewTitle")), Is.EqualTo("VISTA PREVIA DE LA BARRA"));
            Assert.That(Text(abilities, "Content/ListColumn/Filters/FilterAll/Label").text, Is.EqualTo("Todas"));
            Assert.That(Text(abilities, "Content/LoadoutColumn/Subtitle").text, Is.EqualTo("2 Slots Universales de Habilidad"));
            Assert.That(Text(abilities, "Content/LoadoutColumn/Slot1/ClearSlot1Button/Label").text, Is.EqualTo("Quitar"));
            Assert.That(Text(abilities, "Content/LoadoutColumn/LockedNote").text, Does.StartWith("Bloqueado mientras estás Listo."));
            Assert.That(Text(abilities, "UnavailableNote").text, Is.EqualTo("Habilidades no disponibles"));
            Assert.That(Text(abilities, "Content/LoadoutColumn/PreviewKey1").text, Is.EqualTo("Q"));
            Assert.That(Text(abilities, "Content/LoadoutColumn/PreviewKey2").text, Is.EqualTo("E"));
            Assert.That(Text(abilities, "Content/LoadoutColumn/Slot1/Key").text, Is.EqualTo("Q"));
            Assert.That(Text(abilities, "Content/LoadoutColumn/Slot2/Key").text, Is.EqualTo("E"));
        }

        [Test]
        public void OptionsTab_ButtonsAreSpanish()
        {
            GameObject options = Load(OptionsPrefab);

            Assert.That(Text(options, "Actions/SettingsButton/Label").text, Is.EqualTo("Configuración"));
            Assert.That(Text(options, "Actions/ControlsButton/Label").text, Is.EqualTo("Controles"));
            Assert.That(Text(options, "Actions/LogoutButton/Label").text, Is.EqualTo("Cerrar sesión"));
            Assert.That(Text(options, "Actions/ExitButton/Label").text, Is.EqualTo("Salir del juego"));
        }

        [Test]
        public void TabPrefabs_ContainNoEnglishCopy()
        {
            string[] english =
            {
                "Inventory", "Attributes", "Abilities", "Options", "Equipment", "Statistics", "Available", "Points",
                "Vitality", "Resistance", "Strength", "Dexterity", "Intelligence", "Luck", "Helmet", "Armor", "Gloves", "Boots",
                "Unlocked", "Requirement", "Resource", "Description", "Ability", "Empty", "Clear", "Select an", "Settings",
                "Log out", "Exit game", "Locked while", "Can only be", "Equip to", "Loadout", "Preview", "Details", "unavailable"
            };
            var offenders = new List<string>();
            foreach (string path in new[] { MenuPrefab, AttributesPrefab, AbilitiesPrefab, OptionsPrefab })
            {
                foreach (TMP_Text text in Load(path).GetComponentsInChildren<TMP_Text>(true))
                {
                    if (text.transform.GetComponentInParent<SettingsPanelView>(true) != null) continue;
                    string shown = Displayed(text);
                    string hit = english.FirstOrDefault(word => shown.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0);
                    if (hit != null) offenders.Add($"{System.IO.Path.GetFileName(path)}/{text.name}: '{shown}' ({hit})");
                }
            }

            Assert.That(offenders, Is.Empty);
        }

        [Test]
        public void MenuFont_RendersTheSpanishAccentsUsedByTheCopy()
        {
            TMP_Text header = Text(Load(AttributesPrefab), "Content/StatisticsColumn/Title");
            var missing = "áéíóúñÁÉÍÓÚÑ¿¡·—×".Where(ch => !header.font.HasCharacter(ch, true)).ToArray();

            Assert.That(missing, Is.Empty, "Glyphs missing from " + header.font.name);
        }

        [TestCase(SocialPlayerPrefab)]
        public void TownHostedInventory_UsesTheTabAreaEvenly(string socialPrefabPath)
        {
            // Mirrors TownPlayerMenuPresenter.HostContent: the inventory screen root is stretched into the tab content root.
            var social = (GameObject)PrefabUtility.InstantiatePrefab(Load(socialPrefabPath));
            _owned.Add(social);
            PrefabUtility.UnpackPrefabInstance(social, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            var presenter = social.GetComponentInChildren<TownPlayerMenuPresenter>(true);
            var menuPrefab = (TownPlayerMenuView)new SerializedObject(presenter).FindProperty("_viewPrefab").objectReferenceValue;
            var canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            _owned.Add(canvas);
            TownPlayerMenuView menu = Object.Instantiate(menuPrefab, canvas.transform, false);
            var menuRoot = (RectTransform)menu.transform;
            menuRoot.anchorMin = Vector2.zero; menuRoot.anchorMax = Vector2.one;
            menuRoot.offsetMin = menuRoot.offsetMax = Vector2.zero;
            menu.SetOpen(true);

            var inventory = social.GetComponentInChildren<RaidInventoryView>(true);
            inventory.SetScreenVisible(true);
            inventory.SetEquipmentPanelVisible(true);
            inventory.SetContainerPanelVisible(false);
            RectTransform screen = inventory.ScreenRootRect;
            screen.SetParent(menu.ContentRoot, false);
            screen.localScale = Vector3.one;
            screen.anchorMin = Vector2.zero; screen.anchorMax = Vector2.one;
            screen.offsetMin = screen.offsetMax = Vector2.zero;
            screen.gameObject.SetActive(true);
            var row = (RectTransform)screen.Find("PanelsRow");
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(row);

            var frame = (RectTransform)menu.transform.Find("Window/Frame/ContentFrame");
            float left = float.MaxValue, right = float.MinValue;
            var corners = new Vector3[4];
            foreach (Transform child in row)
            {
                if (!child.gameObject.activeSelf) continue;
                ((RectTransform)child).GetWorldCorners(corners);
                left = Mathf.Min(left, frame.InverseTransformPoint(corners[0]).x);
                right = Mathf.Max(right, frame.InverseTransformPoint(corners[2]).x);
            }

            float leftMargin = left - frame.rect.xMin;
            float rightMargin = frame.rect.xMax - right;
            Assert.That(leftMargin, Is.InRange(0f, 12f), "Empty strip on the left of the Equipamiento panel.");
            Assert.That(rightMargin, Is.InRange(0f, 12f), "Empty strip on the right of the Quick Slots column.");
            Assert.That(leftMargin, Is.EqualTo(rightMargin).Within(1f), "The panels must sit centered in the tab area.");
        }

        [Test]
        public void RaidHostedInventory_DocksTheColumn_AndOnlyTheTownTabKeepsTheSpreadRow()
        {
            // US-95 T8 unit 2 (replaces RaidHostedInventory_KeepsTheScreenSpacing, which pinned the Raid host to the shared row
            // spacing): the Raid host no longer uses the row at all. It switches the row's layout group off and docks the panels
            // as one right-hand column (RaidInventoryColumnLayoutTests measures it); the spread row, with the shared spacing,
            // is now the Town tab's arrangement alone.
            HorizontalLayoutGroup Row(string path) => Load(path).GetComponentsInChildren<HorizontalLayoutGroup>(true)
                .Single(group => group.name == "PanelsRow");

            Assert.That(Row(GameplayHudPrefab).enabled, Is.False, "The Raid host docks the column by hand, not through the row.");
            Assert.That(Row(SocialPlayerPrefab).enabled, Is.True, "Only the Town tab spreads the panels.");
            Assert.That(Row(SocialPlayerPrefab).spacing, Is.EqualTo(Row(InventoryPrefab).spacing),
                "The Town hosting keeps the shared inventory screen spacing.");
        }
    }
}
#endif
