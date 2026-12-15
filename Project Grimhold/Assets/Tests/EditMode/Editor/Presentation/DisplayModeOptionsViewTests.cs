#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation
{
    public sealed class DisplayModeOptionsViewTests
    {
        private const string SettingsPrefabPath = "Assets/Prefabs/UI/SettingsPanel.prefab";
        private const string MainMenuPrefabPath = "Assets/Prefabs/UI/MainMenu Canvas.prefab";
        private const string TownOptionsPrefabPath = "Assets/Prefabs/UI/PlayerUI/TownOptions.prefab";
        private const string RaidMenuPrefabPath = "Assets/Prefabs/UI/PlayerUI/RaidMenuPanel.prefab";

        private static readonly Color SelectedColor = new Color(0.72f, 0.55f, 0.3f, 1f);
        private static readonly Color UnselectedColor = new Color(0.15f, 0.13f, 0.12f, 1f);

        private DisplayModePreferencesTests.DisplayModePreferencesTestScope _scope;
        private DisplayModePreferencesTests.FakeDisplayModeBackend _backend;
        private GameObject _root;
        private DisplayModeOptionsView _view;
        private Button _fullScreenButton;
        private Button _windowedButton;
        private Image _fullScreenImage;
        private Image _windowedImage;

        [SetUp]
        public void SetUp()
        {
            _scope = new DisplayModePreferencesTests.DisplayModePreferencesTestScope();
            _backend = new DisplayModePreferencesTests.FakeDisplayModeBackend(
                FullScreenMode.Windowed, 1280, 720, 1920, 1080);

            _root = new GameObject("DisplayModeOptionsViewTests");
            _view = _root.AddComponent<DisplayModeOptionsView>();
            _view.BindBackend(_backend);

            (_fullScreenButton, _fullScreenImage) = CreateButton("FullScreen", "_fullScreenButton");
            (_windowedButton, _windowedImage) = CreateButton("Windowed", "_windowedButton");
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            _scope.Dispose();
        }

        [Test]
        public void Enable_ReflectsCurrentModeOnButtonsWithoutWritingPreferences()
        {
            Invoke("Awake");
            Invoke("OnEnable");

            Assert.That(_windowedButton.interactable, Is.False);
            Assert.That(_fullScreenButton.interactable, Is.True);
            Assert.That(_windowedImage.color, Is.EqualTo(SelectedColor));
            Assert.That(_fullScreenImage.color, Is.EqualTo(UnselectedColor));
            Assert.That(_backend.Calls, Is.Empty);
            Assert.That(PlayerPrefs.HasKey(DisplayModePreferences.ModeKey), Is.False);
        }

        [Test]
        public void ClickFullScreen_SetsFullScreenAndUpdatesButtonStates()
        {
            Invoke("Awake");
            Invoke("OnEnable");

            _fullScreenButton.onClick.Invoke();

            Assert.That(_backend.Calls.Count, Is.EqualTo(1));
            Assert.That(_backend.Calls[0].Mode, Is.EqualTo(FullScreenMode.FullScreenWindow));
            Assert.That(_fullScreenButton.interactable, Is.False);
            Assert.That(_windowedButton.interactable, Is.True);
            Assert.That(_fullScreenImage.color, Is.EqualTo(SelectedColor));
            Assert.That(_windowedImage.color, Is.EqualTo(UnselectedColor));
        }

        [Test]
        public void ClickWindowed_SetsWindowedAndUpdatesButtonStates()
        {
            PlayerPrefs.SetInt(DisplayModePreferences.ModeKey, (int)DisplayMode.FullScreen);
            PlayerPrefs.Save();
            _backend = new DisplayModePreferencesTests.FakeDisplayModeBackend(
                FullScreenMode.FullScreenWindow, 1920, 1080, 1920, 1080);
            _view.BindBackend(_backend);

            Invoke("Awake");
            Invoke("OnEnable");

            _windowedButton.onClick.Invoke();

            Assert.That(_backend.Calls.Count, Is.EqualTo(1));
            Assert.That(_backend.Calls[0].Mode, Is.EqualTo(FullScreenMode.Windowed));
            Assert.That(_windowedButton.interactable, Is.False);
            Assert.That(_fullScreenButton.interactable, Is.True);
            Assert.That(_windowedImage.color, Is.EqualTo(SelectedColor));
            Assert.That(_fullScreenImage.color, Is.EqualTo(UnselectedColor));
        }

        [Test]
        public void Destroy_UnsubscribesButtonListeners()
        {
            Invoke("Awake");
            Invoke("OnEnable");
            Invoke("OnDestroy");

            _fullScreenButton.onClick.Invoke();

            Assert.That(_backend.Calls, Is.Empty);
            Assert.That(PlayerPrefs.HasKey(DisplayModePreferences.ModeKey), Is.False);
        }

        [Test]
        public void SettingsPanelPrefab_ComposesDisplayModeSectionAndIsPresentInMainMenuTownAndRaid()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SettingsPrefabPath);
            Assert.That(prefab, Is.Not.Null);

            var options = prefab.GetComponent<DisplayModeOptionsView>();
            Assert.That(options, Is.Not.Null, "SettingsPanel must host DisplayModeOptionsView.");

            var so = new SerializedObject(options);
            Object fullScreen = so.FindProperty("_fullScreenButton").objectReferenceValue;
            Object windowed = so.FindProperty("_windowedButton").objectReferenceValue;
            Assert.That(fullScreen, Is.Not.Null, "_fullScreenButton");
            Assert.That(windowed, Is.Not.Null, "_windowedButton");
            Assert.That(fullScreen, Is.Not.SameAs(windowed), "FullScreen and Windowed buttons must be distinct.");

            var audio = new SerializedObject(prefab.GetComponent<SettingsPanelView>());
            var screenDamage = new SerializedObject(prefab.GetComponent<ScreenDamageOptionsView>());
            var camera = new SerializedObject(prefab.GetComponent<CameraOptionsView>());
            var reserved = new HashSet<Object>
            {
                audio.FindProperty("_masterSlider").objectReferenceValue,
                audio.FindProperty("_musicSlider").objectReferenceValue,
                audio.FindProperty("_sfxSlider").objectReferenceValue,
                audio.FindProperty("_backButton").objectReferenceValue,
                screenDamage.FindProperty("_intensity").objectReferenceValue,
                camera.FindProperty("_offsetIntensity").objectReferenceValue,
                camera.FindProperty("_smoothing").objectReferenceValue,
                camera.FindProperty("_followSpeed").objectReferenceValue,
                camera.FindProperty("_reset").objectReferenceValue,
            };

            Assert.That(reserved.Contains(fullScreen), Is.False);
            Assert.That(reserved.Contains(windowed), Is.False);

            foreach (string path in new[] { MainMenuPrefabPath, TownOptionsPrefabPath, RaidMenuPrefabPath })
            {
                var container = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.That(container, Is.Not.Null, path);
                Assert.That(container.GetComponentInChildren<DisplayModeOptionsView>(true), Is.Not.Null,
                    $"{path} must include DisplayModeOptionsView via SettingsPanel.");
            }
        }

        private (Button, Image) CreateButton(string name, string field)
        {
            var child = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            child.transform.SetParent(_root.transform);
            Image image = child.GetComponent<Image>();
            Button button = child.GetComponent<Button>();
            button.targetGraphic = image;
            SetField(field, button);
            return (button, image);
        }

        private void Invoke(string method) => typeof(DisplayModeOptionsView)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_view, null);

        private void SetField(string name, object value) => typeof(DisplayModeOptionsView)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_view, value);
    }
}
#endif
