#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Tests.EditMode.Presentation
{
    public sealed class ControlsPanelViewTests
    {
        private const string PanelPath = "Assets/Prefabs/UI/ControlsPanel.prefab";
        private const string ActionsPath = "Assets/Input/PlayerInputActions.inputactions";

        private GameObject _canvas;
        private ControlsPanelView _view;

        [SetUp]
        public void SetUp()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<ControlsPanelView>(PanelPath);
            Assert.That(prefab, Is.Not.Null, PanelPath);
            _canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            ((RectTransform)_canvas.transform).sizeDelta = new Vector2(1920f, 1080f);
            _view = Object.Instantiate(prefab, _canvas.transform, false);
            // EditMode instantiation does not invoke Awake; exercise its real wiring explicitly.
            typeof(ControlsPanelView).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(_view, null);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_canvas);

        [Test]
        public void Prefab_StartsClosed() => Assert.That(_view.IsOpen, Is.False);

        [Test]
        public void Prefab_ReadsTheGameplayInputActions()
        {
            Assert.That(
                new SerializedObject(_view).FindProperty("_inputActions").objectReferenceValue,
                Is.SameAs(AssetDatabase.LoadAssetAtPath<InputActionAsset>(ActionsPath)));
        }

        [Test]
        public void Open_ShowsEveryRowOnce_EvenWhenReopened()
        {
            string[] expected = ControlsReference
                .Build(AssetDatabase.LoadAssetAtPath<InputActionAsset>(ActionsPath))
                .SelectMany(s => s.Entries).Select(e => e.Description).ToArray();

            _view.Open();
            _view.Close();
            _view.Open();

            Assert.That(_view.IsOpen, Is.True);
            Assert.That(expected, Is.Not.Empty);
            Assert.That(Rows().Select(r => r.DescriptionText.text), Is.EquivalentTo(expected));
        }

        [Test]
        public void BackButton_ClosesThePanel()
        {
            _view.Open();

            _view.GetComponentsInChildren<Button>(true).Single().onClick.Invoke();

            Assert.That(_view.IsOpen, Is.False);
        }

        [Test]
        public void Rows_FitTheirPanelAndTheirColumns()
        {
            _view.Open();
            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)_view.transform);
            Canvas.ForceUpdateCanvases();
            Rect panel = WorldRect((RectTransform)_view.transform.Find("Panel"));
            Rect back = WorldRect((RectTransform)_view.GetComponentInChildren<Button>(true).transform);

            foreach (ControlReferenceRowView row in Rows())
            {
                string name = row.DescriptionText.text;
                Rect area = WorldRect((RectTransform)row.transform);
                Assert.That(area.yMin, Is.GreaterThanOrEqualTo(back.yMax), name + " is over the back button.");
                Assert.That(area.xMin, Is.GreaterThanOrEqualTo(panel.xMin), name);
                Assert.That(area.xMax, Is.LessThanOrEqualTo(panel.xMax), name);
                TMP_Text text = row.DescriptionText;
                Assert.That(text.GetPreferredValues(name).x, Is.LessThanOrEqualTo(text.rectTransform.rect.width + .5f), name);
                float keysEnd = row.TokensRoot.Cast<RectTransform>().Where(t => t.gameObject.activeSelf).Max(t => WorldRect(t).xMax);
                Assert.That(keysEnd, Is.LessThanOrEqualTo(WorldRect(text.rectTransform).xMin), name + " keys reach the text.");
            }
        }

        [Test]
        public void Font_HasEveryCharacter()
        {
            _view.Open();

            string missing = new string(_view.GetComponentsInChildren<TMP_Text>(true)
                .SelectMany(t => t.text.Where(c => !t.font.HasCharacter(c, true))).Distinct().ToArray());

            Assert.That(missing, Is.Empty);
        }

        [TestCase("Assets/Prefabs/UI/PlayerUI/LocalGameplayHud.prefab")]
        [TestCase("Assets/Prefabs/UI/PlayerUI/TownOptions.prefab")]
        public void RaidAndTownMenus_NestTheSharedPanel(string path)
        {
            var nested = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentsInChildren<ControlsPanelView>(true);

            Assert.That(nested, Has.Length.EqualTo(1));
            Assert.That(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(nested[0].gameObject), Is.EqualTo(PanelPath));
        }

        private ControlReferenceRowView[] Rows() => _view.GetComponentsInChildren<ControlReferenceRowView>(false);

        private static Rect WorldRect(RectTransform target)
        {
            var corners = new Vector3[4];
            target.GetWorldCorners(corners);
            return Rect.MinMaxRect(corners[0].x, corners[0].y, corners[2].x, corners[2].y);
        }
    }
}
#endif
