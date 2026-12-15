#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    public sealed class DisplayModePreferencesTests
    {
        private DisplayModePreferencesTestScope _scope;

        [SetUp]
        public void SetUp()
        {
            _scope = new DisplayModePreferencesTestScope();
        }

        [TearDown]
        public void TearDown()
        {
            _scope.Dispose();
        }

        [TestCase(FullScreenMode.Windowed, DisplayMode.Windowed)]
        [TestCase(FullScreenMode.FullScreenWindow, DisplayMode.FullScreen)]
        [TestCase(FullScreenMode.ExclusiveFullScreen, DisplayMode.FullScreen)]
        public void GetCurrent_WhenUnset_DerivesFromBackendWithoutWritingPlayerPrefs(
            FullScreenMode fullScreenMode,
            DisplayMode expected)
        {
            var backend = new FakeDisplayModeBackend(fullScreenMode, 1280, 720, 1920, 1080);

            DisplayMode actual = DisplayModePreferences.GetCurrent(backend);

            Assert.That(actual, Is.EqualTo(expected));
            Assert.That(PlayerPrefs.HasKey(DisplayModePreferences.ModeKey), Is.False);
            Assert.That(PlayerPrefs.HasKey(DisplayModePreferences.WindowedWidthKey), Is.False);
            Assert.That(PlayerPrefs.HasKey(DisplayModePreferences.WindowedHeightKey), Is.False);
        }

        [Test]
        public void Set_FullScreen_PersistsModeRemembersWindowedSizeAndAppliesFullScreenWindow()
        {
            var backend = new FakeDisplayModeBackend(FullScreenMode.Windowed, 1024, 576, 1920, 1080);

            DisplayModePreferences.Set(DisplayMode.FullScreen, backend);

            Assert.That(backend.Calls.Count, Is.EqualTo(1));
            Assert.That(backend.Calls[0], Is.EqualTo((1920, 1080, FullScreenMode.FullScreenWindow)));
            Assert.That(PlayerPrefs.GetInt(DisplayModePreferences.ModeKey), Is.EqualTo((int)DisplayMode.FullScreen));
            Assert.That(PlayerPrefs.GetInt(DisplayModePreferences.WindowedWidthKey), Is.EqualTo(1024));
            Assert.That(PlayerPrefs.GetInt(DisplayModePreferences.WindowedHeightKey), Is.EqualTo(576));
            Assert.That(DisplayModePreferences.GetCurrent(backend), Is.EqualTo(DisplayMode.FullScreen));
        }

        [Test]
        public void Set_Windowed_UsesRememberedWindowedSizeAndPersistsMode()
        {
            var backend = new FakeDisplayModeBackend(FullScreenMode.Windowed, 1024, 576, 1920, 1080);

            DisplayModePreferences.Set(DisplayMode.FullScreen, backend);
            DisplayModePreferences.Set(DisplayMode.Windowed, backend);

            Assert.That(backend.Calls.Count, Is.EqualTo(2));
            Assert.That(backend.Calls[1], Is.EqualTo((1024, 576, FullScreenMode.Windowed)));
            Assert.That(PlayerPrefs.GetInt(DisplayModePreferences.ModeKey), Is.EqualTo((int)DisplayMode.Windowed));
            Assert.That(DisplayModePreferences.GetCurrent(backend), Is.EqualTo(DisplayMode.Windowed));
        }

        [Test]
        public void Set_Windowed_WithoutSavedSize_UsesDefault1280x720ClampedToMonitor()
        {
            var standardMonitor = new FakeDisplayModeBackend(FullScreenMode.FullScreenWindow, 1920, 1080, 1920, 1080);
            DisplayModePreferences.Set(DisplayMode.Windowed, standardMonitor);
            Assert.That(standardMonitor.Calls[0], Is.EqualTo((1280, 720, FullScreenMode.Windowed)));

            _scope.Clear();

            var smallMonitor = new FakeDisplayModeBackend(FullScreenMode.FullScreenWindow, 1024, 600, 1024, 600);
            DisplayModePreferences.Set(DisplayMode.Windowed, smallMonitor);
            Assert.That(smallMonitor.Calls[0], Is.EqualTo((1024, 600, FullScreenMode.Windowed)));
        }

        [Test]
        public void ApplySavedIfConfigured_WhenUnset_DoesNotCallSetResolution()
        {
            var backend = new FakeDisplayModeBackend(FullScreenMode.Windowed, 1280, 720, 1920, 1080);

            DisplayModePreferences.ApplySavedIfConfigured(backend);

            Assert.That(backend.Calls, Is.Empty);
        }

        [Test]
        public void ApplySavedIfConfigured_WhenStored_AppliesStoredMode()
        {
            PlayerPrefs.SetInt(DisplayModePreferences.ModeKey, (int)DisplayMode.FullScreen);
            PlayerPrefs.Save();
            var backend = new FakeDisplayModeBackend(FullScreenMode.Windowed, 960, 540, 1920, 1080);

            DisplayModePreferences.ApplySavedIfConfigured(backend);

            Assert.That(backend.Calls.Count, Is.EqualTo(1));
            Assert.That(backend.Calls[0], Is.EqualTo((1920, 1080, FullScreenMode.FullScreenWindow)));
        }

        internal sealed class FakeDisplayModeBackend : IDisplayModeBackend
        {
            public FullScreenMode CurrentFullScreenMode { get; private set; }
            public int CurrentWindowWidth { get; private set; }
            public int CurrentWindowHeight { get; private set; }
            public int MonitorWidth { get; }
            public int MonitorHeight { get; }
            public List<(int Width, int Height, FullScreenMode Mode)> Calls { get; } = new();

            public FakeDisplayModeBackend(
                FullScreenMode currentFullScreenMode,
                int currentWindowWidth,
                int currentWindowHeight,
                int monitorWidth,
                int monitorHeight)
            {
                CurrentFullScreenMode = currentFullScreenMode;
                CurrentWindowWidth = currentWindowWidth;
                CurrentWindowHeight = currentWindowHeight;
                MonitorWidth = monitorWidth;
                MonitorHeight = monitorHeight;
            }

            public void SetResolution(int width, int height, FullScreenMode fullScreenMode)
            {
                Calls.Add((width, height, fullScreenMode));
                CurrentWindowWidth = width;
                CurrentWindowHeight = height;
                CurrentFullScreenMode = fullScreenMode;
            }
        }

        internal sealed class DisplayModePreferencesTestScope : System.IDisposable
        {
            private static readonly string[] Keys =
            {
                DisplayModePreferences.ModeKey,
                DisplayModePreferences.WindowedWidthKey,
                DisplayModePreferences.WindowedHeightKey,
            };

            private readonly Dictionary<string, int?> _previous = new();

            public DisplayModePreferencesTestScope()
            {
                foreach (string key in Keys)
                {
                    _previous[key] = PlayerPrefs.HasKey(key) ? PlayerPrefs.GetInt(key) : null;
                }

                Clear();
            }

            public void Clear()
            {
                foreach (string key in Keys)
                {
                    PlayerPrefs.DeleteKey(key);
                }

                PlayerPrefs.Save();
            }

            public void Dispose()
            {
                foreach (string key in Keys)
                {
                    if (_previous.TryGetValue(key, out int? value) && value.HasValue)
                    {
                        PlayerPrefs.SetInt(key, value.Value);
                    }
                    else
                    {
                        PlayerPrefs.DeleteKey(key);
                    }
                }

                PlayerPrefs.Save();
            }
        }
    }
}
#endif
