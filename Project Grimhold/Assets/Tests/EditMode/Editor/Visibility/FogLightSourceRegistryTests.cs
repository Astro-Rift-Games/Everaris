using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Tests.EditMode.Visibility
{
    public sealed class FogLightSourceRegistryTests
    {
        private readonly List<GameObject> _objects = new();

        [SetUp]
        public void SetUp() => FogLightSourceRegistry.Clear();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _objects.Count; i++)
            {
                if (_objects[i] != null)
                {
                    Object.DestroyImmediate(_objects[i]);
                }
            }

            _objects.Clear();
            FogLightSourceRegistry.Clear();
        }

        private Light2D NewLight(Vector2 position, float intensity = 1.2f, float radius = 5f, Color? color = null,
            Light2D.LightType type = Light2D.LightType.Point)
        {
            var go = new GameObject("FogLight");
            _objects.Add(go);
            go.transform.position = position;
            Light2D light = go.AddComponent<Light2D>();
            light.lightType = type;
            light.intensity = intensity;
            light.pointLightOuterRadius = radius;
            light.color = color ?? Color.white;
            return light;
        }

        [Test]
        public void Register_AddsOnce_AndIgnoresNull()
        {
            Light2D light = NewLight(Vector2.zero);

            FogLightSourceRegistry.Register(light);
            FogLightSourceRegistry.Register(light);
            FogLightSourceRegistry.Register(null);

            Assert.That(FogLightSourceRegistry.Count, Is.EqualTo(1));
            Assert.That(FogLightSourceRegistry.Lights[0], Is.SameAs(light));
        }

        [Test]
        public void Unregister_RemovesOnlyThatLight_AndToleratesUnknownOnes()
        {
            Light2D kept = NewLight(Vector2.zero);
            Light2D removed = NewLight(Vector2.one);
            FogLightSourceRegistry.Register(kept);
            FogLightSourceRegistry.Register(removed);

            FogLightSourceRegistry.Unregister(removed);
            FogLightSourceRegistry.Unregister(removed);
            FogLightSourceRegistry.Unregister(null);

            Assert.That(FogLightSourceRegistry.Count, Is.EqualTo(1));
            Assert.That(FogLightSourceRegistry.Lights[0], Is.SameAs(kept));
        }

        [Test]
        public void Clear_EmptiesTheRegistry()
        {
            FogLightSourceRegistry.Register(NewLight(Vector2.zero));

            FogLightSourceRegistry.Clear();

            Assert.That(FogLightSourceRegistry.Count, Is.EqualTo(0));
        }

        [Test]
        public void DestroyedLights_ArePrunedWithoutAnUnregister()
        {
            Light2D light = NewLight(Vector2.zero);
            FogLightSourceRegistry.Register(light);

            Object.DestroyImmediate(light.gameObject);

            Assert.That(FogLightSourceRegistry.Count, Is.EqualTo(0));
        }

        [Test]
        public void AppendVisibleTo_AddsALitVisibleLightWithItsPositionRadiusIntensityAndTint()
        {
            Light2D light = NewLight(new Vector2(3f, -2f), intensity: 2f, radius: 4f, color: new Color(1f, 0f, 0f));
            FogLightSourceRegistry.Register(light);
            var output = new List<FogLightSource>();

            FogLightSourceRegistry.AppendVisibleTo(output, _ => true);

            Assert.That(output.Count, Is.EqualTo(1));
            Assert.That(output[0].Position, Is.EqualTo(new Vector2(3f, -2f)));
            Assert.That(output[0].Radius, Is.EqualTo(4f));
            Assert.That(output[0].Intensity, Is.EqualTo(2f));
            Assert.That(output[0].Visibility, Is.EqualTo(1f));
            Assert.That(output[0].Color, Is.EqualTo(FogLightSource.ShaderColor(light.color)));
        }

        [Test]
        public void AppendVisibleTo_HiddenSourceContributesNothing_AndItsNeighbourStillDoes()
        {
            Light2D hidden = NewLight(new Vector2(10f, 0f));
            Light2D seen = NewLight(new Vector2(1f, 0f));
            FogLightSourceRegistry.Register(hidden);
            FogLightSourceRegistry.Register(seen);
            var output = new List<FogLightSource>();

            FogLightSourceRegistry.AppendVisibleTo(output, point => point.x < 5f);

            Assert.That(output.Count, Is.EqualTo(1));
            Assert.That(output[0].Position, Is.EqualTo(new Vector2(1f, 0f)));
        }

        [Test]
        public void AppendVisibleTo_AsksVisibilityAboutTheLightsWorldPosition()
        {
            FogLightSourceRegistry.Register(NewLight(new Vector2(7f, 8f)));
            var asked = new List<Vector2>();

            FogLightSourceRegistry.AppendVisibleTo(new List<FogLightSource>(), point =>
            {
                asked.Add(point);
                return true;
            });

            Assert.That(asked, Is.EqualTo(new[] { new Vector2(7f, 8f) }));
        }

        [Test]
        public void AppendVisibleTo_SkipsUnlitDisabledAndNonPointLights_WithoutAskingVisibility()
        {
            Light2D dark = NewLight(Vector2.zero, intensity: 0f);
            Light2D disabled = NewLight(Vector2.zero);
            disabled.enabled = false;
            Light2D global = NewLight(Vector2.zero, type: Light2D.LightType.Global);
            FogLightSourceRegistry.Register(dark);
            FogLightSourceRegistry.Register(disabled);
            FogLightSourceRegistry.Register(global);
            int asks = 0;
            var output = new List<FogLightSource>();

            FogLightSourceRegistry.AppendVisibleTo(output, _ =>
            {
                asks++;
                return true;
            });

            Assert.That(output, Is.Empty);
            Assert.That(asks, Is.EqualTo(0));
        }

        [Test]
        public void ParticleDrivenLight_RegistersItsLightWhileEnabled_AndUnregistersWhenDisabled()
        {
            Light2D light = NewLight(Vector2.zero);
            var driven = light.gameObject.AddComponent<ParticleDrivenLight2D>();

            // Not [ExecuteAlways]: EditMode never runs its lifecycle, so invoke it in runtime order (Awake resolves _light first).
            InvokeLifecycle(driven, "Awake");
            InvokeLifecycle(driven, "OnEnable");
            Assert.That(FogLightSourceRegistry.Lights, Does.Contain(light));

            InvokeLifecycle(driven, "OnDisable");
            Assert.That(FogLightSourceRegistry.Lights, Has.No.Member(light));

            InvokeLifecycle(driven, "OnEnable");
            Assert.That(FogLightSourceRegistry.Lights, Does.Contain(light));
        }

        private static void InvokeLifecycle(ParticleDrivenLight2D driven, string methodName) =>
            typeof(ParticleDrivenLight2D)
                .GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(driven, null);

        [Test]
        public void ParticleDrivenLight_ReconfiguredToAnotherLight_MovesTheRegistration()
        {
            Light2D first = NewLight(Vector2.zero);
            Light2D second = NewLight(Vector2.one);
            var driven = first.gameObject.AddComponent<ParticleDrivenLight2D>();

            driven.Configure(second, null, .05f, .15f);

            Assert.That(FogLightSourceRegistry.Lights, Has.No.Member(first));
            Assert.That(FogLightSourceRegistry.Lights, Does.Contain(second));
        }

        [Test]
        public void HiddenRegistrySource_NeverReachesTheShaderSlots()
        {
            FogLightSourceRegistry.Register(NewLight(new Vector2(1f, 0f), color: Color.red));
            var sources = new List<FogLightSource>();
            FogLightSourceRegistry.AppendVisibleTo(sources, _ => false);
            var lights = new Vector4[VisionFogLightRules.MaxLights];
            var colors = new Vector4[VisionFogLightRules.MaxLights];

            int count = VisionFogLightRules.Select(sources, new Rect(-10f, -10f, 20f, 20f), Vector2.zero, 1.2f, lights, colors);

            Assert.That(count, Is.EqualTo(0));
            Assert.That(lights[0], Is.EqualTo(Vector4.zero));
            Assert.That(colors[0], Is.EqualTo(Vector4.zero));
        }
    }
}
