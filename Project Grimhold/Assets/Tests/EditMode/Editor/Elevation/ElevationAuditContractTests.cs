using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    /// <summary>
    /// Regression & audit contract tests covering US-94 prefab integrity, build settings hygiene,
    /// deployable fail-closed consumption, projectile plane-crossing accuracy, TrueDamage fall
    /// immunity to friendly-fire mitigation, and CA-10 Editor scene validation.
    /// </summary>
    public sealed class ElevationAuditContractTests
    {
        [Test]
        public void ProductionPrefabsAndBuildSettings_HaveNoSandboxOrUiContamination()
        {
            // 1. Systems.prefab must launch CatacombsMap, never CatacombsElevationTest.
            GameObject systemsPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Systems.prefab");
            Assert.That(systemsPrefab, Is.Not.Null);
            SessionConnectionCoordinator coord = systemsPrefab.GetComponentInChildren<SessionConnectionCoordinator>(true);
            Assert.That(coord, Is.Not.Null);
            var soCoord = new SerializedObject(coord);
            Assert.That(soCoord.FindProperty("_gameplaySceneName").stringValue, Is.EqualTo("CatacombsMap"));

            // 2. Main build scenes (0..3) remain MainMenu, Gameplay, Lobby-Town, CatacombsMap.
            // CatacombsElevationTest may appear ONLY at the tail (index >= 4) solely for the temporary Lobby QA NPC.
            Assert.That(EditorBuildSettings.scenes.Length, Is.GreaterThanOrEqualTo(4));
            Assert.That(EditorBuildSettings.scenes[0].path, Does.EndWith("MainMenu.unity"));
            Assert.That(EditorBuildSettings.scenes[1].path, Does.EndWith("Gameplay.unity"));
            Assert.That(EditorBuildSettings.scenes[2].path, Does.EndWith("Lobby-Town.unity"));
            Assert.That(EditorBuildSettings.scenes[3].path, Does.EndWith("CatacombsMap.unity"));
            int sandboxIdx = System.Array.FindIndex(
                EditorBuildSettings.scenes,
                s => s.path.Contains("CatacombsElevationTest"));
            Assert.That(sandboxIdx == -1 || sandboxIdx >= 4, Is.True,
                "CatacombsElevationTest must never displace core build scenes 0..3.");

            // 3. NetworkPlayer.prefab must NOT embed DialogueUI / DialogueController.
            GameObject playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/NetworkPlayer.prefab");
            Assert.That(playerPrefab, Is.Not.Null);
            Assert.That(playerPrefab.GetComponent<EntityElevationNetworkController>(), Is.Not.Null);
            Assert.That(playerPrefab.transform.Find("DialogueUI"), Is.Null, "NetworkPlayer.prefab must not embed DialogueUI.");
            Assert.That(playerPrefab.GetComponentInChildren<DialogueController>(true), Is.Null, "NetworkPlayer.prefab must not embed DialogueController.");

            // 4. NetworkTrap.prefab and LootPickup.prefab MUST carry WorldObjectElevation (TASK-352 / TASK-357).
            GameObject trapPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Abilities/NetworkTrap.prefab");
            Assert.That(trapPrefab, Is.Not.Null);
            Assert.That(trapPrefab.GetComponent<WorldObjectElevation>(), Is.Not.Null, "NetworkTrap.prefab must have WorldObjectElevation.");

            GameObject lootPickupPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/LootPickup.prefab");
            Assert.That(lootPickupPrefab, Is.Not.Null);
            Assert.That(lootPickupPrefab.GetComponent<WorldObjectElevation>(), Is.Not.Null, "LootPickup.prefab must have WorldObjectElevation.");
        }

        [Test]
        public void DeployableConnection_FailsClosedWhenCallbackIsNullAndInstallerUnresolvable()
        {
            var go = new GameObject("TestDeployableConnection");
            try
            {
                var conn = go.AddComponent<NetworkDeployableConnection>();
                // Simulate post-Host-Migration state where transient _consumeItemCallback is null and no registry exists.
                bool consumed = conn.TryConsumeInstallerItemAuthoritative(new EntityId(42), ElevationUtilityItemIds.PortableLadder);
                Assert.That(consumed, Is.False, "Must NEVER install without proven item consumption after Host Migration.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ProjectilePlaneCrossing_ResolvesExactCrossingXY_NotEntireSegment()
        {
            // Shot from (0, 0) at height 0.25 to (10, 0) at height 0.75 crosses the Base/Upper midpoint (0.50) at X=5.
            Vector2 crossing = NetworkProjectile.ComputeBandCrossingPoint(
                new Vector2(0f, 0f),
                new Vector2(10f, 0f),
                0.25f,
                0.75f,
                ElevationBand.Base,
                ElevationBand.Upper);

            Assert.That(crossing.x, Is.EqualTo(5f).Within(0.001f));
            Assert.That(crossing.y, Is.EqualTo(0f).Within(0.001f));

            // Real NetworkProjectile aperture check rejects a hole near the shooter (1, 0) that misses crossing X=5.
            var nearShooterHole = new[]
            {
                new ElevationVisionAperture(0, ElevationBand.Upper, ElevationBand.Base, new Vector2(1f, 0f), new Vector2(1f, 1f))
            };
            bool hasApertureNearShooter = NetworkProjectile.HasOpenApertureForCrossing(
                0, new Vector2(0f, 0f), new Vector2(10f, 0f), 0.25f, 0.75f,
                ElevationBand.Base, ElevationBand.Upper, nearShooterHole);
            Assert.That(hasApertureNearShooter, Is.False,
                "An opening behind/near the shooter must not allow crossing a solid floor at X=5.");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(0.25f, 0.75f, hasApertureNearShooter), Is.True);

            var crossingHole = new[]
            {
                new ElevationVisionAperture(0, ElevationBand.Upper, ElevationBand.Base, new Vector2(5f, 0f), new Vector2(1f, 1f))
            };
            bool hasApertureAtCrossing = NetworkProjectile.HasOpenApertureForCrossing(
                0, new Vector2(0f, 0f), new Vector2(10f, 0f), 0.25f, 0.75f,
                ElevationBand.Base, ElevationBand.Upper, crossingHole);
            Assert.That(hasApertureAtCrossing, Is.True,
                "An opening covering the exact plane-crossing XY (5, 0) must allow the projectile through.");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(0.25f, 0.75f, hasApertureAtCrossing), Is.False);
        }

        [Test]
        public void FallDamageTrueDamage_BypassesFriendlyFireBlockAndScaling()
        {
            var runnerGo = new GameObject("TestRunner");
            var victimGo = new GameObject("Victim");
            var allyGo = new GameObject("Ally");
            try
            {
                var registry = runnerGo.AddComponent<EntityRegistry>();
                var resolver = runnerGo.AddComponent<DamageResolver>();
                var victim = new StubDamageable(new EntityId(101), 100f);
                var ally = new StubDamageable(new EntityId(102), 100f);
                var victimCol = victimGo.AddComponent<BoxCollider2D>();
                var allyCol = allyGo.AddComponent<BoxCollider2D>();
                registry.TryRegister(victim.Id, victim, new[] { victimCol });
                registry.TryRegister(ally.Id, ally, new[] { allyCol });

                // Wire resolver internals for pure deterministic resolution with FriendlyFire DISABLED.
                var regField = typeof(DamageResolver).GetField("_registry", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                regField.SetValue(resolver, registry);
                var allyMultField = typeof(DamageResolver).GetField("_allyDamageMultiplier", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                allyMultField.SetValue(resolver, 0.25f);

                var victimPc = victimGo.AddComponent<PlayerCharacter>();
                var allyPc = allyGo.AddComponent<PlayerCharacter>();
                resolver.AsPlayer = d => d == victim ? victimPc : (d == ally ? allyPc : null);
                resolver.AreInitialTeammates = (_, _) => true;
                resolver.FriendlyFireEnabled = () => false;

                // 1. Ordinary ally attack is blocked when friendly fire is off.
                var normalReq = new DamageRequest(ally.Id, victim.Id, 20f, DamageType.Physical, Vector2.right, Vector2.zero, 1);
                DamageResult normalRes = resolver.Resolve(in normalReq);
                Assert.That(normalRes.IsApplied, Is.False);
                Assert.That(normalRes.FailureReason, Is.EqualTo(DamageFailureReason.FriendlyFireBlocked));

                // 2. Environmental fall TrueDamage with bypassFriendlyFire=true ALWAYS applies 100% unmitigated.
                var fallReq = new DamageRequest(ally.Id, victim.Id, 30f, DamageType.TrueDamage, Vector2.down, Vector2.zero, 2, bypassFriendlyFire: true);
                DamageResult fallRes = resolver.Resolve(in fallReq);
                Assert.That(fallRes.IsApplied, Is.True);
                Assert.That(fallRes.AppliedDamage, Is.EqualTo(30f).Within(0.001f));
                Assert.That(victim.LastReceivedAttackerId, Is.EqualTo(default(EntityId)), "Ally pusher must not receive PvP kill credit.");
            }
            finally
            {
                Object.DestroyImmediate(allyGo);
                Object.DestroyImmediate(victimGo);
                Object.DestroyImmediate(runnerGo);
            }
        }

        [Test]
        public void SceneElevationValidator_DetectsInvalidStairsAndLowerOcclusionSector()
        {
            var badStairGo = new GameObject("BadStair_AuditTest");
            var badSectorGo = new GameObject("BadSector_AuditTest");
            try
            {
                var badStair = badStairGo.AddComponent<StructuralStairZone>();
                badStair.Configure(0, ElevationBand.Lower, ElevationBand.Upper, Vector2.zero, Vector2.up * 2f, 1f);

                var badSector = badSectorGo.AddComponent<DynamicOcclusionSector>();
                badSector.Configure(0, ElevationBand.Lower, Vector2.one, System.Array.Empty<Renderer>());

                int errors = ElevationAuthoringUtility.ValidateActiveSceneElevationSetup(out List<string> errorList, out List<string> warningList);
                Assert.That(errors, Is.GreaterThanOrEqualTo(2));
                Assert.That(errorList.Any(e => e.Contains("BadStair_AuditTest")), Is.True);
                Assert.That(errorList.Any(e => e.Contains("BadSector_AuditTest")), Is.True);
                Assert.That(warningList.Any(w => w.Contains("BadSector_AuditTest")), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(badSectorGo);
                Object.DestroyImmediate(badStairGo);
            }
        }

        private sealed class StubDamageable : IDamageable
        {
            public EntityId Id { get; }
            public float Health { get; private set; }
            public float MaxHealth { get; }
            public bool IsAlive => Health > 0f;
            public bool CanReceiveDamage => IsAlive;
            public EntityId LastReceivedAttackerId { get; private set; }

            public StubDamageable(EntityId id, float maxHp)
            {
                Id = id;
                MaxHealth = maxHp;
                Health = maxHp;
            }

            public DamageResult ApplyDamage(in DamageRequest request)
            {
                LastReceivedAttackerId = request.AttackerId;
                float applied = Mathf.Min(Health, request.Amount);
                Health -= applied;
                return new DamageResult(Id, true, request.Amount, applied, Health <= 0f, DamageFailureReason.None);
            }
        }
    }
}
