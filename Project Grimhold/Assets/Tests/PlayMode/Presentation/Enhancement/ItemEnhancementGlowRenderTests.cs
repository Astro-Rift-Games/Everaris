#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the effect shader on a real UI render, on a 10 x 10 texel item drawn at 2 px per
    /// effect pixel. The element recolors the item and outlines it, a highlight outlines it in cream, the apply ring is tinted with
    /// the gem color and starts on the shader clock, and exactly one half of the gem orbit draws a given gem.
    /// </summary>
    public sealed class ItemEnhancementGlowRenderTests
    {
        private const int Size = 128;
        private const float Grid = 2f;
        private const float Margin = 44f;

        private readonly List<Object> _created = new();
        private ItemEnhancementBadgeStyle _style;
        private EquipmentEnhancementProfile _profile;
        private Camera _camera;
        private RenderTexture _target;
        private Sprite _sprite;
        private Transform _canvas;

        [SetUp]
        public void SetUp()
        {
            _style = AssetDatabase.LoadAssetAtPath<ItemEnhancementBadgeStyle>("Assets/Data/Presentation/ItemEnhancementBadgeStyle.asset");
            Assert.That(_style, Is.Not.Null);
            _profile = AssetDatabase.LoadAssetAtPath<EquipmentEnhancementProfile>("Assets/Data/Presentation/EquipmentEnhancementProfile.asset");
            _target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32);
            _created.Add(_target);

            var cameraObject = new GameObject("GlowRenderCamera", typeof(Camera));
            _created.Add(cameraObject);
            _camera = cameraObject.GetComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.black;
            _camera.orthographic = true;
            _camera.targetTexture = _target;
            _camera.enabled = false;

            var canvasObject = new GameObject("GlowRenderCanvas", typeof(RectTransform), typeof(Canvas));
            _created.Add(canvasObject);
            var canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = _camera;
            canvas.planeDistance = 1f;
            _canvas = canvasObject.transform;

            // A transparent border around an 8x8 opaque gray body, so the body edge has transparent neighbours.
            var texture = new Texture2D(10, 10, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            _created.Add(texture);
            for (int y = 0; y < 10; y++)
                for (int x = 0; x < 10; x++)
                    texture.SetPixel(x, y, x is 0 or 9 || y is 0 or 9 ? Color.clear : new Color(0.3f, 0.3f, 0.3f, 1f));
            texture.Apply();
            _sprite = Sprite.Create(texture, new Rect(0, 0, 10, 10), new Vector2(0.5f, 0.5f), 100f);
            _created.Add(_sprite);
        }

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
        }

        private ItemEnhancementGlow Layer(ItemEnhancementFxParams fx, float margin)
        {
            var go = new GameObject("Layer", typeof(RectTransform), typeof(Image), typeof(ItemEnhancementGlow));
            go.transform.SetParent(_canvas, false);
            var image = go.GetComponent<Image>();
            image.sprite = _sprite;
            image.raycastTarget = false;
            image.rectTransform.sizeDelta = new Vector2(20f + 2f * margin, 20f + 2f * margin);
            fx.GridPx = Grid;
            fx.MarginPx = margin;
            var glow = go.GetComponent<ItemEnhancementGlow>();
            glow.ApplyFx(fx, _style.GlowMaterial);
            return glow;
        }

        private ItemEnhancementFxParams ItemFx(ImbueElement element, bool highlighted = false)
        {
            Assert.That(_profile.TryGetImbueColor(element, out Color color), Is.True);
            return new ItemEnhancementFxParams
            {
                Mode = ItemEnhancementFxMode.Item, Element = element, Color = color, RimStrength = 1f, Tier = 3, Seed = 0.41f, Highlighted = highlighted
            };
        }

        private IEnumerator Render()
        {
            yield return null;
            Canvas.ForceUpdateCanvases();
            yield return null;
            _camera.Render();
        }

        /// <summary>
        /// Renders until the image satisfies the predicate, for at most two seconds. Patterns and particles animate on the shader
        /// clock, so one frame can catch a spark on the measured pixel; what is wrong on every frame still fails.
        /// </summary>
        private IEnumerator RenderUntil(System.Func<Color[], bool> predicate)
        {
            float deadline = Time.realtimeSinceStartup + 2f;
            do yield return Render();
            while (!predicate(Pixels()) && Time.realtimeSinceStartup < deadline);
        }

        private static readonly (int x, int y)[] BodyPixels = { (4, 4), (5, 5), (6, 3), (3, 6) };

        private static int CountBody(Color[] pixels, System.Func<Color, bool> matches)
        {
            int count = 0;
            foreach ((int x, int y) in BodyPixels)
                if (matches(At(pixels, x, y))) count++;
            return count;
        }

        private Color[] Pixels()
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = _target;
            var read = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            read.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            read.Apply();
            RenderTexture.active = previous;
            Color[] pixels = read.GetPixels();
            Object.DestroyImmediate(read);
            return pixels;
        }

        // The item rect is 20 x 20 px centred in the 128 target: effect pixel (px, py) covers target pixels 54 + 2 px .. 55 + 2 px.
        private static Color At(Color[] pixels, int effectX, int effectY) => pixels[(54 + 2 * effectY) * Size + 54 + 2 * effectX];

        [UnityTest]
        public IEnumerator AFireItem_IsRecoloredWarm_OnItsBody()
        {
            Layer(ItemFx(ImbueElement.Fire), 12f);
            int warm = 0;
            yield return RenderUntil(pixels => (warm = CountBody(pixels, c => c.r > c.b + 0.15f)) >= 3);

            Assert.That(warm, Is.GreaterThanOrEqualTo(3), "the gray body shifts toward the fire ramp");
        }

        [UnityTest]
        public IEnumerator AnIceItem_IsRecoloredCold_OnItsBody()
        {
            Layer(ItemFx(ImbueElement.Ice), 12f);
            int cold = 0;
            yield return RenderUntil(pixels => (cold = CountBody(pixels, c => c.b > c.r + 0.1f)) >= 3);

            Assert.That(cold, Is.GreaterThanOrEqualTo(3));
        }

        [UnityTest]
        public IEnumerator TheElementOutline_LightsThePixelsJustOutsideTheSilhouette_InTheElementColor()
        {
            Layer(ItemFx(ImbueElement.Fire), 12f);
            Color outline = default, farOutside = default;
            yield return RenderUntil(pixels =>
            {
                outline = At(pixels, 0, 5);
                farOutside = At(pixels, -5, 5);
                return outline.r > 0.3f && outline.r > outline.b + 0.15f && farOutside.r + farOutside.g + farOutside.b < 0.9f;
            });

            Assert.That(outline.r, Is.GreaterThan(0.3f), "the outline pixel left of the body");
            Assert.That(outline.r, Is.GreaterThan(outline.b + 0.15f), "in the fire color");
            Assert.That(farOutside.r + farOutside.g + farOutside.b, Is.LessThan(0.9f), "far outside, only particles may light");
        }

        [UnityTest]
        public IEnumerator TheHighlight_OutlinesTheItemInCream()
        {
            Layer(ItemFx(ImbueElement.Fire, highlighted: true), 12f);
            yield return Render();
            Color[] pixels = Pixels();

            Color outline = At(pixels, 0, 5);

            Assert.That(outline.r, Is.GreaterThan(0.6f));
            Assert.That(outline.g, Is.GreaterThan(0.55f), "cream, not orange");
            Assert.That(Mathf.Abs(outline.r - outline.b), Is.LessThan(0.3f));
        }

        [UnityTest]
        public IEnumerator TheApplyRing_IsTintedWithTheGemColor_AndStartsOnTheShaderClock()
        {
            Layer(ItemEnhancementFxRules.Apply(new Color(0.15f, 0.35f, 1f), Time.time, 30f, Grid, Margin, 0.3f), Margin);
            yield return Render();
            Color[] pixels = Pixels();

            int blue = 0;
            foreach (Color c in pixels)
                if (c.b > 0.45f && c.b > c.r + 0.2f) blue++;

            Assert.That(blue, Is.GreaterThan(8), "the dashed circle and the sparkle arms are drawn in the gem color from the first frames");
        }

        [UnityTest]
        public IEnumerator TheApplyRing_BeforeItsStartTime_DrawsNothing()
        {
            Layer(ItemEnhancementFxRules.Apply(new Color(0.15f, 0.35f, 1f), Time.time + 60f, 1f, Grid, Margin, 0.3f), Margin);
            yield return Render();

            foreach (Color c in Pixels()) Assert.That(c.r + c.g + c.b, Is.LessThan(0.05f));
        }

        [UnityTest]
        public IEnumerator AnOrbitingGem_IsDrawnByExactlyOneHalfOfTheOrbit()
        {
            Assert.That(_profile.TryGetGemColor(GemType.Fortitude, out Color red), Is.True);
            var orbit = new ItemEnhancementFxParams { Mode = ItemEnhancementFxMode.OrbitBack, GemCount = 1, Seed = 0.2f };
            orbit.SetGem(0, red);
            ItemEnhancementGlow back = Layer(orbit, Margin);
            orbit.Mode = ItemEnhancementFxMode.OrbitFront;
            ItemEnhancementGlow front = Layer(orbit, Margin);
            back.gameObject.SetActive(false);
            yield return Render();
            int frontLit = CountGem(Pixels());
            back.gameObject.SetActive(true);
            front.gameObject.SetActive(false);
            yield return Render();
            int backLit = CountGem(Pixels());

            Assert.That((frontLit > 0) ^ (backLit > 0), Is.True, $"upper half behind ({backLit} px), lower half in front ({frontLit} px): one of them draws the gem");
            Assert.That(frontLit + backLit, Is.EqualTo(4), "the 5 x 5 pixel gem: three body pixels and the shaded one below, in the gem color");
        }

        private static int CountGem(Color[] pixels)
        {
            int count = 0;
            foreach (Color c in pixels)
                if (c.r > 0.5f && c.g < 0.45f && c.b < 0.45f) count++;
            return count;
        }
    }
}
#endif
