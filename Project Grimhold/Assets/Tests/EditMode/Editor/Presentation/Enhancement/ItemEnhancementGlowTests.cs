#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): one effect layer of a slot. Every layer of every cell shares ONE material; the
    /// per-layer parameters travel in the vertex data of its mesh (UV1..UV3, normal, tangent) and the animation runs in the
    /// shader, so nothing rebuilds a mesh per frame.
    /// </summary>
    public sealed class ItemEnhancementGlowTests
    {
        private readonly List<Object> _created = new();
        private Material _shared;
        private GameObject _canvas;

        [SetUp]
        public void SetUp()
        {
            _shared = AssetDatabase.LoadAssetAtPath<ItemEnhancementBadgeStyle>(ItemEnhancementBadgeStyleTests.StylePath)?.GlowMaterial;
            Assert.That(_shared, Is.Not.Null, "the style asset carries the shared glow material");
            _canvas = new GameObject("GlowCanvas", typeof(RectTransform), typeof(Canvas));
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_canvas);
            foreach (Object created in _created) Object.DestroyImmediate(created);
            _created.Clear();
        }

        private (Image image, ItemEnhancementGlow glow) NewLayer()
        {
            var go = new GameObject("Layer", typeof(RectTransform), typeof(Image), typeof(ItemEnhancementGlow));
            go.transform.SetParent(_canvas.transform, false);
            var image = go.GetComponent<Image>();
            image.rectTransform.sizeDelta = new Vector2(70f, 90f);
            return (image, go.GetComponent<ItemEnhancementGlow>());
        }

        private static ItemEnhancementFxParams Fire() => new()
        {
            Mode = ItemEnhancementFxMode.Item, Element = ImbueElement.Fire, Color = new Color(1f, 0.5f, 0.25f), RimStrength = 0.9f,
            ShineStrength = 0.75f, ShinePeriod = 3.2f, Tier = 3, ArmorLevel = 0, Grade = 6, Seed = 0.37f, GridPx = 2f, MarginPx = 10f
        };

        private static List<UIVertex> Mesh(Image image, ItemEnhancementGlow glow)
        {
            using var helper = new VertexHelper();
            Rect rect = image.rectTransform.rect;
            var corners = new[] { new Vector3(rect.xMin, rect.yMin), new Vector3(rect.xMin, rect.yMax), new Vector3(rect.xMax, rect.yMax), new Vector3(rect.xMax, rect.yMin) };
            foreach (Vector3 corner in corners) helper.AddVert(corner, Color.white, Vector4.zero);
            helper.AddTriangle(0, 1, 2);
            helper.AddTriangle(2, 3, 0);
            glow.ModifyMesh(helper);
            var vertices = new List<UIVertex>();
            for (int index = 0; index < helper.currentVertCount; index++)
            {
                var vertex = new UIVertex();
                helper.PopulateUIVertex(ref vertex, index);
                vertices.Add(vertex);
            }

            return vertices;
        }

        [Test]
        public void ApplyFx_PutsTheSharedMaterialOnTheLayer_AndClearRestoresTheDefault()
        {
            var (image, glow) = NewLayer();

            glow.ApplyFx(Fire(), _shared);

            Assert.That(glow.IsGlowing, Is.True);
            Assert.That(image.material, Is.SameAs(_shared));

            glow.Clear();

            Assert.That(glow.IsGlowing, Is.False);
            Assert.That(image.material, Is.SameAs(Graphic.defaultGraphicMaterial));
        }

        [Test]
        public void EveryLayer_SharesTheOneMaterial_AndNoInstanceIsCreated()
        {
            int before = Resources.FindObjectsOfTypeAll<Material>().Count(material => material.name.Contains(_shared.name));
            var layers = new[] { NewLayer(), NewLayer(), NewLayer() };

            foreach (var (_, glow) in layers) glow.ApplyFx(Fire(), _shared);

            foreach (var (image, _) in layers) Assert.That(image.material, Is.SameAs(_shared));
            Assert.That(Resources.FindObjectsOfTypeAll<Material>().Count(material => material.name.Contains(_shared.name)), Is.EqualTo(before),
                "no per-layer material instance");
        }

        [Test]
        public void TheMesh_CarriesTheParameters_InEveryVertex()
        {
            var (image, glow) = NewLayer();
            ItemEnhancementFxParams fx = Fire();
            glow.ApplyFx(fx, _shared);

            List<UIVertex> vertices = Mesh(image, glow);

            Assert.That(vertices, Has.Count.EqualTo(4));
            foreach (UIVertex vertex in vertices)
            {
                Assert.That(vertex.uv1, Is.EqualTo(new Vector4(fx.Color.r, fx.Color.g, fx.Color.b, fx.RimStrength)));
                // code = element 1 + 8 x mode 0 + 64 x tier 3 + 256 x armor 0 + 1024 x grade 6
                Assert.That(vertex.uv3, Is.EqualTo(new Vector4(1f + 192f + 6144f, 0.75f, 3.2f, 0.37f)));
            }
        }

        [Test]
        public void TheMesh_CarriesThePositionInEffectPixels_RelativeToTheItemRect()
        {
            var (image, glow) = NewLayer();
            glow.ApplyFx(Fire(), _shared);

            List<UIVertex> vertices = Mesh(image, glow);

            // 70 x 90 layer, 10 px margin, 2 px effect pixels: the item rect is 25 x 35 effect pixels, the layer starts 5 pixels outside it.
            Assert.That(new Vector2(vertices[0].uv2.x, vertices[0].uv2.y), Is.EqualTo(new Vector2(-5f, -5f)));
            Assert.That(new Vector2(vertices[2].uv2.x, vertices[2].uv2.y), Is.EqualTo(new Vector2(30f, 40f)));
            foreach (UIVertex vertex in vertices) Assert.That(new Vector2(vertex.uv2.z, vertex.uv2.w), Is.EqualTo(new Vector2(25f, 35f)));
        }

        [Test]
        public void TheGems_TravelInTheNormalAndTangent_AsPackedColors_InSocketOrder()
        {
            var (image, glow) = NewLayer();
            ItemEnhancementFxParams fx = Fire();
            fx.GemCount = 4;
            fx.SetGem(0, new Color32(255, 0, 0, 255));
            fx.SetGem(1, new Color32(0, 255, 0, 255));
            fx.SetGem(2, new Color32(0, 0, 255, 255));
            fx.SetGem(3, new Color32(18, 52, 86, 255));
            glow.ApplyFx(fx, _shared);

            UIVertex vertex = Mesh(image, glow)[0];

            Assert.That(vertex.normal, Is.EqualTo(new Vector3(255f * 65536f, 255f * 256f, 255f)));
            Assert.That(vertex.tangent.x, Is.EqualTo(18f * 65536f + 52f * 256f + 86f));
            Assert.That(vertex.tangent.z, Is.EqualTo(4f), "how many gems are packed");
            Assert.That(ItemEnhancementFxParams.PackColor(new Color32(1, 2, 3, 255)), Is.EqualTo(65536f + 512f + 3f));
        }

        [Test]
        public void TheHighlight_IsABitOfTheCode()
        {
            var (image, glow) = NewLayer();
            ItemEnhancementFxParams fx = Fire();
            fx.Highlighted = true;
            glow.ApplyFx(fx, _shared);

            UIVertex vertex = Mesh(image, glow)[0];

            Assert.That(vertex.uv3.x, Is.EqualTo(1f + 192f + 6144f + 8192f));
        }

        [Test]
        public void TheModeAndTheArmorLevel_AreBitsOfTheCode()
        {
            var (image, glow) = NewLayer();
            ItemEnhancementFxParams fx = Fire();
            fx.Mode = ItemEnhancementFxMode.OrbitFront;
            fx.Element = ImbueElement.None;
            fx.Grade = 0;
            fx.ArmorLevel = 2;
            fx.Tier = 2;
            glow.ApplyFx(fx, _shared);

            Assert.That(Mesh(image, glow)[0].uv3.x, Is.EqualTo(0f + 8f * 5f + 64f * 2f + 256f * 2f));
        }

        [Test]
        public void TheApplyRing_PacksItsStartTimeAndDuration()
        {
            var (image, glow) = NewLayer();
            glow.ApplyFx(ItemEnhancementFxRules.Apply(new Color(0.2f, 0.4f, 1f), 12.5f, 0.9f, 2f, 10f, 0.4f), _shared);

            UIVertex vertex = Mesh(image, glow)[0];

            Assert.That(vertex.uv1, Is.EqualTo(new Vector4(0.2f, 0.4f, 1f, 12.5f)), "ring color and start time");
            Assert.That(vertex.uv3.y, Is.EqualTo(0.9f), "duration");
            Assert.That(vertex.uv3.w, Is.EqualTo(0.4f), "seed");
            Assert.That(vertex.uv3.x, Is.EqualTo(8f * 4f), "apply mode");
        }

        [Test]
        public void ClearedLayer_LeavesTheMeshUntouched()
        {
            var (image, glow) = NewLayer();
            glow.ApplyFx(Fire(), _shared);
            glow.Clear();

            foreach (UIVertex vertex in Mesh(image, glow))
            {
                Assert.That(vertex.uv1, Is.EqualTo(Vector4.zero));
                Assert.That(vertex.uv2, Is.EqualTo(Vector4.zero));
                Assert.That(vertex.uv3, Is.EqualTo(Vector4.zero));
            }
        }

        [Test]
        public void WithoutAMaterial_NothingGlows()
        {
            var (image, glow) = NewLayer();

            glow.ApplyFx(Fire(), null);

            Assert.That(glow.IsGlowing, Is.False);
            Assert.That(image.material, Is.SameAs(Graphic.defaultGraphicMaterial));
        }

        [Test]
        public void TheCanvas_ReceivesEveryVertexChannelTheShaderReads()
        {
            var (_, glow) = NewLayer();

            glow.ApplyFx(Fire(), _shared);

            AdditionalCanvasShaderChannels channels = _canvas.GetComponent<Canvas>().additionalShaderChannels;
            const AdditionalCanvasShaderChannels needed = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2 |
                AdditionalCanvasShaderChannels.TexCoord3 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
            Assert.That(channels & needed, Is.EqualTo(needed));
        }

        [Test]
        public void ApplyingTheSameParameters_DoesNotDirtyTheMeshAgain_AndNothingRunsPerFrame()
        {
            var (_, glow) = NewLayer();
            glow.ApplyFx(Fire(), _shared);
            int version = glow.Version;

            glow.ApplyFx(Fire(), _shared);

            Assert.That(glow.Version, Is.EqualTo(version), "a refresh with the same parameters rewrites nothing");
            ItemEnhancementFxParams other = Fire();
            other.Highlighted = true;
            glow.ApplyFx(other, _shared);
            Assert.That(glow.Version, Is.GreaterThan(version));
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            foreach (string perFrame in new[] { "Update", "LateUpdate", "FixedUpdate" })
                Assert.That(typeof(ItemEnhancementGlow).GetMethod(perFrame, flags), Is.Null, perFrame);
        }

        [Test]
        public void TheParameters_AreReadable_ForTheViewAndTheTests()
        {
            var (_, glow) = NewLayer();
            ItemEnhancementFxParams fx = Fire();
            glow.ApplyFx(fx, _shared);

            Assert.That(glow.Params.Element, Is.EqualTo(ImbueElement.Fire));
            Assert.That(glow.Params.Tier, Is.EqualTo(3));
        }
    }
}
#endif
