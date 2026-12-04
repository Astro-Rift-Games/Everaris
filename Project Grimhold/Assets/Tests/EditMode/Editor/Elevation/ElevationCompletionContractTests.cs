using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using LogType = UnityEngine.LogType;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Elevation
{
    /// <summary>
    /// EditMode contract tests covering 100%-completion gaps across TASK-352..TASK-360
    /// and the temporary Lobby-Town sandbox NPC decoupled from the main Raid flow.
    /// </summary>
    public sealed class ElevationCompletionContractTests
    {
        [TearDown]
        public void TearDown()
        {
            DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(null);
            SmokeZoneRegistry.Clear();
        }

        [Test]
        public void ExtractionZone_MatchesElevation_IsolatesDifferentCotas()
        {
            var zoneGo = new GameObject("TestExtractionZone");
            var playerGo = new GameObject("TestPlayer");
            try
            {
                zoneGo.AddComponent<BoxCollider2D>();
                var zoneElev = zoneGo.AddComponent<WorldObjectElevation>();
                zoneElev.SetElevationAuthoritative(0, ElevationBand.Base);
                var zone = zoneGo.AddComponent<ExtractionZone>();
                // Invoke private Awake-style cache via reflection or Match check after setting component.
                var cacheMethod = typeof(ExtractionZone).GetMethod("CacheCollider",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                cacheMethod.Invoke(zone, null);

                var playerElev = playerGo.AddComponent<WorldObjectElevation>();
                playerElev.SetElevationAuthoritative(0, ElevationBand.Base);
                Assert.That(zone.MatchesElevation(playerGo.transform), Is.True);

                playerElev.SetElevationAuthoritative(0, ElevationBand.Upper);
                Assert.That(zone.MatchesElevation(playerGo.transform), Is.False,
                    "ExtractionZone on Base must reject participant on Upper (Doc 24 §11, TASK-352).");
            }
            finally
            {
                Object.DestroyImmediate(playerGo);
                Object.DestroyImmediate(zoneGo);
            }
        }

        [Test]
        public void ElevationDropEdgeZone_ValidatesDropSpanAndReceptorInSceneValidator()
        {
            var badEdgeGo = new GameObject("BadDropEdge_CompletionTest");
            try
            {
                badEdgeGo.AddComponent<BoxCollider2D>();
                var edge = badEdgeGo.AddComponent<ElevationDropEdgeZone>();
                // Invalid: Base -> Upper (upward) AND null receptor.
                edge.Configure(0, ElevationBand.Base, ElevationBand.Upper, null);

                int errors = ElevationAuthoringUtility.ValidateActiveSceneElevationSetup(
                    out List<string> errorList, out _);
                Assert.That(errors, Is.GreaterThanOrEqualTo(2));
                Assert.That(errorList.Any(e => e.Contains("BadDropEdge_CompletionTest") && e.Contains("drop span")), Is.True);
                Assert.That(errorList.Any(e => e.Contains("BadDropEdge_CompletionTest") && e.Contains("ElevationReceptorMarker")), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(badEdgeGo);
            }
        }

        [Test]
        public void SmokeZoneRegistry_FiltersOcclusionAndPointCheckByElevationBand()
        {
            var baseSmoke = new StubSmokeZone(new Vector2(5f, 0f), 2.5f, 0, ElevationBand.Base);
            SmokeZoneRegistry.Register(baseSmoke);

            // Base line/point IS occluded by Base smoke.
            Assert.That(SmokeZoneRegistry.IsLineOccluded(
                new Vector2(0f, 0f), new Vector2(10f, 0f),
                floorIndex: 0, band: ElevationBand.Base, filterByElevation: true), Is.True);
            Assert.That(SmokeZoneRegistry.IsPointInSmoke(
                new Vector2(5f, 0f),
                floorIndex: 0, band: ElevationBand.Base, filterByElevation: true), Is.True);

            // Upper line/point is NOT occluded by Base smoke (TASK-357).
            Assert.That(SmokeZoneRegistry.IsLineOccluded(
                new Vector2(0f, 0f), new Vector2(10f, 0f),
                floorIndex: 0, band: ElevationBand.Upper, filterByElevation: true), Is.False);
            Assert.That(SmokeZoneRegistry.IsPointInSmoke(
                new Vector2(5f, 0f),
                floorIndex: 0, band: ElevationBand.Upper, filterByElevation: true), Is.False);
            Assert.That(SmokeZoneRegistry.CastOcclusion(
                Vector2.zero, Vector2.right, 10f,
                floorIndex: 0, band: ElevationBand.Upper, filterByElevation: true), Is.EqualTo(10f).Within(0.001f));
        }

        [Test]
        public void NoiseBarrierCounter_ReturnsZeroWithOpenStair_AndBandDeltaWhenSolid()
        {
            var listener = new SpatialIdentity(0, new Vector2(0f, 0f), ElevationBand.Base);
            var upperNoise = new NoiseEvent(0, ElevationBand.Upper, new Vector2(2f, 0f), 80f, NoiseEventKind.HeavyImpact, 10);

            // Without any open vertical connection, barrier count equals BandDelta (1).
            Assert.That(EnemyMovementAIController.CountElevationNoiseBarriers(listener, upperNoise), Is.EqualTo(1));

            // With an open StructuralStairZone bridging Base <-> Upper nearby, barrier count drops to 0 (TASK-359).
            var stairGo = new GameObject("NoiseTestStair");
            var onEnable = typeof(StructuralStairZone).GetMethod("OnEnable",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var onDisable = typeof(StructuralStairZone).GetMethod("OnDisable",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            StructuralStairZone stair = null;
            try
            {
                stair = stairGo.AddComponent<StructuralStairZone>();
                stair.Configure(0, ElevationBand.Base, ElevationBand.Upper, new Vector2(1f, 0f), new Vector2(1f, 2f), 1f);
                onEnable.Invoke(stair, null);
                Assert.That(EnemyMovementAIController.CountElevationNoiseBarriers(listener, upperNoise), Is.EqualTo(0));
            }
            finally
            {
                if (stair != null) onDisable.Invoke(stair, null);
                Object.DestroyImmediate(stairGo);
            }
        }

        [Test]
        public void EnemyPatrolRoute_StoresElevationBandAndClamps()
        {
            var go = new GameObject("TestPatrolRoute");
            try
            {
                var route = go.AddComponent<EnemyPatrolRoute>();
                Assert.That(route.FloorIndex, Is.EqualTo(0));
                Assert.That(route.Band, Is.EqualTo(ElevationBand.Base));

                route.ConfigureElevation(1, ElevationBand.Upper);
                Assert.That(route.FloorIndex, Is.EqualTo(1));
                Assert.That(route.Band, Is.EqualTo(ElevationBand.Upper));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void World3DSfxPresenters_RouteThroughElevationAudioAttenuation()
        {
            string[] files =
            {
                "Assets/Scripts/Gameplay/Presentation/ChestOpeningPresenter.cs",
                "Assets/Scripts/Player/Presentation/ConsumableParticlePresenter.cs",
                "Assets/Scripts/Scenario/Extraction/ExtractionSanctuaryPresenter.cs",
                "Assets/Scripts/Player/Presentation/AimStanceDrawPresenter.cs",
                "Assets/Scripts/Player/Interaction/PlayerInventoryPassiveEffectsController.cs"
            };

            foreach (string path in files)
            {
                string src = File.ReadAllText(path);
                Assert.That(src, Does.Contain("PlaySfxAtElevation("),
                    $"{path} must route World3D SFX through AudioManager.PlaySfxAtElevation (TASK-360).");
                Assert.That(src, Does.Not.Contain("PlaySfx(") .Or.Not.Contain("SfxSpatialMode.World3D"),
                    $"{path} must not bypass elevation attenuation with plain PlaySfx(..., World3D).");
            }
        }

        [Test]
        public void TemporarySandboxNpc_IsPlacedInLobbyTownAndDecoupledFromMainRaidFlow()
        {
            // 1. Temporary prefab exists and targets CatacombsElevationTest.
            GameObject npcPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/TempElevationSandboxNpc.prefab");
            Assert.That(npcPrefab, Is.Not.Null, "TempElevationSandboxNpc.prefab must exist.");
            var interactable = npcPrefab.GetComponent<TownElevationSandboxNpcInteractable>();
            Assert.That(interactable, Is.Not.Null);
            Assert.That(interactable.SandboxSceneName, Is.EqualTo("CatacombsElevationTest"));
            Assert.That(npcPrefab.GetComponent<TownRaidNpcInteractable>(), Is.Null,
                "Temporary sandbox NPC must not carry main Raid queue interactable.");

            // 2. Lobby-Town.unity contains TempElevationSandboxNpc AND preserves TownRaidNpc.
            string lobbyYaml = File.ReadAllText("Assets/Scenes/Lobby-Town.unity");
            Assert.That(lobbyYaml, Does.Contain("TempElevationSandboxNpc"),
                "Lobby-Town.unity must contain the temporary sandbox NPC.");
            Assert.That(lobbyYaml, Does.Contain("TownRaidNpc"),
                "Lobby-Town.unity must preserve TownRaidNpc untouched.");

            // 3. Systems.prefab remains strictly configured to CatacombsMap.
            GameObject systemsPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Systems.prefab");
            var coord = systemsPrefab.GetComponentInChildren<SessionConnectionCoordinator>(true);
            Assert.That(new SerializedObject(coord).FindProperty("_gameplaySceneName").stringValue,
                Is.EqualTo("CatacombsMap"));
        }

        [Test]
        public void TemporarySandboxNpc_IsDisabledAndRejectsInteractionInReleaseBuilds()
        {
            var npcGo = new GameObject("ReleaseSandboxNpcTest");
            try
            {
                var collider = npcGo.AddComponent<BoxCollider2D>();
                var interactable = npcGo.AddComponent<TownElevationSandboxNpcInteractable>();

                DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(false);

                MethodInfo awakeMethod = typeof(TownElevationSandboxNpcInteractable).GetMethod(
                    "Awake",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(awakeMethod, Is.Not.Null);
                awakeMethod.Invoke(interactable, null);

                Assert.That(npcGo.activeSelf, Is.False,
                    "Sandbox NPC must deactivate itself during Awake in Release builds.");
                Assert.That(collider.enabled, Is.False,
                    "Sandbox NPC colliders must be disabled in Release builds.");

                interactable.Spawned();
                Assert.That(npcGo.activeSelf, Is.False,
                    "Sandbox NPC Spawned() must keep it disabled without registering in Release builds.");

                var request = new InteractionRequest(new EntityId(1), interactable.Id, 1);
                Assert.That(interactable.CanInteract(request), Is.False,
                    "Sandbox NPC must reject CanInteract in Release builds.");

                InteractionResult result = interactable.Interact(request);
                Assert.That(result.Success, Is.False);
                Assert.That(result.FailureReason, Is.EqualTo(InteractionFailureReason.TargetUnavailable));
            }
            finally
            {
                DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(null);
                Object.DestroyImmediate(npcGo);
            }
        }

        [Test]
        public async Task SessionConnectionCoordinator_RefusesTemporarySandboxInReleaseBuildsWithoutTouchingStash()
        {
            ProfileId previousProfile = LocalProfileProvider.GetOrCreateLocalProfile();
            var testProfile = new ProfileId("94949494949494949494949494949494");
            var root = new GameObject("SandboxReleaseCoordinatorTest");
            try
            {
                LocalProfileProvider.SetRemoteCharacterId(testProfile);
                var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                    "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
                var repository = new InMemoryLocalProfileRepository();
                Assert.That(repository.Initialize(testProfile, catalog), Is.True);
                var store = new LocalProfileStore(repository, testProfile, catalog);
                var weapon = new LootId("training_short_sword");
                Assert.That(store.TryImportItems(new[] { new StashItem(weapon, 1) }), Is.EqualTo(StashOperationResult.Success));
                Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.WeaponSetAMainHand, weapon),
                    Is.EqualTo(StashOperationResult.Success));
                PreparedEquipmentLoadout preparedBefore = store.GetPreparedEquipment();

                var service = root.AddComponent<InMemoryPlayerLoadoutService>();
                service.Initialize(store);
                root.AddComponent<ApplicationStashContext>().Initialize(store, null, service, null, null);
                var coordinator = root.AddComponent<SessionConnectionCoordinator>();

                DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(false);
                var warningPattern = new Regex("temporary elevation sandbox route is unavailable");

                LogAssert.Expect(LogType.Warning, warningPattern);
                SessionTransitionResult sandboxResult =
                    await coordinator.TryEnterTemporarySandboxSceneAsync("CatacombsElevationTest");
                Assert.That(sandboxResult, Is.EqualTo(SessionTransitionResult.ServiceUnavailable));

                LogAssert.Expect(LogType.Warning, warningPattern);
                SessionTransitionResult emptyResult =
                    await coordinator.TryEnterTemporarySandboxSceneAsync(string.Empty);
                Assert.That(emptyResult, Is.EqualTo(SessionTransitionResult.ServiceUnavailable),
                    "Release build gate must execute before any scene or state validation.");

                Assert.That(coordinator.ActiveTicket, Is.Null);
                Assert.That(store.PendingReservation, Is.Null,
                    "Refused Release sandbox attempt must never reserve the player loadout.");
                Assert.That(store.GetPreparedEquipment(), Is.EqualTo(preparedBefore));
            }
            finally
            {
                DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(null);
                LocalProfileProvider.SetRemoteCharacterId(previousProfile);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ElevationSandboxBuildGuard_BlocksReleaseBuildWithEnabledSandboxScene_AllowsDevelopmentAndCleanRelease()
        {
            var scenesWithEnabledSandbox = new[]
            {
                new EditorBuildSettingsScene("Assets/Scenes/MainMenu.unity", true),
                new EditorBuildSettingsScene("Assets/Scenes/Lobby-Town.unity", true),
                new EditorBuildSettingsScene("Assets/Scenes/CatacombsMap.unity", true),
                new EditorBuildSettingsScene(ElevationSandboxBuildGuard.SandboxSceneAssetPath, true)
            };

            Assert.That(
                ElevationSandboxBuildGuard.ShouldBlockBuild(BuildOptions.None, scenesWithEnabledSandbox, out string releaseReason),
                Is.True,
                "Release build with enabled CatacombsElevationTest.unity must be blocked.");
            Assert.That(releaseReason, Does.Contain("CatacombsElevationTest.unity"));

            Assert.That(
                ElevationSandboxBuildGuard.ShouldBlockBuild(BuildOptions.Development, scenesWithEnabledSandbox, out string devReason),
                Is.False,
                "Development builds must still allow CatacombsElevationTest.unity for QA.");
            Assert.That(devReason, Is.Null);

            var scenesWithDisabledSandbox = new[]
            {
                new EditorBuildSettingsScene("Assets/Scenes/CatacombsMap.unity", true),
                new EditorBuildSettingsScene(ElevationSandboxBuildGuard.SandboxSceneAssetPath, false)
            };

            Assert.That(
                ElevationSandboxBuildGuard.ShouldBlockBuild(BuildOptions.None, scenesWithDisabledSandbox, out string cleanReason),
                Is.False,
                "Release build with disabled CatacombsElevationTest.unity must succeed.");
            Assert.That(cleanReason, Is.Null);
        }

        private sealed class StubSmokeZone : ISmokeZone
        {
            public Vector2 Position { get; }
            public float Radius { get; }
            public bool IsActive => true;
            public byte FloorIndex { get; }
            public ElevationBand EffectiveBand { get; }

            public StubSmokeZone(Vector2 position, float radius, byte floor, ElevationBand band)
            {
                Position = position;
                Radius = radius;
                FloorIndex = floor;
                EffectiveBand = band;
            }

            public bool ContainsPoint(Vector2 point) => (point - Position).sqrMagnitude <= Radius * Radius;
            public bool BlocksLine(Vector2 start, Vector2 end, float closeVisionDistance = 1.2f)
                => SmokeZoneRegistry.CircleBlocksLine(Position, Radius, start, end, closeVisionDistance);
        }
    }
}
