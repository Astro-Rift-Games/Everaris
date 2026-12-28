using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using Spawning;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Enemies
{
    public sealed class Us105SpecterImbuingParityTests
    {
        private const string SpecterPath = "Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab";

        [Test]
        public void SpecterPrefab_HasNormalAffinities_AndThreatCostEight()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SpecterPath);
            Assert.That(prefab, Is.Not.Null);

            EnemyCharacter character = prefab.GetComponent<EnemyCharacter>();
            using (var so = new SerializedObject(character))
            {
                SerializedProperty affinity = so.FindProperty("_elementalAffinity");
                int normal = (int)ElementalAffinity.Normal;
                Assert.That(affinity.FindPropertyRelative("_fire").intValue, Is.EqualTo(normal));
                Assert.That(affinity.FindPropertyRelative("_ice").intValue, Is.EqualTo(normal));
                Assert.That(affinity.FindPropertyRelative("_lightning").intValue, Is.EqualTo(normal));
                Assert.That(affinity.FindPropertyRelative("_toxic").intValue, Is.EqualTo(normal));
            }

            EnemySpawnMetadata meta = prefab.GetComponent<EnemySpawnMetadata>();
            Assert.That(meta, Is.Not.Null);
            Assert.That(meta.EnemyId, Is.EqualTo(MvpEnemyCatalog.SpecterId));
            Assert.That(meta.SpawnWeight, Is.EqualTo(15));
            Assert.That(meta.ThreatCost, Is.EqualTo(8));
            Assert.That(meta.RequiredEnvironment, Is.EqualTo(DungeonEnvironmentResolver.Catacombs));
        }

        [Test]
        public void SpecterRules_HybridDamage_BlocksPhysicalWhileIncorporeal_AndAppliesMagicalComponent()
        {
            float incorporealDamage = SpecterRules.CalculateHybridMitigatedDamage(
                SpecterStateType.Persecucion,
                primaryAmount: 20f,
                primaryDamageType: DamageType.Physical,
                secondaryMagicalAmount: 10f);
            Assert.That(incorporealDamage, Is.EqualTo(10f).Within(0.001f));

            float manifestedDamage = SpecterRules.CalculateHybridMitigatedDamage(
                SpecterStateType.Canalizacion,
                primaryAmount: 20f,
                primaryDamageType: DamageType.Physical,
                secondaryMagicalAmount: 10f);
            Assert.That(manifestedDamage, Is.EqualTo(30f).Within(0.001f));

            float vanishedDamage = SpecterRules.CalculateHybridMitigatedDamage(
                SpecterStateType.Desvanecido,
                primaryAmount: 20f,
                primaryDamageType: DamageType.Physical,
                secondaryMagicalAmount: 10f);
            Assert.That(vanishedDamage, Is.EqualTo(0f).Within(0.001f));
        }

        [Test]
        public void DamageRequest_WithAmount_ScalesSecondaryMagicalProportionally_AndDefaultsToZero()
        {
            var plain = new DamageRequest(new EntityId(1), new EntityId(2), 10f, DamageType.Physical, Vector2.right, Vector2.zero, 1);
            Assert.That(plain.HasSecondaryMagicalComponent, Is.False);
            Assert.That(plain.SecondaryMagicalAmount, Is.EqualTo(0f));

            var hybrid = new DamageRequest(
                new EntityId(1), new EntityId(2), 20f, DamageType.Physical, Vector2.right, Vector2.zero, 1,
                secondaryMagicalAmount: 10f, secondaryElementalElement: ImbueElement.Fire);
            DamageRequest scaled = hybrid.WithAmount(10f);
            Assert.That(scaled.Amount, Is.EqualTo(10f).Within(0.001f));
            Assert.That(scaled.SecondaryMagicalAmount, Is.EqualTo(5f).Within(0.001f));
            Assert.That(scaled.SecondaryElementalElement, Is.EqualTo(ImbueElement.Fire));
        }
    }
}
