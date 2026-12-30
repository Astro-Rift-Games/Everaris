#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Extraction
{
    public sealed class ExtractionProgressPlayModeTests
    {
        private static readonly ProfileId TestProfileId =
            new("33333333333333333333333333333333");
        private static readonly RaidParticipantId TestParticipantId = CreateTestParticipantId();
        private static readonly ProfileId FirstTeamProfile = new("11111111111111111111111111111111");
        private static readonly ProfileId SecondTeamProfile = new("22222222222222222222222222222222");

        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string MatchControllerGuid = "b91f8c7e96a4d784a92c3bd1a88dfec8";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string EnemyMeleeGuid = "5deca87613df0fa409d98702aec643d4";
        private const string EnemyRangedGuid = "6f7ab2fe6d6193a4ea17a843ff58f94b";
        private const string ContainerGuid = "2c19a78647c64b84a765ff0280706b7d";
        private const string PickupGuid = "5d26f13a358d7894b9419465e4ba1869";
        private const string SanctuaryPrefabPath = "Assets/Prefabs/ExtractionSanctuary.prefab";
        private const int GameplaySceneBuildIndex = 1;

        private NetworkRunner _runner;
        private ExtractionProgressSimulationDriver _driver;
        private RaidLaunchContext _launch;
        private Scene _ownedGameplayScene;
        private bool _previousIgnoreFailingMessages;
        private readonly List<ExtractionConfig> _ritualTestConfigs = new();

        private static readonly FieldInfo SanctuaryConfigField =
            typeof(ExtractionSanctuary).GetField("_config", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo RitualDurationField =
            typeof(ExtractionConfig).GetField("_ritualDurationSeconds", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo SessionSeedField =
            typeof(ExtractionSanctuaryAssignmentService).GetField("_sessionSeed", BindingFlags.Instance | BindingFlags.NonPublic);

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _previousIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;

            var runnerObject = new GameObject("US13 Single Runner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            runnerObject.AddComponent<EntityRegistry>();
            runnerObject.AddComponent<LocalInputContext>();
            ExtractionSanctuaryAssignmentService assignmentService =
                runnerObject.AddComponent<ExtractionSanctuaryAssignmentService>();
            Assert.That(assignmentService.Initialize(_runner, GameMode.Host), Is.True);
            _driver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();
            var sceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>();
            var objectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>();
            var startTask = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"us13-{Guid.NewGuid():N}",
                SceneManager = sceneManager,
                ObjectProvider = objectProvider
            });

            while (!startTask.IsCompleted)
            {
                yield return null;
            }

            Assert.That(startTask.IsFaulted, Is.False, startTask.Exception?.ToString());
            Assert.That(startTask.Result.Ok, Is.True, startTask.Result.ShutdownReason.ToString());
        }

        /// <summary>
        /// Composes the authoritative team pool hosted by <see cref="NetworkMatchController"/>. Only
        /// progress tests compose it: the manager would also react to the Gameplay scene load.
        /// </summary>
        private IEnumerator ComposeTeamProgress(RaidLaunchContext launch)
        {
            _launch = launch;
            Assert.That(_runner.gameObject.AddComponent<NetworkSpawnManager>().InitializeForRunner(_runner,
                default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);
            TeamExtractionProgress teamProgress =
                Spawn(MatchControllerGuid, Vector3.zero).GetComponent<TeamExtractionProgress>();

            // The pool initializes the launch teams on its first tick.
            Assert.That(RaidTeamId.TryCreate(1, out RaidTeamId firstTeam), Is.True);
            yield return Execute(_ => { });
            Assert.That(teamProgress.IsAssignedToTeam(firstTeam), Is.True);
            Assert.That(_runner.GetComponent<EntityRegistry>().TryGetTeamExtractionProgress(
                out ITeamExtractionProgress registered), Is.True);
            Assert.That(registered, Is.SameAs(teamProgress));
        }

        /// <summary>Freezes two solo teams: <see cref="FirstTeamProfile"/> in Team 1 and <see cref="SecondTeamProfile"/> in Team 2.</summary>
        private static RaidLaunchContext CreateTwoTeamLaunch() => CreateLaunch(secondProfileTeam: 2);

        /// <summary>Freezes both profiles as the Duo of Team 1.</summary>
        private static RaidLaunchContext CreateDuoLaunch() => CreateLaunch(secondProfileTeam: 1);

        private static RaidLaunchContext CreateLaunch(int secondProfileTeam)
        {
            Assert.That(RaidCode.TryParse("123456", out RaidCode code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out RaidTeamId firstTeam), Is.True);
            Assert.That(RaidTeamId.TryCreate(secondProfileTeam, out RaidTeamId secondTeam), Is.True);
            var roster = new[]
            {
                new RaidLaunchParticipant(FirstTeamProfile, firstTeam),
                new RaidLaunchParticipant(SecondTeamProfile, secondTeam)
            };
            Assert.That(RaidLaunchContext.TryCreate(
                code, FirstTeamProfile, roster, FirstTeamProfile, 1, out RaidLaunchContext launch), Is.True);
            return launch;
        }

        /// <summary>Spawns the avatar of a frozen launch participant so team resolution reads its affiliation.</summary>
        private NetworkObject SpawnAffiliatedPlayer(
            ProfileId profileId, Vector3 position, PlayerRef? inputAuthority = null)
        {
            Assert.That(_launch, Is.Not.Null, "Compose the launch roster before spawning affiliated players.");
            var profiles = new ProfileId[_launch.Participants.Count];
            for (int i = 0; i < profiles.Length; i++)
            {
                profiles[i] = _launch.Participants[i].ProfileId;
            }

            Assert.That(RaidParticipantIdAssignment.TryResolve(
                profiles, profileId, out RaidParticipantId participantId), Is.True);
            NetworkObject participantObject = _runner.Spawn(
                Load(ParticipantGuid),
                position,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        profileId.Value,
                        participantId,
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel,
                        0,
                        "us13-generation"));
            // Ritual continuation counts the team's Raiding members through the manager's tracked roster.
            _runner.GetComponent<NetworkSpawnManager>().Test_RegisterParticipant(
                PlayerRef.FromEncoded(participantId.Value), participantObject);
            NetworkObject avatar = _runner.Spawn(
                Load(PlayerGuid),
                position,
                Quaternion.identity,
                inputAuthority: inputAuthority,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObject));
            Assert.That(participantObject.GetComponent<NetworkRaidParticipant>().TrySetCurrentAvatar(avatar), Is.True);
            return avatar;
        }

        /// <summary>
        /// Any seed is a legitimate session. This one makes the selection policy pick the same
        /// candidate index for both teams, so Sanctuary sharing is exercised on every run
        /// instead of only when the random session seed happens to collide.
        /// </summary>
        private static void ForceCollidingSessionSeed(
            ExtractionSanctuaryAssignmentService service,
            int tick,
            RaidTeamId firstTeam,
            RaidTeamId secondTeam,
            int sanctuaryCount)
        {
            Assert.That(SessionSeedField, Is.Not.Null);
            for (ulong seed = 1; seed <= 1024; seed++)
            {
                if (SanctuarySelectionPolicy.SelectIndex(seed, tick, firstTeam, sanctuaryCount) ==
                    SanctuarySelectionPolicy.SelectIndex(seed, tick, secondTeam, sanctuaryCount))
                {
                    SessionSeedField.SetValue(service, seed);
                    return;
                }
            }

            Assert.Fail("No colliding session seed was found for the selection policy.");
        }

        /// <summary>
        /// A fatal hit leaves an avatar Downed and still alive; damage that depletes its reserve is
        /// the definitive Defeat (GD 06 and DownedAndReviveArchitecture T1/T4).
        /// </summary>
        private IEnumerator DefeatDefinitively(NetworkObject avatar, Func<NetworkRunner, DamageResult> hit)
        {
            PlayerCharacter character = avatar.GetComponent<PlayerCharacter>();
            DamageResult downed = default;
            yield return Execute(runner => downed = hit(runner));
            Assert.That(downed.IsApplied, Is.True);
            Assert.That(PlayerDownedGate.IsDowned(character), Is.True, "A fatal hit must leave the avatar Downed.");
            Assert.That(character.IsAlive, Is.True);

            DamageResult defeated = default;
            yield return Execute(runner => defeated = hit(runner));
            Assert.That(defeated.IsApplied && defeated.IsFatal, Is.True);
            Assert.That(character.IsAlive, Is.False);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            SceneManager.sceneLoaded -= CaptureOwnedGameplayScene;
            LogAssert.ignoreFailingMessages = _previousIgnoreFailingMessages;
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted)
                {
                    yield return null;
                }
            }

            if (_runner != null)
            {
                UnityEngine.Object.DestroyImmediate(_runner.gameObject);
            }

            // The test body can fail before its normal Fusion unload. Shutdown alone
            // does not unload additive scenes in single-peer mode.
            if (_ownedGameplayScene.IsValid() && _ownedGameplayScene.isLoaded)
            {
                AsyncOperation unload = SceneManager.UnloadSceneAsync(_ownedGameplayScene);
                while (unload != null && !unload.isDone)
                {
                    yield return null;
                }
            }

            for (int i = 0; i < _ritualTestConfigs.Count; i++)
            {
                UnityEngine.Object.DestroyImmediate(_ritualTestConfigs[i]);
            }

            _ritualTestConfigs.Clear();
            Assert.That(_ownedGameplayScene.isLoaded, Is.False,
                "The fixture must release its Gameplay scene even when the test body fails.");
            _ownedGameplayScene = default;
        }

        private void CaptureOwnedGameplayScene(Scene scene, LoadSceneMode mode)
        {
            if (scene.buildIndex == GameplaySceneBuildIndex && mode == LoadSceneMode.Additive)
            {
                _ownedGameplayScene = scene;
            }
        }

        [UnityTest]
        public IEnumerator TeamProgress_AllowsSameTickContributionsSaturatesAndPersistsAcrossAvatars()
        {
            yield return ComposeTeamProgress(CreateDuoLaunch());
            SpawnSanctuary(Vector3.left * 4f);
            NetworkObject player = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            PlayerExtractionProgressController progress = player.GetComponent<PlayerExtractionProgressController>();

            yield return Execute(runner =>
            {
                Assert.That(progress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(501), 10, runner.Tick)), Is.True);
                Assert.That(progress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.ContainerFirstOpen, new EntityId(502), 5, runner.Tick)), Is.True);
            });

            Assert.That(progress.CurrentProgress, Is.EqualTo(15));
            Assert.That((bool)progress.AssignmentRequested, Is.False);

            // Expedition progress is owned by the team (GD 06), so another avatar of the same team
            // observes the shared pool instead of starting from zero.
            NetworkObject teammate = SpawnAffiliatedPlayer(SecondTeamProfile, Vector3.right * 2f);
            PlayerExtractionProgressController teammateProgress =
                teammate.GetComponent<PlayerExtractionProgressController>();
            Assert.That(teammateProgress.CurrentProgress, Is.EqualTo(15));

            PlayerCharacter teammateCharacter = teammate.GetComponent<PlayerCharacter>();
            yield return DefeatDefinitively(teammate, runner => teammateCharacter.ApplyDamage(new DamageRequest(
                new EntityId(900),
                teammateCharacter.Id,
                1000f,
                DamageType.TrueDamage,
                Vector2.down,
                teammate.transform.position,
                runner.Tick)));
            bool acceptedAfterDefeat = true;
            yield return Execute(runner => acceptedAfterDefeat = teammateProgress.TryApplyContribution(
                new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat,
                    new EntityId(901),
                    10,
                    runner.Tick)));
            Assert.That(acceptedAfterDefeat, Is.False);
            Assert.That(progress.CurrentProgress, Is.EqualTo(15));

            yield return Execute(runner => progress.TryApplyContribution(new ExtractionProgressContribution(
                ExtractionProgressSourceType.ContainerFirstOpen, new EntityId(503), long.MaxValue, runner.Tick)));
            Assert.That(progress.CurrentProgress, Is.EqualTo(progress.Quota));
            Assert.That(progress.Quota, Is.EqualTo(150), "Duo quota.");
            Assert.That((bool)progress.AssignmentRequested, Is.True);
        }

        [UnityTest]
        public IEnumerator UnresolvedTeam_ContributionIsRejectedAndTeamOneProgressIsUnchanged()
        {
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            PlayerExtractionProgressController teamOne = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero)
                .GetComponent<PlayerExtractionProgressController>();
            // An avatar outside the frozen launch roster has no team.
            PlayerExtractionProgressController unaffiliated = Spawn(PlayerGuid, Vector3.right * 2f)
                .GetComponent<PlayerExtractionProgressController>();
            bool teamOneAccepted = false;
            bool unaffiliatedAccepted = true;

            LogAssert.Expect(UnityEngine.LogType.Warning, new Regex("contribution rejected: no team could be resolved"));
            yield return Execute(runner =>
            {
                teamOneAccepted = teamOne.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(801), 10, runner.Tick));
                unaffiliatedAccepted = unaffiliated.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(802), 10, runner.Tick));
            });

            Assert.That(teamOneAccepted, Is.True, "The affiliated avatar proves the contribution itself is valid.");
            Assert.That(unaffiliatedAccepted, Is.False);
            Assert.That(teamOne.CurrentProgress, Is.EqualTo(10));
            Assert.That(unaffiliated.TryGetSnapshot(out _), Is.False);
        }

        [UnityTest]
        public IEnumerator InvalidLaunchRoster_CreatesNoTeamPoolAndReportsItOnce()
        {
            // The direct development start can freeze three profiles in Team 1, a size no roster accepts.
            Assert.That(RaidCode.TryParse("123456", out RaidCode code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out RaidTeamId teamOne), Is.True);
            var oversizedTeam = new[]
            {
                new RaidLaunchParticipant(FirstTeamProfile, teamOne),
                new RaidLaunchParticipant(SecondTeamProfile, teamOne),
                new RaidLaunchParticipant(TestProfileId, teamOne)
            };
            Assert.That(RaidLaunchContext.TryCreate(
                code, FirstTeamProfile, oversizedTeam, FirstTeamProfile, 1, out _launch), Is.True);
            Assert.That(_runner.gameObject.AddComponent<NetworkSpawnManager>().InitializeForRunner(_runner,
                default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, _launch), Is.True);

            // One expected error: a second report would fail the test as an unhandled log.
            LogAssert.Expect(UnityEngine.LogType.Error, new Regex("the launch roster is invalid"));
            TeamExtractionProgress pool = Spawn(MatchControllerGuid, Vector3.zero).GetComponent<TeamExtractionProgress>();
            PlayerExtractionProgressController member = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero)
                .GetComponent<PlayerExtractionProgressController>();
            yield return Execute(_ => { });
            bool accepted = true;
            yield return Execute(runner => accepted = member.TryApplyContribution(new ExtractionProgressContribution(
                ExtractionProgressSourceType.Defeat, new EntityId(803), 10, runner.Tick)));

            Assert.That(member.TryGetTeamId(out RaidTeamId resolved), Is.True);
            Assert.That(resolved, Is.EqualTo(teamOne));
            Assert.That(accepted, Is.False, "No quota exists for an invalid team size.");
            Assert.That(pool.IsAssignedToTeam(teamOne), Is.False);
        }

        [UnityTest]
        public IEnumerator MissingLaunch_CreatesNoTeamPool()
        {
            Assert.That(_runner.gameObject.AddComponent<NetworkSpawnManager>().InitializeForRunner(_runner,
                default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, null), Is.True);
            TeamExtractionProgress pool = Spawn(MatchControllerGuid, Vector3.zero).GetComponent<TeamExtractionProgress>();
            Assert.That(RaidTeamId.TryCreate(1, out RaidTeamId teamOne), Is.True);
            yield return Execute(_ => { });
            yield return Execute(_ => { });
            Assert.That(pool.IsAssignedToTeam(teamOne), Is.False);
        }

        [UnityTest]
        public IEnumerator QuotaCompletion_CollidingSelectionSharesTheSanctuaryAndRepeatedRequestIsIdempotent()
        {
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject firstSanctuary = SpawnSanctuary(Vector3.left * 4f);
            NetworkObject secondSanctuary = SpawnSanctuary(Vector3.right * 4f);
            NetworkObject firstPlayer = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            NetworkObject secondPlayer = SpawnAffiliatedPlayer(SecondTeamProfile, Vector3.up * 2f);
            PlayerExtractionProgressController firstProgress =
                firstPlayer.GetComponent<PlayerExtractionProgressController>();
            PlayerExtractionProgressController secondProgress =
                secondPlayer.GetComponent<PlayerExtractionProgressController>();
            Assert.That(firstProgress.TryGetTeamId(out RaidTeamId firstTeam), Is.True);
            Assert.That(secondProgress.TryGetTeamId(out RaidTeamId secondTeam), Is.True);
            Assert.That(firstTeam, Is.Not.EqualTo(secondTeam));
            ExtractionSanctuaryAssignmentService service =
                _runner.GetComponent<ExtractionSanctuaryAssignmentService>();
            EntityId firstSanctuaryId = firstSanctuary.GetComponent<ExtractionSanctuary>().Id;
            EntityId secondSanctuaryId = secondSanctuary.GetComponent<ExtractionSanctuary>().Id;
            EntityId[] ascendingIds = firstSanctuaryId.Value < secondSanctuaryId.Value
                ? new[] { firstSanctuaryId, secondSanctuaryId }
                : new[] { secondSanctuaryId, firstSanctuaryId };
            int expectedIndex = -1;

            yield return Execute(runner =>
            {
                ForceCollidingSessionSeed(service, runner.Tick, firstTeam, secondTeam, 2);
                expectedIndex = SanctuarySelectionPolicy.SelectIndex(
                    (ulong)SessionSeedField.GetValue(service), runner.Tick, firstTeam, 2);
                Assert.That(firstProgress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat,
                    new EntityId(7001),
                    long.MaxValue,
                    runner.Tick)), Is.True);
                Assert.That(secondProgress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat,
                    new EntityId(7002),
                    long.MaxValue,
                    runner.Tick)), Is.True);
            });

            SanctuaryAssignmentResult first = service.TryGetAssignment(firstTeam);
            SanctuaryAssignmentResult second = service.TryGetAssignment(secondTeam);
            Assert.That(first.Success, Is.True);
            Assert.That(second.Success, Is.True);
            Assert.That(first.SanctuaryId, Is.EqualTo(ascendingIds[expectedIndex]),
                "Selection stays the deterministic policy over every registered Sanctuary in ascending identity order.");
            Assert.That(second.SanctuaryId, Is.EqualTo(first.SanctuaryId),
                "Several teams may receive the same Sanctuary simultaneously (GD 10 section 8).");
            ExtractionSanctuary shared = first.SanctuaryId == firstSanctuaryId
                ? firstSanctuary.GetComponent<ExtractionSanctuary>()
                : secondSanctuary.GetComponent<ExtractionSanctuary>();
            Assert.That(shared.IsAssignedToTeam(firstTeam), Is.True);
            Assert.That(shared.IsAssignedToTeam(secondTeam), Is.True);

            SanctuaryAssignmentResult repeated = default;
            yield return Execute(runner =>
            {
                PlayerCharacter character = firstPlayer.GetComponent<PlayerCharacter>();
                character.ApplyDamage(new DamageRequest(
                    secondProgress.Id,
                    character.Id,
                    1000f,
                    DamageType.TrueDamage,
                    Vector2.zero,
                    character.transform.position,
                    runner.Tick));
                repeated = service.TryAssign(firstTeam);
            });

            Assert.That(repeated.Success, Is.True);
            Assert.That(repeated.IsExistingAssignment, Is.True);
            Assert.That(repeated.SanctuaryId, Is.EqualTo(first.SanctuaryId));
        }

        [UnityTest]
        public IEnumerator QuotaCompletion_WithoutSanctuariesPreservesProgressWithoutPartialAssignment()
        {
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject player = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            PlayerExtractionProgressController progress = player.GetComponent<PlayerExtractionProgressController>();
            ExtractionSanctuaryAssignmentService service =
                _runner.GetComponent<ExtractionSanctuaryAssignmentService>();
            SanctuaryAssignmentResult result = default;

            LogAssert.Expect(UnityEngine.LogType.Error,
                "ExtractionSanctuaryAssignmentService configuration failure: NoSanctuariesConfigured.");
            yield return Execute(runner =>
            {
                Assert.That(progress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat,
                    new EntityId(7101),
                    long.MaxValue,
                    runner.Tick)), Is.True);
                result = service.TryAssign(progress.Id);
            });

            Assert.That(progress.CurrentProgress, Is.EqualTo(progress.Quota));
            Assert.That((bool)progress.AssignmentRequested, Is.True);
            Assert.That(result.Success, Is.False);
            Assert.That(result.FailureReason, Is.EqualTo(SanctuaryAssignmentFailureReason.NoSanctuariesConfigured));
            Assert.That(service.TryGetAssignment(progress.Id).FailureReason,
                Is.EqualTo(SanctuaryAssignmentFailureReason.AssignmentNotFound));

            // The pending request is retried every tick; the configuration failure is reported once.
            yield return AssertAssignmentRetriesAreSilent(5);
        }

        [UnityTest]
        public IEnumerator QuotaCompletion_WithMoreTeamsThanSanctuariesAssignsEveryTeamToTheSharedSanctuary()
        {
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject sanctuary = SpawnSanctuary(Vector3.left * 4f);
            PlayerExtractionProgressController firstProgress = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero)
                .GetComponent<PlayerExtractionProgressController>();
            PlayerExtractionProgressController secondProgress = SpawnAffiliatedPlayer(SecondTeamProfile, Vector3.up * 2f)
                .GetComponent<PlayerExtractionProgressController>();
            Assert.That(firstProgress.TryGetTeamId(out RaidTeamId firstTeam), Is.True);
            Assert.That(secondProgress.TryGetTeamId(out RaidTeamId secondTeam), Is.True);
            ExtractionSanctuaryAssignmentService service =
                _runner.GetComponent<ExtractionSanctuaryAssignmentService>();
            SanctuaryAssignmentResult later = default;

            yield return Execute(runner =>
            {
                Assert.That(firstProgress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(7201), long.MaxValue, runner.Tick)), Is.True);
                Assert.That(secondProgress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(7202), long.MaxValue, runner.Tick)), Is.True);
                later = service.TryAssign(secondTeam);
            });

            EntityId sanctuaryId = sanctuary.GetComponent<ExtractionSanctuary>().Id;
            SanctuaryAssignmentResult first = service.TryGetAssignment(firstTeam);
            Assert.That(first.Success, Is.True);
            Assert.That(first.SanctuaryId, Is.EqualTo(sanctuaryId));
            Assert.That(later.Success, Is.True,
                "A Sanctuary already assigned to another team remains selectable (GD 10 section 8).");
            Assert.That(later.SanctuaryId, Is.EqualTo(sanctuaryId));
            Assert.That(service.TryGetAssignment(secondTeam).SanctuaryId, Is.EqualTo(sanctuaryId));
            Assert.That(service.TryGetAssignment(firstTeam).SanctuaryId, Is.EqualTo(sanctuaryId),
                "Sharing must not displace the first team's assignment.");
        }

        [UnityTest]
        public IEnumerator GameplayScene_FusionSpawnsFourDistinctSanctuaryIdentities()
        {
            SceneRef gameplayScene = SceneRef.FromIndex(GameplaySceneBuildIndex);
            SceneManager.sceneLoaded += CaptureOwnedGameplayScene;
            NetworkSceneAsyncOp load = _runner.LoadScene(gameplayScene, LoadSceneMode.Additive);
            while (!load.IsDone)
            {
                yield return null;
            }

            Assert.That(load.Error, Is.Null);
            yield return null;

            ExtractionSanctuary[] sanctuaries = UnityEngine.Object.FindObjectsByType<ExtractionSanctuary>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None);
            Assert.That(sanctuaries.Length, Is.EqualTo(4));

            var identities = new HashSet<EntityId>();
            for (int i = 0; i < sanctuaries.Length; i++)
            {
                Assert.That(sanctuaries[i].Id.Value, Is.Not.Zero);
                Assert.That(identities.Add(sanctuaries[i].Id), Is.True);
            }

            NetworkSceneAsyncOp unload = _runner.UnloadScene(gameplayScene);
            while (!unload.IsDone)
            {
                yield return null;
            }

            Assert.That(unload.Error, Is.Null);
            EntityRegistry registry = _runner.GetComponent<EntityRegistry>();
            foreach (EntityId identity in identities)
            {
                Assert.That(registry.TryGetExtractionSanctuary(identity, out _), Is.False);
            }

            Assert.That(_runner.GetComponent<ExtractionSanctuaryAssignmentService>()
                .TryGetAssignment(new EntityId(987654321)).FailureReason,
                Is.EqualTo(SanctuaryAssignmentFailureReason.InvalidPlayer));
        }

        [UnityTest]
        public IEnumerator FatalDamage_AwardsConfiguredMeleeRangedAndPlayerRewardsOnlyOnce()
        {
            // Player-versus-player damage needs a resolvable initial affiliation: an unresolved one is protective
            // (assumed ally, FIX-79) and the hit would be blocked. The two avatars are therefore rivals of a frozen roster.
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject attacker = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            NetworkObject melee = Spawn(EnemyMeleeGuid, Vector3.right * 2f);
            NetworkObject ranged = Spawn(EnemyRangedGuid, Vector3.right * 4f);
            PlayerExtractionProgressController progress = attacker.GetComponent<PlayerExtractionProgressController>();
            DamageResolver resolver = attacker.GetComponent<DamageResolver>();
            DamageResult meleeResult = default;
            DamageResult rangedResult = default;

            yield return Execute(runner =>
            {
                meleeResult = resolver.Resolve(FatalRequest(attacker, melee, runner.Tick));
                rangedResult = resolver.Resolve(FatalRequest(attacker, ranged, runner.Tick));
            });

            Assert.That(meleeResult.IsApplied && meleeResult.IsFatal, Is.True);
            Assert.That(rangedResult.IsApplied && rangedResult.IsFatal, Is.True);
            Assert.That(progress.CurrentProgress, Is.EqualTo(25));

            yield return Execute(runner => resolver.Resolve(FatalRequest(attacker, melee, runner.Tick)));
            Assert.That(progress.CurrentProgress, Is.EqualTo(25));

            // An enemy player grants PvP progress only at definitive Defeat, never while Downed (GD 06).
            NetworkObject victim = SpawnAffiliatedPlayer(SecondTeamProfile, Vector3.left * 3f);
            DamageResult downed = default;
            yield return Execute(runner => downed = resolver.Resolve(FatalRequest(attacker, victim, runner.Tick)));
            Assert.That(downed.IsApplied, Is.True,
                $"A confirmed rival takes the hit (failure: {downed.FailureReason}).");
            Assert.That(PlayerDownedGate.IsDowned(victim.GetComponent<PlayerCharacter>()), Is.True);
            Assert.That(progress.CurrentProgress, Is.EqualTo(25));

            yield return Execute(runner => resolver.Resolve(FatalRequest(attacker, victim, runner.Tick)));
            Assert.That(victim.GetComponent<PlayerCharacter>().IsAlive, Is.False);
            Assert.That(progress.CurrentProgress, Is.EqualTo(55));
        }

        [UnityTest]
        public IEnumerator Containers_ResolveFirstOpenAndMixedProvenanceWithoutDuplication()
        {
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject player = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            PlayerExtractionProgressController progress = player.GetComponent<PlayerExtractionProgressController>();
            PlayerLootReceiver inventory = player.GetComponent<PlayerLootReceiver>();
            NetworkObject natural = SpawnContainer(new[] { new LootEntry(new LootId("RES_WITHERED_BONE"), 4) }, Vector3.right);
            NetworkLootContainer naturalContainer = natural.GetComponent<NetworkLootContainer>();
            NetworkLootContainerInteractable naturalInteractable = natural.GetComponent<NetworkLootContainerInteractable>();

            yield return Execute(runner =>
            {
                InteractionRequest open = new InteractionRequest(player.GetComponent<PlayerCharacter>().Id, naturalContainer.Id, runner.Tick);
                naturalInteractable.Interact(open);
                naturalInteractable.Interact(open);
            });
            Assert.That(progress.CurrentProgress, Is.EqualTo(5));

            NetworkObject empty = SpawnContainer(Array.Empty<LootEntry>(), Vector3.left);
            NetworkLootContainer emptyContainer = empty.GetComponent<NetworkLootContainer>();
            NetworkLootContainerInteractable emptyInteractable = empty.GetComponent<NetworkLootContainerInteractable>();
            yield return Execute(runner =>
            {
                EntityId playerId = player.GetComponent<PlayerCharacter>().Id;
                emptyInteractable.Interact(new InteractionRequest(playerId, emptyContainer.Id, runner.Tick));
                var deposit = new LootTransferRequest(playerId, emptyContainer.Id, new LootId("RES_WITHERED_BONE"), 2, runner.Tick);
                Assert.That(emptyContainer.ValidateReceive(deposit), Is.EqualTo(LootTransferFailureReason.None));
                CommitPlayerOrigin(emptyContainer, deposit);
                emptyInteractable.Interact(new InteractionRequest(playerId, emptyContainer.Id, runner.Tick));
            });
            Assert.That(progress.CurrentProgress, Is.EqualTo(5));

            LootFirstAcquisitionResult rejectedAcquisition = default;
            LootFirstAcquisitionResult firstAcquisition = default;
            LootFirstAcquisitionResult secondAcquisition = default;
            yield return Execute(runner =>
            {
                EntityId playerId = player.GetComponent<PlayerCharacter>().Id;
                var creditedDeposit = new LootTransferRequest(playerId, naturalContainer.Id, new LootId("RES_WITHERED_BONE"), 6, runner.Tick);
                Assert.That(naturalContainer.ValidateReceive(creditedDeposit), Is.EqualTo(LootTransferFailureReason.None));
                CommitPlayerOrigin(naturalContainer, creditedDeposit);

                var request = new LootTransferRequest(naturalContainer.Id, playerId, new LootId("RES_WITHERED_BONE"), 3, runner.Tick);
                LootTransferResult rejected = LootTransferTransaction.Execute(
                    naturalContainer, new RejectingReceiver(playerId), request, out rejectedAcquisition);
                Assert.That(rejected.Success, Is.False);
                Assert.That(naturalContainer.GetLootAmount(new LootId("RES_WITHERED_BONE")), Is.EqualTo(10));

                Assert.That(LootTransferTransaction.Execute(
                    naturalContainer, inventory, request, out firstAcquisition).Success, Is.True);
                var second = new LootTransferRequest(naturalContainer.Id, playerId, new LootId("RES_WITHERED_BONE"), 3, runner.Tick);
                Assert.That(LootTransferTransaction.Execute(
                    naturalContainer, inventory, second, out secondAcquisition).Success, Is.True);
            });

            Assert.That(rejectedAcquisition.EligibleAmount, Is.Zero);
            Assert.That(firstAcquisition.EligibleAmount, Is.EqualTo(3));
            Assert.That(secondAcquisition.EligibleAmount, Is.EqualTo(1));
            Assert.That(naturalContainer.GetLootAmount(new LootId("RES_WITHERED_BONE")), Is.EqualTo(4));
        }

        private static void CommitPlayerOrigin(
            NetworkLootContainer container,
            in LootTransferRequest request)
        {
            Assert.That(
                RaidLootOriginTransfer.TryCreatePlayer(
                    TestParticipantId,
                    request.RequestedAmount,
                    out RaidLootOriginTransfer transfer),
                Is.True);
            Assert.That(
                container.ValidateRaidLootOriginReceive(request, transfer),
                Is.EqualTo(LootTransferFailureReason.None));
            container.CommitRaidLootReceive(request, transfer);
        }

        private static RaidParticipantId CreateTestParticipantId()
        {
            RaidParticipantId.TryCreate(1, out RaidParticipantId participantId);
            return participantId;
        }

        [UnityTest]
        public IEnumerator Pickups_NaturalLootAndTreasureNeverContributeExpeditionProgress()
        {
            // GD 06 §6: picking up normal Loot or owning treasures never generates Expedition Progress.
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject player = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            PlayerCharacter character = player.GetComponent<PlayerCharacter>();
            PlayerLootReceiver inventory = player.GetComponent<PlayerLootReceiver>();
            PlayerExtractionProgressController progress = player.GetComponent<PlayerExtractionProgressController>();

            NetworkObject natural = SpawnPickup(new LootEntry(new LootId("RES_WITHERED_BONE"), 2), 2, Vector3.right);
            NetworkLootPickup naturalPickup = natural.GetComponent<NetworkLootPickup>();
            // A catalog value that used to be converted into progress must no longer be.
            Assert.That(naturalPickup.LootDefinition.ExtractionValuePerUnit, Is.Positive);
            yield return Execute(runner => naturalPickup.Interact(
                new InteractionRequest(character.Id, naturalPickup.Id, runner.Tick)));
            Assert.That(inventory.GetLootAmount(new LootId("RES_WITHERED_BONE")), Is.EqualTo(2));
            Assert.That(progress.CurrentProgress, Is.Zero);

            NetworkObject treasure = SpawnPickup(new LootEntry(new LootId("TRE_CHALICE"), 1), 1, Vector3.left);
            NetworkLootPickup treasurePickup = treasure.GetComponent<NetworkLootPickup>();
            Assert.That(treasurePickup.LootDefinition.Category, Is.EqualTo(LootCategory.Treasure));
            Assert.That(treasurePickup.LootDefinition.ExtractionValuePerUnit, Is.GreaterThanOrEqualTo(progress.Quota));
            yield return Execute(runner => treasurePickup.Interact(
                new InteractionRequest(character.Id, treasurePickup.Id, runner.Tick)));
            Assert.That(inventory.GetLootAmount(new LootId("TRE_CHALICE")), Is.EqualTo(1));
            Assert.That(progress.CurrentProgress, Is.Zero);
            Assert.That((bool)progress.AssignmentRequested, Is.False);
        }

        [UnityTest]
        public IEnumerator ContainerWithdrawal_ThroughTransferControllerNeverContributesExpeditionProgress()
        {
            // GD 06 §6: transferring Loot never generates Expedition Progress; the first open still does.
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject player = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero, _runner.LocalPlayer);
            EntityId playerId = player.GetComponent<PlayerCharacter>().Id;
            PlayerLootReceiver inventory = player.GetComponent<PlayerLootReceiver>();
            PlayerLootTransferNetworkController transfer = player.GetComponent<PlayerLootTransferNetworkController>();
            PlayerExtractionProgressController progress = player.GetComponent<PlayerExtractionProgressController>();
            NetworkObject natural = SpawnContainer(
                new[] { new LootEntry(new LootId("RES_WITHERED_BONE"), 4) }, new Vector3(0.5f, 0f, 0f));
            NetworkLootContainer container = natural.GetComponent<NetworkLootContainer>();
            NetworkLootContainerInteractable interactable = natural.GetComponent<NetworkLootContainerInteractable>();

            yield return Execute(runner => interactable.Interact(
                new InteractionRequest(playerId, container.Id, runner.Tick)));
            Assert.That(progress.CurrentProgress, Is.EqualTo(5));

            Assert.That(transfer.TryRequestTransfer(container.Id, inventory.Id, new LootId("RES_WITHERED_BONE"),
                LootTransferQuantityMode.FullStack), Is.True);
            int frames = 240;
            while ((transfer.HasRequestInFlight || !container.IsEmpty) && frames-- > 0)
            {
                yield return null;
            }

            Assert.That(container.IsEmpty, Is.True, "The withdrawal was not committed.");
            Assert.That(inventory.GetLootAmount(new LootId("RES_WITHERED_BONE")), Is.EqualTo(4));
            Assert.That(progress.CurrentProgress, Is.EqualTo(5));
        }

        [UnityTest]
        public IEnumerator Ritual_OwnerIsPredictiveCandidateAndCompletionPermanentlyEnablesOwnZone()
        {
            // The rival belongs to another team that has not reached its quota, so it holds no slot on this Sanctuary.
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject sanctuaryObject = SpawnRitualSanctuary(Vector3.zero, 0.05f);
            NetworkObject ownerObject = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            NetworkObject rivalObject = SpawnAffiliatedPlayer(SecondTeamProfile, Vector3.right);
            ExtractionSanctuary sanctuary = sanctuaryObject.GetComponent<ExtractionSanctuary>();
            ExtractionZone zone = sanctuaryObject.GetComponent<ExtractionZone>();
            PlayerExtractionProgressController ownerProgress =
                ownerObject.GetComponent<PlayerExtractionProgressController>();
            PlayerExtractionController ownerExtraction =
                ownerObject.GetComponent<PlayerExtractionController>();
            PlayerExtractionController rivalExtraction =
                rivalObject.GetComponent<PlayerExtractionController>();
            EntityId ownerId = ownerObject.GetComponent<PlayerCharacter>().Id;
            EntityId rivalId = rivalObject.GetComponent<PlayerCharacter>().Id;

            yield return Execute(runner => ownerProgress.TryApplyContribution(
                new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat,
                    new EntityId(8101),
                    long.MaxValue,
                    runner.Tick)));

            Assert.That(sanctuary.IsOwnedBy(ownerId), Is.True);
            Assert.That(zone.IsAvailable, Is.False);
            Assert.That(sanctuary.TryGetRitualProgress(out ExtractionRitualSnapshot notStarted), Is.True);
            Assert.That(notStarted.State, Is.EqualTo(ExtractionRitualState.NotStarted));
            Assert.That(notStarted.TotalSeconds, Is.EqualTo(0.05f));
            Assert.That(notStarted.RemainingSeconds, Is.EqualTo(0.05f));
            Assert.That(notStarted.Progress, Is.Zero);
            Assert.That(sanctuary.CanInteract(new InteractionRequest(ownerId, sanctuary.Id, _runner.Tick)), Is.True);
            Assert.That(sanctuary.CanInteract(new InteractionRequest(rivalId, sanctuary.Id, _runner.Tick)), Is.False);

            bool prematureExtraction = true;
            yield return Execute(_ => prematureExtraction = ownerExtraction.TryBeginExtraction(zone.Id));
            Assert.That(prematureExtraction, Is.False);

            InteractionResult result = default;
            yield return Execute(runner => result = sanctuary.Interact(
                new InteractionRequest(ownerId, sanctuary.Id, runner.Tick)));
            Assert.That(result.Success, Is.True);
            Assert.That(sanctuary.RitualState, Is.EqualTo(ExtractionRitualState.InProgress));
            Assert.That(sanctuary.TryGetRitualProgress(out ExtractionRitualSnapshot running), Is.True);
            Assert.That(running.TotalSeconds, Is.EqualTo(0.05f));

            float deadline = Time.realtimeSinceStartup + 2f;
            while (sanctuary.RitualState != ExtractionRitualState.Completed &&
                Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(sanctuary.RitualState, Is.EqualTo(ExtractionRitualState.Completed));
            Assert.That(zone.IsAvailable, Is.True);
            Assert.That(sanctuary.TryGetRitualProgress(out ExtractionRitualSnapshot completed), Is.True);
            Assert.That(completed.RemainingSeconds, Is.Zero);
            Assert.That(completed.Progress, Is.EqualTo(1f));
            Assert.That(sanctuary.CanUseExtraction(ownerId), Is.True);
            Assert.That(sanctuary.CanUseExtraction(rivalId), Is.False);

            yield return Execute(_ => { });
            Assert.That(ownerExtraction.State, Is.EqualTo(ExtractionState.InProgress));
            Assert.That(rivalExtraction.State, Is.EqualTo(ExtractionState.None));

            bool disabled = true;
            yield return Execute(_ => disabled = zone.TrySetAvailability(false));
            Assert.That(disabled, Is.False);
            Assert.That(zone.IsAvailable, Is.True);

            yield return null;
            yield return null;
            Assert.That(sanctuary.RitualState, Is.EqualTo(ExtractionRitualState.Completed));
            Assert.That(zone.IsAvailable, Is.True);
        }

        [UnityTest]
        public IEnumerator SharedSanctuary_EachTeamRunsItsOwnRitualAndCountdownWithoutBlockingTheOther()
        {
            // A single registered Sanctuary: both teams necessarily receive it (GD 10 section 8).
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject sanctuaryObject = SpawnRitualSanctuary(Vector3.zero, 0.05f);
            NetworkObject firstObject = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            NetworkObject secondObject = SpawnAffiliatedPlayer(SecondTeamProfile, new Vector3(0.2f, 0f, 0f));
            ExtractionSanctuary sanctuary = sanctuaryObject.GetComponent<ExtractionSanctuary>();
            ExtractionZone zone = sanctuaryObject.GetComponent<ExtractionZone>();
            PlayerExtractionController firstExtraction = firstObject.GetComponent<PlayerExtractionController>();
            PlayerExtractionController secondExtraction = secondObject.GetComponent<PlayerExtractionController>();
            EntityId firstId = firstObject.GetComponent<PlayerCharacter>().Id;
            EntityId secondId = secondObject.GetComponent<PlayerCharacter>().Id;
            PlayerExtractionProgressController firstProgress =
                firstObject.GetComponent<PlayerExtractionProgressController>();
            PlayerExtractionProgressController secondProgress =
                secondObject.GetComponent<PlayerExtractionProgressController>();

            yield return Execute(runner =>
            {
                Assert.That(firstProgress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(8201), long.MaxValue, runner.Tick)), Is.True);
                Assert.That(secondProgress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(8202), long.MaxValue, runner.Tick)), Is.True);
            });

            Assert.That(sanctuary.IsOwnedBy(firstId), Is.True);
            Assert.That(sanctuary.IsOwnedBy(secondId), Is.True, "Both teams are assigned to the same Sanctuary.");
            Assert.That(zone.IsAvailable, Is.False);

            // Team 1 runs its own ritual; team 2 is neither started nor blocked by it.
            InteractionResult firstResult = default;
            yield return Execute(runner => firstResult = sanctuary.Interact(
                new InteractionRequest(firstId, sanctuary.Id, runner.Tick)));
            Assert.That(firstResult.Success, Is.True);
            Assert.That(sanctuary.CanInteract(new InteractionRequest(secondId, sanctuary.Id, _runner.Tick)), Is.True,
                "The second team can start its own ritual while the first team's ritual runs.");

            float deadline = Time.realtimeSinceStartup + 2f;
            while (!sanctuary.CanUseExtraction(firstId) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(sanctuary.CanUseExtraction(firstId), Is.True);
            Assert.That(zone.IsAvailable, Is.True);
            Assert.That(sanctuary.CanUseExtraction(secondId), Is.False,
                "A team that has not completed its own ritual cannot extract because the other team did.");
            yield return Execute(_ => { });
            Assert.That(firstExtraction.State, Is.EqualTo(ExtractionState.InProgress));
            Assert.That(secondExtraction.State, Is.EqualTo(ExtractionState.None));

            // Team 2 completes its own ritual and starts its own countdown; team 1's keeps running.
            InteractionResult secondResult = default;
            yield return Execute(runner => secondResult = sanctuary.Interact(
                new InteractionRequest(secondId, sanctuary.Id, runner.Tick)));
            Assert.That(secondResult.Success, Is.True);
            Assert.That(secondProgress.TryGetTeamId(out RaidTeamId secondTeam), Is.True);
            Assert.That(sanctuary.TryGetRitualProgress(secondTeam, out ExtractionRitualSnapshot secondRitual), Is.True);
            Assert.That(secondRitual.State, Is.Not.EqualTo(ExtractionRitualState.Cancelled));

            deadline = Time.realtimeSinceStartup + 2f;
            while (!sanctuary.CanUseExtraction(secondId) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(sanctuary.CanUseExtraction(secondId), Is.True);
            Assert.That(sanctuary.CanUseExtraction(firstId), Is.True, "Team 1's completed ritual is unaffected.");
            yield return Execute(_ => { });
            Assert.That(secondExtraction.State, Is.EqualTo(ExtractionState.InProgress));
            Assert.That(firstExtraction.State, Is.EqualTo(ExtractionState.InProgress),
                "The second team's ritual and countdown must not cancel the first team's countdown.");
            Assert.That(zone.IsAvailable, Is.True);
        }

        [UnityTest]
        public IEnumerator SharedSanctuary_PublicAggregateReportsTheRunningRitualWithHighestProgressWhateverTheSlotOrder()
        {
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject sanctuaryObject = SpawnRitualSanctuary(Vector3.zero, 30f);
            NetworkObject firstObject = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            NetworkObject secondObject = SpawnAffiliatedPlayer(SecondTeamProfile, new Vector3(0.2f, 0f, 0f));
            ExtractionSanctuary sanctuary = sanctuaryObject.GetComponent<ExtractionSanctuary>();
            EntityId firstId = firstObject.GetComponent<PlayerCharacter>().Id;
            EntityId secondId = secondObject.GetComponent<PlayerCharacter>().Id;
            PlayerExtractionProgressController firstProgress =
                firstObject.GetComponent<PlayerExtractionProgressController>();
            PlayerExtractionProgressController secondProgress =
                secondObject.GetComponent<PlayerExtractionProgressController>();

            // The first team takes the lower slot; the second team takes the later one.
            yield return Execute(runner =>
            {
                Assert.That(firstProgress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(8301), long.MaxValue, runner.Tick)), Is.True);
                Assert.That(secondProgress.TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(8302), long.MaxValue, runner.Tick)), Is.True);
            });
            Assert.That(firstProgress.TryGetTeamId(out RaidTeamId firstTeam), Is.True);
            Assert.That(secondProgress.TryGetTeamId(out RaidTeamId secondTeam), Is.True);
            Assert.That(sanctuary.TryGetRitualProgress(out ExtractionRitualSnapshot idle), Is.True);
            Assert.That(idle.State, Is.EqualTo(ExtractionRitualState.NotStarted));

            // The later slot starts first, so it has the higher progress when the lower slot starts.
            InteractionResult secondResult = default;
            yield return Execute(runner => secondResult = sanctuary.Interact(
                new InteractionRequest(secondId, sanctuary.Id, runner.Tick)));
            Assert.That(secondResult.Success, Is.True);
            Assert.That(sanctuary.TryGetRitualProgress(out ExtractionRitualSnapshot onlySecondRunning), Is.True);
            Assert.That(onlySecondRunning.State, Is.EqualTo(ExtractionRitualState.InProgress),
                "A running ritual in a later slot lights the aggregate while the lower slot is idle.");

            float deadline = Time.realtimeSinceStartup + 0.3f;
            while (Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            InteractionResult firstResult = default;
            yield return Execute(runner => firstResult = sanctuary.Interact(
                new InteractionRequest(firstId, sanctuary.Id, runner.Tick)));
            Assert.That(firstResult.Success, Is.True);

            Assert.That(sanctuary.TryGetRitualProgress(firstTeam, out ExtractionRitualSnapshot first), Is.True);
            Assert.That(sanctuary.TryGetRitualProgress(secondTeam, out ExtractionRitualSnapshot second), Is.True);
            Assert.That(sanctuary.TryGetRitualProgress(out ExtractionRitualSnapshot aggregate), Is.True);
            Assert.That(first.State, Is.EqualTo(ExtractionRitualState.InProgress));
            Assert.That(second.State, Is.EqualTo(ExtractionRitualState.InProgress));
            Assert.That(second.Progress, Is.GreaterThan(first.Progress),
                "The team that started earlier has progressed further.");
            Assert.That(aggregate.Progress, Is.EqualTo(second.Progress),
                "The aggregate follows the running ritual with the highest progress, not the first slot.");
            Assert.That(aggregate.Progress, Is.GreaterThan(first.Progress));
        }

        [UnityTest]
        public IEnumerator Ritual_DefeatedOwnerCancelsTerminallyAndCannotRestart()
        {
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject sanctuaryObject = SpawnRitualSanctuary(Vector3.zero, 1f);
            NetworkObject ownerObject = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            ExtractionSanctuary sanctuary = sanctuaryObject.GetComponent<ExtractionSanctuary>();
            PlayerCharacter owner = ownerObject.GetComponent<PlayerCharacter>();
            PlayerExtractionProgressController progress =
                ownerObject.GetComponent<PlayerExtractionProgressController>();

            yield return Execute(runner => progress.TryApplyContribution(
                new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat,
                    new EntityId(8201),
                    long.MaxValue,
                    runner.Tick)));
            yield return Execute(runner => sanctuary.Interact(
                new InteractionRequest(owner.Id, sanctuary.Id, runner.Tick)));

            // A Downed initiator does not cancel the ritual; the definitive Defeat of every team
            // member does (GD 06). This team has a single member.
            yield return DefeatDefinitively(ownerObject, runner =>
            {
                DamageResult hit = owner.ApplyDamage(new DamageRequest(
                    new EntityId(8202),
                    owner.Id,
                    1000f,
                    DamageType.TrueDamage,
                    Vector2.zero,
                    owner.transform.position,
                    runner.Tick));
                if (PlayerDownedGate.IsDowned(owner))
                {
                    Assert.That(sanctuary.RitualState, Is.EqualTo(ExtractionRitualState.InProgress));
                }

                return hit;
            });

            int frames = 60;
            while (sanctuary.RitualState == ExtractionRitualState.InProgress && frames-- > 0)
            {
                yield return null;
            }

            Assert.That(sanctuary.RitualState, Is.EqualTo(ExtractionRitualState.Cancelled));
            Assert.That(sanctuaryObject.GetComponent<ExtractionZone>().IsAvailable, Is.False);
            Assert.That(sanctuary.TryGetRitualProgress(out ExtractionRitualSnapshot cancelled), Is.True);
            Assert.That(cancelled.RemainingSeconds, Is.EqualTo(1f));
            Assert.That(cancelled.Progress, Is.Zero);
            Assert.That(sanctuary.CanInteract(
                new InteractionRequest(owner.Id, sanctuary.Id, _runner.Tick)), Is.False);

            InteractionResult repeated = default;
            yield return Execute(runner => repeated = sanctuary.Interact(
                new InteractionRequest(owner.Id, sanctuary.Id, runner.Tick)));
            Assert.That(repeated.Success, Is.False);
            Assert.That(sanctuary.RitualState, Is.EqualTo(ExtractionRitualState.Cancelled));
        }

        [UnityTest]
        public IEnumerator DuoCountdown_DefeatedMemberKeepsNoResidualCountdownWhenItRestarts()
        {
            yield return ComposeTeamProgress(CreateDuoLaunch());
            NetworkObject sanctuaryObject = SpawnRitualSanctuary(Vector3.zero, 0.05f);
            NetworkObject survivorObject = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            NetworkObject defeatedObject = SpawnAffiliatedPlayer(SecondTeamProfile, new Vector3(0.2f, 0f, 0f));
            ExtractionSanctuary sanctuary = sanctuaryObject.GetComponent<ExtractionSanctuary>();
            PlayerExtractionController survivor = survivorObject.GetComponent<PlayerExtractionController>();
            PlayerExtractionController defeated = defeatedObject.GetComponent<PlayerExtractionController>();
            PlayerCharacter survivorCharacter = survivorObject.GetComponent<PlayerCharacter>();
            PlayerCharacter defeatedCharacter = defeatedObject.GetComponent<PlayerCharacter>();

            yield return Execute(runner => survivorObject.GetComponent<PlayerExtractionProgressController>()
                .TryApplyContribution(new ExtractionProgressContribution(
                    ExtractionProgressSourceType.Defeat, new EntityId(8301), long.MaxValue, runner.Tick)));
            InteractionResult started = default;
            yield return Execute(runner => started = sanctuary.Interact(
                new InteractionRequest(survivorCharacter.Id, sanctuary.Id, runner.Tick)));
            Assert.That(started.Success, Is.True);

            float deadline = Time.realtimeSinceStartup + 2f;
            while (defeated.State != ExtractionState.InProgress && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(survivor.State, Is.EqualTo(ExtractionState.InProgress));
            Assert.That(defeated.State, Is.EqualTo(ExtractionState.InProgress));

            yield return DefeatDefinitively(defeatedObject, runner => defeatedCharacter.ApplyDamage(new DamageRequest(
                new EntityId(8302),
                defeatedCharacter.Id,
                1000f,
                DamageType.TrueDamage,
                Vector2.zero,
                defeatedCharacter.transform.position,
                runner.Tick)));

            Assert.That(defeatedObject.GetComponent<RaidAvatarParticipantLink>()
                .TryResolveParticipant(out NetworkRaidParticipant participant), Is.True);
            deadline = Time.realtimeSinceStartup + 1f;
            while (participant.State == RaidParticipantState.Raiding && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(participant.State, Is.EqualTo(RaidParticipantState.Defeated));
            yield return Execute(_ => { });
            yield return Execute(_ => { });
            Assert.That(survivor.State, Is.EqualTo(ExtractionState.InProgress), "The survivor's countdown restarts.");
            Assert.That(defeated.State, Is.EqualTo(ExtractionState.None));
        }

        [UnityTest]
        public IEnumerator ExtractionPreparation_PersistentFailureLogsAtMostOncePerRetryInterval()
        {
            const float ObservedSeconds = 2.5f;
            LogAssert.ignoreFailingMessages = true;
            yield return ComposeTeamProgress(CreateTwoTeamLaunch());
            NetworkObject playerObject = SpawnAffiliatedPlayer(FirstTeamProfile, Vector3.zero);
            PlayerExtractionLootSaver saver = playerObject.GetComponent<PlayerExtractionLootSaver>();
            FieldInfo producerField = typeof(PlayerExtractionLootSaver).GetField(
                "_experienceProducer", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(producerField, Is.Not.Null);
            object producer = producerField.GetValue(saver);
            Assert.That(producer, Is.Not.Null);
            producerField.SetValue(saver, null);

            var errorTicks = new List<int>();
            void Capture(string condition, string stackTrace, UnityEngine.LogType type)
            {
                if (type == UnityEngine.LogType.Error && condition.Contains(nameof(PlayerExtractionLootSaver)))
                {
                    errorTicks.Add(_runner.Tick);
                }
            }

            Application.logMessageReceived += Capture;
            try
            {
                yield return Execute(_ => playerObject.GetComponent<PlayerExtractionController>().CompleteExtraction());
                float deadline = Time.realtimeSinceStartup + ObservedSeconds;
                while (Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                }
            }
            finally
            {
                Application.logMessageReceived -= Capture;
            }

            Assert.That(errorTicks.Count, Is.GreaterThanOrEqualTo(2), "The failure is reported and preparation is retried.");
            for (int i = 1; i < errorTicks.Count; i++)
            {
                Assert.That(errorTicks[i] - errorTicks[i - 1], Is.GreaterThanOrEqualTo(_runner.TickRate - 1),
                    $"One error per retry interval at most. Ticks: {string.Join(", ", errorTicks)}");
            }

            // Once the cause is gone, the pending extraction still advances through the same retry.
            producerField.SetValue(saver, producer);
            float recovery = Time.realtimeSinceStartup + 2f;
            while (saver.LocalSaveStatus == ExtractionLootSaveStatus.None && Time.realtimeSinceStartup < recovery)
            {
                yield return null;
            }

            Assert.That(saver.LocalSaveStatus, Is.Not.EqualTo(ExtractionLootSaveStatus.None));
        }

        [UnityTest]
        public IEnumerator Ritual_ExecutionOutsideARunnerReturnsTypedRejection()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SanctuaryPrefabPath);
            GameObject instance = UnityEngine.Object.Instantiate(prefab);
            try
            {
                ExtractionSanctuary sanctuary = instance.GetComponent<ExtractionSanctuary>();
                InteractionResult result = sanctuary.Interact(new InteractionRequest(
                    new EntityId(1),
                    new EntityId(2),
                    1));

                Assert.That(result.Success, Is.False);
                // Without a runner the sanctuary treats the caller as authoritative (ce0aae543) and the unassigned team is rejected.
                Assert.That(result.FailureReason, Is.EqualTo(InteractionFailureReason.TargetUnavailable));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(instance);
            }

            yield return null;
        }

        [UnityTest]
        public IEnumerator SanctuaryAndZoneCleanup_IsOrderIndependentAndRemovesColliderMappingLast()
        {
            yield return VerifyCleanupOrder(sanctuaryFirst: true, Vector3.left * 3f);
            yield return VerifyCleanupOrder(sanctuaryFirst: false, Vector3.right * 3f);
        }

        /// <summary>
        /// Advances simulation ticks while the team pool retries a pending assignment and fails if the
        /// assignment service or a Sanctuary logs a warning or error for any of those attempts.
        /// </summary>
        private IEnumerator AssertAssignmentRetriesAreSilent(int ticks)
        {
            var repeated = new List<string>();
            void Capture(string condition, string stackTrace, UnityEngine.LogType type)
            {
                if ((type == UnityEngine.LogType.Error || type == UnityEngine.LogType.Warning) &&
                    (condition.Contains(nameof(ExtractionSanctuaryAssignmentService)) ||
                     condition.Contains(nameof(ExtractionSanctuary))))
                {
                    repeated.Add(condition);
                }
            }

            Application.logMessageReceived += Capture;
            try
            {
                for (int i = 0; i < ticks; i++)
                {
                    yield return Execute(_ => { });
                }
            }
            finally
            {
                Application.logMessageReceived -= Capture;
            }

            Assert.That(repeated, Is.Empty, "Retried assignment attempts must not log again.");
        }

        private IEnumerator Execute(Action<NetworkRunner> action)
        {
            _driver.ClearException();
            _driver.PendingAction = action;
            int frames = 120;
            while (_driver.PendingAction != null && frames-- > 0)
            {
                yield return null;
            }

            Assert.That(_driver.PendingAction, Is.Null);
            Assert.That(_driver.LastException, Is.Null, _driver.LastException?.ToString());
        }

        private NetworkObject Spawn(string guid, Vector3 position, PlayerRef? inputAuthority = null)
        {
            NetworkObject prefab = Load(guid);
            NetworkObject spawned = _runner.Spawn(prefab, position, Quaternion.identity, inputAuthority: inputAuthority);
            Assert.That(spawned, Is.Not.Null);
            return spawned;
        }

        private NetworkObject SpawnContainer(IReadOnlyList<LootEntry> content, Vector3 position)
        {
            NetworkObject prefab = Load(ContainerGuid);
            bool initialized = false;
            NetworkObject spawned = _runner.Spawn(
                prefab, position, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (runner, instance) => initialized =
                    instance.GetComponent<NetworkLootContainer>().TrySetInitialContentOverride(runner, instance, content));
            Assert.That(initialized, Is.True);
            return spawned;
        }

        private NetworkObject SpawnPickup(LootEntry entry, int eligibleAmount, Vector3 position)
        {
            NetworkObject prefab = Load(PickupGuid);
            bool initialized = false;
            NetworkObject spawned = _runner.Spawn(
                prefab, position, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (runner, instance) => initialized =
                    instance.GetComponent<NetworkLootPickup>().TrySetSpawnContentOverride(
                        runner, instance, entry, true, eligibleAmount));
            Assert.That(initialized, Is.True);
            return spawned;
        }

        private NetworkObject SpawnSanctuary(Vector3 position)
        {
            string guid = AssetDatabase.AssetPathToGUID(SanctuaryPrefabPath);
            Assert.That(guid, Is.Not.Empty);
            return Spawn(guid, position);
        }

        private NetworkObject SpawnRitualSanctuary(Vector3 position, float durationSeconds)
        {
            string guid = AssetDatabase.AssetPathToGUID(SanctuaryPrefabPath);
            NetworkObject prefab = Load(guid);
            Assert.That(SanctuaryConfigField, Is.Not.Null);
            Assert.That(RitualDurationField, Is.Not.Null);
            ExtractionConfig source = (ExtractionConfig)SanctuaryConfigField.GetValue(
                prefab.GetComponent<ExtractionSanctuary>());
            ExtractionConfig config = UnityEngine.Object.Instantiate(source);
            RitualDurationField.SetValue(config, durationSeconds);
            _ritualTestConfigs.Add(config);

            bool configured = false;
            NetworkObject spawned = _runner.Spawn(
                prefab,
                position,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                {
                    SanctuaryConfigField.SetValue(instance.GetComponent<ExtractionSanctuary>(), config);
                    configured = true;
                });
            Assert.That(configured, Is.True);
            Assert.That(spawned, Is.Not.Null);
            return spawned;
        }

        private IEnumerator VerifyCleanupOrder(bool sanctuaryFirst, Vector3 position)
        {
            NetworkObject spawned = SpawnSanctuary(position);
            ExtractionSanctuary sanctuary = spawned.GetComponent<ExtractionSanctuary>();
            ExtractionZone zone = spawned.GetComponent<ExtractionZone>();
            Collider2D collider = spawned.GetComponent<Collider2D>();
            EntityRegistry registry = _runner.GetComponent<EntityRegistry>();
            EntityId id = sanctuary.Id;

            Assert.That(registry.TryGetEntityId(collider, out EntityId mapped), Is.True);
            Assert.That(mapped, Is.EqualTo(id));

            if (sanctuaryFirst)
            {
                sanctuary.Despawned(_runner, true);
                Assert.That(registry.TryGetInteractable(id, out _), Is.False);
                Assert.That(registry.TryGetExtractionSanctuary(id, out _), Is.False);
                Assert.That(registry.TryGetExtractionZone(id, out _), Is.True);
                Assert.That(registry.TryGetEntityId(collider, out _), Is.True);
                zone.Despawned(_runner, true);
            }
            else
            {
                zone.Despawned(_runner, true);
                Assert.That(registry.TryGetExtractionZone(id, out _), Is.False);
                Assert.That(registry.TryGetExtractionSanctuary(id, out _), Is.True);
                Assert.That(registry.TryGetInteractable(id, out _), Is.True);
                Assert.That(registry.TryGetEntityId(collider, out _), Is.True);
                sanctuary.Despawned(_runner, true);
            }

            Assert.That(registry.TryGetInteractable(id, out _), Is.False);
            Assert.That(registry.TryGetExtractionSanctuary(id, out _), Is.False);
            Assert.That(registry.TryGetExtractionZone(id, out _), Is.False);
            Assert.That(registry.TryGetEntityId(collider, out _), Is.False);
            yield return null;
        }

        private NetworkObject Load(string guid)
        {
            NetworkPrefabId id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            Assert.That(id.IsValid, Is.True);
            return _runner.Config.PrefabTable.Load(id, true);
        }

        private static DamageRequest FatalRequest(NetworkObject attacker, NetworkObject target, int tick)
        {
            return new DamageRequest(
                attacker.GetComponent<PlayerCharacter>().Id,
                target.GetComponent<ICharacter>().Id,
                1000f,
                DamageType.TrueDamage,
                Vector2.right,
                target.transform.position,
                tick);
        }

        private sealed class RejectingReceiver : ILootReceiver
        {
            public RejectingReceiver(EntityId id) => Id = id;
            public EntityId Id { get; }
            public LootTransferFailureReason ValidateReceive(in LootTransferRequest request) =>
                LootTransferFailureReason.InventoryFull;
            public void CommitReceive(in LootTransferRequest request) =>
                throw new InvalidOperationException("Rejected destination must not commit.");
        }
    }
}
#endif
