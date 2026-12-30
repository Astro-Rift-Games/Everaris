#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Elevation
{
    /// <summary>
    /// PlayMode integration suite completing end-to-end runtime verification across US-94 tasks:
    /// - TASK-353: Live NetworkPlayer + StructuralStairZone traversal, vertical state transitions & action blocking.
    /// - TASK-354: Live PlayerCharacter TrueDamage fall application, receptor landing & DropEdgeZone geometry.
    /// - TASK-355: Live NetworkBreakableFloor wear -> warning -> irreversible rupture, player fall & pickup drop.
    /// - TASK-356: Live NetworkDeployableConnection upper-only gate, cancel 0-consume, full install & occupancy.
    /// - TASK-357: Cross-cota projectile plane crossing & aperture check, plus SmokeZone cota isolation.
    /// - TASK-359: Post-fall fallback anchor resolution & open-stair noise barrier reduction.
    /// </summary>
    public sealed class ElevationFullSuitePlayModeTests
    {
        private const string PlayerPrefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
        private const string BreakableFloorPrefabPath = "Assets/Prefabs/Elevation/BreakableFloor.prefab";
        private const string TempSandboxNpcPrefabPath = "Assets/Prefabs/TempElevationSandboxNpc.prefab";
        private const string MatchControllerGuid = "b91f8c7e96a4d784a92c3bd1a88dfec8";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string PlayerMeleeAttackConfigPath = "Assets/Scriptable Objects/PlayerMeleeAttackConfig.asset";
        private const string GreatHammerPath = "Assets/Scriptable Objects/Loot/Definitions/GreatHammerWeaponDefinition.asset";
        private const string ZweihanderPath = "Assets/Scriptable Objects/Loot/Definitions/ZweihanderWeaponDefinition.asset";
        private const string ArmingSwordPath = "Assets/Scriptable Objects/Loot/Definitions/ArmingSwordWeaponDefinition.asset";

        private const float RunnerShutdownTimeoutSeconds = 5f;
        private readonly List<Object> _created = new();
        private NetworkRunner _runner;
        private EntityRegistry _registry;
        private ElevationTestSimulationDriver _driver;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            // UTF creates a fresh LogScope for UnityTearDown; drain async WwiseOneShot switch-group callbacks cleanly.
            LogAssert.ignoreFailingMessages = true;
            NetworkRunner runner = _runner;
            GameObject runnerGo = runner != null ? runner.gameObject : null;
            _runner = null;
            _registry = null;
            _driver = null;

            try
            {
                if (runner != null && runner.IsRunning)
                {
                    Task shutdownTask = runner.Shutdown();
                    float deadline = Time.realtimeSinceStartup + RunnerShutdownTimeoutSeconds;
                    while (runner != null && runner.IsRunning && !shutdownTask.IsCompleted && Time.realtimeSinceStartup < deadline)
                    {
                        yield return null;
                    }
                }

                if (runnerGo != null)
                {
                    Object.Destroy(runnerGo);
                }
            }
            finally
            {
                for (int i = _created.Count - 1; i >= 0; i--)
                {
                    if (_created[i] != null) Object.Destroy(_created[i]);
                }
                _created.Clear();
                DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(null);
                SmokeZoneRegistry.Clear();
                ElevationColliderRegistry.Active.Clear();
                LayeredNavigationGraph.Active = null;
                Physics2D.SyncTransforms();
            }

            yield return null;
        }

        private GameObject Track(GameObject go)
        {
            _created.Add(go);
            return go;
        }

        private T Track<T>(T obj) where T : Object
        {
            _created.Add(obj);
            return obj;
        }

        private IEnumerator StartSingleRunner(
            NetworkProjectConfig configOverride = null,
            Action<GameObject> configureRunner = null,
            NetworkRunnerCallbacksAdapter callbacks = null)
        {
            var runnerObject = new GameObject("ElevationPlayModeRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            _registry = runnerObject.AddComponent<EntityRegistry>();
            _driver = runnerObject.AddComponent<ElevationTestSimulationDriver>();
            configureRunner?.Invoke(runnerObject);
            if (callbacks != null)
            {
                _runner.AddCallbacks(callbacks);
            }
            var sceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>();
            var objectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>();

            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"elev-suite-{Guid.NewGuid():N}",
                SceneManager = sceneManager,
                ObjectProvider = objectProvider,
                Config = configOverride
            });
            while (!startTask.IsCompleted)
            {
                yield return null;
            }

            Assert.That(startTask.IsFaulted, Is.False, startTask.Exception?.ToString());
            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ShutdownReason.ToString());
        }

        private NetworkObject LoadNetworkPrefabByGuid(string guid)
        {
            Assert.That(guid, Is.Not.Empty, "Missing prefab GUID.");
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            Assert.That(prefabId.IsValid, Is.True, $"Prefab GUID {guid} must be registered in Fusion PrefabTable");
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, $"Failed to load prefab for GUID {guid}");
            return prefab;
        }

        private static RaidLaunchContext CreateTwoTeamLaunch(
            ProfileId firstTeamMemberA,
            ProfileId secondTeamMember,
            ProfileId firstTeamMemberB = default)
        {
            Assert.That(RaidCode.TryParse("123456", out RaidCode code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out RaidTeamId team1), Is.True);
            Assert.That(RaidTeamId.TryCreate(2, out RaidTeamId team2), Is.True);
            var roster = new List<RaidLaunchParticipant>
            {
                new RaidLaunchParticipant(firstTeamMemberA, team1)
            };
            if (!string.IsNullOrEmpty(firstTeamMemberB.Value))
            {
                roster.Add(new RaidLaunchParticipant(firstTeamMemberB, team1));
            }
            roster.Add(new RaidLaunchParticipant(secondTeamMember, team2));
            Assert.That(RaidLaunchContext.TryCreate(
                code, firstTeamMemberA, roster.ToArray(), firstTeamMemberA, 1, out RaidLaunchContext launch), Is.True);
            return launch;
        }

        private NetworkObject SpawnAffiliatedPlayer(
            RaidLaunchContext launch,
            ProfileId profileId,
            Vector3 position,
            PlayerRef inputAuthority = default,
            PreparedAbilityLoadout preparedAbilities = default,
            Action<NetworkObject> onBeforeAvatarSpawned = null)
        {
            var profiles = new ProfileId[launch.Participants.Count];
            for (int i = 0; i < profiles.Length; i++)
            {
                profiles[i] = launch.Participants[i].ProfileId;
            }

            Assert.That(RaidParticipantIdAssignment.TryResolve(
                profiles, profileId, out RaidParticipantId participantId), Is.True);
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);

            NetworkObject participantObj = _runner.Spawn(
                LoadNetworkPrefabByGuid(ParticipantGuid),
                position,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        profileId.Value,
                        participantId,
                        attributes,
                        ExperienceCurve.InitialLevel,
                        0,
                        "elev-fix159",
                        preparedAbilities: preparedAbilities));

            _runner.GetComponent<NetworkSpawnManager>().Test_RegisterParticipant(
                PlayerRef.FromEncoded(participantId.Value), participantObj);

            NetworkObject avatar = _runner.Spawn(
                LoadNetworkPrefab(PlayerPrefabPath),
                position,
                Quaternion.identity,
                inputAuthority: inputAuthority,
                onBeforeSpawned: (_, instance) =>
                {
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObj);
                    onBeforeAvatarSpawned?.Invoke(instance);
                });
            Assert.That(participantObj.GetComponent<NetworkRaidParticipant>().TrySetCurrentAvatar(avatar), Is.True);
            return avatar;
        }

        private NetworkObject LoadNetworkPrefab(string assetPath)
        {
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            Assert.That(guid, Is.Not.Empty, $"Missing prefab GUID for {assetPath}");
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            Assert.That(prefabId.IsValid, Is.True, $"{assetPath} must be registered in Fusion PrefabTable");
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, $"Failed to load prefab {assetPath}");
            return prefab;
        }

        private IEnumerator RunOnSimulationTick(Action<NetworkRunner> action)
        {
            _driver.PendingException = null;
            _driver.PendingAction = action;
            int guardFrames = 240;
            while (_driver.PendingAction != null && guardFrames-- > 0)
            {
                yield return null;
            }

            Assert.That(_driver.PendingAction, Is.Null, "Simulation tick driver did not execute pending action.");
            if (_driver.PendingException != null)
            {
                Exception ex = _driver.PendingException;
                _driver.PendingException = null;
                ExceptionDispatchInfo.Capture(ex).Throw();
            }
        }

        private static IEnumerator WaitUntilOrTimeout(Func<bool> predicate, float timeoutSeconds, string failureMessage)
        {
            float elapsed = 0f;
            while (!predicate() && elapsed < timeoutSeconds)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            Assert.That(predicate(), Is.True, failureMessage);
        }

        private static void TeleportPlayer(PlayerCharacter player, Vector2 pos)
        {
            player.transform.position = new Vector3(pos.x, pos.y, player.transform.position.z);
            if (player.TryGetComponent(out Rigidbody2D rb))
            {
                rb.position = pos;
            }
            Physics2D.SyncTransforms();
        }

        [UnityTest]
        public IEnumerator Task353_StructuralStairTraversal_AndVerticalActionBlocking()
        {
            yield return StartSingleRunner();
            NetworkObject playerPrefab = LoadNetworkPrefab(PlayerPrefabPath);

            var stairGo = Track(new GameObject("StairPlayMode"));
            var stair = stairGo.AddComponent<StructuralStairZone>();
            stair.Configure(0, ElevationBand.Base, ElevationBand.Upper, new Vector2(0f, 0f), new Vector2(0f, 4f), 1.5f);

            NetworkObject playerObj = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity);
            var player = playerObj.GetComponent<PlayerCharacter>();
            var elev = playerObj.GetComponent<EntityElevationNetworkController>();
            Assert.That(player, Is.Not.Null);
            Assert.That(elev, Is.Not.Null);
            yield return null;

            // Walk halfway up the stair: LogicalHeight interpolates cleanly to ~0.5.
            yield return RunOnSimulationTick(_ =>
            {
                TeleportPlayer(player, new Vector2(0f, 2f));
                elev.EvaluateStructuralStairs();
            });
            Assert.That(elev.LogicalHeight, Is.EqualTo(0.5f).Within(0.15f));
            Assert.That(elev.CanPerformOffensiveActions, Is.True, "Combat remains enabled on StructuralStair.");

            // Reach upper anchor: commits Upper band cleanly.
            yield return RunOnSimulationTick(_ =>
            {
                TeleportPlayer(player, new Vector2(0f, 4f));
                elev.EvaluateStructuralStairs();
            });
            Assert.That(elev.CurrentBand, Is.EqualTo(ElevationBand.Upper));
            Assert.That(elev.VerticalState, Is.EqualTo(VerticalMovementState.Grounded));
            Assert.That(elev.CanPerformOffensiveActions, Is.True);
            Assert.That(elev.CanSprint, Is.True);

            // Authoritative fall blocks offensive actions and sprint during Falling, Landing, and restores on Grounded.
            bool fallStarted = false;
            yield return RunOnSimulationTick(_ =>
            {
                fallStarted = elev.TryBeginFallAuthoritative(ElevationBand.Base, Vector2.zero);
            });
            Assert.That(fallStarted, Is.True);
            Assert.That(elev.VerticalState, Is.EqualTo(VerticalMovementState.Falling));
            Assert.That(elev.CanPerformOffensiveActions, Is.False);
            Assert.That(elev.CanSprint, Is.False);

            yield return WaitUntilOrTimeout(
                () => elev.VerticalState == VerticalMovementState.Landing || elev.VerticalState == VerticalMovementState.Grounded,
                2.0f,
                "Falling player never reached Landing state.");
            Assert.That(elev.CurrentBand, Is.EqualTo(ElevationBand.Base));
            if (elev.VerticalState == VerticalMovementState.Landing)
            {
                Assert.That(elev.CanPerformOffensiveActions, Is.False);
                Assert.That(elev.CanSprint, Is.False);
            }

            yield return WaitUntilOrTimeout(
                () => elev.VerticalState == VerticalMovementState.Grounded,
                2.0f,
                "Landing player never recovered to Grounded.");
            Assert.That(elev.CanPerformOffensiveActions, Is.True);
        }

        [UnityTest]
        public IEnumerator Task354_FallDamage_LandingSlow_AndNonBreakableDropEdgeZone()
        {
            // Matches repo PlayMode convention: WwiseOneShotEmitterPool emits pre-existing switch-group error on physical hit audio.
            LogAssert.ignoreFailingMessages = true;
            var victimProfile = new ProfileId("elev-354-victim");
            var rivalProfile = new ProfileId("elev-354-rival");
            RaidLaunchContext launch = CreateTwoTeamLaunch(victimProfile, rivalProfile);

            yield return StartSingleRunner(configureRunner: runnerGo =>
            {
                Assert.That(runnerGo.AddComponent<NetworkSpawnManager>().InitializeForRunner(
                    runnerGo.GetComponent<NetworkRunner>(),
                    default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);
            });

            var receptorGo = Track(new GameObject("BalconyReceptor"));
            receptorGo.transform.position = new Vector3(4f, -2f, 0f);
            var receptor = receptorGo.AddComponent<ElevationReceptorMarker>();

            var edgeGo = Track(new GameObject("BalconyDropEdge"));
            edgeGo.transform.position = new Vector3(4f, 0f, 0f);
            var edgeCol = edgeGo.AddComponent<BoxCollider2D>();
            edgeCol.size = new Vector2(2f, 1f);
            edgeCol.isTrigger = true;
            var edgeZone = edgeGo.AddComponent<ElevationDropEdgeZone>();
            edgeZone.Configure(0, ElevationBand.Upper, ElevationBand.Base, receptor);
            Physics2D.SyncTransforms();

            NetworkObject victimObj = SpawnAffiliatedPlayer(launch, victimProfile, new Vector3(2.4f, 0f, 0f));
            NetworkObject rivalObj = SpawnAffiliatedPlayer(launch, rivalProfile, new Vector3(0.5f, 0f, 0f), inputAuthority: _runner.LocalPlayer);
            var victim = victimObj.GetComponent<PlayerCharacter>();
            var rival = rivalObj.GetComponent<PlayerCharacter>();
            var elev = victimObj.GetComponent<EntityElevationNetworkController>();
            var rivalCombat = rivalObj.GetComponent<PlayerCombatNetworkController>();
            var rivalResolver = rivalObj.GetComponent<DamageResolver>();
            yield return null;

            Assert.That(elev.Config, Is.Not.Null, "NetworkPlayer prefab must supply its configured ElevationConfig.");
            Assert.That(edgeZone.HasValidDropSpan, Is.True);
            Assert.That(edgeZone.ContainsPoint(new Vector2(2.4f, 0f)), Is.False,
                "Victim must start outside the drop edge so knockback movement is what triggers the fall.");

            var recordedEvents = new List<CombatPresentationEvent>();
            void OnRivalFeedback(CombatPresentationEvent evt) => recordedEvents.Add(evt);
            rivalCombat.CombatFeedbackResolved += OnRivalFeedback;
            try
            {
                float maxHp = victim.MaxHealth;
                float hpBeforeHit = victim.Health;
                float knockbackHitDamage = 5f;
                DamageResult hitResult = default;
                yield return RunOnSimulationTick(runner =>
                {
                    elev.SetElevationAuthoritative(0, ElevationBand.Upper);
                    rival.GetComponent<EntityElevationNetworkController>().SetElevationAuthoritative(0, ElevationBand.Upper);
                    TeleportPlayer(victim, new Vector2(2.4f, 0f));
                    hitResult = rivalResolver.Resolve(new DamageRequest(
                        rival.Id,
                        victim.Id,
                        knockbackHitDamage,
                        DamageType.Physical,
                        Vector2.right,
                        new Vector2(2.4f, 0f),
                        runner.Tick,
                        knockbackForce: 15f));
                });

                Assert.That(hitResult.IsApplied, Is.True, $"Rival knockback hit must apply (failure: {hitResult.FailureReason}).");
                float hpAfterHitBeforeLanding = victim.Health;
                Assert.That(hpAfterHitBeforeLanding, Is.LessThan(hpBeforeHit));

                // PlayerMovementNetworkController pushes victim into ElevationDropEdgeZone and triggers edge fall automatically.
                yield return WaitUntilOrTimeout(
                    () => elev.VerticalState == VerticalMovementState.Falling,
                    2.0f,
                    "Knockback onto ElevationDropEdgeZone never triggered Falling through movement edge detection.");

                yield return WaitUntilOrTimeout(
                    () => elev.CurrentBand == ElevationBand.Base && elev.VerticalState != VerticalMovementState.Falling,
                    2.5f,
                    "Player falling from ElevationDropEdgeZone never landed on Base.");
                // Allow Render() to dispatch CombatFeedbackResolved on the Input Authority rival.
                yield return null;

                Assert.That(Vector2.Distance(victim.transform.position, new Vector2(4f, -2f)), Is.LessThan(0.25f));
                float expectedFallDamage = FallDamageRules.ComputeFallDamage(maxHp, 1f, elev.Config);
                Assert.That(victim.Health, Is.EqualTo(hpAfterHitBeforeLanding - expectedFallDamage).Within(0.05f),
                    "1-cota fall must apply unmitigated TrueDamage calculated with the prefab's ElevationConfig.");
                Assert.That(_registry.NoiseRegistry.Count, Is.GreaterThan(0),
                    "Heavy fall landing must emit gameplay noise on the runner registry.");
                Assert.That(recordedEvents.Exists(e =>
                        e.Kind == CombatFeedbackKind.ConfirmedImpact &&
                        e.DamageType == DamageType.TrueDamage &&
                        Mathf.Approximately(e.AppliedDamage, expectedFallDamage)),
                    Is.True,
                    "Fall TrueDamage must flow through DamageResolver preserving the rival pusher's attribution feedback.");
            }
            finally
            {
                rivalCombat.CombatFeedbackResolved -= OnRivalFeedback;
            }
        }

        [UnityTest]
        public IEnumerator Fix159_Task354_AlliedFatalFall_AwardsZeroExtractionProgressAndKillExperience_WhileRivalReceivesRewards()
        {
            // Matches repo PlayMode convention: WwiseOneShotEmitterPool emits pre-existing switch-group error on physical hit audio.
            LogAssert.ignoreFailingMessages = true;
            var allyProfile = new ProfileId("fix159-ally");
            var victimAllyProfile = new ProfileId("fix159-victim-ally");
            var rivalProfile = new ProfileId("fix159-rival");
            RaidLaunchContext launch = CreateTwoTeamLaunch(allyProfile, rivalProfile, victimAllyProfile);

            yield return StartSingleRunner(configureRunner: runnerGo =>
            {
                Assert.That(runnerGo.AddComponent<NetworkSpawnManager>().InitializeForRunner(
                    runnerGo.GetComponent<NetworkRunner>(),
                    default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);
            });

            TeamExtractionProgress teamProgress = _runner.Spawn(LoadNetworkPrefabByGuid(MatchControllerGuid), Vector3.zero, Quaternion.identity)
                .GetComponent<TeamExtractionProgress>();
            yield return RunOnSimulationTick(_ => { });
            Assert.That(_registry.TryGetTeamExtractionProgress(out ITeamExtractionProgress registeredProgress), Is.True);
            Assert.That(registeredProgress, Is.SameAs(teamProgress));

            NetworkObject allyObj = SpawnAffiliatedPlayer(launch, allyProfile, new Vector3(0f, 0f, 0f), inputAuthority: _runner.LocalPlayer);
            NetworkObject victimAllyObj = SpawnAffiliatedPlayer(launch, victimAllyProfile, new Vector3(2f, 0f, 0f));
            NetworkObject rivalObj = SpawnAffiliatedPlayer(launch, rivalProfile, new Vector3(6f, 0f, 0f));
            yield return null;

            var ally = allyObj.GetComponent<PlayerCharacter>();
            var victimAlly = victimAllyObj.GetComponent<PlayerCharacter>();
            var rival = rivalObj.GetComponent<PlayerCharacter>();
            var victimAllyResolver = victimAllyObj.GetComponent<DamageResolver>();
            var rivalResolver = rivalObj.GetComponent<DamageResolver>();
            var allyProgress = allyObj.GetComponent<PlayerExtractionProgressController>();
            var rivalProgress = rivalObj.GetComponent<PlayerExtractionProgressController>();
            var allyCombat = allyObj.GetComponent<PlayerCombatNetworkController>();
            var allyXp = allyObj.GetComponent<RaidAvatarParticipantLink>().TryResolveParticipant(out NetworkRaidParticipant allyParticipant)
                ? allyParticipant.GetComponent<PlayerExpeditionExperienceLedger>()
                : null;
            Assert.That(allyXp, Is.Not.Null);
            Assert.That(victimAllyResolver.HasStateAuthority, Is.True, "Spawned player DamageResolver must have State Authority.");

            var allyFeedback = new List<CombatPresentationEvent>();
            void OnAllyFeedback(CombatPresentationEvent evt) => allyFeedback.Add(evt);
            allyCombat.CombatFeedbackResolved += OnAllyFeedback;
            try
            {
                // 1. Rival downs victimAlly first (PvP defeat requires Downed -> Defeat).
                DamageResult downHit = default;
                yield return RunOnSimulationTick(runner =>
                {
                    downHit = rivalResolver.Resolve(new DamageRequest(
                        rival.Id, victimAlly.Id, 999f, DamageType.Physical, Vector2.left, victimAlly.transform.position, runner.Tick));
                });
                Assert.That(downHit.IsApplied, Is.True);
                Assert.That(PlayerDownedGate.IsDowned(victimAlly), Is.True);

                // 2. Allied fatal fall TrueDamage through victimAlly's authoritative DamageResolver:
                // victimAlly must die, while ally gets ZERO extraction progress, ZERO kill XP, and ZERO feedback.
                DamageResult alliedFallKill = default;
                yield return RunOnSimulationTick(runner =>
                {
                    alliedFallKill = victimAllyResolver.Resolve(new DamageRequest(
                        ally.Id,
                        victimAlly.Id,
                        999f,
                        DamageType.TrueDamage,
                        Vector2.down,
                        victimAlly.transform.position,
                        runner.Tick,
                        bypassFriendlyFire: true));
                });
                Assert.That(alliedFallKill.IsApplied && alliedFallKill.IsFatal, Is.True);
                Assert.That(victimAlly.IsAlive, Is.False);
                // Allow Render() to dispatch CombatFeedbackResolved on ally if attribution were leaked.
                yield return null;
                Assert.That(allyProgress.CurrentProgress, Is.EqualTo(0),
                    "Allied fatal fall must award ZERO extraction progress (TryAwardFatalProgress must use resolvedRequest).");
                Assert.That(allyXp.KillExperience, Is.EqualTo(0),
                    "Allied fatal fall must award ZERO kill experience.");
                Assert.That(allyFeedback.Count, Is.EqualTo(0),
                    "Allied fatal fall must emit ZERO damage/kill feedback to the allied pusher.");

                // 3. Control check: rival fatal fall on ally awards real PvP extraction progress (30).
                DamageResult rivalDown = default;
                DamageResult rivalFallKill = default;
                yield return RunOnSimulationTick(runner =>
                {
                    rivalDown = rivalResolver.Resolve(new DamageRequest(
                        rival.Id, ally.Id, 999f, DamageType.Physical, Vector2.left, ally.transform.position, runner.Tick));
                    rivalFallKill = rivalResolver.Resolve(new DamageRequest(
                        rival.Id,
                        ally.Id,
                        999f,
                        DamageType.TrueDamage,
                        Vector2.down,
                        ally.transform.position,
                        runner.Tick,
                        bypassFriendlyFire: true));
                });
                Assert.That(rivalDown.IsApplied, Is.True);
                Assert.That(rivalFallKill.IsApplied && rivalFallKill.IsFatal, Is.True);
                Assert.That(ally.IsAlive, Is.False);
                Assert.That(rivalProgress.CurrentProgress, Is.GreaterThan(0),
                    "Rival fatal fall must award PvP extraction progress through the exact same authoritative pipeline.");
            }
            finally
            {
                allyCombat.CombatFeedbackResolved -= OnAllyFeedback;
            }
        }

        [UnityTest]
        public IEnumerator Fix158_BreakableFloorRupture_DropsPlayerAndPickupOnSameSideOfWall()
        {
            yield return StartSingleRunner();
            NetworkObject playerPrefab = LoadNetworkPrefab(PlayerPrefabPath);
            NetworkObject floorPrefab = LoadNetworkPrefab(BreakableFloorPrefabPath);

            // Thin vertical wall on Layer 6 at x in [4.15, 4.35]. Receptor at (4, 0) is unwalkable
            // (0.15 < DefaultWalkableCheckRadius 0.35); opposite side (+4.75, 0) is walkable but wrong room.
            var wallGo = Track(new GameObject("ThinReceptorWall_PlayModeFix158") { layer = 6 });
            wallGo.transform.position = new Vector3(4.25f, 0f, 0f);
            wallGo.AddComponent<BoxCollider2D>().size = new Vector2(0.2f, 6f);
            Physics2D.SyncTransforms();

            NetworkObject floorObj = _runner.Spawn(floorPrefab, Vector3.zero, Quaternion.identity, onBeforeSpawned: (_, instance) =>
            {
                Transform receptorChild = instance.transform.Find("Receptor");
                Assert.That(receptorChild, Is.Not.Null);
                receptorChild.position = new Vector3(4f, 0f, 0f);
            });
            var bf = floorObj.GetComponent<NetworkBreakableFloor>();

            NetworkObject playerObj = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity);
            var player = playerObj.GetComponent<PlayerCharacter>();
            var elev = playerObj.GetComponent<EntityElevationNetworkController>();

            var pickupGo = Track(new GameObject("Pickup_Fix158"));
            pickupGo.transform.position = Vector3.zero;
            var pickupElev = pickupGo.AddComponent<WorldObjectElevation>();
            pickupElev.SetElevationAuthoritative(0, ElevationBand.Upper);
            _registry.RegisterElevationProvider(new EntityId(90158), pickupElev);
            yield return null;

            yield return RunOnSimulationTick(_ =>
            {
                elev.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(player, Vector2.zero);
                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.GroundImpactAbility);
            });

            yield return WaitUntilOrTimeout(() => bf.FloorState == BreakableFloorState.Broken, 2.0f,
                "BreakableFloor failed to rupture.");
            yield return WaitUntilOrTimeout(() => elev.CurrentBand == ElevationBand.Base && elev.VerticalState != VerticalMovementState.Falling, 2.5f,
                "Player failed to land on Base after rupture.");
            // Allow Rigidbody2D interpolation (m_Interpolate=1 on NetworkPlayer) to settle to the authoritative landing position.
            yield return new WaitForFixedUpdate();
            yield return null;
            Physics2D.SyncTransforms();

            Vector2 playerRbPos = player.GetComponent<Rigidbody2D>().position;
            Assert.That(bf.ReceptorPosition.x, Is.EqualTo(4f).Within(0.05f),
                $"Expected offset receptor at x=4, got {bf.ReceptorPosition}.");
            Assert.That(playerRbPos.x, Is.LessThan(4.15f),
                $"Player landing at wall-adjacent receptor must stay on the receptor's side of the wall (rbPos={playerRbPos}).");
            Assert.That(pickupGo.transform.position.x, Is.LessThan(4.15f),
                $"Pickup dropped at wall-adjacent receptor must stay on the receptor's side of the wall (pos={pickupGo.transform.position}).");
            Assert.That(ReceptorLandingResolver.IsWalkableOnTargetBand(playerRbPos, 0, ElevationBand.Base), Is.True,
                $"Player landed at non-walkable position rbPos={playerRbPos}, tx={player.transform.position} (receptor={bf.ReceptorPosition}).");
            Assert.That(ReceptorLandingResolver.IsWalkableOnTargetBand(pickupGo.transform.position, 0, ElevationBand.Base), Is.True,
                $"Pickup landed at non-walkable position {pickupGo.transform.position} (receptor={bf.ReceptorPosition}).");
        }

        [UnityTest]
        public IEnumerator Fix159_Task355_MeleeAttackExecute_OnlyGreatHammerWearsBreakableFloor_IgnoresHighKnockbackWeapons()
        {
            // Async WwiseOneShot switch-group callback from the preceding physical-hit test may drain during this frame.
            LogAssert.ignoreFailingMessages = true;
            yield return StartSingleRunner();
            NetworkObject playerPrefab = LoadNetworkPrefab(PlayerPrefabPath);
            NetworkObject floorPrefab = LoadNetworkPrefab(BreakableFloorPrefabPath);

            var meleeConfig = AssetDatabase.LoadAssetAtPath<MeleeAttackConfig>(PlayerMeleeAttackConfigPath);
            var greatHammer = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(GreatHammerPath);
            var zweihander = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(ZweihanderPath);
            var armingSword = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(ArmingSwordPath);
            Assert.That(meleeConfig, Is.Not.Null);
            Assert.That(greatHammer, Is.Not.Null);
            Assert.That(zweihander, Is.Not.Null);
            Assert.That(armingSword, Is.Not.Null);

            NetworkObject floorObj = _runner.Spawn(floorPrefab, Vector3.zero, Quaternion.identity);
            var bf = floorObj.GetComponent<NetworkBreakableFloor>();

            NetworkObject playerObj = _runner.Spawn(playerPrefab, new Vector3(-1f, 0f, 0f), Quaternion.identity);
            var player = playerObj.GetComponent<PlayerCharacter>();
            var elev = playerObj.GetComponent<EntityElevationNetworkController>();
            var melee = playerObj.GetComponent<MeleeAttack>();
            Assert.That(melee, Is.Not.Null);
            yield return null;

            AttackExecutionParameters zweihanderParams =
                PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(zweihander, zweihander.BaseDamage);
            AttackExecutionParameters armingSwordParams =
                PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(armingSword, armingSword.BaseDamage);
            AttackExecutionParameters greatHammerParams =
                PlayerWeaponEquipmentNetworkController.CreateExecutionParameters(greatHammer, greatHammer.BaseDamage);
            var highKnockbackNonHeavyParams = new AttackExecutionParameters(
                damage: 50f,
                damageType: DamageType.Physical,
                cooldownSeconds: 1f,
                range: 2f,
                knockbackForce: 25f,
                wearsBreakableFloorAsHeavyAttack: false);

            bool cfgZweihander = false;
            bool cfgArmingSword = false;
            bool cfgHighKnockback = false;
            bool cfgGreatHammer = false;
            int afterZweihander = -1;
            int afterArmingSword = -1;
            int afterHighKnockback = -1;
            int afterGreatHammer = -1;

            yield return RunOnSimulationTick(runner =>
            {
                elev.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(player, new Vector2(-1f, 0f));
                var req = new AttackRequest(player.Id, new Vector2(-1f, 0f), Vector2.right, runner.Tick);

                cfgZweihander = melee.TryConfigure(meleeConfig, zweihanderParams);
                melee.Execute(req, zweihanderParams, 1f);
                afterZweihander = bf.CurrentIntegrity;

                cfgArmingSword = melee.TryConfigure(meleeConfig, armingSwordParams);
                melee.Execute(req, armingSwordParams, 1f);
                afterArmingSword = bf.CurrentIntegrity;

                cfgHighKnockback = melee.TryConfigure(meleeConfig, highKnockbackNonHeavyParams);
                melee.Execute(req, highKnockbackNonHeavyParams, 1f);
                afterHighKnockback = bf.CurrentIntegrity;

                cfgGreatHammer = melee.TryConfigure(meleeConfig, greatHammerParams);
                melee.Execute(req, greatHammerParams, 1f);
                afterGreatHammer = bf.CurrentIntegrity;
            });

            Assert.That(cfgZweihander, Is.True);
            Assert.That(afterZweihander, Is.EqualTo(6), "Zweihander (knockback 10) must NOT wear breakable floor.");
            Assert.That(cfgArmingSword, Is.True);
            Assert.That(afterArmingSword, Is.EqualTo(6), "ArmingSword must NOT wear breakable floor.");
            Assert.That(cfgHighKnockback, Is.True);
            Assert.That(afterHighKnockback, Is.EqualTo(6),
                "High knockback (25) without WearsBreakableFloorAsHeavyAttack must NOT wear breakable floor.");
            Assert.That(cfgGreatHammer, Is.True);
            Assert.That(afterGreatHammer, Is.EqualTo(3), "GreatHammer must wear breakable floor by 3 points.");
        }

        [UnityTest]
        public IEnumerator Fix159_Task353_FallInterruptsActiveAbilityExecutionWithFallStopReason()
        {
            var profile = new ProfileId("fix159-ability-fall");
            RaidLaunchContext launch = CreateTwoTeamLaunch(profile, new ProfileId("fix159-other"));
            AbilitySlot1InputDriver inputDriver = null;

            yield return StartSingleRunner(configureRunner: runnerGo =>
            {
                inputDriver = runnerGo.AddComponent<AbilitySlot1InputDriver>();
                Assert.That(runnerGo.AddComponent<NetworkSpawnManager>().InitializeForRunner(
                    runnerGo.GetComponent<NetworkRunner>(),
                    default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);
            });

            TestAbilityExecutionBehaviour testBehaviour = null;
            var prepared = new PreparedAbilityLoadout(new AbilityId("charge"), default);
            NetworkObject playerObj = SpawnAffiliatedPlayer(
                launch,
                profile,
                Vector3.zero,
                inputAuthority: _runner.LocalPlayer,
                preparedAbilities: prepared,
                onBeforeAvatarSpawned: instance =>
                {
                    var runtime = instance.GetComponent<PlayerAbilityRuntimeNetworkController>();
                    var catalog = (AbilityDefinitionCatalog)typeof(PlayerAbilityRuntimeNetworkController)
                        .GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(runtime);
                    Assert.That(catalog.TryGet(new AbilityId("charge"), out AbilityDefinition def), Is.True);
                    testBehaviour = instance.gameObject.AddComponent<TestAbilityExecutionBehaviour>();
                    testBehaviour.Interruptible = false; // Proves Fall is a mandatory stop reason.
                    typeof(AbilityExecutionBehaviour)
                        .GetField("_definition", BindingFlags.Instance | BindingFlags.NonPublic)
                        .SetValue(testBehaviour, def);
                    typeof(PlayerAbilityRuntimeNetworkController)
                        .GetField("_executionBehaviours", BindingFlags.Instance | BindingFlags.NonPublic)
                        .SetValue(runtime, new AbilityExecutionBehaviour[] { testBehaviour });
                });

            var elev = playerObj.GetComponent<EntityElevationNetworkController>();
            var abilityRuntime = playerObj.GetComponent<PlayerAbilityRuntimeNetworkController>();
            _runner.SetPlayerObject(_runner.LocalPlayer, playerObj);
            yield return WaitUntilOrTimeout(
                () => abilityRuntime.IsInitialized,
                3.0f,
                "PlayerAbilityRuntimeNetworkController never finished initializing.");
            yield return RunOnSimulationTick(_ => elev.SetElevationAuthoritative(0, ElevationBand.Upper));

            // Activate Slot 1 through the real input pipeline with a clean rising edge.
            inputDriver.PressSlot1 = false;
            int waitUntilTick = _runner.Tick.Raw + 3;
            yield return WaitUntilOrTimeout(() => _runner.Tick.Raw >= waitUntilTick, 2.0f, "Ticks did not advance before Slot 1 press.");
            inputDriver.PressSlot1 = true;
            float deadline = Time.realtimeSinceStartup + 3.0f;
            while (!abilityRuntime.HasActiveExecution && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(abilityRuntime.HasActiveExecution, Is.True,
                $"Ability Slot 1 failed to enter active execution before fall (lastFailure={abilityRuntime.GetLastActivationFailure(UniversalAbilitySlot.Slot1)}, isInit={abilityRuntime.IsInitialized}, st={playerObj.GetComponent<PlayerStaminaNetworkController>()?.CurrentStamina}, hasAuth={playerObj.HasInputAuthority}).");
            inputDriver.PressSlot1 = false;

            bool fell = false;
            yield return RunOnSimulationTick(_ =>
            {
                fell = elev.TryBeginFallAuthoritative(ElevationBand.Base, Vector2.zero);
            });
            Assert.That(fell, Is.True);

            Assert.That(abilityRuntime.TryGetExecutionSnapshot(UniversalAbilitySlot.Slot1, out var afterFall) && afterFall.IsActive, Is.False,
                "Authoritative fall must interrupt an active non-interruptible ability execution.");
            Assert.That(testBehaviour.Stops, Is.EqualTo(1));
            Assert.That(testBehaviour.LastStop, Is.EqualTo(AbilityExecutionStopReason.Fall));
        }

        [UnityTest]
        public IEnumerator Fix159_SandboxNpc_SpawnedCanInteractAndInteractGates_EnforcedOnRegisteredNpc()
        {
            var npcPrefabGo = AssetDatabase.LoadAssetAtPath<GameObject>(TempSandboxNpcPrefabPath);
            Assert.That(npcPrefabGo, Is.Not.Null, $"Missing prefab at {TempSandboxNpcPrefabPath}.");
            var npcPrefabNetObj = npcPrefabGo.GetComponent<NetworkObject>();
            Assert.That(npcPrefabNetObj, Is.Not.Null);

            yield return StartSingleRunner();
            string npcGuidStr = AssetDatabase.AssetPathToGUID(TempSandboxNpcPrefabPath);
            Assert.That(npcGuidStr, Is.Not.Empty);
            NetworkObjectGuid npcGuid = NetworkObjectGuid.Parse(npcGuidStr);
            NetworkPrefabId npcPrefabId = _runner.Config.PrefabTable.GetId(npcGuid);
            if (!npcPrefabId.IsValid)
            {
                var npcSource = new NetworkPrefabSourceStatic
                {
                    Object = npcPrefabNetObj,
                    AssetGuid = npcGuid,
                    AssetPath = TempSandboxNpcPrefabPath
                };
                Assert.That(_runner.Config.PrefabTable.TryAddSource(npcSource, out npcPrefabId), Is.True,
                    "Failed to register TempElevationSandboxNpc into runner PrefabTable.");
            }

            // Sub-case A: Spawned() gate disables NPC and skips EntityRegistry registration when unavailable.
            DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(true);
            NetworkObject gatedObj = _runner.Spawn(
                npcPrefabId,
                Vector3.zero,
                Quaternion.identity,
                onBeforeSpawned: (_, __) => DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(false));
            var gatedNpc = gatedObj.GetComponent<TownElevationSandboxNpcInteractable>();
            yield return null;

            Assert.That(gatedObj.gameObject.activeSelf, Is.False,
                "Sandbox NPC Spawned() must deactivate the GameObject when route is unavailable.");
            foreach (Collider2D col in gatedObj.GetComponentsInChildren<Collider2D>(true))
            {
                Assert.That(col.enabled, Is.False, "Sandbox NPC Spawned() must disable all colliders when route is unavailable.");
            }
            Assert.That(_registry.TryGetInteractable(gatedNpc.Id, out _), Is.False,
                "Sandbox NPC Spawned() must never register in EntityRegistry when route is unavailable.");

            // Sub-case B: CanInteract & Interact gates enforced on a genuinely registered NPC.
            DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(true);
            NetworkObject liveObj = _runner.Spawn(npcPrefabId, new Vector3(3f, 0f, 0f), Quaternion.identity);
            var liveNpc = liveObj.GetComponent<TownElevationSandboxNpcInteractable>();
            yield return null;

            Assert.That(liveNpc.Id.Value, Is.Not.EqualTo(0));
            Assert.That(_registry.TryGetInteractable(liveNpc.Id, out IInteractable registered), Is.True,
                "Sandbox NPC must be genuinely registered in EntityRegistry when route is available.");
            Assert.That(registered, Is.SameAs(liveNpc));

            var request = new InteractionRequest(new EntityId(77), liveNpc.Id, 1);
            Assert.That(liveNpc.CanInteract(request), Is.True,
                "Registered sandbox NPC must allow CanInteract when route is available.");

            // Flip availability off while NPC remains registered.
            DevelopmentRaidRouteAvailability.SetAvailabilityOverrideForTests(false);
            Assert.That(liveNpc.CanInteract(request), Is.False,
                "Registered sandbox NPC must reject CanInteract when route becomes unavailable.");
            InteractionResult result = liveNpc.Interact(request);
            Assert.That(result.Success, Is.False);
            Assert.That(result.FailureReason, Is.EqualTo(InteractionFailureReason.TargetUnavailable));
        }

        private sealed class AbilitySlot1InputDriver : NetworkRunnerCallbacksAdapter
        {
            public bool PressSlot1;

            public override void OnInput(NetworkRunner runner, NetworkInput input)
            {
                NetworkButtons buttons = default;
                if (PressSlot1) buttons.Set(PlayerInputButton.AbilitySlot1, true);
                input.Set(new PlayerNetworkInput { Buttons = buttons });
            }
        }

        [UnityTest]
        public IEnumerator Task355_BreakableFloorWear_RuptureDrop_AndPickupDropToReceptor()
        {
            yield return StartSingleRunner();
            NetworkObject playerPrefab = LoadNetworkPrefab(PlayerPrefabPath);
            NetworkObject floorPrefab = LoadNetworkPrefab(BreakableFloorPrefabPath);

            NetworkObject floorObj = _runner.Spawn(floorPrefab, Vector3.zero, Quaternion.identity);
            var bf = floorObj.GetComponent<NetworkBreakableFloor>();
            Assert.That(bf, Is.Not.Null);

            NetworkObject playerObj = _runner.Spawn(playerPrefab, Vector3.zero, Quaternion.identity);
            var player = playerObj.GetComponent<PlayerCharacter>();
            var elev = playerObj.GetComponent<EntityElevationNetworkController>();

            // Also place an elevated static pickup on the breakable footprint so rupture drops both entities & pickups.
            var pickupGo = Track(new GameObject("DroppedPickup"));
            pickupGo.transform.position = Vector3.zero;
            var pickupElev = pickupGo.AddComponent<WorldObjectElevation>();
            pickupElev.SetElevationAuthoritative(0, ElevationBand.Upper);
            var pickupEntityId = new EntityId(90094);
            _registry.RegisterElevationProvider(pickupEntityId, pickupElev);
            yield return null;

            float hpBefore = player.Health;
            Assert.That(bf.FloorState, Is.EqualTo(BreakableFloorState.Intact));

            // Keep player anchored on Upper inside footprint and apply wear progression: -1, 0, -3, -3 -> Warning.
            yield return RunOnSimulationTick(_ =>
            {
                elev.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(player, Vector2.zero);
                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.StepEquivalent);
                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.OtherAttackOrProjectile);
                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.HeavyAttack);
            });
            Assert.That(bf.CurrentIntegrity, Is.EqualTo(2));
            Assert.That(bf.FloorState, Is.EqualTo(BreakableFloorState.Intact));

            yield return RunOnSimulationTick(_ =>
            {
                bf.TryApplyWearAuthoritative(BreakableFloorWearSource.HeavyAttack);
            });
            Assert.That(bf.CurrentIntegrity, Is.EqualTo(0));
            Assert.That(bf.FloorState, Is.EqualTo(BreakableFloorState.Warning));

            // Wait for 0.5s warning window to transition irreversibly to Broken inside FixedUpdateNetwork.
            yield return WaitUntilOrTimeout(
                () => bf.FloorState == BreakableFloorState.Broken,
                2.0f,
                "BreakableFloor Warning state never transitioned irreversibly to Broken.");

            Assert.That(bf.IsOpenAperture, Is.True);
            Assert.That(pickupElev.EffectiveBand, Is.EqualTo(ElevationBand.Base),
                "Pickup standing on breaking floor must drop to lower cota upon rupture.");

            yield return WaitUntilOrTimeout(
                () => elev.CurrentBand == ElevationBand.Base && elev.VerticalState != VerticalMovementState.Falling,
                2.0f,
                "Standing player was not dropped and landed on Base upon floor rupture.");
            Assert.That(player.Health, Is.LessThan(hpBefore),
                "Standing player must suffer real fall damage when floor ruptures underneath.");
        }

        [UnityTest]
        public IEnumerator Task356_DeployableConnection_UpperOnly_CancelZeroConsume_InstallAndOccupancy()
        {
            yield return StartSingleRunner();
            NetworkObject playerPrefab = LoadNetworkPrefab(PlayerPrefabPath);
            NetworkObject floorPrefab = LoadNetworkPrefab(BreakableFloorPrefabPath);

            NetworkObject floorObj = _runner.Spawn(floorPrefab, Vector3.zero, Quaternion.identity);
            var bf = floorObj.GetComponent<NetworkBreakableFloor>();
            var conn = floorObj.GetComponent<NetworkDeployableConnection>();
            Assert.That(bf, Is.Not.Null);
            Assert.That(conn, Is.Not.Null);

            NetworkObject objA = _runner.Spawn(playerPrefab, new Vector3(10f, 10f, 0f), Quaternion.identity);
            NetworkObject objB = _runner.Spawn(playerPrefab, new Vector3(12f, 12f, 0f), Quaternion.identity);
            var playerA = objA.GetComponent<PlayerCharacter>();
            var elevA = objA.GetComponent<EntityElevationNetworkController>();
            var playerB = objB.GetComponent<PlayerCharacter>();
            var elevB = objB.GetComponent<EntityElevationNetworkController>();
            yield return null;

            // Break the floor first so the opening is ready for installation.
            yield return RunOnSimulationTick(_ => bf.TryApplyWearAuthoritative(BreakableFloorWearSource.GroundImpactAbility));
            yield return WaitUntilOrTimeout(() => bf.FloorState == BreakableFloorState.Broken, 2.0f,
                "Floor failed to reach Broken before deployable install test.");
            Assert.That(conn.IsOpeningOpen, Is.True);

            // 1. Attempting install from Base (lower cota) is rejected by live NetworkDeployableConnection.
            DeployableInstallRejectReason lowerAttempt = DeployableInstallRejectReason.None;
            yield return RunOnSimulationTick(_ =>
            {
                elevA.SetElevationAuthoritative(0, ElevationBand.Base);
                TeleportPlayer(playerA, conn.LowerAnchor);
                SpatialIdentity baseActor = elevA.SpatialIdentity;
                lowerAttempt = conn.TryBeginInstallAuthoritative(
                    playerA.Id, in baseActor, true, false, elevA.VerticalState,
                    ElevationConnectionType.PortableLadder, true, null);
            });
            Assert.That(lowerAttempt, Is.EqualTo(DeployableInstallRejectReason.MustInstallFromUpperCota));

            // 2. Starting install from Upper and cancelling consumes 0 items.
            int consumeCount = 0;
            DeployableInstallRejectReason cancelAttempt = DeployableInstallRejectReason.ActorCannotInstall;
            yield return RunOnSimulationTick(_ =>
            {
                elevA.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(playerA, conn.UpperAnchor);
                SpatialIdentity upperActor = elevA.SpatialIdentity;
                cancelAttempt = conn.TryBeginInstallAuthoritative(
                    playerA.Id, in upperActor, true, false, elevA.VerticalState,
                    ElevationConnectionType.PortableLadder, true,
                    (_, _) => { consumeCount++; return true; });
            });
            Assert.That(cancelAttempt, Is.EqualTo(DeployableInstallRejectReason.None));
            Assert.That(conn.IsInstallationInProgress, Is.True);

            yield return RunOnSimulationTick(_ => conn.CancelInstallationAuthoritative(playerA.Id));
            Assert.That(conn.IsInstallationInProgress, Is.False);
            Assert.That(conn.IsInstalled, Is.False);
            Assert.That(consumeCount, Is.EqualTo(0), "Cancelling install must consume zero items.");

            // 3. Completing full 2.0s install channel consumes 1 item atomically and enables occupancy lock.
            DeployableInstallRejectReason installAttempt = DeployableInstallRejectReason.ActorCannotInstall;
            yield return RunOnSimulationTick(_ =>
            {
                elevA.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(playerA, conn.UpperAnchor);
                SpatialIdentity upperActor = elevA.SpatialIdentity;
                installAttempt = conn.TryBeginInstallAuthoritative(
                    playerA.Id, in upperActor, true, false, elevA.VerticalState,
                    ElevationConnectionType.PortableLadder, true,
                    (_, _) => { consumeCount++; return true; });
            });
            Assert.That(installAttempt, Is.EqualTo(DeployableInstallRejectReason.None));

            yield return WaitUntilOrTimeout(() => conn.IsInstalled, 3.5f,
                "PortableLadder install channel did not finish within expected duration.");
            Assert.That(conn.InstalledType, Is.EqualTo(ElevationConnectionType.PortableLadder));
            Assert.That(consumeCount, Is.EqualTo(1));

            // 4. Single-entity occupancy: PlayerA climbs, PlayerB is rejected until PlayerA releases.
            bool enterA = false;
            bool enterB = false;
            yield return RunOnSimulationTick(_ =>
            {
                elevA.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(playerA, conn.UpperAnchor);
                enterA = conn.TryEnterConnectionAuthoritative(playerA.Id, elevA, true, false);

                elevB.SetElevationAuthoritative(0, ElevationBand.Upper);
                TeleportPlayer(playerB, conn.UpperAnchor);
                enterB = conn.TryEnterConnectionAuthoritative(playerB.Id, elevB, true, false);
            });
            Assert.That(enterA, Is.True);
            Assert.That(conn.IsOccupied, Is.True);
            Assert.That(elevA.VerticalState, Is.EqualTo(VerticalMovementState.Climbing));
            Assert.That(enterB, Is.False, "Occupied connection must reject concurrent second climber.");

            yield return RunOnSimulationTick(_ => conn.ReleaseOccupancyAuthoritative(playerA.Id));
            Assert.That(conn.IsOccupied, Is.False);
        }

        [UnityTest]
        public IEnumerator Task357_SmokeElevationIsolation_ByViewerCota()
        {
            // Smoke on Base (Z0) at (3, 0) radius 2.5m.
            var baseSmoke = new StubSmokeZone(new Vector2(3f, 0f), 2.5f, 0, ElevationBand.Base);
            SmokeZoneRegistry.Register(baseSmoke);

            var hitBuf = new RaycastHit2D[16];

            // Viewer on Base (Z0) looking through (3, 0) IS blinded by Base smoke.
            var baseQuery = new VisionQuery(
                Vector2.zero, Vector2.right, 1f, Mathf.Cos(45f * Mathf.Deg2Rad),
                0, hitBuf, null, VisibilityFadeTimings.Instant,
                distanceMultiplier: 1f, edgeSoftDegrees: 5f,
                viewerFloorIndex: 0, viewerBand: ElevationBand.Base, viewerLogicalHeight: 0f);
            Assert.That(baseQuery.IsPointVisible(new Vector2(6f, 0f), null, requiresCone: true), Is.False);

            // Viewer on Upper (Z+1) looking over (3, 0) is NOT blinded by Base smoke (TASK-357).
            var upperQuery = new VisionQuery(
                Vector2.zero, Vector2.right, 1f, Mathf.Cos(45f * Mathf.Deg2Rad),
                0, hitBuf, null, VisibilityFadeTimings.Instant,
                distanceMultiplier: 1f, edgeSoftDegrees: 5f,
                viewerFloorIndex: 0, viewerBand: ElevationBand.Upper, viewerLogicalHeight: 1f);
            Assert.That(upperQuery.IsPointVisible(new Vector2(6f, 0f), null, requiresCone: true), Is.True);

            yield return null;
        }

        // Shot from (0, 0) at height 0.1 to (8, 0) at height 0.9 crosses the Base/Upper plane (0.5) at X=4.
        private static readonly Vector2 CrossingShotStart = new Vector2(0f, 0f);
        private static readonly Vector2 CrossingShotEnd = new Vector2(8f, 0f);
        private const float CrossingShotStartHeight = 0.1f;
        private const float CrossingShotEndHeight = 0.9f;

        private static bool ProjectileHasApertureAtCrossing(byte floorIndex)
        {
            return NetworkProjectile.HasOpenApertureForCrossing(
                floorIndex, CrossingShotStart, CrossingShotEnd,
                CrossingShotStartHeight, CrossingShotEndHeight,
                ElevationBand.Base, ElevationBand.Upper);
        }

        private IEnumerator SpawnFloorAt(Vector2 position, Action<NetworkBreakableFloor> onSpawned)
        {
            NetworkObject floorPrefab = LoadNetworkPrefab(BreakableFloorPrefabPath);
            NetworkObject floorObj = _runner.Spawn(floorPrefab, new Vector3(position.x, position.y, 0f), Quaternion.identity);
            var bf = floorObj.GetComponent<NetworkBreakableFloor>();
            Assert.That(bf, Is.Not.Null);
            Assert.That((Vector2)bf.transform.position, Is.EqualTo(position), "Floor must be placed where the scenario expects it.");
            yield return null;
            Assert.That(bf.FloorState, Is.EqualTo(BreakableFloorState.Intact));
            onSpawned(bf);
        }

        private IEnumerator BreakFloors(params NetworkBreakableFloor[] floors)
        {
            yield return RunOnSimulationTick(_ =>
            {
                for (int i = 0; i < floors.Length; i++)
                {
                    floors[i].TryApplyWearAuthoritative(BreakableFloorWearSource.GroundImpactAbility);
                }
            });

            yield return WaitUntilOrTimeout(
                () =>
                {
                    for (int i = 0; i < floors.Length; i++)
                    {
                        if (floors[i].FloorState != BreakableFloorState.Broken) return false;
                    }

                    return true;
                },
                2.0f,
                "Breakable floors failed to reach Broken.");
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_BrokenFloorCoveringCrossingPoint_AllowsPassage()
        {
            yield return StartSingleRunner();

            NetworkBreakableFloor bf = null;
            yield return SpawnFloorAt(new Vector2(4f, 0f), f => bf = f);
            yield return BreakFloors(bf);

            Assert.That(bf.IsOpenAperture, Is.True);
            Assert.That(bf.ContainsPoint(new Vector2(4f, 0f)), Is.True);
            Assert.That(bf.ContainsPoint(CrossingShotStart), Is.False, "Scenario requires the shooter to stand outside the hole.");

            bool hasAperture = ProjectileHasApertureAtCrossing(bf.FloorIndex);
            Assert.That(hasAperture, Is.True,
                "A Broken floor whose footprint covers the plane-crossing XY (4, 0) must let the projectile through.");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                CrossingShotStartHeight, CrossingShotEndHeight, hasAperture), Is.False);

            Assert.That(ProjectileHasApertureAtCrossing((byte)(bf.FloorIndex + 1)), Is.False,
                "An aperture on another floor index must never admit the projectile.");
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_BrokenFloorsElsewhere_BlockPassage()
        {
            yield return StartSingleRunner();

            NetworkBreakableFloor nearShooter = null;
            NetworkBreakableFloor nearTarget = null;
            NetworkBreakableFloor besideLine = null;
            // Footprints are 2x2: [0,2]x[-1,1] covers the shot start, [6,8]x[-1,1] covers the shot end,
            // [3,5]x[2,4] shares the crossing X but sits off the shot line. None covers (4, 0).
            yield return SpawnFloorAt(new Vector2(1f, 0f), f => nearShooter = f);
            yield return SpawnFloorAt(new Vector2(7f, 0f), f => nearTarget = f);
            yield return SpawnFloorAt(new Vector2(4f, 3f), f => besideLine = f);
            yield return BreakFloors(nearShooter, nearTarget, besideLine);

            Assert.That(nearShooter.ContainsPoint(CrossingShotStart), Is.True);
            Assert.That(nearTarget.ContainsPoint(CrossingShotEnd), Is.True);
            Assert.That(besideLine.ContainsPoint(new Vector2(4f, 0f)), Is.False);

            bool hasAperture = ProjectileHasApertureAtCrossing(nearShooter.FloorIndex);
            Assert.That(hasAperture, Is.False,
                "Open holes behind, beyond or beside the shot line must not let it through solid floor at (4, 0).");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                CrossingShotStartHeight, CrossingShotEndHeight, hasAperture), Is.True);
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_IntactFloorCoveringCrossingPoint_BlocksPassage()
        {
            yield return StartSingleRunner();

            NetworkBreakableFloor bf = null;
            yield return SpawnFloorAt(new Vector2(4f, 0f), f => bf = f);

            Assert.That(bf.IsOpenAperture, Is.False);
            Assert.That(bf.ContainsPoint(new Vector2(4f, 0f)), Is.True);

            bool hasAperture = ProjectileHasApertureAtCrossing(bf.FloorIndex);
            Assert.That(hasAperture, Is.False, "An Intact floor is solid even when it sits exactly at the crossing point.");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                CrossingShotStartHeight, CrossingShotEndHeight, hasAperture), Is.True);
        }

        // Asymmetric shot: (0, 0) at height 0.1 to (8, 0) at height 0.6 crosses the Base/Upper plane (0.5)
        // at t = (0.5 - 0.1) / 0.5 = 0.8, i.e. X = 6.4. The segment midpoint (4, 0) is NOT the crossing.
        private static readonly Vector2 AsymmetricShotEnd = new Vector2(8f, 0f);
        private const float AsymmetricShotStartHeight = 0.1f;
        private const float AsymmetricShotEndHeight = 0.6f;
        private static readonly Vector2 AsymmetricRealCrossing = new Vector2(6.4f, 0f);
        private static readonly Vector2 AsymmetricSegmentMidpoint = new Vector2(4f, 0f);

        private static bool AsymmetricProjectileHasApertureAtCrossing(byte floorIndex)
        {
            return NetworkProjectile.HasOpenApertureForCrossing(
                floorIndex, CrossingShotStart, AsymmetricShotEnd,
                AsymmetricShotStartHeight, AsymmetricShotEndHeight,
                ElevationBand.Base, ElevationBand.Upper);
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_AsymmetricShot_BrokenFloorAtRealCrossingNotMidpoint_AllowsPassage()
        {
            yield return StartSingleRunner();

            Vector2 crossing = NetworkProjectile.ComputeBandCrossingPoint(
                CrossingShotStart, AsymmetricShotEnd, AsymmetricShotStartHeight, AsymmetricShotEndHeight,
                ElevationBand.Base, ElevationBand.Upper);
            Assert.That(crossing.x, Is.EqualTo(AsymmetricRealCrossing.x).Within(0.001f));
            Assert.That(crossing.y, Is.EqualTo(AsymmetricRealCrossing.y).Within(0.001f));

            // Footprint [6,8]x[-1,1] covers the real crossing (6.4, 0) but not the midpoint (4, 0).
            NetworkBreakableFloor bf = null;
            yield return SpawnFloorAt(new Vector2(7f, 0f), f => bf = f);
            yield return BreakFloors(bf);

            Assert.That(bf.IsOpenAperture, Is.True);
            Assert.That(bf.ContainsPoint(AsymmetricRealCrossing), Is.True);
            Assert.That(bf.ContainsPoint(AsymmetricSegmentMidpoint), Is.False, "Scenario requires the midpoint to be outside the hole.");

            bool hasAperture = AsymmetricProjectileHasApertureAtCrossing(bf.FloorIndex);
            Assert.That(hasAperture, Is.True,
                "The aperture must be tested at the height-derived crossing (6.4, 0), not at the segment midpoint (4, 0).");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                AsymmetricShotStartHeight, AsymmetricShotEndHeight, hasAperture), Is.False);
        }

        [UnityTest]
        public IEnumerator Task357_ProjectileCrossing_AsymmetricShot_BrokenFloorAtMidpointNotRealCrossing_BlocksPassage()
        {
            yield return StartSingleRunner();

            // Footprint [3,5]x[-1,1] covers the segment midpoint (4, 0) but not the real crossing (6.4, 0).
            NetworkBreakableFloor bf = null;
            yield return SpawnFloorAt(new Vector2(4f, 0f), f => bf = f);
            yield return BreakFloors(bf);

            Assert.That(bf.IsOpenAperture, Is.True);
            Assert.That(bf.ContainsPoint(AsymmetricSegmentMidpoint), Is.True);
            Assert.That(bf.ContainsPoint(AsymmetricRealCrossing), Is.False, "Scenario requires the real crossing to be outside the hole.");

            bool hasAperture = AsymmetricProjectileHasApertureAtCrossing(bf.FloorIndex);
            Assert.That(hasAperture, Is.False,
                "A hole under the segment midpoint (4, 0) must not admit a shot that crosses the plane at (6.4, 0).");
            Assert.That(ElevationCombatRules.DoesSolidFloorInterceptTrajectory(
                AsymmetricShotStartHeight, AsymmetricShotEndHeight, hasAperture), Is.True);
        }

        [UnityTest]
        public IEnumerator Task359_PostFallFallbackPatrol_AndOpenStairNoiseReduction()
        {
            var listener = new SpatialIdentity(0, new Vector2(0f, 0f), ElevationBand.Base);
            var upperRupture = new NoiseEvent(0, ElevationBand.Upper, new Vector2(3f, 0f), 100f, NoiseEventKind.FloorRupture, 5);

            // Solid floor separation => 1 barrier.
            Assert.That(EnemyMovementAIController.CountElevationNoiseBarriers(listener, upperRupture), Is.EqualTo(1));

            // Add open stair nearby => 0 barriers (sound carries through open connection).
            var stairGo = Track(new GameObject("OpenNoiseStair"));
            var stair = stairGo.AddComponent<StructuralStairZone>();
            stair.Configure(0, ElevationBand.Base, ElevationBand.Upper, new Vector2(1f, 0f), new Vector2(1f, 3f), 1f);
            yield return null;

            Assert.That(EnemyMovementAIController.CountElevationNoiseBarriers(listener, upperRupture), Is.EqualTo(0));

            // Stranded post-fall enemy without return path adopts current Base position as fallback home anchor.
            var solver = new LayeredAStarSolver();
            var emptyGraph = new LayeredNavigationGraph(0, 8, 8, 1f, Vector2.zero);
            var currentBase = new SpatialIdentity(0, new Vector2(2f, 2f), ElevationBand.Base);
            var originalUpper = new SpatialIdentity(0, new Vector2(2f, 2f), ElevationBand.Upper);
            bool relocated = EnemyVerticalPursuitRules.TryResolvePostFallHomeAnchor(
                emptyGraph, solver, EnemyVerticalCapabilities.TerrestrialStandard,
                in currentBase, in originalUpper, out SpatialIdentity resolvedHome);
            Assert.That(relocated, Is.True);
            Assert.That(resolvedHome.EffectiveBand, Is.EqualTo(ElevationBand.Base));
        }

        private sealed class ElevationTestSimulationDriver : SimulationBehaviour
        {
            public Action<NetworkRunner> PendingAction { get; set; }
            public Exception PendingException { get; set; }

            public override void FixedUpdateNetwork()
            {
                if (PendingAction == null || Runner == null || !Runner.IsForward)
                {
                    return;
                }

                Action<NetworkRunner> action = PendingAction;
                PendingAction = null;
                try
                {
                    action.Invoke(Runner);
                }
                catch (Exception ex)
                {
                    PendingException = ex;
                }
            }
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
#endif
