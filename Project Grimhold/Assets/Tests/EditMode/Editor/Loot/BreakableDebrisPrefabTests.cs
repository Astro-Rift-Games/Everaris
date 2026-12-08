#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Loot
{
    /// <summary>
    /// Wiring of the debris pieces on the crate prefab and its jar variant: one presenter on the root, the
    /// crate's pieces on the base, the jar overriding only its piece sprites, and nothing physical added.
    /// </summary>
    public sealed class BreakableDebrisPrefabTests
    {
        private const string CratePath = "Assets/Prefabs/BreakableObject.prefab";
        private const string JarPath = "Assets/Prefabs/JarBreakable.prefab";

        [TestCase(CratePath, "Crate-Broken-Debris-Pieces", 12)]
        [TestCase(JarPath, "Pot-Break-Shards-Pieces", 6)]
        public void Prefab_HasOneDebrisPresenterWiredToItsPieces(string prefabPath, string piecesTexture, int pieceCount)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            BreakableDebrisPresenter[] presenters = prefab.GetComponentsInChildren<BreakableDebrisPresenter>(true);
            Assert.That(presenters, Has.Length.EqualTo(1), "one debris presenter per breakable");
            Assert.That(presenters[0].gameObject, Is.SameAs(prefab), "on the root, beside the destruction presenter");

            var debris = new SerializedObject(presenters[0]);
            var destruction = new SerializedObject(prefab.GetComponent<BreakableDestructionPresenter>());
            Assert.That(destruction.FindProperty("_debris").objectReferenceValue, Is.SameAs(presenters[0]));
            Assert.That(debris.FindProperty("_shardsRenderer").objectReferenceValue,
                Is.SameAs(destruction.FindProperty("_shardsRenderer").objectReferenceValue),
                "the pieces copy their sorting and lighting from the static shards renderer");
            Assert.That(debris.FindProperty("_visibility").objectReferenceValue,
                Is.SameAs(prefab.GetComponent<EntityVisibilityPresenter>()), "pieces follow the entity's fog");

            SerializedProperty sprites = debris.FindProperty("_pieceSprites");
            Assert.That(sprites.arraySize, Is.EqualTo(pieceCount));
            for (int index = 0; index < pieceCount; index++)
            {
                var sprite = (Sprite)sprites.GetArrayElementAtIndex(index).objectReferenceValue;
                Assert.That(sprite, Is.Not.Null, $"piece {index}");
                Assert.That(sprite.name, Is.EqualTo($"{piecesTexture}_{index}"), $"piece {index} keeps the sheet order");
            }
        }

        [Test]
        public void PusherLayers_AreTheCharacterAndEnemyLayersOnly()
        {
            int character = LayerMask.NameToLayer("Character");
            int enemies = LayerMask.NameToLayer("Enemies");
            Assert.That(character, Is.GreaterThanOrEqualTo(0));
            Assert.That(enemies, Is.GreaterThanOrEqualTo(0));

            foreach (string path in new[] { CratePath, JarPath })
            {
                var debris = new SerializedObject(AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<BreakableDebrisPresenter>());
                int mask = debris.FindProperty("_pusherLayers.m_Bits").intValue;
                Assert.That(mask, Is.EqualTo((1 << character) | (1 << enemies)), path);
            }
        }

        [Test]
        public void Jar_OverridesOnlyThePieceSprites()
        {
            GameObject jar = AssetDatabase.LoadAssetAtPath<GameObject>(JarPath);
            var presenter = jar.GetComponent<BreakableDebrisPresenter>();
            PropertyModification[] modifications = PrefabUtility.GetPropertyModifications(jar);
            Assert.That(modifications, Is.Not.Null);

            // Modifications name the component of the base prefab they override.
            var baseDebris = AssetDatabase.LoadAssetAtPath<GameObject>(CratePath).GetComponent<BreakableDebrisPresenter>();
            var overridden = modifications
                .Where(modification => modification.target == baseDebris && !string.IsNullOrEmpty(modification.propertyPath))
                .Select(modification => modification.propertyPath)
                .ToArray();
            // The variant of the crate carries the same tunables, so only its sprites differ.
            Assert.That(overridden, Is.Not.Empty, "the jar has its own pieces");
            Assert.That(overridden, Has.All.StartWith("_pieceSprites"), string.Join(", ", overridden));

            var crateDebris = new SerializedObject(AssetDatabase.LoadAssetAtPath<GameObject>(CratePath).GetComponent<BreakableDebrisPresenter>());
            var jarDebris = new SerializedObject(presenter);
            Assert.That(jarDebris.FindProperty("_tuning.TravelBeforeFade").floatValue,
                Is.EqualTo(crateDebris.FindProperty("_tuning.TravelBeforeFade").floatValue));
            Assert.That(jarDebris.FindProperty("_pieceSprites").GetArrayElementAtIndex(0).objectReferenceValue,
                Is.Not.SameAs(crateDebris.FindProperty("_pieceSprites").GetArrayElementAtIndex(0).objectReferenceValue));
        }

        [Test]
        public void DefaultTuning_HasTheDocumentedValues()
        {
            BreakableDebrisTuning tuning = BreakableDebrisTuning.Default;
            Assert.That(tuning.TravelBeforeFade, Is.EqualTo(0.75f));
            Assert.That(tuning.FadeDuration, Is.EqualTo(0.4f));

            var debris = new SerializedObject(AssetDatabase.LoadAssetAtPath<GameObject>(CratePath).GetComponent<BreakableDebrisPresenter>());
            Assert.That(debris.FindProperty("_tuning.TravelBeforeFade").floatValue, Is.EqualTo(tuning.TravelBeforeFade));
            Assert.That(debris.FindProperty("_tuning.FadeDuration").floatValue, Is.EqualTo(tuning.FadeDuration));
            Assert.That(debris.FindProperty("_tuning.MaxSpeed").floatValue, Is.EqualTo(tuning.MaxSpeed));
            Assert.That(debris.FindProperty("_tuning.Deceleration").floatValue, Is.EqualTo(tuning.Deceleration));
        }

        [TestCase(CratePath)]
        [TestCase(JarPath)]
        public void Prefab_AddsNoPhysicsBodiesOrCollidersForTheDebris(string prefabPath)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab.GetComponentsInChildren<Rigidbody2D>(true), Is.Empty, "no Rigidbody2D anywhere");
            Assert.That(prefab.GetComponentsInChildren<Rigidbody>(true), Is.Empty);
            Assert.That(prefab.GetComponentsInChildren<Transform>(true).Select(child => child.name),
                Has.None.StartWith("DebrisPiece"), "pieces are created at runtime, never authored");
            Assert.That(prefab.GetComponent<Fusion.NetworkObject>(), Is.Not.Null, "still a Fusion network prefab");
            // Only the presenters that already networked the breakable are NetworkBehaviours.
            Assert.That(prefab.GetComponent<BreakableDebrisPresenter>(), Is.Not.InstanceOf<Fusion.NetworkBehaviour>());
        }

        [Test]
        public void DebrisPresenter_IsLocalPresentation_NoNetworkedStateRpcOrSimulationTick()
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            System.Type type = typeof(BreakableDebrisPresenter);

            Assert.That(typeof(Fusion.NetworkBehaviour).IsAssignableFrom(type), Is.False);
            Assert.That(typeof(Fusion.SimulationBehaviour).IsAssignableFrom(type), Is.False);
            Assert.That(type.GetMethod("FixedUpdateNetwork", all), Is.Null, "never simulated on Fusion ticks");
            Assert.That(type.GetFields(all).Where(field => field.GetCustomAttribute<Fusion.NetworkedAttribute>() != null), Is.Empty);
            Assert.That(type.GetMethods(all).Where(method => method.GetCustomAttribute<Fusion.RpcAttribute>() != null), Is.Empty);
            Assert.That(typeof(BreakableDebrisSimulation).GetMethod("FixedUpdateNetwork", all), Is.Null);
        }
    }
}
#endif
