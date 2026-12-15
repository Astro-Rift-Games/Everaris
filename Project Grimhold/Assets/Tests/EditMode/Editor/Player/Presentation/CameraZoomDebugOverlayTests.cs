#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Player.Presentation
{
    public sealed class CameraZoomDebugOverlayTests
    {
        private const float Tolerance = 0.0001f;

        private GameObject _cameraObject;
        private Camera _camera;
        private LocalCameraController _controller;
        private GameplayCameraConfig _config;

        [SetUp]
        public void SetUp()
        {
            _cameraObject = new GameObject("CameraZoomDebugOverlayTests");
            _camera = _cameraObject.AddComponent<Camera>();
            _camera.orthographic = true;
            _camera.orthographicSize = 5f;

            _controller = _cameraObject.AddComponent<LocalCameraController>();
            _config = ScriptableObject.CreateInstance<GameplayCameraConfig>();
            SetConfigOrthographicSize(10f);

            var controllerObject = new SerializedObject(_controller);
            controllerObject.FindProperty("_config").objectReferenceValue = _config;
            controllerObject.ApplyModifiedPropertiesWithoutUndo();

            typeof(LocalCameraController)
                .GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(_controller, null);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_cameraObject);
            Object.DestroyImmediate(_config);
        }

        [Test]
        public void UpdateCamera_WithoutDebugOverride_AppliesConfigOrthographicSize()
        {
            _controller.UpdateCamera(0.016f);

            Assert.That(_camera.orthographicSize, Is.EqualTo(10f).Within(Tolerance));
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.Null);
        }

        [Test]
        public void SetDebugOrthographicSizeOverride_AppliesOverrideWithoutMutatingConfig()
        {
            _controller.SetDebugOrthographicSizeOverride(7.5f);
            _controller.UpdateCamera(0.016f);

            Assert.That(_camera.orthographicSize, Is.EqualTo(7.5f).Within(Tolerance));
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.EqualTo(7.5f).Within(Tolerance));
            Assert.That(_config.OrthographicSize, Is.EqualTo(10f).Within(Tolerance));
        }

        [Test]
        public void SetDebugOrthographicSizeOverride_Null_RestoresConfigOrthographicSize()
        {
            _controller.SetDebugOrthographicSizeOverride(7.5f);
            _controller.UpdateCamera(0.016f);

            _controller.SetDebugOrthographicSizeOverride(null);
            _controller.UpdateCamera(0.016f);

            Assert.That(_camera.orthographicSize, Is.EqualTo(10f).Within(Tolerance));
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.Null);
        }

        [Test]
        public void SetDebugOrthographicSizeOverride_ClampsRangeAndIgnoresNonFiniteValues()
        {
            _controller.SetDebugOrthographicSizeOverride(0.5f);
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.EqualTo(LocalCameraController.MinDebugOrthographicSize).Within(Tolerance));

            _controller.SetDebugOrthographicSizeOverride(99f);
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.EqualTo(LocalCameraController.MaxDebugOrthographicSize).Within(Tolerance));

            _controller.SetDebugOrthographicSizeOverride(8f);
            _controller.SetDebugOrthographicSizeOverride(float.NaN);
            _controller.SetDebugOrthographicSizeOverride(float.PositiveInfinity);
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.EqualTo(8f).Within(Tolerance));
        }

        [Test]
        public void StepZoom_AdjustsCurrentValueAndClampsToValidRange()
        {
            CameraZoomDebugOverlay.StepZoom(_controller, -0.5f);
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.EqualTo(9.5f).Within(Tolerance));

            CameraZoomDebugOverlay.StepZoom(_controller, 0.5f);
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.EqualTo(10f).Within(Tolerance));

            _controller.SetDebugOrthographicSizeOverride(LocalCameraController.MinDebugOrthographicSize + 0.1f);
            CameraZoomDebugOverlay.StepZoom(_controller, -1f);
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.EqualTo(LocalCameraController.MinDebugOrthographicSize).Within(Tolerance));

            _controller.SetDebugOrthographicSizeOverride(LocalCameraController.MaxDebugOrthographicSize - 0.1f);
            CameraZoomDebugOverlay.StepZoom(_controller, 1f);
            Assert.That(_controller.DebugOrthographicSizeOverride, Is.EqualTo(LocalCameraController.MaxDebugOrthographicSize).Within(Tolerance));
        }

        private void SetConfigOrthographicSize(float size)
        {
            var so = new SerializedObject(_config);
            so.FindProperty("_orthographicSize").floatValue = size;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
#endif
