#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4) on the real <c>NetworkPlayer.prefab</c>: every decorated piece has its overlay, the
    /// overlays and auras obey the entity visibility presenter, and the base renderers keep the material hit flash relies on.
    /// </summary>
    public sealed class NetworkPlayerEnhancementWiringTests
    {
        private const string PrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string OverlayMaterialPath = "Assets/Art/Shaders/EquipmentEnhancementSprite.mat";
        private const string ProfilePath = "Assets/Data/Presentation/EquipmentEnhancementProfile.asset";

        private GameObject _root;

        [SetUp]
        public void SetUp() => _root = PrefabUtility.LoadPrefabContents(PrefabPath);

        [TearDown]
        public void TearDown()
        {
            if (_root != null) PrefabUtility.UnloadPrefabContents(_root);
        }

        [Test]
        public void ThePlayer_HasOneEnhancementPresenter_BoundToItsEquipmentControllerAndTheSharedProfile()
        {
            PlayerEquipmentEnhancementPresenter[] presenters = _root.GetComponentsInChildren<PlayerEquipmentEnhancementPresenter>(true);
            Assert.That(presenters, Has.Length.EqualTo(1));

            var serialized = new SerializedObject(presenters[0]);
            var equipment = _root.GetComponent<PlayerWeaponEquipmentNetworkController>();
            Assert.That(serialized.FindProperty("_equipmentSource").objectReferenceValue, Is.SameAs(equipment));
            Assert.That(serialized.FindProperty("_profile").objectReferenceValue,
                Is.SameAs(AssetDatabase.LoadAssetAtPath<EquipmentEnhancementProfile>(ProfilePath)));

            // The records decode with the catalog the equipment controller encodes with: the presenter keeps no catalog of its own.
            Assert.That(serialized.FindProperty("_lootCatalog"), Is.Null, "no serialized catalog field on the presenter");
            Object equipmentCatalog = new SerializedObject(equipment).FindProperty("_lootCatalog").objectReferenceValue;
            Assert.That(equipmentCatalog, Is.Not.Null);
            Assert.That(new NetworkEquipmentEnhancementSource(equipment).LootCatalog, Is.SameAs(equipmentCatalog));
        }

        [Test]
        public void ThePrefabFile_KeepsNoOrphanCatalogReference_OnTheEnhancementPresenter()
        {
            var script = MonoScript.FromMonoBehaviour(_root.GetComponentInChildren<PlayerEquipmentEnhancementPresenter>(true));
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string guid, out long _), Is.True);
            string yaml = System.IO.File.ReadAllText(PrefabPath);
            int blocks = 0;
            foreach (string block in yaml.Split(new[] { "--- !u!" }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                if (!block.Contains($"guid: {guid}")) continue;
                blocks++;
                Assert.That(block, Does.Not.Contain("_lootCatalog"), "a removed serialized field must not linger in the prefab");
            }

            Assert.That(blocks, Is.EqualTo(1));
        }

        [Test]
        public void EveryDecoratedPiece_HasAnOverlayOverTheRendererItsPresenterDrives()
        {
            var weapons = new SerializedObject(_root.GetComponentInChildren<PlayerWeaponPresenter>(true));
            var armor = new SerializedObject(_root.GetComponentInChildren<PlayerArmorPresenter>(true));
            var expected = new Dictionary<EquipmentEnhancementTargetKind, List<Object>>
            {
                [EquipmentEnhancementTargetKind.MainHand] = new() { weapons.FindProperty("_mainHandRenderer").objectReferenceValue },
                [EquipmentEnhancementTargetKind.OffHand] = new() { weapons.FindProperty("_offHandRenderer").objectReferenceValue },
                [EquipmentEnhancementTargetKind.Helmet] = new() { armor.FindProperty("_helmetVisual").objectReferenceValue },
                [EquipmentEnhancementTargetKind.Armor] = new() { armor.FindProperty("_armorVisual").objectReferenceValue },
                [EquipmentEnhancementTargetKind.Gloves] = new()
                {
                    armor.FindProperty("_leftGloveVisual").objectReferenceValue,
                    armor.FindProperty("_rightGloveVisual").objectReferenceValue
                },
                [EquipmentEnhancementTargetKind.Boots] = new() { armor.FindProperty("_bootsVisual").objectReferenceValue }
            };

            SerializedProperty targets = new SerializedObject(_root.GetComponentInChildren<PlayerEquipmentEnhancementPresenter>(true))
                .FindProperty("_targets");
            for (int index = 0; index < targets.arraySize; index++)
            {
                SerializedProperty target = targets.GetArrayElementAtIndex(index);
                var kind = (EquipmentEnhancementTargetKind)target.FindPropertyRelative("_kind").enumValueIndex;
                Object baseRenderer = target.FindPropertyRelative("_base").objectReferenceValue;
                Assert.That(expected[kind], Does.Contain(baseRenderer), $"{kind} overlay decorates the renderer its presenter drives");
                expected[kind].Remove(baseRenderer);
            }

            foreach (KeyValuePair<EquipmentEnhancementTargetKind, List<Object>> pair in expected)
            {
                Assert.That(pair.Value, Is.Empty, $"{pair.Key} has a target for every renderer it decorates");
            }
        }

        [Test]
        public void EveryOverlay_IsAChildOfItsBaseAtZero_WithTheSharedMaterial_AndTheBaseKeepsItsMaterial()
        {
            var overlayMaterial = AssetDatabase.LoadAssetAtPath<Material>(OverlayMaterialPath);
            Assert.That(overlayMaterial, Is.Not.Null);

            foreach (SerializedProperty target in Targets())
            {
                var baseRenderer = (SpriteRenderer)target.FindPropertyRelative("_base").objectReferenceValue;
                var overlay = (SpriteRenderer)target.FindPropertyRelative("_overlay").objectReferenceValue;
                Assert.That(baseRenderer, Is.Not.Null);
                Assert.That(overlay, Is.Not.Null, baseRenderer.name);
                Assert.That(overlay.transform.parent, Is.SameAs(baseRenderer.transform), baseRenderer.name);
                Assert.That(overlay.transform.localPosition, Is.EqualTo(Vector3.zero), baseRenderer.name);
                Assert.That(overlay.transform.localRotation, Is.EqualTo(Quaternion.identity), baseRenderer.name);
                Assert.That(overlay.transform.localScale, Is.EqualTo(Vector3.one), baseRenderer.name);
                Assert.That(overlay.sharedMaterial, Is.SameAs(overlayMaterial), baseRenderer.name);
                Assert.That(overlay.enabled, Is.False, "an overlay starts hidden until a piece is enhanced");
                Assert.That(baseRenderer.sharedMaterial, Is.Not.SameAs(overlayMaterial),
                    "hit flash swaps the base material, so the base must never carry the overlay");
            }
        }

        [Test]
        public void EveryOverlayAndAura_IsRegisteredWithTheVisibilityPresenter_AndHiddenWhenTheEntityIsNotSeen()
        {
            var visibility = _root.GetComponent<EntityVisibilityPresenter>();
            Assert.That(visibility, Is.Not.Null);
            var registered = new HashSet<Object>();
            SerializedProperty renderers = new SerializedObject(visibility).FindProperty("_renderers");
            for (int index = 0; index < renderers.arraySize; index++)
            {
                registered.Add(renderers.GetArrayElementAtIndex(index).objectReferenceValue);
            }

            var added = new List<Renderer>();
            foreach (SerializedProperty target in Targets())
            {
                added.Add((Renderer)target.FindPropertyRelative("_overlay").objectReferenceValue);
                var aura = (ParticleSystem)target.FindPropertyRelative("_aura").objectReferenceValue;
                if (aura != null) added.Add(aura.GetComponent<ParticleSystemRenderer>());
            }

            Assert.That(added, Has.Count.GreaterThanOrEqualTo(7), "six pieces with gloves on both hands, plus the hand auras");
            Assert.That(added, Has.Some.InstanceOf<ParticleSystemRenderer>(), "imbued hand pieces carry an aura");
            foreach (Renderer renderer in added)
            {
                Assert.That(renderer, Is.Not.Null);
                Assert.That(registered, Does.Contain(renderer), $"{renderer.name} must obey visibility, or a hidden proxy shows its gear");
            }

            visibility.ApplyVisibility(0f);
            foreach (Renderer renderer in added)
            {
                Assert.That(renderer.forceRenderingOff, Is.True, renderer.name);
            }

            visibility.ApplyVisibility(1f);
            foreach (Renderer renderer in added)
            {
                Assert.That(renderer.forceRenderingOff, Is.False, renderer.name);
            }
        }

        [Test]
        public void EveryOverlayAndAura_ShareTheLayerAndSpriteMaskInteractionOfTheirBase()
        {
            foreach (SerializedProperty target in Targets())
            {
                var baseRenderer = (SpriteRenderer)target.FindPropertyRelative("_base").objectReferenceValue;
                var overlay = (SpriteRenderer)target.FindPropertyRelative("_overlay").objectReferenceValue;
                Assert.That(overlay.gameObject.layer, Is.EqualTo(baseRenderer.gameObject.layer),
                    $"{baseRenderer.name}: a camera or mask pass that filters the base by layer must filter its overlay the same way");
                Assert.That(overlay.maskInteraction, Is.EqualTo(baseRenderer.maskInteraction), baseRenderer.name);
                Assert.That(overlay.renderingLayerMask, Is.EqualTo(baseRenderer.renderingLayerMask), baseRenderer.name);

                var aura = (ParticleSystem)target.FindPropertyRelative("_aura").objectReferenceValue;
                if (aura == null) continue;
                Assert.That(aura.gameObject.layer, Is.EqualTo(baseRenderer.gameObject.layer), baseRenderer.name);
                Assert.That(aura.GetComponent<ParticleSystemRenderer>().maskInteraction, Is.EqualTo(baseRenderer.maskInteraction),
                    baseRenderer.name);
            }
        }

        [Test]
        public void EveryOverlay_SortsWithItsBase_AndBelowEveryRigRendererOfAHigherOrder()
        {
            var added = new HashSet<Renderer>();
            foreach (SerializedProperty target in Targets())
            {
                added.Add((Renderer)target.FindPropertyRelative("_overlay").objectReferenceValue);
                var aura = (ParticleSystem)target.FindPropertyRelative("_aura").objectReferenceValue;
                if (aura != null) added.Add(aura.GetComponent<ParticleSystemRenderer>());
            }

            foreach (SerializedProperty target in Targets())
            {
                var baseRenderer = (SpriteRenderer)target.FindPropertyRelative("_base").objectReferenceValue;
                var overlay = (SpriteRenderer)target.FindPropertyRelative("_overlay").objectReferenceValue;
                int order = EquipmentEnhancementSortingRule.ResolveOverlaySortingOrder(baseRenderer.sortingOrder);
                Assert.That(order, Is.GreaterThanOrEqualTo(baseRenderer.sortingOrder), baseRenderer.name);
                Assert.That(overlay.sortingOrder, Is.EqualTo(order), $"{baseRenderer.name}: the authored overlay already starts at its rule order");

                foreach (Renderer other in _root.GetComponentsInChildren<Renderer>(true))
                {
                    if (added.Contains(other) || other == baseRenderer || other.sortingLayerID != baseRenderer.sortingLayerID) continue;
                    if (other.sortingOrder <= baseRenderer.sortingOrder) continue;
                    Assert.That(order, Is.LessThan(other.sortingOrder),
                        $"the {baseRenderer.name} overlay (order {order}) must not draw over {other.name} (order {other.sortingOrder}), which covers its base");
                }
            }
        }

        [Test]
        public void TheOverlayMaterial_UsesTheEnhancementShader_AndTheProfileAssetLoads()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(OverlayMaterialPath);
            Assert.That(material.shader.name, Is.EqualTo("Grimhold/Presentation/EquipmentEnhancementSprite"));
            Assert.That(ShaderUtil.ShaderHasError(material.shader), Is.False);
            Assert.That(AssetDatabase.LoadAssetAtPath<EquipmentEnhancementProfile>(ProfilePath), Is.Not.Null);
        }

        private IEnumerable<SerializedProperty> Targets()
        {
            SerializedProperty targets = new SerializedObject(_root.GetComponentInChildren<PlayerEquipmentEnhancementPresenter>(true))
                .FindProperty("_targets");
            Assert.That(targets.arraySize, Is.EqualTo(7), "main hand, off hand, helmet, armor, left and right gloves, boots");
            for (int index = 0; index < targets.arraySize; index++)
            {
                yield return targets.GetArrayElementAtIndex(index);
            }
        }
    }
}
#endif
