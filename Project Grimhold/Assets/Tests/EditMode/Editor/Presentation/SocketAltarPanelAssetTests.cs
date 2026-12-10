#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// TASK-349 T4 (S7): the authored Altar panel and its wiring. <c>SocketAltarPanel.prefab</c> carries the view with every serialized
    /// reference set and reuses the fonts, sprites and colors of the existing gem modal; <c>LocalGameplayHud.prefab</c> hosts the presenter
    /// wired to it, and the player binder reaches that presenter through the HUD, so <c>NetworkPlayer.prefab</c> needed no change.
    /// </summary>
    public sealed class SocketAltarPanelAssetTests
    {
        private const string PanelPath = "Assets/Prefabs/UI/SocketAltarPanel.prefab";
        private const string HudPath = "Assets/Prefabs/UI/PlayerUI/LocalGameplayHud.prefab";
        private const string PlayerPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string GemModalPath = "Assets/Prefabs/UI/GemInstallConfirmation.prefab";

        private readonly List<Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
        }

        // ---- the panel prefab --------------------------------------------------------------------------------------------------

        [Test]
        public void Panel_HasTheViewOnItsRoot_WithEverySerializedReferenceSet()
        {
            GameObject prefab = LoadPanel();

            Assert.That(prefab.TryGetComponent(out SocketAltarPanelView view), Is.True, "the view lives on the prefab root");
            var serialized = new SerializedObject(view);
            SerializedProperty property = serialized.GetIterator();
            int checkedFields = 0;
            for (bool enter = true; property.NextVisible(enter); enter = false)
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference || property.name == "m_Script") continue;
                checkedFields++;
                Assert.That(property.objectReferenceValue, Is.Not.Null, $"{property.name} is assigned");
            }

            Assert.That(checkedFields, Is.GreaterThanOrEqualTo(30), "the view exposes its whole layout through serialized references");
        }

        [Test]
        public void Panel_RowTemplate_IsAnInactiveButtonWithALabelAndABackground()
        {
            SocketAltarPanelView view = LoadPanel().GetComponent<SocketAltarPanelView>();
            Button template = (Button)Field(view, "_rowTemplate");

            Assert.That(template.gameObject.activeSelf, Is.False, "the template itself is never shown");
            Assert.That(template.targetGraphic, Is.InstanceOf<Image>());
            Assert.That(template.GetComponentInChildren<TMP_Text>(true), Is.Not.Null);
            Assert.That(template.GetComponent<LayoutElement>(), Is.Not.Null, "rows size themselves inside the scroll list");
        }

        [Test]
        public void Panel_StartsHidden_ThePresenterOpensIt()
        {
            SocketAltarPanelView view = LoadPanel().GetComponent<SocketAltarPanelView>();

            Assert.That(((GameObject)Field(view, "_root")).activeSelf, Is.False);
            Assert.That(((GameObject)Field(view, "_progressRoot")).activeSelf, Is.False);
            Assert.That(((Button)Field(view, "_cancelRitualButton")).gameObject.activeSelf, Is.False);
        }

        [Test]
        public void Panel_ReusesTheFontSpritesAndColorsOfTheGemModal()
        {
            GameObject panel = LoadPanel();
            var gem = AssetDatabase.LoadAssetAtPath<GameObject>(GemModalPath);
            TMP_FontAsset gemFont = gem.GetComponentInChildren<TMP_Text>(true).font;
            Image gemCard = gem.transform.Find("Modal/Card").GetComponent<Image>();
            Image gemDim = gem.transform.Find("Modal").GetComponent<Image>();
            Button gemButton = gem.transform.Find("Modal/Confirm").GetComponent<Button>();

            Assert.That(panel.GetComponentsInChildren<TMP_Text>(true).Select(text => text.font).Distinct().ToArray(), Is.EqualTo(new[] { gemFont }),
                "every text uses the font of the gem modal");
            Image card = panel.transform.Find("Modal/Card").GetComponent<Image>();
            Assert.That(card.sprite, Is.EqualTo(gemCard.sprite));
            Assert.That(panel.transform.Find("Modal").GetComponent<Image>().color, Is.EqualTo(gemDim.color));
            Button confirm = panel.transform.Find("Modal/Card/Confirm").GetComponent<Button>();
            Assert.That(confirm.GetComponent<Image>().sprite, Is.EqualTo(gemButton.GetComponent<Image>().sprite));
            Assert.That(confirm.spriteState.highlightedSprite, Is.EqualTo(gemButton.spriteState.highlightedSprite));
        }

        [Test]
        public void Panel_TheProgressIndicatorIsAHorizontalFill()
        {
            SocketAltarPanelView view = LoadPanel().GetComponent<SocketAltarPanelView>();
            var fill = (Image)Field(view, "_progressFill");

            Assert.That(fill.type, Is.EqualTo(Image.Type.Filled));
            Assert.That(fill.fillMethod, Is.EqualTo(Image.FillMethod.Horizontal));
        }

        // ---- the view renders the session ----------------------------------------------------------------------------------------

        [Test]
        public void View_ShowsTheSelectionStageAndHidesOnClose()
        {
            SocketAltarPanelView view = Instantiate();
            using var session = new SocketAltarSession(new EmptyBackpack(), new EmptyEquipment());
            var altar = new IdleAltar();

            session.Open(altar);
            view.Present(session);

            Assert.That(view.IsOpen, Is.True);
            Assert.That(((TMP_Text)Field(view, "_title")).text, Is.EqualTo("Altar de ranuras"));
            Assert.That(((TMP_Text)Field(view, "_verdictText")).text, Is.EqualTo(SocketAltarText.SelectPiece));
            Assert.That(((Button)Field(view, "_confirmButton")).interactable, Is.False);
            Assert.That(((Button)Field(view, "_cancelRitualButton")).gameObject.activeSelf, Is.False);
            Assert.That(((GameObject)Field(view, "_progressRoot")).activeSelf, Is.False);
            Assert.That(((GameObject)Field(view, "_materialsGroup")).activeSelf, Is.True);
            Assert.That(((GameObject)Field(view, "_sacrificeGroup")).activeSelf, Is.False);

            session.Close();
            view.Present(session);

            Assert.That(view.IsOpen, Is.False);
        }

        [Test]
        public void View_DuringTheRitual_ShowsTheProgressAndTheCancelControl()
        {
            SocketAltarPanelView view = Instantiate();
            using var session = new SocketAltarSession(new EmptyBackpack(), new EmptyEquipment());
            var altar = new IdleAltar { IsReserved = true, IsReservedByLocalPlayer = true };

            session.Open(altar);
            view.Present(session);
            view.SetProgress(0.25f);

            Assert.That(session.Stage, Is.EqualTo(SocketAltarStage.Ritual));
            Assert.That(((GameObject)Field(view, "_progressRoot")).activeSelf, Is.True);
            Assert.That(((Image)Field(view, "_progressFill")).fillAmount, Is.EqualTo(0.25f));
            Assert.That(((TMP_Text)Field(view, "_progressLabel")).text, Is.EqualTo("Ritual en curso…"));
            Assert.That(((TMP_Text)Field(view, "_verdictText")).text, Is.Empty, "the progress label says it; the verdict line is for the selection");
            Assert.That(((Button)Field(view, "_cancelRitualButton")).gameObject.activeSelf, Is.True);
            Assert.That(((Button)Field(view, "_confirmButton")).gameObject.activeSelf, Is.False);
        }

        [Test]
        public void View_ASpentAltar_SaysSo()
        {
            SocketAltarPanelView view = Instantiate();
            using var session = new SocketAltarSession(new EmptyBackpack(), new EmptyEquipment());
            var altar = new IdleAltar { IsSpent = true };

            session.Open(altar);
            view.Present(session);

            Assert.That(((TMP_Text)Field(view, "_statusText")).text, Is.EqualTo("Altar agotado: solo se puede usar una vez por Raid."));
        }

        [Test]
        public void View_SacrificePayment_ShowsTheWarning()
        {
            SocketAltarPanelView view = Instantiate();
            using var session = new SocketAltarSession(new EmptyBackpack(), new EmptyEquipment());
            session.Open(new IdleAltar());

            session.SelectPayment(SocketAltarPaymentKind.Sacrifice);
            view.Present(session);

            Assert.That(((GameObject)Field(view, "_sacrificeGroup")).activeSelf, Is.True);
            Assert.That(((TMP_Text)Field(view, "_warningText")).text,
                Is.EqualTo("Advertencia: el sacrificio destruye la pieza con todas sus gemas, ranuras, escalados e imbución, y no se puede deshacer. Solo se pueden sacrificar piezas de la mochila, no las equipadas."));
        }

        [Test]
        public void View_ItsButtonsRaiseTheIntentions()
        {
            SocketAltarPanelView view = Instantiate();
            var raised = new List<string>();
            view.ConfirmRequested += () => raised.Add("confirm");
            view.CancelRitualRequested += () => raised.Add("cancel");
            view.CloseRequested += () => raised.Add("close");
            view.PaymentSelected += payment => raised.Add(payment.ToString());

            ((Button)Field(view, "_confirmButton")).onClick.Invoke();
            ((Button)Field(view, "_cancelRitualButton")).onClick.Invoke();
            ((Button)Field(view, "_closeButton")).onClick.Invoke();
            ((Button)Field(view, "_sacrificeTab")).onClick.Invoke();
            ((Button)Field(view, "_materialsTab")).onClick.Invoke();

            Assert.That(raised, Is.EqualTo(new[] { "confirm", "cancel", "close", "Sacrifice", "Materials" }));
        }

        // ---- the wiring --------------------------------------------------------------------------------------------------------

        [Test]
        public void Hud_HostsOnePresenterWiredToThePanelPrefab()
        {
            var hud = AssetDatabase.LoadAssetAtPath<GameObject>(HudPath);
            SocketAltarPresenter[] presenters = hud.GetComponentsInChildren<SocketAltarPresenter>(true);

            Assert.That(presenters.Length, Is.EqualTo(1));
            var panelPrefab = (GameObject)Field(presenters[0], "_panelPrefab");
            Assert.That(AssetDatabase.GetAssetPath(panelPrefab), Is.EqualTo(PanelPath));
            Assert.That(panelPrefab.GetComponent<SocketAltarPanelView>(), Is.Not.Null);
            Assert.That(presenters[0].transform, Is.InstanceOf<RectTransform>(), "the panel is instantiated under a full-screen rect");
        }

        [Test]
        public void Binder_ReachesThePresenterThroughTheHud_SoThePlayerPrefabIsUntouched()
        {
            var player = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPath);
            LocalPlayerHudBinder binder = player.GetComponentInChildren<LocalPlayerHudBinder>(true);
            var hudRoot = (GameObject)Field(binder, "_hudRoot");

            Assert.That(hudRoot.GetComponentInChildren<SocketAltarPresenter>(true), Is.Not.Null,
                "the binder resolves the presenter from the HUD root it already owns");
            FieldInfo field = typeof(LocalPlayerHudBinder).GetField("_socketAltarPresenter", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            Assert.That(field.GetCustomAttribute<SerializeField>(), Is.Null, "no serialized reference: it would have to live in the player prefab");
        }

        // ---- fixture --------------------------------------------------------------------------------------------------------------

        private static GameObject LoadPanel()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PanelPath);
            Assert.That(prefab, Is.Not.Null, $"{PanelPath} exists");
            return prefab;
        }

        private SocketAltarPanelView Instantiate()
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(LoadPanel());
            _created.Add(instance);
            var view = instance.GetComponent<SocketAltarPanelView>();
            // Edit mode does not run Awake, which wires the buttons and writes the static labels.
            typeof(SocketAltarPanelView).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
            return view;
        }

        private static object Field(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            return field.GetValue(target);
        }

        private sealed class EmptyBackpack : ISocketAltarBackpack
        {
            public LootDefinitionCatalog Catalog => null;
            public int Revision => 0;

            public bool TryGetSlot(int slot, out LootInventorySlot inventory, out EquipmentUnitNetworkData record)
            {
                inventory = default;
                record = default;
                return slot >= 0 && slot < LootInventoryRules.PhysicalSlotCount;
            }
        }

        private sealed class EmptyEquipment : ISocketAltarEquipment
        {
            public int Revision => 0;

            public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition)
            {
                definition = null;
                return false;
            }

            public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record)
            {
                record = default;
                return EquipmentSlotRules.IsEquipmentSlot(slot);
            }
        }

        private sealed class IdleAltar : ISocketAltarEndpoint
        {
            public PlayerRef LocalPlayer { get; } = PlayerRef.FromIndex(1);
            public bool IsSpent { get; set; }
            public bool IsReserved { get; set; }
            public bool IsReservedByLocalPlayer { get; set; }
            public float RitualProgress { get; set; }
            public bool TryRequestRitual(in SocketAltarRitualRequest request) => true;
            public bool TryCancelRitual() => true;
        }
    }
}
#endif
