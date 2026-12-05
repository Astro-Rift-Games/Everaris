#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-348 S3, the weapon side: the imbuing of the resolved weapon record rides in <see cref="AttackExecutionParameters"/>, the
    /// accepted swing or shot copies it with its damage, and it ends in the <see cref="DamageRequest"/> of the hit (melee) or in the
    /// <see cref="ProjectileSpawnRequest"/> of the projectile. Enemies, traps and abilities build their requests as before and never
    /// carry it. Percentages are the Doc 25 section 10 table (5, 9, 12 and 14 percent), written out, never computed by the code under test.
    /// </summary>
    public sealed class ElementalWeaponWiringTests
    {
        private static readonly string[] SerializedParameterFields =
        {
            "_damage", "_damageType", "_cooldownSeconds", "_range", "_knockbackForce", "_releaseDelaySeconds",
            "_hasProjectileSpawnDistance", "_projectileSpawnDistance", "_wearsBreakableFloorAsHeavyAttack"
        };

        private static AttackExecutionParameters Plain(float damage = 10f) =>
            new(damage, DamageType.Physical, 0.5f, 1.5f, 7f, 0.1f);

        private static AttackExecutionParameters Imbued(ImbueElement element, int level, float damage = 10f) =>
            new(damage, DamageType.Physical, 0.5f, 1.5f, 7f, 0.1f, imbueElement: element, imbueLevel: level);

        // ---- AttackExecutionParameters ---------------------------------------------------------------------------------------

        [Test]
        public void ParametersBuiltWithoutAnImbuing_HaveNone()
        {
            Assert.That(Plain().ImbueElement, Is.EqualTo(ImbueElement.None));
            Assert.That(Plain().ImbueLevel, Is.Zero);
            Assert.That(default(AttackExecutionParameters).ImbueElement, Is.EqualTo(ImbueElement.None));
        }

        [TestCase(ImbueElement.Fire, 1)]
        [TestCase(ImbueElement.Ice, 2)]
        [TestCase(ImbueElement.Lightning, 3)]
        [TestCase(ImbueElement.Toxic, 4)]
        public void ParametersCarryTheImbuing_AndKeepEveryOtherValue(ImbueElement element, int level)
        {
            AttackExecutionParameters parameters = Imbued(element, level, 12f);

            Assert.That(parameters.ImbueElement, Is.EqualTo(element));
            Assert.That(parameters.ImbueLevel, Is.EqualTo(level));
            Assert.That(parameters.Damage, Is.EqualTo(12f));
            Assert.That(parameters.DamageType, Is.EqualTo(DamageType.Physical));
            Assert.That(parameters.CooldownSeconds, Is.EqualTo(0.5f));
            Assert.That(parameters.Range, Is.EqualTo(1.5f));
            Assert.That(parameters.KnockbackForce, Is.EqualTo(7f));
            Assert.That(parameters.ReleaseDelaySeconds, Is.EqualTo(0.1f));
            Assert.That(parameters.TryValidate(out string error), Is.True, error);
        }

        [TestCase(ImbueElement.None, 3)]
        [TestCase(ImbueElement.Fire, 0)]
        [TestCase(ImbueElement.Fire, 5)]
        [TestCase((ImbueElement)99, 2)]
        public void APairThatIsNotAValidElementAndLevel_IsNoImbuingAtAll(ImbueElement element, int level)
        {
            AttackExecutionParameters parameters = Imbued(element, level);

            Assert.That(parameters.ImbueElement, Is.EqualTo(ImbueElement.None));
            Assert.That(parameters.ImbueLevel, Is.Zero);
        }

        [Test]
        public void TheImbuingIsNeverSerialized_SoThePrefabsKeepExactlyTheFieldsTheyHad()
        {
            FieldInfo[] fields = typeof(AttackExecutionParameters).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            string[] serialized = fields
                .Where(field => field.IsPublic && !field.IsNotSerialized || field.GetCustomAttribute<SerializeField>() != null)
                .Select(field => field.Name).OrderBy(name => name).ToArray();

            Assert.That(serialized, Is.EqualTo(SerializedParameterFields.OrderBy(name => name).ToArray()));
            foreach (string name in new[] { "_imbueElement", "_imbueLevel" })
            {
                FieldInfo field = typeof(AttackExecutionParameters).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(field, Is.Not.Null, name);
                Assert.That(field.IsNotSerialized, Is.True, $"{name} is runtime only.");
                Assert.That(field.GetCustomAttribute<SerializeField>(), Is.Null, name);
            }
        }

        [Test]
        public void SerializingTheParameters_WritesNoImbuing_AndReadsItBackAsNone()
        {
            string json = JsonUtility.ToJson(Imbued(ImbueElement.Fire, 4, 21f));

            Assert.That(json, Does.Not.Contain("mbue"));
            AttackExecutionParameters read = JsonUtility.FromJson<AttackExecutionParameters>(json);
            Assert.That(read.Damage, Is.EqualTo(21f));
            Assert.That(read.ImbueElement, Is.EqualTo(ImbueElement.None));
            Assert.That(read.ImbueLevel, Is.Zero);
        }

        [Test]
        public void TheDefaultParametersOfEveryPrefab_KeepExactlyTheSerializedFieldsTheyHad()
        {
            int checkedExecutors = 0;
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null) continue;
                foreach (Component executor in prefab.GetComponentsInChildren<MeleeAttack>(true)
                             .Cast<Component>().Concat(prefab.GetComponentsInChildren<RangedAttack>(true)))
                {
                    SerializedProperty property = new SerializedObject(executor).FindProperty("_defaultParameters");
                    Assert.That(property, Is.Not.Null, path);
                    var names = new List<string>();
                    SerializedProperty end = property.GetEndProperty();
                    SerializedProperty child = property.Copy();
                    bool enterChildren = true;
                    while (child.NextVisible(enterChildren) && !SerializedProperty.EqualContents(child, end))
                    {
                        names.Add(child.name);
                        enterChildren = false;
                    }

                    Assert.That(names, Is.EquivalentTo(SerializedParameterFields), $"{path}: {executor.GetType().Name}._defaultParameters");
                    checkedExecutors++;
                }
            }

            Assert.That(checkedExecutors, Is.GreaterThan(0), "No prefab carries a melee or ranged executor?");
        }

        [Test]
        public void CreateExecutionParameters_CarriesTheImbuingOfTheWeapon_AndNoneWithoutIt()
        {
            WeaponDefinition weapon = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
                "Assets/Scriptable Objects/Loot/Definitions/ArmingSwordWeaponDefinition.asset");
            Assert.That(weapon, Is.Not.Null);

            AttackExecutionParameters imbued = PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(
                weapon, 30f, 0f, new EquipmentImbue(ImbueElement.Lightning, 3));
            AttackExecutionParameters plain = PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(weapon, 30f, 0f);
            AttackExecutionParameters plainShort = PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(weapon, 30f);

            Assert.That(imbued.ImbueElement, Is.EqualTo(ImbueElement.Lightning));
            Assert.That(imbued.ImbueLevel, Is.EqualTo(3));
            Assert.That(imbued.Damage, Is.EqualTo(plain.Damage), "The imbuing never changes the damage of the hit.");
            Assert.That(imbued.Range, Is.EqualTo(plain.Range));
            Assert.That(plain.ImbueElement, Is.EqualTo(ImbueElement.None));
            Assert.That(plainShort.ImbueLevel, Is.Zero);
        }

        // ---- the accepted melee swing ------------------------------------------------------------------------------------------------

        private static readonly AttackRequest SwingRequest = new(new EntityId(7), Vector2.zero, Vector2.right, 100);

        [Test]
        public void AnAcceptedSwing_CopiesTheImbuing_AndRebuildsItInItsParameters()
        {
            MeleeAttackRelease release = default;
            Assert.That(release.TryAccept(SwingRequest, Imbued(ImbueElement.Ice, 2, 25f), 4, 0.02f), Is.True);

            Assert.That(release.ElementalElement, Is.EqualTo(ImbueElement.Ice));
            Assert.That(release.ElementalLevel, Is.EqualTo(2));
            AttackExecutionParameters rebuilt = release.ExecutionParameters;
            Assert.That(rebuilt.ImbueElement, Is.EqualTo(ImbueElement.Ice));
            Assert.That(rebuilt.ImbueLevel, Is.EqualTo(2));
            Assert.That(rebuilt.Damage, Is.EqualTo(25f));
            Assert.That(rebuilt.KnockbackForce, Is.EqualTo(7f));
        }

        [Test]
        public void AnAcceptedSwingWithoutAnImbuing_RebuildsParametersWithNone()
        {
            MeleeAttackRelease release = default;
            Assert.That(release.TryAccept(SwingRequest, Plain(25f), 4, 0.02f), Is.True);

            Assert.That(release.ElementalElement, Is.EqualTo(ImbueElement.None));
            Assert.That(release.ElementalLevel, Is.Zero);
            Assert.That(release.ExecutionParameters.ImbueElement, Is.EqualTo(ImbueElement.None));
        }

        [Test]
        public void ASwingKeepsItsImbuing_WhateverTheSharedExecutorIsConfiguredWithLater()
        {
            MeleeAttackRelease release = default;
            AttackExecutionParameters shared = Imbued(ImbueElement.Fire, 4);
            Assert.That(release.TryAccept(SwingRequest, shared, 4, 0.02f), Is.True);

            shared = Plain(); // the executor is reconfigured for another hand or weapon
            MeleeAttackRelease snapshot = release; // the networked struct is copied by value

            Assert.That(snapshot.ExecutionParameters.ImbueElement, Is.EqualTo(ImbueElement.Fire));
            Assert.That(snapshot.ExecutionParameters.ImbueLevel, Is.EqualTo(4));
            Assert.That(shared.ImbueElement, Is.EqualTo(ImbueElement.None));
        }

        // ---- MeleeAttack.Execute -----------------------------------------------------------------------------------------------------

        private GameObject _holder;

        [TearDown]
        public void TearDown()
        {
            if (_holder != null) Object.DestroyImmediate(_holder);
            _holder = null;
        }

        private MeleeAttack CreateMelee(AttackExecutionParameters parameters, out RecordingResolver resolver)
        {
            var config = ScriptableObject.CreateInstance<MeleeAttackConfig>();
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(AttackConfig).GetField("_inputMode", flags).SetValue(config, AttackInputMode.Press);
            typeof(MeleeAttackConfig).GetField("_radius", flags).SetValue(config, 0.5f);
            typeof(MeleeAttackConfig).GetField("_maximumTargets", flags).SetValue(config, 2);
            typeof(MeleeAttackConfig).GetField("_targetLayerMask", flags).SetValue(config, new LayerMask { value = -1 });
            _holder = new GameObject("ElementalMelee");
            MeleeAttack melee = _holder.AddComponent<MeleeAttack>();
            resolver = new RecordingResolver();
            var query = new SingleTargetQuery();
            melee.Initialize(config, parameters, query, resolver);
            return melee;
        }

        [Test]
        public void MeleeExecute_PutsTheImbuingOfItsParametersInTheDamageRequest()
        {
            MeleeAttack melee = CreateMelee(Imbued(ImbueElement.Fire, 3, 40f), out RecordingResolver resolver);

            Assert.That(melee.Execute(new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10)).WasExecuted, Is.True);

            DamageRequest request = resolver.Single();
            Assert.That(request.Amount, Is.EqualTo(40f), "The base part of the hit is untouched.");
            Assert.That(request.ElementalElement, Is.EqualTo(ImbueElement.Fire));
            Assert.That(request.ElementalLevel, Is.EqualTo(3));
            Assert.That(request.ElementalBase, Is.EqualTo(4.8f).Within(0.0001f), "12% of the hit's own 40.");
            Assert.That(request.KnockbackForce, Is.EqualTo(7f));
        }

        [Test]
        public void MeleeExecute_WithoutAnImbuing_BuildsTheSameRequestAsBefore()
        {
            MeleeAttack melee = CreateMelee(Plain(40f), out RecordingResolver resolver);

            melee.Execute(new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10));

            DamageRequest request = resolver.Single();
            Assert.That(request.Amount, Is.EqualTo(40f));
            Assert.That(request.HasElementalComponent, Is.False);
            Assert.That(request.ElementalBase, Is.Zero);
            Assert.That(request.DamageType, Is.EqualTo(DamageType.Physical));
            Assert.That(request.KnockbackForce, Is.EqualTo(7f));
        }

        [Test]
        public void TheMultiplierOfAnEmpoweredSwing_ScalesTheElementalBaseWithTheAmount()
        {
            MeleeAttack melee = CreateMelee(Imbued(ImbueElement.Toxic, 4, 40f), out RecordingResolver resolver);

            melee.Execute(new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10), 1.5f);

            DamageRequest request = resolver.Single();
            Assert.That(request.Amount, Is.EqualTo(60f));
            Assert.That(request.ElementalBase, Is.EqualTo(8.4f).Within(0.0001f), "14% of the empowered 60, not of the unempowered 40.");
        }

        [Test]
        public void TheHandPath_UsesTheImbuingOfTheAcceptedSwing_NotTheOneOfTheSharedExecutor()
        {
            // The executor was last configured for an imbued hand; the swing being released was accepted from a plain one.
            MeleeAttack melee = CreateMelee(Imbued(ImbueElement.Fire, 4, 40f), out RecordingResolver resolver);
            var request = new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10);

            melee.Execute(request, Plain(30f), 1f);
            melee.Execute(request, Imbued(ImbueElement.Ice, 1, 30f), 1f);

            Assert.That(resolver.Requests[0].HasElementalComponent, Is.False);
            Assert.That(resolver.Requests[0].Amount, Is.EqualTo(30f));
            Assert.That(resolver.Requests[1].ElementalElement, Is.EqualTo(ImbueElement.Ice));
            Assert.That(resolver.Requests[1].ElementalLevel, Is.EqualTo(1));
        }

        // ---- the accepted ranged shot ------------------------------------------------------------------------------------------------

        private static RangedAttackConfig ProductionRangedConfig => AssetDatabase.LoadAssetAtPath<RangedAttackConfig>(
            "Assets/Scriptable Objects/RangePlayerAttackConfig.asset");

        [Test]
        public void AnAcceptedShot_CopiesTheImbuing_AndCarriesItIntoTheSpawnRequest()
        {
            RangedAttackRelease release = default;
            Assert.That(release.TryAccept(SwingRequest, ProductionRangedConfig, Imbued(ImbueElement.Lightning, 2, 28f), 0.02f), Is.True);

            Assert.That(release.ElementalElement, Is.EqualTo(ImbueElement.Lightning));
            Assert.That(release.ElementalLevel, Is.EqualTo(2));
            Assert.That(release.TryConsume(release.ReleaseTick, new EntityId(7), Vector2.zero, out ProjectileSpawnRequest shot), Is.True);
            Assert.That(shot.ElementalElement, Is.EqualTo(ImbueElement.Lightning));
            Assert.That(shot.ElementalLevel, Is.EqualTo(2));
            Assert.That(shot.HasElementalComponent, Is.True);
            Assert.That(shot.Damage, Is.EqualTo(28f), "The damage of the shot is untouched.");
            Assert.That(shot.TryValidate(), Is.True);
        }

        [Test]
        public void AnAcceptedShotWithoutAnImbuing_SpawnsTheSameRequestAsBefore()
        {
            RangedAttackRelease release = default;
            Assert.That(release.TryAccept(SwingRequest, ProductionRangedConfig, Plain(28f), 0.02f), Is.True);

            Assert.That(release.TryConsume(release.ReleaseTick, new EntityId(7), Vector2.zero, out ProjectileSpawnRequest shot), Is.True);

            Assert.That(shot.HasElementalComponent, Is.False);
            Assert.That(shot.ElementalElement, Is.EqualTo(ImbueElement.None));
            Assert.That(shot.ElementalLevel, Is.Zero);
            Assert.That(shot.Damage, Is.EqualTo(28f));
        }

        [Test]
        public void AShot_KeepsItsImbuing_WhateverTheShooterEquipsDuringTheWindUp()
        {
            RangedAttackRelease release = default;
            AttackExecutionParameters shared = Imbued(ImbueElement.Fire, 4, 28f);
            Assert.That(release.TryAccept(SwingRequest, ProductionRangedConfig, shared, 0.02f), Is.True);

            shared = Plain(28f);
            RangedAttackRelease snapshot = release;

            Assert.That(snapshot.TryConsume(snapshot.ReleaseTick, new EntityId(7), Vector2.zero, out ProjectileSpawnRequest shot), Is.True);
            Assert.That(shot.ElementalElement, Is.EqualTo(ImbueElement.Fire));
            Assert.That(shot.ElementalLevel, Is.EqualTo(4));
            Assert.That(shared.ImbueElement, Is.EqualTo(ImbueElement.None));
        }

        private IEnumerator CreateRanged(AttackExecutionParameters parameters, SpawnRecorder spawner, System.Action<RangedAttack> then)
        {
            _holder = new GameObject("ElementalRanged");
            _holder.SetActive(false);
            RangedAttack attack = _holder.AddComponent<RangedAttack>();
            var config = ScriptableObject.CreateInstance<RangedAttackConfig>();
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(RangedAttackConfig).GetField("_projectileSpeed", flags).SetValue(config, 10f);
            typeof(RangedAttackConfig).GetField("_lifetimeSeconds", flags).SetValue(config, 5f);
            typeof(RangedAttackConfig).GetField("_projectileSpawnOffset", flags).SetValue(config, 0.7f);
            typeof(RangedAttackConfig).GetField("_projectilePrefab", flags).SetValue(config, new NetworkPrefabRef("00000000000000000000000000000001"));
            typeof(RangedAttackConfig).GetField("_impactLayerMask", flags).SetValue(config, new LayerMask { value = 1 });
            SpawnRecorderBehaviour spawnerBehaviour = _holder.AddComponent<SpawnRecorderBehaviour>();
            spawnerBehaviour.Recorder = spawner;
            typeof(RangedAttack).GetField("_config", flags).SetValue(attack, config);
            typeof(RangedAttack).GetField("_defaultParameters", flags).SetValue(attack, parameters);
            typeof(RangedAttack).GetField("_projectileSpawnerSource", flags).SetValue(attack, spawnerBehaviour);
            Assert.That(attack.TryConfigure(config, parameters), Is.True);
            _holder.SetActive(true);
            yield return null;
            then(attack);
        }

        [UnityTest]
        public IEnumerator RangedAcceptRelease_CopiesTheImbuing_AndTheMultiplierScalesTheDamageItIsDerivedFrom()
        {
            var spawner = new SpawnRecorder();
            yield return CreateRanged(Imbued(ImbueElement.Ice, 3, 40f), spawner, attack =>
            {
                Assert.That(attack.TryAcceptRelease(new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10), 0.02f,
                    out RangedAttackRelease release, null, 1.5f), Is.True);

                Assert.That(release.ElementalElement, Is.EqualTo(ImbueElement.Ice));
                Assert.That(release.ElementalLevel, Is.EqualTo(3));
                Assert.That(release.Damage, Is.EqualTo(60f));
                Assert.That(ElementalDamageRules.GetElementalBase(release.Damage, release.ElementalLevel), Is.EqualTo(7.2f).Within(0.0001f),
                    "12% of the empowered 60.");
            });
        }

        [UnityTest]
        public IEnumerator RangedExecute_PutsTheImbuingOfItsParametersInTheSpawnRequest()
        {
            var spawner = new SpawnRecorder();
            yield return CreateRanged(Imbued(ImbueElement.Toxic, 1, 10f), spawner, attack =>
            {
                Assert.That(attack.Execute(new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10)).WasExecuted, Is.True);
            });

            Assert.That(spawner.Last.ElementalElement, Is.EqualTo(ImbueElement.Toxic));
            Assert.That(spawner.Last.ElementalLevel, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator AnEnemyShot_WithoutAnImbuing_NeverCarriesTheComponent()
        {
            var spawner = new SpawnRecorder();
            yield return CreateRanged(Plain(10f), spawner, attack =>
            {
                Assert.That(attack.Execute(new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10)).WasExecuted, Is.True);
            });

            Assert.That(spawner.Last.HasElementalComponent, Is.False);
        }

        // ---- ProjectileSpawnRequest --------------------------------------------------------------------------------------------------

        private static ProjectileSpawnRequest Spawn(ImbueElement element = ImbueElement.None, int level = 0) =>
            new(new EntityId(1), Vector2.zero, Vector2.right, 10f, DamageType.Physical, 10f, 5f, 8f, 3,
                elementalElement: element, elementalLevel: level);

        [Test]
        public void ASpawnRequestBuiltWithoutAnImbuing_HasNoElementalComponent()
        {
            ProjectileSpawnRequest request = Spawn();

            Assert.That(request.HasElementalComponent, Is.False);
            Assert.That(request.ElementalElement, Is.EqualTo(ImbueElement.None));
            Assert.That(request.ElementalLevel, Is.Zero);
            Assert.That(request.TryValidate(), Is.True);
        }

        [TestCase(ImbueElement.Fire, 4)]
        [TestCase(ImbueElement.Toxic, 1)]
        public void ASpawnRequestCarriesItsElementAndLevel(ImbueElement element, int level)
        {
            ProjectileSpawnRequest request = Spawn(element, level);

            Assert.That(request.HasElementalComponent, Is.True);
            Assert.That(request.ElementalElement, Is.EqualTo(element));
            Assert.That(request.ElementalLevel, Is.EqualTo(level));
            Assert.That(request.Damage, Is.EqualTo(10f));
            Assert.That(request.TryValidate(), Is.True);
        }

        [TestCase(ImbueElement.None, 2)]
        [TestCase(ImbueElement.Fire, 0)]
        [TestCase(ImbueElement.Fire, 5)]
        public void ASpawnRequestWithAnInvalidPair_HasNoElementalComponent(ImbueElement element, int level)
        {
            ProjectileSpawnRequest request = Spawn(element, level);

            Assert.That(request.HasElementalComponent, Is.False);
            Assert.That(request.ElementalElement, Is.EqualTo(ImbueElement.None));
        }

        // ---- never carried by ability, enemy, trap or hazard requests ------------------------------------------------------------------------

        [Test]
        public void AnAbilityHit_BuiltByAbilityImpact_NeverCarriesTheComponent()
        {
            var resolver = new RecordingResolver();
            _holder = new GameObject("AbilityOwner");

            Assert.That(AbilityImpact.TryApply(resolver, new EntityId(1), new EntityId(2), null, 25f, DamageType.Physical, 3f,
                Vector2.right, Vector2.zero, 5, _holder), Is.True);

            DamageRequest request = resolver.Single();
            Assert.That(request.Amount, Is.EqualTo(25f));
            Assert.That(request.HasElementalComponent, Is.False);
        }

        [Test]
        public void AnEnemyMeleeHit_WithDefaultParameters_NeverCarriesTheComponent()
        {
            MeleeAttack melee = CreateMelee(Plain(15f), out RecordingResolver resolver);

            melee.Execute(new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10));

            Assert.That(resolver.Single().HasElementalComponent, Is.False);
        }

        [Test]
        public void OnlyTheWeaponHitSites_BuildARequestWithAnElement()
        {
            // Structural guard for the "never carries it" rule: the only production sources that pass an element to a DamageRequest or a
            // ProjectileSpawnRequest are the weapon strategies and the projectile that fires their request. Abilities, hazards, traps,
            // consumables and enemies keep their old constructors. The resolver copies the fields positionally.
            string scripts = Path.Combine(Application.dataPath, "Scripts");
            string[] sites = Directory.GetFiles(scripts, "*.cs", SearchOption.AllDirectories)
                .Where(path => File.ReadAllText(path).Contains("elementalElement:"))
                .Select(Path.GetFileName)
                .OrderBy(name => name)
                .ToArray();

            Assert.That(sites, Is.EqualTo(new[] { "MeleeAttack.cs", "NetworkProjectile.cs", "RangedAttack.cs", "RangedAttackRelease.cs" }));
        }

        // ---- fakes ---------------------------------------------------------------------------------------------------------------------------

        private sealed class SingleTargetQuery : IAttackTargetQuery
        {
            public IReadOnlyList<AttackTarget> FindTargets(in AttackTargetQuery query) =>
                new[] { new AttackTarget(new EntityId(22), new Vector2(0.5f, 0f)) };
        }

        private sealed class RecordingResolver : IDamageResolver
        {
            public List<DamageRequest> Requests { get; } = new();

            public DamageRequest Single()
            {
                Assert.That(Requests, Has.Count.EqualTo(1));
                return Requests[0];
            }

            public DamageResult Resolve(in DamageRequest request)
            {
                Requests.Add(request);
                return new DamageResult(request.TargetId, true, request.Amount, 100f, false, DamageFailureReason.None);
            }
        }

        private sealed class SpawnRecorder
        {
            public ProjectileSpawnRequest Last { get; set; }
        }

        private sealed class SpawnRecorderBehaviour : MonoBehaviour, IProjectileSpawner
        {
            public SpawnRecorder Recorder { get; set; }

            public ProjectileSpawnResult Spawn(in ProjectileSpawnRequest request)
            {
                Recorder.Last = request;
                return new ProjectileSpawnResult(true);
            }
        }
    }
}
#endif
