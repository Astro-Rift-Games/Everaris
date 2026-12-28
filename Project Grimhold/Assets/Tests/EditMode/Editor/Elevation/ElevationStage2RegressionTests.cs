#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Reflection;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    /// <summary>
    /// EditMode regression tests covering Stage 2 fixes:
    /// - TASK-354: Allied fall-kill attribution cleared across feedback and reward resolution.
    /// - TASK-355: Explicit heavy-attack floor wear flag (GreatHammer only, no knockback proxy).
    /// - TASK-357: Specter detonation occlusion preserves Layer 11 (Obstacles) per elevation band.
    /// - TASK-360: AudioManager resets listener elevation context on scene unload and visibility teardown.
    /// </summary>
    public sealed class ElevationStage2RegressionTests
    {
        private static readonly BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly BindingFlags NonPublicStatic = BindingFlags.Static | BindingFlags.NonPublic;

        [Test]
        public void TASK354_AlliedFatalFallTrueDamage_ClearsAttackerCreditWhilePreservingEnemyFallKills()
        {
            var runnerGo = new GameObject("Runner_Task354");
            var victimGo = new GameObject("Victim_Task354");
            var allyGo = new GameObject("Ally_Task354");
            var enemyGo = new GameObject("Enemy_Task354");
            try
            {
                EntityRegistry registry = runnerGo.AddComponent<EntityRegistry>();
                DamageResolver resolver = runnerGo.AddComponent<DamageResolver>();
                typeof(DamageResolver).GetField("_registry", NonPublicInstance).SetValue(resolver, registry);

                var victim = victimGo.AddComponent<StubFatalDamageable>();
                victim.Id = new EntityId(101);
                var ally = allyGo.AddComponent<StubFatalDamageable>();
                ally.Id = new EntityId(102);
                var allySink = allyGo.AddComponent<RecordingFeedbackSink>();
                var enemy = enemyGo.AddComponent<StubFatalDamageable>();
                enemy.Id = new EntityId(103);
                var enemySink = enemyGo.AddComponent<RecordingFeedbackSink>();

                registry.TryRegisterEntity(victim.Id, victim, Array.Empty<Collider2D>());
                registry.TryRegisterEntity(ally.Id, ally, Array.Empty<Collider2D>());
                registry.TryRegisterEntity(enemy.Id, enemy, Array.Empty<Collider2D>());

                PlayerCharacter victimPc = victimGo.AddComponent<PlayerCharacter>();
                PlayerCharacter allyPc = allyGo.AddComponent<PlayerCharacter>();
                PlayerCharacter enemyPc = enemyGo.AddComponent<PlayerCharacter>();

                resolver.AsPlayer = d =>
                    ReferenceEquals(d, victim) ? victimPc :
                    ReferenceEquals(d, ally) ? allyPc :
                    ReferenceEquals(d, enemy) ? enemyPc : null;
                resolver.AreInitialTeammates = (left, right) =>
                    (left == allyPc && right == victimPc) || (left == victimPc && right == allyPc);
                resolver.FriendlyFireEnabled = () => false;

                // 1. Allied knockback fall: victim takes fatal TrueDamage, ally receives zero credit/feedback.
                var allyFallRequest = new DamageRequest(
                    ally.Id,
                    victim.Id,
                    100f,
                    DamageType.TrueDamage,
                    Vector2.down,
                    Vector2.zero,
                    10,
                    bypassFriendlyFire: true);

                DamageResult allyFallResult = resolver.Resolve(in allyFallRequest);
                Assert.That(allyFallResult.IsApplied, Is.True);
                Assert.That(allyFallResult.IsFatal, Is.True);
                Assert.That(victim.LastRequest.AttackerId, Is.EqualTo(default(EntityId)),
                    "Resolved request must clear ally AttackerId on fatal fall.");
                Assert.That(allySink.CallCount, Is.EqualTo(0),
                    "CompleteResolution must not emit resolved damage/kill feedback to an allied pusher.");

                // 2. Rival enemy knockback fall: enemy retains full killer attribution and resolved feedback.
                var enemyFallRequest = new DamageRequest(
                    enemy.Id,
                    victim.Id,
                    100f,
                    DamageType.TrueDamage,
                    Vector2.down,
                    Vector2.zero,
                    11,
                    bypassFriendlyFire: true);

                DamageResult enemyFallResult = resolver.Resolve(in enemyFallRequest);
                Assert.That(enemyFallResult.IsApplied, Is.True);
                Assert.That(enemyFallResult.IsFatal, Is.True);
                Assert.That(victim.LastRequest.AttackerId, Is.EqualTo(enemy.Id));
                Assert.That(enemySink.CallCount, Is.EqualTo(1));
                Assert.That(enemySink.LastEvent.Request.AttackerId, Is.EqualTo(enemy.Id));
            }
            finally
            {
                Object.DestroyImmediate(enemyGo);
                Object.DestroyImmediate(allyGo);
                Object.DestroyImmediate(victimGo);
                Object.DestroyImmediate(runnerGo);
            }
        }

        [Test]
        public void TASK355_HeavyAttackWearFlag_IsEnabledOnlyOnGreatHammer_AndIgnoresKnockbackProxy()
        {
            string[] guids = AssetDatabase.FindAssets(
                "t:WeaponDefinition",
                new[] { "Assets/Scriptable Objects/Loot/Definitions" });
            Assert.That(guids.Length, Is.GreaterThanOrEqualTo(3));

            bool foundHammer = false;
            bool foundZweihander = false;
            bool foundArmingSword = false;

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var weapon = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(path);
                Assert.That(weapon, Is.Not.Null, $"Failed to load WeaponDefinition at {path}.");

                AttackExecutionParameters execParams =
                    PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(weapon, weapon.BaseDamage);

                if (weapon.name == "GreatHammerWeaponDefinition")
                {
                    foundHammer = true;
                    Assert.That(weapon.WearsBreakableFloorAsHeavyAttack, Is.True,
                        "GreatHammerWeaponDefinition must wear breakable floors as heavy attack.");
                    Assert.That(execParams.WearsBreakableFloorAsHeavyAttack, Is.True);
                }
                else
                {
                    if (weapon.name == "ZweihanderWeaponDefinition") foundZweihander = true;
                    if (weapon.name == "ArmingSwordWeaponDefinition") foundArmingSword = true;

                    Assert.That(weapon.WearsBreakableFloorAsHeavyAttack, Is.False,
                        $"{weapon.name} must NOT wear breakable floors as a heavy attack.");
                    Assert.That(execParams.WearsBreakableFloorAsHeavyAttack, Is.False);
                }
            }

            Assert.That(foundHammer, Is.True, "GreatHammerWeaponDefinition asset must exist.");
            Assert.That(foundZweihander, Is.True, "ZweihanderWeaponDefinition asset must exist.");
            Assert.That(foundArmingSword, Is.True, "ArmingSwordWeaponDefinition asset must exist.");

            var highKnockbackNonHeavy = new AttackExecutionParameters(
                damage: 50f,
                damageType: DamageType.Physical,
                cooldownSeconds: 1f,
                range: 2f,
                knockbackForce: 25f);
            Assert.That(highKnockbackNonHeavy.WearsBreakableFloorAsHeavyAttack, Is.False,
                "High knockback force alone must never proxy as a breakable-floor heavy attack.");
        }

        [Test]
        public void TASK357_WorldOcclusion_WithObstacleMask_BlocksLayer11ObstaclesOnSameCota_AndRespectsElevationBand()
        {
            int obstaclesLayer = LayerMask.NameToLayer("Obstacles");
            Assert.That(obstaclesLayer, Is.EqualTo(11));

            var obstacleGo = new GameObject("TestLayer11Obstacle") { layer = obstaclesLayer };
            try
            {
                obstacleGo.transform.position = new Vector3(2f, 0f, 0f);
                var box = obstacleGo.AddComponent<BoxCollider2D>();
                box.size = new Vector2(1f, 2f);
                Physics2D.SyncTransforms();

                int specterMask = (1 << 6) | (1 << obstaclesLayer);
                Vector2 from = Vector2.zero;
                Vector2 to = new Vector2(4f, 0f);

                // Untagged Obstacles (Layer 11) defaults to Floor 0 / Base: blocks same-cota Specter detonation.
                Assert.That(WorldOcclusion.IsBlocked(from, to, 0, ElevationBand.Base, specterMask), Is.True,
                    "Layer 11 Obstacles on Base must block Specter detonation on Base.");

                // Tagging the obstacle as Upper isolates it from Base while blocking Upper.
                var surface = obstacleGo.AddComponent<ElevationSurfaceCollider>();
                surface.Configure(0, ElevationBand.Upper);
                Assert.That(WorldOcclusion.IsBlocked(from, to, 0, ElevationBand.Base, specterMask), Is.False,
                    "Layer 11 Obstacles tagged Upper must not block Base.");
                Assert.That(WorldOcclusion.IsBlocked(from, to, 0, ElevationBand.Upper, specterMask), Is.True,
                    "Layer 11 Obstacles tagged Upper must block Upper.");
            }
            finally
            {
                Object.DestroyImmediate(obstacleGo);
                Physics2D.SyncTransforms();
            }
        }

        [Test]
        public void TASK360_EntityVisibilitySystem_ResetsAudioListenerElevationOnViewerUnregister()
        {
            AudioManager previousInstance = AudioManager.Instance;
            FieldInfo instanceField = typeof(AudioManager).GetField("<Instance>k__BackingField", NonPublicStatic);
            Assert.That(instanceField, Is.Not.Null);

            var audioGo = new GameObject("TestAudioManager_Task360");
            var visGo = new GameObject("TestVisibilitySystem_Task360");
            try
            {
                AudioManager manager = audioGo.AddComponent<AudioManager>();
                instanceField.SetValue(null, manager);
                EntityVisibilitySystem visibility = visGo.AddComponent<EntityVisibilitySystem>();

                var localViewer = new StubVisionViewer();
                var spectatedViewer = new StubVisionViewer();

                // 1. Unregistering the sole local viewer resets listener elevation to Floor 0 / Base.
                visibility.RegisterLocalViewer(localViewer);
                manager.SetListenerElevationContext(1, ElevationBand.Upper);
                visibility.UnregisterLocalViewer(localViewer);
                Assert.That(manager.ListenerFloorIndex, Is.EqualTo(0));
                Assert.That(manager.ListenerElevationBand, Is.EqualTo(ElevationBand.Base));
                Assert.That(manager.ComputeElevationVolumeMultiplier(Vector3.zero, 0, ElevationBand.Base),
                    Is.EqualTo(1.0f).Within(0.001f));

                // 2. While a spectated viewer remains active, unregistering the local viewer must NOT reset.
                visibility.RegisterLocalViewer(localViewer);
                visibility.SetSpectatedViewer(spectatedViewer);
                manager.SetListenerElevationContext(1, ElevationBand.Upper);
                visibility.UnregisterLocalViewer(localViewer);
                Assert.That(manager.ListenerFloorIndex, Is.EqualTo(1));
                Assert.That(manager.ListenerElevationBand, Is.EqualTo(ElevationBand.Upper));

                // Clearing the last (spectated) viewer resets to Floor 0 / Base.
                visibility.ClearSpectatedViewer(spectatedViewer);
                Assert.That(manager.ListenerFloorIndex, Is.EqualTo(0));
                Assert.That(manager.ListenerElevationBand, Is.EqualTo(ElevationBand.Base));

                // 3. Clearing a standalone spectated viewer resets to Floor 0 / Base.
                visibility.SetSpectatedViewer(spectatedViewer);
                manager.SetListenerElevationContext(1, ElevationBand.Lower);
                visibility.ClearSpectatedViewer(spectatedViewer);
                Assert.That(manager.ListenerFloorIndex, Is.EqualTo(0));
                Assert.That(manager.ListenerElevationBand, Is.EqualTo(ElevationBand.Base));
                // Real Unity OnDestroy() reset is verified in PlayMode (ElevationIntegrationPlayModeTests).
            }
            finally
            {
                instanceField.SetValue(null, previousInstance);
                if (visGo != null) Object.DestroyImmediate(visGo);
                Object.DestroyImmediate(audioGo);
            }
        }

        private sealed class StubVisionViewer : IVisionViewer
        {
            public bool TryBuildQuery(out VisionQuery query)
            {
                query = default;
                return false;
            }
        }

        private sealed class StubFatalDamageable : MonoBehaviour, IDamageable
        {
            public EntityId Id { get; set; }
            public bool CanReceiveDamage => true;
            public DamageRequest LastRequest { get; private set; }

            public DamageResult ApplyDamage(in DamageRequest request)
            {
                LastRequest = request;
                return new DamageResult(Id, true, request.Amount, 0f, true, DamageFailureReason.None);
            }
        }

        private sealed class RecordingFeedbackSink : MonoBehaviour, IResolvedDamageFeedbackSink
        {
            public int CallCount { get; private set; }
            public DamageResolvedEvent LastEvent { get; private set; }

            public void RecordResolvedDamage(in DamageResolvedEvent resolvedDamage)
            {
                CallCount++;
                LastEvent = resolvedDamage;
            }
        }
    }
}
#endif
