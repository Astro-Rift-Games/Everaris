#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): where an overlay draws, checked on pixels rendered by the project's real 2D renderer.
    /// The rig packs sorting orders tightly, so an overlay must draw right after its own base and still below any renderer of a
    /// higher order, wherever the piece stands and however its base is rotated.
    /// </summary>
    public sealed class EquipmentEnhancementSortingRenderTests
    {
        private const int Size = 600;
        private const int BaseOrder = 2;
        private const string OverlayMaterialPath = "Assets/Art/Shaders/EquipmentEnhancementSprite.mat";
        private const string UnlitMaterialPath = "Packages/com.unity.render-pipelines.universal/Runtime/Materials/Sprite-Unlit-Default.mat";

        private readonly List<Object> _created = new();
        private Camera _camera;
        private Sprite _sprite;
        private Material _unlit;
        private Material _overlayMaterial;
        private LootDefinitionCatalog _catalog;
        private EquipmentEnhancementProfile _profile;
        private LootDefinition _helmet;
        private int _layer;

        [SetUp]
        public void SetUp()
        {
            _layer = SortingLayer.NameToID("Characters");
            _unlit = AssetDatabase.LoadAssetAtPath<Material>(UnlitMaterialPath);
            _overlayMaterial = AssetDatabase.LoadAssetAtPath<Material>(OverlayMaterialPath);
            Assert.That(_unlit, Is.Not.Null);
            Assert.That(_overlayMaterial, Is.Not.Null);

            var cameraObject = Own(new GameObject("SortingProbeCamera"));
            _camera = cameraObject.AddComponent<Camera>();
            _camera.orthographic = true;
            _camera.orthographicSize = 3f;
            _camera.transform.position = new Vector3(0f, 0f, -10f);
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.black;

            // 6x6 texels, a 1-texel transparent frame around a 4x4 opaque block: the overlay rim draws on the block edge.
            var texture = Own(new Texture2D(6, 6, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp });
            for (int y = 0; y < 6; y++)
                for (int x = 0; x < 6; x++)
                    texture.SetPixel(x, y, x >= 1 && x <= 4 && y >= 1 && y <= 4 ? Color.white : Color.clear);
            texture.Apply();
            _sprite = Own(Sprite.Create(texture, new Rect(0, 0, 6, 6), new Vector2(0.5f, 0.5f), 6f));

            _catalog = Own(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            _profile = Own(ScriptableObject.CreateInstance<EquipmentEnhancementProfile>());
            _helmet = Own(ScriptableObject.CreateInstance<LootDefinition>());
            SetField(_helmet, "_id", "PROBE_HELMET");
            SetField(_helmet, "_displayName", "PROBE_HELMET");
            SetField(_helmet, "_category", LootCategory.Helmet);
        }

        [TearDown]
        public void TearDown()
        {
            for (int index = _created.Count - 1; index >= 0; index--)
                if (_created[index] != null) Object.DestroyImmediate(_created[index]);
            _created.Clear();
        }

        [UnityTest]
        public IEnumerator OverlayDrawsOverItsOwnBase_ButBelowARendererOfAHigherOrder()
        {
            Probe alone = BuildPiece(-1.6f, 0f, withHigherOrderNeighbour: false);
            Probe covered = BuildPiece(1.6f, 0f, withHigherOrderNeighbour: true);
            alone.Presenter.PresentFrame();
            covered.Presenter.PresentFrame();
            yield return null;

            Color32[] pixels = Render();
            Color32 aloneEdge = pixels[Index(alone.EdgePixel)];
            Color32 coveredEdge = pixels[Index(covered.EdgePixel)];

            // The base is pure red; the level-3 armor rim adds its warm color on the edge texels when the overlay draws after the base.
            Assert.That(aloneEdge.g, Is.GreaterThan(150), $"the overlay glows on its base edge, got {aloneEdge}");
            // A neighbour of a higher order (pure blue) covers the whole piece, overlay included.
            Assert.That(coveredEdge, Is.EqualTo(new Color32(0, 0, 255, 255)), "the overlay must not draw over a renderer of a higher order");
        }

        [UnityTest]
        public IEnumerator OverlayDrawsAfterItsBase_AtAnyHeightOfTheRig_AndWhateverTheBaseRotation()
        {
            foreach (float height in new[] { 0f, 37.31f, -120.77f })
            {
                foreach (float rotation in new[] { 0f, 90f, 180f, 270f })
                {
                    Probe probe = BuildPiece(0f, height, withHigherOrderNeighbour: false, baseRotationZ: rotation);
                    probe.Presenter.PresentFrame();
                    yield return null;

                    Color32 edge = Render(height)[Index(probe.EdgePixel)];
                    Assert.That(edge.g, Is.GreaterThan(150), $"height {height}, rotation {rotation}: the overlay draws after its base, got {edge}");
                    Object.DestroyImmediate(probe.Root);
                }
            }
        }

        // ---- helpers ----------------------------------------------------------------------------------------------

        private sealed class Probe
        {
            public GameObject Root;
            public SpriteRenderer Base;
            public SpriteRenderer Overlay;
            public PlayerEquipmentEnhancementPresenter Presenter;
            public Vector2Int EdgePixel;
        }

        private Probe BuildPiece(float x, float y, bool withHigherOrderNeighbour, float baseRotationZ = 0f)
        {
            var root = Own(new GameObject("ProbeRoot"));
            root.SetActive(false);
            root.AddComponent<SortingGroup>().sortingLayerID = _layer;
            root.transform.position = new Vector3(x, y, 0f);

            var baseObject = new GameObject("Base");
            baseObject.transform.SetParent(root.transform, false);
            baseObject.transform.localRotation = Quaternion.Euler(0f, 0f, baseRotationZ);
            SpriteRenderer baseRenderer = baseObject.AddComponent<SpriteRenderer>();
            baseRenderer.sprite = _sprite;
            baseRenderer.sharedMaterial = _unlit;
            baseRenderer.color = Color.red;
            baseRenderer.sortingLayerID = _layer;
            baseRenderer.sortingOrder = BaseOrder;

            var overlayObject = new GameObject("Overlay");
            overlayObject.transform.SetParent(baseObject.transform, false);
            SpriteRenderer overlay = overlayObject.AddComponent<SpriteRenderer>();
            overlay.sharedMaterial = _overlayMaterial;
            overlay.enabled = false;

            if (withHigherOrderNeighbour)
            {
                var neighbour = new GameObject("Neighbour");
                neighbour.transform.SetParent(root.transform, false);
                // Equal orders tie by hierarchy order inside the sorting group: first in the hierarchy puts this renderer before the
                // overlay, so a tie would let the overlay glow over it. This is the bad case the overlay order must avoid.
                neighbour.transform.SetAsFirstSibling();
                SpriteRenderer neighbourRenderer = neighbour.AddComponent<SpriteRenderer>();
                neighbourRenderer.sprite = _sprite;
                neighbourRenderer.sharedMaterial = _unlit;
                neighbourRenderer.color = Color.blue;
                neighbourRenderer.sortingLayerID = _layer;
                neighbourRenderer.sortingOrder = BaseOrder + 1;
            }

            var source = new FakeSource { LootCatalog = _catalog };
            source.Slot = (_helmet, ArmorRecord(level: 3));
            var presenter = root.AddComponent<PlayerEquipmentEnhancementPresenter>();
            presenter.Configure(source, _profile,
                new[] { new EquipmentEnhancementTarget(EquipmentEnhancementTargetKind.Helmet, baseRenderer, overlay) });
            root.SetActive(true);

            // The left edge texel column of the opaque block, at the vertical middle, in pixels of the 600x600 camera (100 px per unit).
            // A rotated base only turns the block around its centre, so a pixel on the block's left edge at rotation 0 is the pixel
            // the same distance from the centre along the rotated axis.
            Vector2 centre = new Vector2(Size / 2f + x * 100f, Size / 2f);
            Vector2 offset = Quaternion.Euler(0f, 0f, baseRotationZ) * new Vector2(-31f, 0f);
            return new Probe
            {
                Root = root,
                Base = baseRenderer,
                Overlay = overlay,
                Presenter = presenter,
                EdgePixel = new Vector2Int(Mathf.RoundToInt(centre.x + offset.x), Mathf.RoundToInt(centre.y + offset.y))
            };
        }

        private EquipmentUnitNetworkData ArmorRecord(int level)
        {
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Helmet, new WeaponGemSocket[0], out GemSocketSet set, out string error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(GemSocketPieceKind.Helmet, set, level, new EquipmentImbue(ImbueElement.None), _catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        private Color32[] Render(float cameraY = 0f)
        {
            _camera.transform.position = new Vector3(0f, cameraY, -10f);
            RenderTexture target = RenderTexture.GetTemporary(Size, Size, 24);
            RenderTexture previous = RenderTexture.active;
            try
            {
                _camera.targetTexture = target;
                _camera.Render();
                RenderTexture.active = target;
                var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                texture.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                Color32[] pixels = texture.GetPixels32();
                Object.DestroyImmediate(texture);
                return pixels;
            }
            finally
            {
                _camera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static int Index(Vector2Int pixel) => pixel.y * Size + pixel.x;


        private T Own<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }

        private static void SetField(object target, string name, object value)
        {
            System.Reflection.FieldInfo field = target.GetType().GetField(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }

        private sealed class FakeSource : IEquipmentEnhancementSource
        {
            public (LootDefinition Definition, EquipmentUnitNetworkData Record) Slot;
            public LootDefinitionCatalog LootCatalog { get; set; }

            public bool IsReadable => true;
            public int ObservedEquipmentRevision => 1;
            public WeaponSetSlot ActiveWeaponSetSlot => WeaponSetSlot.None;

            public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition)
            {
                definition = slot == EquipmentSlot.Helmet ? Slot.Definition : null;
                return definition != null;
            }

            public bool TryGetSlotRecord(EquipmentSlot slot, out EquipmentUnitNetworkData record)
            {
                record = slot == EquipmentSlot.Helmet ? Slot.Record : default;
                return EquipmentSlotRules.IsEquipmentSlot(slot);
            }
        }
    }
}
#endif
