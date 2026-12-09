#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Enemies
{
    /// <summary>
    /// TASK-377: the clearance radius of a Spectral Displacement destination is a Specter parameter (default 0.4, the value the
    /// code used before) instead of a literal. The check runs through real 2D physics against a wall of the obstacle layer.
    /// </summary>
    public sealed class SpecterObstacleClearanceTests
    {
        private const string SpecterPrefabPath = "Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab";
        private const int ObstaclesLayer = 11;
        private const float WallHalfExtent = 0.5f;

        private readonly List<GameObject> _owned = new();
        private readonly Collider2D[] _buffer = new Collider2D[16];

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject owned in _owned)
            {
                if (owned != null) Object.DestroyImmediate(owned);
            }

            _owned.Clear();
        }

        /// <summary>A 1x1 wall whose nearest edge is <paramref name="edgeDistance"/> to the right of the origin.</summary>
        private void WallWithEdgeAt(float edgeDistance)
        {
            var wall = new GameObject("ClearanceTestWall") { layer = ObstaclesLayer };
            wall.transform.position = new Vector3(edgeDistance + WallHalfExtent, 0f, 0f);
            wall.AddComponent<BoxCollider2D>().size = Vector2.one * (WallHalfExtent * 2f);
            _owned.Add(wall);
            Physics2D.SyncTransforms();
        }

        private bool IsOriginBlocked(float radius) => SpecterObstacleClearance.IsPointBlocked(
            Vector2.zero, radius, 1 << ObstaclesLayer, 0, ElevationBand.Base, _buffer);

        [Test]
        public void DefaultRadius_IsTheValueTheCodeUsedBefore()
        {
            Assert.That(SpecterRules.DefaultObstacleClearanceRadius, Is.EqualTo(0.4f));
        }

        [TestCase(0.35f, true)]
        [TestCase(0.45f, false)]
        public void DefaultRadius_DetectsTheSameWallsAsBefore(float edgeDistance, bool expectedBlocked)
        {
            WallWithEdgeAt(edgeDistance);

            Assert.That(IsOriginBlocked(SpecterRules.DefaultObstacleClearanceRadius), Is.EqualTo(expectedBlocked));
        }

        [Test]
        public void ALargerRadius_DetectsAWallBetweenTheDefaultAndTheNewRadius()
        {
            WallWithEdgeAt(0.6f);

            Assert.That(IsOriginBlocked(SpecterRules.DefaultObstacleClearanceRadius), Is.False, "outside the default radius");
            Assert.That(IsOriginBlocked(0.8f), Is.True, "inside the configured radius");
        }

        [Test]
        public void ASmallerRadius_NoLongerDetectsAWallInsideTheDefaultRadius()
        {
            WallWithEdgeAt(0.3f);

            Assert.That(IsOriginBlocked(SpecterRules.DefaultObstacleClearanceRadius), Is.True, "inside the default radius");
            Assert.That(IsOriginBlocked(0.2f), Is.False, "outside the configured radius");
        }

        [TestCase(0.4f)]
        [TestCase(0.75f)]
        [TestCase(0.05f)]
        public void APositiveRadius_IsKeptAsConfigured(float configured)
        {
            float resolved = SpecterRules.ResolveObstacleClearanceRadius(configured, out bool isInvalid);

            Assert.That(isInvalid, Is.False);
            Assert.That(resolved, Is.EqualTo(configured));
        }

        [TestCase(0f)]
        [TestCase(-0.4f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void AnInvalidRadius_IsFlagged_AndFallsBackToTheDefault(float configured)
        {
            float resolved = SpecterRules.ResolveObstacleClearanceRadius(configured, out bool isInvalid);

            Assert.That(isInvalid, Is.True);
            Assert.That(resolved, Is.EqualTo(SpecterRules.DefaultObstacleClearanceRadius));
        }

        [Test]
        public void SpecterPrefab_ConfiguresTheDefaultRadius_AndKeepsItsOtherParameters()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SpecterPrefabPath);
            Assert.That(prefab, Is.Not.Null, SpecterPrefabPath);
            var controller = new SerializedObject(prefab.GetComponent<SpecterAIController>());

            SerializedProperty radius = controller.FindProperty("_obstacleClearanceRadius");
            Assert.That(radius, Is.Not.Null, "the radius is a serialized Specter parameter");
            Assert.That(radius.floatValue, Is.EqualTo(SpecterRules.DefaultObstacleClearanceRadius));

            Assert.That(controller.FindProperty("_chaseSpeed").floatValue, Is.EqualTo(2.2f));
            Assert.That(controller.FindProperty("_detectionRange").floatValue, Is.EqualTo(7f));
            Assert.That(controller.FindProperty("_disengageRange").floatValue, Is.EqualTo(12f));
            Assert.That(controller.FindProperty("_attackRange").floatValue, Is.EqualTo(5f));
            Assert.That(controller.FindProperty("_leashRadius").floatValue, Is.EqualTo(15f));
            Assert.That(controller.FindProperty("_detonationDamage").floatValue, Is.EqualTo(25f));
            Assert.That(controller.FindProperty("_detonationKnockback").floatValue, Is.EqualTo(2f));
        }
    }
}
#endif
