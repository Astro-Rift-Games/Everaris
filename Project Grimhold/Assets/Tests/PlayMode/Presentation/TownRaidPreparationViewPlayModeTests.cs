#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Presentation
{
    /// <summary>The authored preparation panel prefab: Waiting-state regions, tooltips, footer and button states.</summary>
    public sealed class TownRaidPreparationViewPlayModeTests
    {
        private const string PrefabPath = "Assets/Prefabs/TownRaidPreparationView.prefab";
        private const string LootPath = "Assets/Scriptable Objects/Loot/Definitions/";
        private GameObject _instance;
        private GameObject _eventSystemObject;
        private TownRaidPreparationView _view;
        private TownRaidPreparationWaitingPanelView _panel;
        private FakePreparedEquipmentReader _reader;

        [SetUp]
        public void SetUp()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            Assert.That(prefab, Is.Not.Null, PrefabPath);
            _instance = Object.Instantiate(prefab);
            _view = _instance.GetComponent<TownRaidPreparationView>();
            Assert.That(_view, Is.Not.Null);
            _view.Open();
            Assert.That(_view.IsPanelOpen, Is.True);
            _panel = _view.WaitingPanel;
            Assert.That(_panel, Is.Not.Null, "The prefab must author the Waiting-state panel.");
            if (EventSystem.current == null)
                _eventSystemObject = new GameObject("PreparationTestEventSystem", typeof(EventSystem));
            _reader = new FakePreparedEquipmentReader { ObservedEquipmentRevision = 1 };
            _reader.Definitions[EquipmentSlot.WeaponSetAMainHand] = LoadLoot("GreatHammer");
            // Set A off hand is intentionally empty: the two-handed main hand reserves it visually.
            _reader.Definitions[EquipmentSlot.Helmet] = LoadLoot("HeavyArmorHelmet");
            _reader.Definitions[EquipmentSlot.Armor] = LoadLoot("HeavyArmorBreastplate");
            _reader.Definitions[EquipmentSlot.Gloves] = LoadLoot("HeavyArmorGauntlets");
            _reader.Definitions[EquipmentSlot.Boots] = LoadLoot("HeavyArmorLegPlate");
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_instance);
            if (_eventSystemObject != null) Object.DestroyImmediate(_eventSystemObject);
        }

        // ---------------------------------------------------------------- structure and text hierarchy

        [Test]
        public void Panel_AuthorsTheMockupTexts()
        {
            // Literal strings from the mockup/spec: the prefab must carry exactly these, not whatever the constants hold.
            var texts = PanelTexts().Select(t => t.text).ToList();
            foreach (string expected in new[]
            {
                "Tablón de la expedición",
                "Preparación en el Pueblo · Expedición de hasta 16 participantes",
                "CÓDIGO DE LA RAID",
                "Copiar",
                "Cerrar",
                "Host de la Raid",
                "en la Raid",
                "Tu equipo",
                "LOS DEMÁS EQUIPOS",
                "PARA INICIAR LA EXPEDICIÓN",
                "Cambiar",
                "Equipos provisionales: siguen a las Party y se fijan al iniciar la expedición.",
                "Abandonar",
                "Iniciar Expedición",
                "Esperando al Host de la Raid"
            })
            {
                Assert.That(texts, Does.Contain(expected));
            }
        }

        [Test]
        public void Panel_EveryTextIsAlagardAndAtLeastTheMinimumSizeExceptTheSharedTooltip()
        {
            foreach (TMP_Text text in PanelTexts())
            {
                Assert.That(text.fontSize, Is.GreaterThanOrEqualTo(TownRaidPreparationTextStyle.MinimumFontSize),
                    Path(text.transform));
                Assert.That(text.font.name, Is.EqualTo("alagard SDF"), Path(text.transform));
            }

            TMP_Text title = PanelTexts().Single(t => t.text == TownRaidPreparationPanelRules.Title);
            Assert.That(title.fontSize, Is.EqualTo(TownRaidPreparationTextStyle.Size(TownRaidPreparationTextRole.Title)));
            Assert.That(title.color, Is.EqualTo(TownRaidPreparationTextStyle.TextColor(TownRaidPreparationTextRole.Title)));
        }

        [Test]
        public void Panel_ButtonsCarryTheirRoleAndEveryButtonKeepsSpriteSwap()
        {
            Assert.That(Style(Field<Button>(_panel, "_startButton")).Role, Is.EqualTo(TownRaidPreparationButtonRole.Primary));
            Assert.That(Style(Field<Button>(_panel, "_leaveButton")).Role, Is.EqualTo(TownRaidPreparationButtonRole.Destructive));
            Assert.That(Style(Field<Button>(_panel, "_readyButton")).Role, Is.EqualTo(TownRaidPreparationButtonRole.Normal));
            foreach (Button button in PanelRoot().GetComponentsInChildren<Button>(true))
                Assert.That(button.transition, Is.EqualTo(Selectable.Transition.SpriteSwap), button.name);
        }

        // ---------------------------------------------------------------- Waiting-state rendering

        [Test]
        public void Present_FillsHeaderReadyRowChecklistAndFooter()
        {
            Present(16, localIndex: 3, ready: i => i != 3 && i < 11, party: i => i == 3 || i == 5 ? (7, 2) : (0, 0));

            Assert.That(Field<TMP_Text>(_panel, "_codeText").text, Is.EqualTo("100 002"));
            Assert.That(Field<TMP_Text>(_panel, "_hostNameText").text, Is.EqualTo("Member 0"));
            Assert.That(Field<TMP_Text>(_panel, "_hostCaptionText").text, Is.EqualTo("Solo el Host puede iniciar"));
            Assert.That(Field<TMP_Text>(_panel, "_readySummaryText").text, Is.EqualTo("10 de 16 listos"));
            Assert.That(Field<TMP_Text>(_panel, "_capacityValueText").text, Is.EqualTo("16 / 16"));
            Color readyColor = TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Ready);
            Assert.That(ActiveSegments().Count(segment => segment.color == readyColor), Is.EqualTo(10));
            Assert.That(ActiveSegments(), Has.Count.EqualTo(16));

            string[] checklist = Field<TMP_Text[]>(_panel, "_checklistTexts").Select(t => t.text).ToArray();
            Assert.That(checklist[0], Is.EqualTo("Tu arma equipada"));
            Assert.That(checklist[1], Is.EqualTo("Participantes listos: 10 de 16"));
            Assert.That(checklist[2], Is.EqualTo("Inicia el Host de la Raid: Member 0"));
            Assert.That(checklist[3], Is.EqualTo("Fuego amigo: Desactivado"));
            Assert.That(Footer().text, Is.EqualTo("No se puede iniciar: faltás vos y 5 más."));
        }

        [Test]
        public void Present_ReadySegmentsPutTheLocalTeamFirstAndColourByReadiness()
        {
            // Local is member 3 (Duo with 5). Ready: 1, 2 and 5.
            Present(6, localIndex: 3, ready: i => i == 1 || i == 2 || i == 5, party: i => i == 3 || i == 5 ? (7, 2) : (0, 0));

            Color ready = TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Ready);
            Color pending = TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Pending);
            Assert.That(ActiveSegments().Select(s => s.color).ToArray(),
                Is.EqualTo(new[] { pending, ready, pending, ready, ready, pending }));
        }

        [Test]
        public void Present_LocalTeamShowsBigCardsAndOtherTeamsShowBoxesWithHeaderState()
        {
            // Local Duo (0 and 1) + one ready Solo + a Duo with one ready member.
            Present(5, localIndex: 0, ready: i => i == 1 || i == 2 || i == 3,
                party: i => i <= 1 ? (1, 2) : i >= 3 ? (2, 2) : (0, 0));

            var localCards = LocalCards();
            Assert.That(localCards.Count(c => c.gameObject.activeSelf), Is.EqualTo(2));
            Assert.That(Field<TMP_Text>(_panel, "_localTeamKindText").text, Is.EqualTo("Dúo"));
            Assert.That(Field<TMP_Text>(localCards[0], "_stateText").text, Is.EqualTo("Preparando · vos"));
            Assert.That(Field<TMP_Text>(localCards[1], "_stateText").text, Is.EqualTo("Listo"));
            Assert.That(Field<GameObject>(localCards[0], "_hostIndicator").activeSelf, Is.True);

            var boxes = ActiveBoxes();
            Assert.That(boxes, Has.Count.EqualTo(2));
            Assert.That(Field<TMP_Text>(boxes[0], "_kindText").text, Is.EqualTo("Solo"));
            Assert.That(Field<TMP_Text>(boxes[0], "_stateText").text, Is.EqualTo("Listo"));
            Assert.That(Field<TMP_Text>(boxes[1], "_kindText").text, Is.EqualTo("Dúo"));
            Assert.That(Field<TMP_Text>(boxes[1], "_stateText").text, Is.EqualTo("1 de 2"));
            Assert.That(boxes[1].ActiveCardCount, Is.EqualTo(2));
            Assert.That(Field<TMP_Text>(_panel, "_otherTeamsSummaryText").text, Is.EqualTo("2 equipos · 1 dúo, 1 solo"));
        }

        [Test]
        public void Present_PoolsLocalCardsAndTeamBoxesWithoutDestroyingThem()
        {
            Present(10, 0, ready: _ => false);
            var cards = LocalCards();
            var boxes = AllBoxes();
            Assert.That(ActiveBoxes(), Has.Count.EqualTo(9));

            Present(3, 0, ready: _ => false);
            Assert.That(ActiveBoxes(), Has.Count.EqualTo(2));
            Assert.That(AllBoxes(), Is.EqualTo(boxes), "Shrinking retains the pooled boxes.");
            Assert.That(LocalCards(), Is.EqualTo(cards));

            _view.PresentNoPreparation();
            Present(10, 0, ready: _ => false);
            Assert.That(AllBoxes(), Is.EqualTo(boxes), "Growing again reuses the pool.");
        }

        [UnityTest]
        public IEnumerator Present_SixteenSoloRosterScrollsInsideTheOtherTeamsViewport()
        {
            Present(16, 0, ready: _ => false);
            Assert.That(ActiveBoxes(), Has.Count.EqualTo(15));
            Assert.That(Field<TMP_Text>(_panel, "_otherTeamsSummaryText").text, Is.EqualTo("15 equipos · 15 solos"));

            var scroll = Field<ScrollRect>(_panel, "_otherTeamsScroll");
            Assert.That(scroll.vertical, Is.True);
            Assert.That(scroll.horizontal, Is.False);
            Assert.That(scroll.content, Is.SameAs(Field<RectTransform>(_panel, "_otherTeamsContainer")));
            Assert.That(scroll.viewport.GetComponent<RectMask2D>(), Is.Not.Null);
            Assert.That(scroll.verticalScrollbar, Is.Not.Null);

            yield return null;
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);
            Assert.That(scroll.content.rect.height, Is.GreaterThan(scroll.viewport.rect.height),
                "15 team boxes must overflow the viewport so the area scrolls instead of clipping.");
        }

        [Test]
        public void Present_GuestSeesTheInfoBoxAndNoStartOrFriendlyFireChange()
        {
            Present(4, 2, ready: _ => true);

            Assert.That(Field<Button>(_panel, "_startButton").gameObject.activeSelf, Is.False);
            Assert.That(Field<GameObject>(_panel, "_waitingForHostRoot").activeSelf, Is.True);
            Assert.That(Field<Button>(_panel, "_friendlyFireButton").gameObject.activeSelf, Is.False);
            Assert.That(Field<TMP_Text>(_panel, "_hostCaptionText").text, Is.EqualTo("Solo el Host puede iniciar"));
            Assert.That(Footer().text, Is.EqualTo("Todos listos. Falta que el Host inicie la expedición."));
        }

        [Test]
        public void Present_HostSeesStartAndFriendlyFireChangeAndNoInfoBox()
        {
            Present(4, 0, ready: _ => true);

            Assert.That(Field<Button>(_panel, "_startButton").gameObject.activeSelf, Is.True);
            Assert.That(Field<Button>(_panel, "_startButton").interactable, Is.True);
            Assert.That(Field<GameObject>(_panel, "_waitingForHostRoot").activeSelf, Is.False);
            Assert.That(Field<Button>(_panel, "_friendlyFireButton").gameObject.activeSelf, Is.True);
            Assert.That(Field<TMP_Text>(_panel, "_hostCaptionText").text, Is.EqualTo("Sos el Host: vos iniciás"));
            Assert.That(Footer().text, Is.EqualTo("Todos listos. Podés iniciar la expedición."));
        }

        [Test]
        public void Present_ReadyButtonTogglesBetweenEstoyListoAndCancelarListo()
        {
            var ready = Field<Button>(_panel, "_readyButton");
            Present(3, 1, ready: _ => false);
            Assert.That(ready.GetComponentInChildren<TMP_Text>().text, Is.EqualTo("Estoy Listo"));
            Present(3, 1, ready: _ => true);
            Assert.That(ready.GetComponentInChildren<TMP_Text>().text, Is.EqualTo("Cancelar Listo"));
        }

        [Test]
        public void Present_FriendlyFireUsesANeutralIconAndMissingWeaponAFailedOne()
        {
            Present(2, 1, ready: _ => false, weapon: TownRaidPreparationPresentation.WeaponReadiness.Missing, friendlyFire: true);

            Image[] icons = Field<Image[]>(_panel, "_checklistIcons");
            Assert.That(icons[0].sprite, Is.SameAs(TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Cross)));
            Assert.That(icons[3].sprite, Is.SameAs(TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Info)));
            Assert.That(Field<TMP_Text[]>(_panel, "_checklistTexts")[3].text, Is.EqualTo("Fuego amigo: Activado"));
            Assert.That(Footer().text, Is.EqualTo(TownRaidPreparationFooterRules.WeaponRequiredMessage));
        }

        // ---------------------------------------------------------------- notices and awaiting party

        [Test]
        public void Notices_GoToTheFooterAndNeverWipeTheChecklistOrRoster()
        {
            Present(4, 0, ready: i => i != 3);
            string[] checklist = Field<TMP_Text[]>(_panel, "_checklistTexts").Select(t => t.text).ToArray();

            _view.ShowActionRejected(TownRaidPreparationActionResult.NotAllMembersReady);

            Assert.That(Footer().text, Is.EqualTo("Todos los integrantes deben marcar Listo antes de iniciar."));
            Assert.That(Footer().color, Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Failed)));
            Assert.That(Field<TMP_Text[]>(_panel, "_checklistTexts").Select(t => t.text).ToArray(), Is.EqualTo(checklist));
            Assert.That(LocalCards().Count(c => c.gameObject.activeSelf), Is.EqualTo(1));
            Assert.That(ActiveBoxes(), Has.Count.EqualTo(3));
        }

        [Test]
        public void Notices_ACancellationIsPendingAndARefusalIsFailedInTheFooter()
        {
            // The same tones the no-preparation notice line uses for the same two kinds of notice.
            Present(3, 1, ready: _ => false);

            _view.ShowCancellationNotice(TownRaidPreparationCancelReason.MemberDisconnected);
            Assert.That(Footer().text, Is.EqualTo("Se canceló la expedición: un integrante se desconectó."));
            Assert.That(Footer().color, Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Pending)));

            Present(3, 1, ready: _ => false);
            _view.ShowActionRejected(TownRaidPreparationActionResult.NotAllMembersReady);
            Assert.That(Footer().color, Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Failed)));
        }

        [Test]
        public void PreparationRejected_ShowsTheWeaponMessageInTheFooterUntilTheLocalMemberIsReady()
        {
            Present(3, 1, ready: _ => false, weapon: TownRaidPreparationPresentation.WeaponReadiness.Ready);
            _view.ShowPreparationRejected(ExpeditionPreparationResult.PreparedWeaponRequired);
            Assert.That(Footer().text, Is.EqualTo(TownRaidPreparationFooterRules.WeaponRequiredMessage));

            Present(3, 1, ready: i => i == 1);
            Assert.That(Footer().text, Does.Not.Contain("arma equipada"), "Marking Ready resolves the rejection.");
        }

        [Test]
        public void AwaitingPartyCompletion_IsVisibleInTheFooterAndLocksReadyAndStart()
        {
            var ready = Field<Button>(_panel, "_readyButton");
            var start = Field<Button>(_panel, "_startButton");

            Present(2, 1, awaitingPartyCompletion: true, ready: _ => false);
            Assert.That(Footer().text, Is.EqualTo("Tu compañero sigue en la Dungeon. Esperá a que termine su expedición."));
            Assert.That(ready.interactable, Is.False, "A NotReady member cannot become Ready while the partner is in the Dungeon.");
            _view.SetBusy(false);
            Assert.That(ready.interactable, Is.False, "Clearing a busy state must not lift the lock.");

            Present(1, 0, awaitingPartyCompletion: true, ready: _ => true);
            Assert.That(start.interactable, Is.False, "The Host cannot start while the partner is in the Dungeon.");
            Assert.That(ready.interactable, Is.True, "A Ready member may still cancel Ready.");

            Present(2, 1, ready: _ => false);
            Assert.That(ready.interactable, Is.True);
            Assert.That(Footer().text, Does.Not.Contain(TownRaidPreparationView.AwaitingPartyCompletionMessage));
        }

        [Test]
        public void PresentNoPreparation_ShowsTheCompactPanelAndPresentPreparationTheLargeOne()
        {
            var noPreparation = Field<GameObject>(_view, "_noPreparationPanel");
            var preparation = Field<GameObject>(_view, "_preparationPanel");
            Assert.That(noPreparation.activeSelf, Is.True);
            Assert.That(preparation.activeSelf, Is.False);

            Present(2, 0, ready: _ => false);
            Assert.That(noPreparation.activeSelf, Is.False);
            Assert.That(preparation.activeSelf, Is.True);

            _view.PresentNoPreparation(true);
            Assert.That(noPreparation.activeSelf, Is.True);
            Assert.That(preparation.activeSelf, Is.False);
            Assert.That(Field<Button>(_view, "_createButton").interactable, Is.False);
            Assert.That(Field<TMP_Text>(_view, "_statusText").text, Does.Contain(TownRaidPreparationView.AwaitingPartyCompletionMessage));

            _view.PresentNoPreparation();
            Assert.That(Field<Button>(_view, "_createButton").interactable, Is.True);
            Assert.That(Field<Button>(_view, "_joinButton").interactable, Is.True);
        }

        // ---------------------------------------------------------------- cards and tooltips

        [Test]
        public void Cards_ShowNamesReadinessHostAndReservedSummaryIcons()
        {
            Present(2, 1, ready: i => i == 0);
            var cards = LocalCards().Concat(AllBoxes().SelectMany(b => b.GetComponentsInChildren<TownRaidPreparationMemberCardView>(true)))
                .Where(c => c.gameObject.activeInHierarchy).ToArray();
            Assert.That(cards, Has.Length.EqualTo(2));
            foreach (var card in cards)
            {
                AssertIcon(Field<Image>(card, "_mainHandIcon"), _reader.Definitions[EquipmentSlot.WeaponSetAMainHand]);
                var offHand = Field<Image>(card, "_offHandIcon");
                AssertIcon(offHand, _reader.Definitions[EquipmentSlot.WeaponSetAMainHand]);
                Assert.That(offHand.color.a, Is.LessThan(1f));
                AssertIcon(Field<Image>(card, "_armorIcon"), _reader.Definitions[EquipmentSlot.Armor]);
            }

            var local = cards.Single(c => Field<TMP_Text>(c, "_nameText").text == "Member 1");
            Assert.That(Field<TMP_Text>(local, "_stateText").text, Is.EqualTo("Preparando · vos"));
            Assert.That(Field<TMP_Text>(local, "_stateText").color,
                Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Pending)));
            Assert.That(Field<GameObject>(cards.Single(c => c != local), "_hostIndicator").activeSelf, Is.True);
        }

        [Test]
        public void Tooltip_OnRemoteCardIconShowsAnchorsToTheIconAndClosesOnExit()
        {
            Present(2, 0, ready: _ => false);
            var tooltip = Field<EquipmentTooltipView>(_panel, "_tooltip");
            var remoteCard = AllBoxes().SelectMany(b => b.GetComponentsInChildren<TownRaidPreparationMemberCardView>(false)).Single();
            var pointer = new PointerEventData(EventSystem.current);
            var hover = Field<TownRaidPreparationEquipmentHover>(remoteCard, "_armorHover");
            Assert.That(tooltip.IsOpen, Is.False);

            hover.OnPointerEnter(pointer);
            Assert.That(tooltip.IsOpen, Is.True);
            Assert.That(tooltip.CurrentAnchor, Is.SameAs(hover.Anchor));
            hover.OnPointerExit(pointer);
            Assert.That(tooltip.IsOpen, Is.False);
        }

        [Test]
        public void Tooltip_OnLocalCardIconAlsoShowsAndEmptySlotsShowNone()
        {
            _reader.Definitions.Remove(EquipmentSlot.Armor);
            Present(2, 0, ready: _ => false);
            var tooltip = Field<EquipmentTooltipView>(_panel, "_tooltip");
            var pointer = new PointerEventData(EventSystem.current);
            var card = LocalCards()[0];

            Field<TownRaidPreparationEquipmentHover>(card, "_mainHandHover").OnPointerEnter(pointer);
            Assert.That(tooltip.IsOpen, Is.True);
            Field<TownRaidPreparationEquipmentHover>(card, "_mainHandHover").OnPointerExit(pointer);

            var empty = Field<TownRaidPreparationEquipmentHover>(card, "_armorHover");
            Assert.That(empty.Definition, Is.Null);
            empty.OnPointerEnter(pointer);
            Assert.That(tooltip.IsOpen, Is.False);
            empty.OnPointerExit(pointer);
        }

        [Test]
        public void Tooltip_ClosesWhenThePanelRefreshesAndWhenItCloses()
        {
            Present(2, 0, ready: _ => false);
            var tooltip = Field<EquipmentTooltipView>(_panel, "_tooltip");
            var pointer = new PointerEventData(EventSystem.current);
            var hover = Field<TownRaidPreparationEquipmentHover>(LocalCards()[0], "_mainHandHover");

            hover.OnPointerEnter(pointer);
            Assert.That(tooltip.IsOpen, Is.True);
            Present(2, 0, ready: _ => true);
            Assert.That(tooltip.IsOpen, Is.False, "A refresh hides the tooltip.");

            hover.OnPointerEnter(pointer);
            Assert.That(tooltip.IsOpen, Is.True);
            _view.Close();
            Assert.That(tooltip.IsOpen, Is.False);

            _view.Open();
            hover.OnPointerEnter(pointer);
            _view.PresentNoPreparation();
            Assert.That(tooltip.IsOpen, Is.False);
        }

        [Test]
        public void EquipmentIcons_AreTheOnlyRaycastTargetsOfACardSummaryRow()
        {
            Present(2, 0, ready: _ => false);
            var card = LocalCards()[0];
            foreach (string field in new[] { "_mainHandHover", "_offHandHover", "_armorHover" })
            {
                var hover = Field<TownRaidPreparationEquipmentHover>(card, field);
                Assert.That(hover.GetComponent<Graphic>().raycastTarget, Is.True, field + " must receive the pointer.");
            }
        }

        // ---------------------------------------------------------------- disabled buttons

        [UnityTest]
        public IEnumerator DisabledButtons_ReadQuieterThanEnabledOnes()
        {
            Present(3, 0, ready: _ => true);
            var ready = Field<Button>(_panel, "_readyButton");
            var style = Style(ready);
            var label = ready.GetComponentInChildren<TMP_Text>();
            yield return null;
            Assert.That(label.color, Is.EqualTo(TownRaidPreparationButtonStyle.LabelColor(style.Role, true)));

            _view.SetBusy(true);
            yield return null;
            Assert.That(ready.interactable, Is.False);
            Assert.That(label.color, Is.EqualTo(TownRaidPreparationButtonStyle.LabelColor(style.Role, false)));
            Assert.That(ready.targetGraphic.color, Is.EqualTo(TownRaidPreparationButtonStyle.FrameTint(false)));

            _view.SetBusy(false);
            yield return null;
            Assert.That(label.color, Is.EqualTo(TownRaidPreparationButtonStyle.LabelColor(style.Role, true)));
        }

        // ---------------------------------------------------------------- no-preparation state (mockup 1 and 1b)

        [Test]
        public void NoPreparation_AuthorsTheMockupTextsWithTheSharedStyles()
        {
            var texts = NoPreparationRoot().GetComponentsInChildren<TMP_Text>(true).Select(t => t.text).ToList();
            foreach (string expected in new[]
            {
                "Tablón de la expedición",
                "Creá una Raid o ingresá el código de una existente",
                "Cerrar",
                "Crear una Raid",
                "Vas a ser el Host de la Raid.",
                "Vas a recibir un código de 6 números para compartirlo con quien quieras.",
                "Entran hasta 16 participantes.",
                "Crear Raid",
                "Unirse a una Raid",
                "Código de 6 números",
                "Te lo comparte quien creó la Raid.",
                "Unirse con este código",
                "Tu Party",
                "La Party no entra sola a la Raid: cada integrante se une con el código.",
                "Volver a la raid",
                "Descartar reconexión"
            })
            {
                Assert.That(texts, Does.Contain(expected));
            }

            foreach (TMP_Text text in NoPreparationRoot().GetComponentsInChildren<TMP_Text>(true).Where(t => !string.IsNullOrEmpty(t.text)))
            {
                Assert.That(text.fontSize, Is.GreaterThanOrEqualTo(TownRaidPreparationTextStyle.MinimumFontSize), Path(text.transform));
                Assert.That(text.font.name, Is.EqualTo("alagard SDF"), Path(text.transform));
            }

            Assert.That(Style(Field<Button>(_view, "_createButton")).Role, Is.EqualTo(TownRaidPreparationButtonRole.Primary));
            Assert.That(Style(Field<Button>(_view, "_joinButton")).Role, Is.EqualTo(TownRaidPreparationButtonRole.Normal));
            Assert.That(Style(Field<Button>(_view, "_reconnectButton")).Role, Is.EqualTo(TownRaidPreparationButtonRole.Primary));
            Assert.That(Style(Field<Button>(_view, "_discardReconnectButton")).Role, Is.EqualTo(TownRaidPreparationButtonRole.Destructive));
            foreach (Button button in NoPreparationRoot().GetComponentsInChildren<Button>(true))
                Assert.That(button.transition, Is.EqualTo(Selectable.Transition.SpriteSwap), button.name);
        }

        [Test]
        public void CodeInput_AcceptsDigitsOnlyAndShowsOneDigitPerCell()
        {
            _view.PresentNoPreparation();
            var input = Field<TMP_InputField>(_view, "_codeInput");

            input.text = "48a2-91";

            Assert.That(input.text, Is.EqualTo("48291"), "letters and signs never reach the code");
            Assert.That(Digits().Select(d => d.text).ToArray(), Is.EqualTo(new[] { "4", "8", "2", "9", "1", string.Empty }));
            Assert.That(Digits(), Has.Length.EqualTo(RaidCode.Length));

            input.text = "4829137";
            Assert.That(input.text, Is.EqualTo("482913"));
            Assert.That(Digits().Select(d => d.text).ToArray(), Is.EqualTo(new[] { "4", "8", "2", "9", "1", "3" }));

            input.text = string.Empty;
            Assert.That(Digits().All(d => d.text.Length == 0), Is.True);
        }

        [UnityTest]
        public IEnumerator CodeInput_FocusMarksTheNextEmptyCell()
        {
            _view.PresentNoPreparation();
            var input = Field<TMP_InputField>(_view, "_codeInput");
            var cells = Field<Image[]>(CodeCells(), "_cells");
            Sprite empty = Field<Sprite>(CodeCells(), "_emptySprite");
            Sprite filled = Field<Sprite>(CodeCells(), "_filledSprite");
            Sprite active = Field<Sprite>(CodeCells(), "_activeSprite");
            input.text = "48";
            Assert.That(cells.Select(c => c.sprite).ToArray(), Is.EqualTo(new[] { filled, filled, empty, empty, empty, empty }));

            input.ActivateInputField();
            yield return null;
            yield return null;
            Assert.That(input.isFocused, Is.True);
            Assert.That(cells.Select(c => c.sprite).ToArray(), Is.EqualTo(new[] { filled, filled, active, empty, empty, empty }));

            input.DeactivateInputField();
            yield return null;
            Assert.That(cells.Select(c => c.sprite).ToArray(), Is.EqualTo(new[] { filled, filled, empty, empty, empty, empty }));
        }

        [Test]
        public void Join_WithFewerThanSixDigitsShowsTheValidationInFailedTone()
        {
            _view.PresentNoPreparation();
            string joined = null;
            _view.JoinRequested += code => joined = code;
            var input = Field<TMP_InputField>(_view, "_codeInput");
            var helper = Field<TMP_Text>(NoPreparation(), "_codeHelperText");
            Assert.That(helper.text, Is.EqualTo(TownRaidPreparationNoPreparationRules.CodeHelper));

            input.text = "4829";
            Field<Button>(_view, "_joinButton").onClick.Invoke();

            Assert.That(joined, Is.Null, "an incomplete code never reaches the directory");
            Assert.That(helper.text, Is.EqualTo("El código debe tener exactamente 6 números."));
            Assert.That(helper.color, Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Failed)));
            Assert.That(NoticeRoot().activeSelf, Is.False, "the validation lives under the field, not in the notice line");

            input.text = "48291";
            Assert.That(helper.text, Is.EqualTo(TownRaidPreparationNoPreparationRules.CodeHelper), "typing clears the validation");
            Assert.That(helper.color, Is.Not.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Failed)));

            input.text = "482913";
            Field<Button>(_view, "_joinButton").onClick.Invoke();
            Assert.That(joined, Is.EqualTo("482913"));
        }

        [Test]
        public void Create_RaisesTheCreateIntentWithoutACode()
        {
            _view.PresentNoPreparation();
            int created = 0;
            _view.CreateRequested += _ => created++;

            Field<Button>(_view, "_createButton").onClick.Invoke();

            Assert.That(created, Is.EqualTo(1));
        }

        [Test]
        public void NoPreparation_PartyBlockShowsTheDuoHeadlinePortraitsAndTheRule()
        {
            _view.PresentNoPreparation(false, Summary("Aldric", "Kael"));

            Assert.That(PartyRoot().activeSelf, Is.True);
            Assert.That(Field<TMP_Text>(NoPreparation(), "_partyHeadlineText").text, Is.EqualTo("Dúo con Kael"));
            Assert.That(Field<Image>(NoPreparation(), "_partyKindIcon").sprite, Is.SameAs(TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Duo)));
            var cards = ActivePartyCards();
            Assert.That(cards.Select(c => Field<TMP_Text>(c, "_nameText").text).ToArray(), Is.EqualTo(new[] { "Aldric · vos", "Kael" }));
            Assert.That(cards.All(c => !Field<GameObject>(c, "_summaryRoot").activeSelf), Is.True, "the party block shows portraits, not equipment");
            Assert.That(Field<TMP_Text>(NoPreparation(), "_partyRuleText").text, Is.EqualTo(TownRaidPreparationNoPreparationRules.PartyRule));
        }

        [Test]
        public void NoPreparation_PartyBlockForSoloAndNone_ReusesItsPortraits()
        {
            _view.PresentNoPreparation(false, Summary("Aldric", "Kael"));
            var pooled = PartyCards();

            _view.PresentNoPreparation(false, Summary("Aldric", null));
            Assert.That(PartyRoot().activeSelf, Is.True);
            Assert.That(Field<TMP_Text>(NoPreparation(), "_partyHeadlineText").text, Is.EqualTo("Solo"));
            Assert.That(Field<Image>(NoPreparation(), "_partyKindIcon").sprite, Is.SameAs(TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Solo)));
            Assert.That(ActivePartyCards().Select(c => Field<TMP_Text>(c, "_nameText").text).ToArray(), Is.EqualTo(new[] { "Aldric · vos" }));
            Assert.That(PartyCards(), Is.EqualTo(pooled), "portraits are pooled, never rebuilt");

            _view.PresentNoPreparation(false, TownRaidPreparationPartySummary.None);
            Assert.That(PartyRoot().activeSelf, Is.False, "without a resolved Town party the block is hidden rather than guessed");

            _view.PresentNoPreparation();
            Assert.That(PartyRoot().activeSelf, Is.False);
        }

        [Test]
        public void NoPreparation_AwaitingPartyLocksCreateAndJoinWithAPendingNotice()
        {
            _view.PresentNoPreparation(true, Summary("Aldric", "Kael"));

            Assert.That(Field<Button>(_view, "_createButton").interactable, Is.False);
            Assert.That(Field<Button>(_view, "_joinButton").interactable, Is.False);
            Assert.That(NoticeRoot().activeSelf, Is.True);
            Assert.That(Notice().text, Does.Contain("Tu compañero sigue en la Dungeon. Esperá a que termine su expedición."));
            Assert.That(Notice().color, Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Pending)));
            _view.SetBusy(false);
            Assert.That(Field<Button>(_view, "_createButton").interactable, Is.False, "Clearing a busy state must not lift the lock.");

            _view.PresentNoPreparation(false, Summary("Aldric", "Kael"));
            Assert.That(Field<Button>(_view, "_createButton").interactable, Is.True);
            Assert.That(NoticeRoot().activeSelf, Is.False, "the default hint lives in the subtitle");
        }

        [Test]
        public void NoPreparation_NoticesUseTheNoticeLineAndKeepTheColumns()
        {
            _view.PresentNoPreparation();
            _view.ShowActionRejected(TownRaidPreparationActionResult.CodeNotFound);
            Assert.That(NoticeRoot().activeSelf, Is.True);
            Assert.That(Notice().text, Is.EqualTo("No existe ninguna preparación con ese código."),
                "the default hint is the subtitle's job and is not repeated under a notice");
            Assert.That(Notice().color, Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Failed)));
            Assert.That(ColumnsRoot().activeSelf, Is.True);

            _view.Open();
            _view.PresentNoPreparation();
            _view.ShowCancellationNotice(TownRaidPreparationCancelReason.HostLeft);
            Assert.That(Notice().text, Does.Contain("El Host abandonó la preparación. La sala fue disuelta."));
            Assert.That(Notice().color, Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Pending)));

            _view.Open();
            _view.PresentNoPreparation();
            _view.ShowTransitionFailure(SessionTransitionResult.ConnectionFailed);
            Assert.That(Notice().text, Is.EqualTo("No se pudo completar la conexión. Volvé a intentar."));
            Assert.That(Notice().color, Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Failed)));
            Assert.That(NoticeRoot().activeSelf, Is.True);
        }

        [Test]
        public void NoPreparation_AnInvalidCodeRefusedByTheDirectoryShowsUnderTheCodeField()
        {
            _view.PresentNoPreparation();

            _view.ShowActionRejected(TownRaidPreparationActionResult.InvalidCode);

            var helper = Field<TMP_Text>(NoPreparation(), "_codeHelperText");
            Assert.That(helper.text, Is.EqualTo(TownRaidPreparationCodeRules.InvalidCodeMessage));
            Assert.That(helper.color, Is.EqualTo(TownRaidPreparationTextStyle.ToneColor(TownRaidPreparationTone.Failed)));
        }

        [Test]
        public void ReconnectOpportunity_ReplacesTheColumnsWithTheReconnectActions()
        {
            Assert.That(RaidCode.TryParse("482913", out var code), Is.True);
            var ticket = new RaidReconnectTicket(code, Profile(0), "generation", "session");
            int reconnect = 0, discard = 0;
            _view.ReconnectRequested += () => reconnect++;
            _view.DiscardReconnectRequested += () => discard++;
            _view.PresentNoPreparation(false, Summary("Aldric", "Kael"));

            _view.PresentReconnectOpportunity(ticket);

            Assert.That(ColumnsRoot().activeSelf, Is.False);
            Assert.That(PartyRoot().activeSelf, Is.False);
            Assert.That(Field<GameObject>(NoPreparation(), "_reconnectRoot").activeSelf, Is.True);
            Assert.That(_view.ReconnectButton.gameObject.activeInHierarchy, Is.True);
            Assert.That(_view.DiscardReconnectButton.gameObject.activeInHierarchy, Is.True);
            Assert.That(_view.ReconnectButton.interactable, Is.True);
            Assert.That(Notice().text, Does.Contain("482913"));
            Assert.That(_view.ReconnectButton.GetComponentInChildren<TMP_Text>().text, Is.EqualTo("Volver a la raid"));
            Assert.That(_view.DiscardReconnectButton.GetComponentInChildren<TMP_Text>().text, Is.EqualTo("Descartar reconexión"));
            _view.ReconnectButton.onClick.Invoke();
            _view.DiscardReconnectButton.onClick.Invoke();
            Assert.That((reconnect, discard), Is.EqualTo((1, 1)));

            _view.PresentNoPreparation(false, Summary("Aldric", "Kael"));
            Assert.That(ColumnsRoot().activeSelf, Is.True);
            Assert.That(PartyRoot().activeSelf, Is.True);
            Assert.That(Field<GameObject>(NoPreparation(), "_reconnectRoot").activeSelf, Is.False);
            Assert.That(_view.ReconnectButton.gameObject.activeInHierarchy, Is.False);
        }

        // ---------------------------------------------------------------- launch (mockup 6 and 7)

        [Test]
        public void Launching_ShowsTheOverlayOverADimmedLockedPanelThatStillShowsTheRoster()
        {
            PresentLaunching(16, localIndex: 3, acknowledged: 12);

            Assert.That(Field<GameObject>(_panel, "_launchOverlay").activeSelf, Is.True);
            Assert.That(Field<GameObject>(_panel, "_connectingRoot").activeSelf, Is.False);
            Assert.That(Field<TMP_Text>(_panel, "_launchTeamsText").text,
                Is.EqualTo("Los equipos quedaron fijados: 16 equipos, 16 participantes."));
            Assert.That(Field<TMP_Text>(_panel, "_launchProgressText").text, Is.EqualTo("Confirmando participantes: 12 de 16"));
            Assert.That(Field<RectTransform>(_panel, "_launchBarFill").anchorMax.x, Is.EqualTo(0.75f).Within(1e-4f));
            var texts = PanelTexts().Select(t => t.text).ToList();
            Assert.That(texts, Does.Contain("Iniciando la expedición"));
            Assert.That(texts, Does.Contain("No cierres el juego. La preparación ya no se puede modificar."));

            var group = Field<CanvasGroup>(_panel, "_contentGroup");
            Assert.That(Field<GameObject>(_panel, "_contentRoot").activeSelf, Is.True, "the roster and checklist stay visible");
            Assert.That(Field<GameObject>(_panel, "_dimOverlay").activeSelf, Is.True, "dimmed by the overlay");
            Assert.That(group.interactable, Is.False);
            Assert.That(group.blocksRaycasts, Is.False, "no hover, no tooltip, no click while locked");
            foreach (string field in new[] { "_copyButton", "_closeButton", "_readyButton", "_startButton", "_leaveButton", "_friendlyFireButton" })
                Assert.That(Field<Button>(_panel, field).interactable, Is.False, field);

            Assert.That(Footer().text, Is.EqualTo("Expedición iniciada por Member 0."));
            Assert.That(Field<TMP_Text>(_panel, "_captionText").text, Is.EqualTo("Equipos fijados: ya no cambian aunque cambie una Party."));
            Assert.That(Field<TMP_Text>(_panel, "_localTeamTitleText").text, Is.EqualTo("Tu equipo · fijado"));
            Assert.That(Field<TMP_Text>(_panel, "_otherTeamsTitleText").text, Is.EqualTo("LOS DEMÁS EQUIPOS · FIJADOS"));
            Assert.That(LocalCards().Count(c => c.gameObject.activeSelf), Is.EqualTo(1));
            Assert.That(ActiveBoxes(), Has.Count.EqualTo(15));
        }

        [Test]
        public void Launching_FrozenTeamsFollowTheStateAuthorityOrdinals()
        {
            // Members 0 (local) and 1 share ordinal 1; 2 and 3 stand alone: three fixed teams of four participants.
            PresentLaunching(4, localIndex: 0, acknowledged: 1, ordinals: new[] { 1, 1, 2, 3 });

            Assert.That(Field<TMP_Text>(_panel, "_launchTeamsText").text,
                Is.EqualTo("Los equipos quedaron fijados: 3 equipos, 4 participantes."));
            Assert.That(Field<TMP_Text>(_panel, "_localTeamKindText").text, Is.EqualTo("Dúo"));
            Assert.That(LocalCards().Count(c => c.gameObject.activeSelf), Is.EqualTo(2));
            Assert.That(Field<TMP_Text>(_panel, "_launchProgressText").text, Is.EqualTo("Confirmando participantes: 1 de 4"));
        }

        [Test]
        public void Launching_DimsThePanelWithAnOverlayAndLayeredPortraitsKeepTheirEquipment()
        {
            // A layered portrait (body + helmet + armor ...) faded per graphic lets the body show through its equipment,
            // so the panel is dimmed as a unit by a dark overlay above the content and never by group alpha.
            PresentLaunching(4, localIndex: 1, acknowledged: 2);

            var group = Field<CanvasGroup>(_panel, "_contentGroup");
            Assert.That(group.alpha, Is.EqualTo(1f), "the content itself is never faded");
            var dim = Field<GameObject>(_panel, "_dimOverlay");
            Assert.That(dim.activeSelf, Is.True);
            var dimImage = dim.GetComponent<Image>();
            Assert.That(dimImage, Is.Not.Null);
            Assert.That(dimImage.raycastTarget, Is.True, "the dimmed panel receives no pointer input");
            Assert.That(dimImage.color.a, Is.InRange(0.3f, 0.7f), "visibly dimmed, still readable");
            Assert.That(dimImage.color.r + dimImage.color.g + dimImage.color.b, Is.LessThan(0.3f), "a dark veil");
            int content = Field<GameObject>(_panel, "_contentRoot").transform.GetSiblingIndex();
            int launch = Field<GameObject>(_panel, "_launchOverlay").transform.GetSiblingIndex();
            Assert.That(dim.transform.GetSiblingIndex(), Is.GreaterThan(content), "above the content");
            Assert.That(dim.transform.GetSiblingIndex(), Is.LessThan(launch), "below the launch window");

            TownRaidPreparationMemberCardView card = LocalCards().First(c => c.gameObject.activeSelf);
            Assert.That(Field<Image>(card, "_helmet").enabled, Is.True, "the portrait still wears its equipment");
            foreach (Graphic graphic in card.GetComponentsInChildren<Graphic>(false))
                Assert.That(EffectiveGroupAlpha(graphic, _panel.transform), Is.EqualTo(1f).Within(1e-4f), Path(graphic.transform));

            // A cancelled launch never goes back to Waiting: the cohort dissolves, then a new preparation starts.
            _view.PresentNoPreparation();
            Present(4, 1, ready: _ => false);
            Assert.That(dim.activeSelf, Is.False, "no veil outside the launch");
            Assert.That(group.interactable, Is.True);
        }

        [Test]
        public void Launching_LocksTheInputDrivenCloseUntilThePreparationLeavesTheLaunch()
        {
            Present(4, 1, ready: _ => true);
            Assert.That(_view.IsLaunchLocked, Is.False);

            PresentLaunching(4, localIndex: 1, acknowledged: 2);
            Assert.That(_view.IsLaunchLocked, Is.True, "Confirmando participantes");

            PresentLaunching(4, localIndex: 1, acknowledged: 4);
            Assert.That(_view.IsLaunchLocked, Is.True, "Conectando");

            _view.PresentNoPreparation();
            Assert.That(_view.IsLaunchLocked, Is.False);
        }

        [Test]
        public void Launching_DissolvedPreparationLeavesTheUnlockedNoPreparationPanel()
        {
            // A cancelled launch never goes back to Waiting: the cohort dissolves and the panel repaints without a preparation.
            PresentLaunching(4, localIndex: 1, acknowledged: 2);

            _view.PresentNoPreparation();

            Assert.That(Field<GameObject>(_view, "_preparationPanel").activeSelf, Is.False);
            Assert.That(Field<GameObject>(_view, "_noPreparationPanel").activeSelf, Is.True);
            Assert.That(Field<Button>(_view, "_createButton").interactable, Is.True);
            Assert.That(Field<Button>(_view, "_joinButton").interactable, Is.True);
            Assert.That(Field<Button>(_view, "_closeButton").interactable, Is.True);
            Assert.That(_view.IsLaunchLocked, Is.False);
        }

        [Test]
        public void Launching_BusyStateNeverUnlocksTheLockedActions()
        {
            PresentLaunching(4, localIndex: 1, acknowledged: 2);

            _view.SetBusy(true);
            _view.SetBusy(false);

            foreach (string field in new[] { "_copyButton", "_closeButton", "_readyButton", "_startButton", "_leaveButton", "_friendlyFireButton" })
                Assert.That(Field<Button>(_panel, field).interactable, Is.False, field);
        }

        [Test]
        public void Connecting_ReplacesThePanelOnceEveryMemberAcknowledged()
        {
            PresentLaunching(4, localIndex: 1, acknowledged: 4);

            Assert.That(Field<GameObject>(_panel, "_connectingRoot").activeSelf, Is.True);
            Assert.That(Field<GameObject>(_panel, "_launchOverlay").activeSelf, Is.False);
            Assert.That(Field<GameObject>(_panel, "_contentRoot").activeSelf, Is.False);
            Assert.That(Field<Image>(_panel, "_frame").enabled, Is.False, "the large window gives way to the small Conectando one");
            Assert.That(Field<TMP_Text>(_panel, "_connectingSubtitleText").text, Is.EqualTo("Raid 100 002 · 4 participantes"));
            var texts = PanelTexts().Select(t => t.text).ToList();
            Assert.That(texts, Does.Contain("Conectando"));
            Assert.That(texts, Does.Contain("Tu equipo · fijado"));
            Assert.That(texts, Does.Contain("La expedición ya comenzó para todos los participantes."));
            Assert.That(texts, Does.Contain("No hay acciones disponibles durante la conexión."));

            Assert.That(Field<TMP_Text[]>(_panel, "_connectingTexts").Select(t => t.text).ToArray(), Is.EqualTo(new[]
            {
                "Equipamiento reservado", "Participantes confirmados: 4 de 4", "Entrando a la expedición…"
            }));
            Assert.That(Field<Image[]>(_panel, "_connectingIcons").Select(i => i.sprite).ToArray(), Is.EqualTo(new[]
            {
                TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Check),
                TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Check),
                TownRaidPreparationIcons.Get(TownRaidPreparationIconKind.Pending)
            }));
            Assert.That(Field<RectTransform>(_panel, "_connectingBarFill").anchorMax.x, Is.EqualTo(1f));
            var cards = Field<RectTransform>(_panel, "_connectingCardContainer")
                .GetComponentsInChildren<TownRaidPreparationMemberCardView>(false);
            Assert.That(cards.Select(c => Field<TMP_Text>(c, "_nameText").text).ToArray(), Is.EqualTo(new[] { "Member 1" }));
            Assert.That(Field<Image>(cards[0], "_helmet").enabled, Is.True, "the portrait wears the member's prepared equipment");
            Assert.That(Field<GameObject>(cards[0], "_summaryRoot").activeSelf, Is.False, "but offers no equipment tooltip");
            foreach (string field in new[] { "_copyButton", "_closeButton", "_readyButton", "_startButton", "_leaveButton", "_friendlyFireButton" })
                Assert.That(Field<Button>(_panel, field).interactable, Is.False, field);
        }

        [Test]
        public void Connecting_NeverClaimsReservedEquipmentBeforeTheLocalMemberAcknowledged()
        {
            // Everybody else confirmed, the local member (index 3) did not: still the confirming overlay.
            PresentLaunching(4, localIndex: 3, acknowledged: 3);

            Assert.That(Field<GameObject>(_panel, "_connectingRoot").activeSelf, Is.False);
            Assert.That(Field<GameObject>(_panel, "_launchOverlay").activeSelf, Is.True);
            Assert.That(Field<TMP_Text>(_panel, "_launchProgressText").text, Is.EqualTo("Confirmando participantes: 3 de 4"));
        }

        [Test]
        public void Connecting_AfterTheCohortDissolvesAndANewPreparationStartsRestoresTheLargePanel()
        {
            PresentLaunching(4, localIndex: 1, acknowledged: 4);

            _view.PresentNoPreparation();
            Present(4, 1, ready: _ => true);

            Assert.That(Field<GameObject>(_panel, "_connectingRoot").activeSelf, Is.False);
            Assert.That(Field<GameObject>(_panel, "_contentRoot").activeSelf, Is.True);
            Assert.That(Field<Image>(_panel, "_frame").enabled, Is.True);
        }

        [Test]
        public void Tooltip_OnACardIconIsTheStructuredInventoryTooltip()
        {
            Present(2, 0, ready: _ => false);
            var tooltip = Field<EquipmentTooltipView>(_panel, "_tooltip");
            var hover = Field<TownRaidPreparationEquipmentHover>(LocalCards()[0], "_mainHandHover");

            hover.OnPointerEnter(new PointerEventData(EventSystem.current));

            Assert.That(tooltip.IsOpen, Is.True);
            Assert.That(tooltip.TitleText, Is.Not.Null, "hierarchical tooltip");
            Assert.That(tooltip.TitleText.text, Is.EqualTo(EquipmentTooltipPresentationBuilder.Build(hover.Definition).Title));
            Assert.That(tooltip.TitleText.fontSize, Is.EqualTo(32f));
            Assert.That(tooltip.SubtitleText.gameObject.activeSelf, Is.True);
            Assert.That(tooltip.Divider.gameObject.activeSelf, Is.True);
            hover.OnPointerExit(new PointerEventData(EventSystem.current));
        }

        // ---------------------------------------------------------------- helpers

        private void Present(int count, int localIndex, System.Func<int, bool> ready,
            System.Func<int, (int, int)> party = null, bool awaitingPartyCompletion = false,
            TownRaidPreparationPresentation.WeaponReadiness weapon = TownRaidPreparationPresentation.WeaponReadiness.Ready,
            bool friendlyFire = false)
        {
            Assert.That(RaidCode.TryParse("100002", out var code), Is.True);
            var members = new TownRaidPreparationMember[count];
            for (int index = 0; index < count; index++)
                members[index] = new TownRaidPreparationMember(Profile(index), ready(index));
            var snapshot = new TownRaidPreparationSnapshot(code, Profile(0), TownRaidPreparationState.Waiting, members, 1, 0, 0, friendlyFire);
            bool ResolveName(ProfileId id, out string name)
            {
                name = "Member " + id.Value.Substring("profile-".Length);
                return true;
            }
            bool ResolveEquipment(ProfileId id, out IPreparedEquipmentReader reader)
            {
                reader = _reader;
                return true;
            }
            bool ResolveParty(ProfileId id, out int partyId, out int size)
            {
                (partyId, size) = party != null ? party(int.Parse(id.Value.Substring("profile-".Length))) : (0, 0);
                return partyId > 0;
            }
            Assert.That(TownRaidPreparationPresentation.TryCreate(snapshot, Profile(localIndex),
                ResolveName, ResolveEquipment, ResolveParty, weapon, out var presentation), Is.True);
            _view.PresentPreparation(presentation, awaitingPartyCompletion);
        }

        private void PresentLaunching(int count, int localIndex, int acknowledged, int[] ordinals = null)
        {
            Assert.That(RaidCode.TryParse("100002", out var code), Is.True);
            var members = new TownRaidPreparationMember[count];
            for (int index = 0; index < count; index++)
            {
                members[index] = new TownRaidPreparationMember(Profile(index), true)
                    .WithLaunchRevision(1)
                    .WithTeamOrdinal(ordinals != null ? ordinals[index] : index + 1)
                    .WithLaunchAcknowledged(index < acknowledged);
            }

            var snapshot = new TownRaidPreparationSnapshot(code, Profile(0), TownRaidPreparationState.Launching, members, 1, 1, count, false);
            bool ResolveName(ProfileId id, out string name)
            {
                name = "Member " + id.Value.Substring("profile-".Length);
                return true;
            }
            bool ResolveEquipment(ProfileId id, out IPreparedEquipmentReader reader)
            {
                reader = _reader;
                return true;
            }
            Assert.That(TownRaidPreparationPresentation.TryCreate(snapshot, Profile(localIndex), ResolveName, ResolveEquipment, null,
                TownRaidPreparationPresentation.WeaponReadiness.Ready, out var presentation), Is.True);
            _view.PresentPreparation(presentation);
        }

        private static TownRaidPreparationPartySummary Summary(string local, string companion)
        {
            var members = companion != null ? new[] { Profile(0), Profile(1) } : new[] { Profile(0) };
            var party = new TownPartySnapshot(1, Profile(0), members, 1);
            return TownRaidPreparationPartySummary.FromParty(party, Profile(0), local, companion);
        }

        private TownRaidPreparationNoPreparationPanelView NoPreparation() =>
            Field<TownRaidPreparationNoPreparationPanelView>(_view, "_noPreparationView");
        private Transform NoPreparationRoot() => Field<GameObject>(_view, "_noPreparationPanel").transform;
        private TMP_Text Notice() => Field<TMP_Text>(_view, "_statusText");
        private GameObject NoticeRoot() => Field<GameObject>(NoPreparation(), "_noticeRoot");
        private GameObject ColumnsRoot() => Field<GameObject>(NoPreparation(), "_columnsRoot");
        private GameObject PartyRoot() => Field<GameObject>(NoPreparation(), "_partyRoot");
        private TownRaidPreparationCodeCellsView CodeCells() => NoPreparation().GetComponentInChildren<TownRaidPreparationCodeCellsView>(true);
        private TMP_Text[] Digits() => Field<TMP_Text[]>(CodeCells(), "_digits");
        private TownRaidPreparationMemberCardView[] PartyCards() =>
            Field<RectTransform>(NoPreparation(), "_partyCardContainer").GetComponentsInChildren<TownRaidPreparationMemberCardView>(true);
        private TownRaidPreparationMemberCardView[] ActivePartyCards() => PartyCards().Where(c => c.gameObject.activeSelf).ToArray();

        /// <summary>
        /// The alpha a graphic is drawn with from the canvas groups between it and <paramref name="panelRoot"/> (the panel's own
        /// open/close fade above it is not part of the launch dimming).
        /// </summary>
        private static float EffectiveGroupAlpha(Graphic graphic, Transform panelRoot)
        {
            float alpha = 1f;
            for (Transform current = graphic.transform; current != null; current = current.parent)
            {
                if (current.TryGetComponent(out CanvasGroup group))
                {
                    alpha *= group.alpha;
                    if (group.ignoreParentGroups) break;
                }

                if (current == panelRoot) break;
            }

            return alpha;
        }

        private static ProfileId Profile(int index) => new("profile-" + index);
        private Transform PanelRoot() => Field<GameObject>(_view, "_preparationPanel").transform;
        private TMP_Text Footer() => _panel.StatusText;
        private TownRaidPreparationButtonStyle Style(Button button) => button.GetComponent<TownRaidPreparationButtonStyle>();

        private IEnumerable<TMP_Text> PanelTexts() =>
            PanelRoot().GetComponentsInChildren<TMP_Text>(true).Where(t => !string.IsNullOrEmpty(t.text));

        private static string Path(Transform transform)
        {
            string path = transform.name;
            for (Transform parent = transform.parent; parent != null; parent = parent.parent) path = parent.name + "/" + path;
            return path;
        }

        private TownRaidPreparationMemberCardView[] LocalCards() =>
            Field<RectTransform>(_panel, "_localCardContainer").GetComponentsInChildren<TownRaidPreparationMemberCardView>(true);
        private TownRaidPreparationTeamBoxView[] AllBoxes() =>
            Field<RectTransform>(_panel, "_otherTeamsContainer").GetComponentsInChildren<TownRaidPreparationTeamBoxView>(true);
        private List<TownRaidPreparationTeamBoxView> ActiveBoxes() => AllBoxes().Where(b => b.gameObject.activeSelf).ToList();
        private List<Image> ActiveSegments() =>
            Field<RectTransform>(_panel, "_segmentContainer").GetComponentsInChildren<Image>(false).Where(i => i.name == "Segment").ToList();

        private static LootDefinition LoadLoot(string name)
        {
            var definition = AssetDatabase.LoadAssetAtPath<LootDefinition>(LootPath + name + ".asset");
            Assert.That(definition, Is.Not.Null, name);
            Assert.That(definition.Icon, Is.Not.Null, name + " icon");
            return definition;
        }
        private static void AssertIcon(Image icon, LootDefinition definition)
        {
            Assert.That(icon.enabled, Is.True);
            Assert.That(icon.sprite, Is.SameAs(definition.Icon));
        }
        private static T Field<T>(object owner, string name)
        {
            var field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, name);
            var value = (T)field.GetValue(owner);
            Assert.That(value, Is.Not.Null, name);
            return value;
        }
        private sealed class FakePreparedEquipmentReader : IPreparedEquipmentReader
        {
            public int ObservedEquipmentRevision { get; set; }
            public Dictionary<EquipmentSlot, LootDefinition> Definitions { get; } = new();
            public bool TryGetPreparedSlotDefinition(EquipmentSlot slot, out LootDefinition definition) =>
                Definitions.TryGetValue(slot, out definition);
        }
    }
}
#endif
