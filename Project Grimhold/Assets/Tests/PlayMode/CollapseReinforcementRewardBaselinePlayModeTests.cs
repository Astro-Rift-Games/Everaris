#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using Fusion;
using NUnit.Framework;
using Spawning;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Progression
{
    /// <summary>
    /// TASK-376 T1 (S3, S5; D1 and D4) characterization on a real single-peer runner: the defeat rewards of an enemy with
    /// <see cref="EnemyPopulationOrigin.Reinforcement"/> are exactly those of an equivalent <see cref="EnemyPopulationOrigin.Bootstrap"/>
    /// enemy (kill experience, assist experience and Expedition Progress), a defeat is rewarded once, and the origin survives a
    /// state copy. D1 (Game Design, 2026-12-11) restricts no reward: these tests pin the current behavior so it cannot change
    /// unnoticed. Instability and spawn-time loot are in <c>CollapseReinforcementSpawnBaselinePlayModeTests</c>.
    ///
    /// Limits: the Host Migration cases are state-copy tests (<c>CopyStateFrom</c>), not a real multi-process migration. The mission
    /// progress leg (<c>PlayerMissionContributionLedger</c> to the local profile store) is an RPC to the Input Authority and holds
    /// no observable state here; only the registered mission source is pinned.
    /// </summary>
    public sealed class CollapseReinforcementRewardBaselinePlayModeTests
    {
        private const string PlayerPrefabGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantPrefabGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";

        // Green Slime prefab values (kill XP 10, assist 5 for Bootstrap; 25% rounded for Reinforcement -> 3 / 1).
        private const long SlimeKillExperience = 10;
        private const long SlimeAssistExperience = 5;
        private const long ReinforcementSlimeKillExperience = 3;
        private const long ReinforcementSlimeAssistExperience = 1;
        private const int SlimeDefeatProgress = 10;
        private const string FirstProfile = "first-profile";
        private const string SecondProfile = "second-profile";

        private NetworkRunner _runner;
        private EnemyFatalDamageSimulationDriver _damageDriver;
        private ExtractionProgressSimulationDriver _tickDriver;
        private PlayModeTeamExtractionProgress _teamProgress;
        private RaidTeamId _team;
        private NetworkObject _firstPlayer;
        private NetworkObject _secondPlayer;
        private NetworkRaidParticipant _firstParticipant;
        private NetworkRaidParticipant _secondParticipant;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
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
                Object.DestroyImmediate(_runner.gameObject);
            }
        }

        // ---- A2: defeat rewards do not depend on the origin ------------------------------------------------

        [UnityTest]
        public IEnumerator DefeatRewards_OfAReinforcementGrantQuarterXp_AndFullProgress()
        {
            yield return StartRunnerAndSpawnParticipants();
            NetworkObject encounterEnemy = SpawnSlime(Vector3.up * 3f, EnemyPopulationOrigin.Bootstrap);
            NetworkObject reinforcement = SpawnSlime(Vector3.up * 6f, EnemyPopulationOrigin.Reinforcement);
            Assert.That(encounterEnemy.GetComponent<EnemyCharacter>().PopulationOrigin, Is.EqualTo(EnemyPopulationOrigin.Bootstrap));
            Assert.That(reinforcement.GetComponent<EnemyCharacter>().PopulationOrigin, Is.EqualTo(EnemyPopulationOrigin.Reinforcement));

            RewardState beforeEncounter = Capture();
            yield return KillWithOneAssist(encounterEnemy);
            RewardState afterEncounter = Capture();
            yield return KillWithOneAssist(reinforcement);
            RewardState afterReinforcement = Capture();

            AssertRewardedOnce(beforeEncounter, afterEncounter, SlimeKillExperience, SlimeAssistExperience, "encounter (Bootstrap) enemy");
            AssertRewardedOnce(afterEncounter, afterReinforcement, ReinforcementSlimeKillExperience, ReinforcementSlimeAssistExperience, "Reinforcement enemy");
            Assert.That((bool)reinforcement.GetComponent<KillExperienceSource>().IsGranted, Is.True);
            Assert.That((bool)reinforcement.GetComponent<KillExperienceSource>().IsAssistResolutionCompleted, Is.True);
        }

        [UnityTest]
        public IEnumerator DefeatRewards_OfAReinforcementSpawnedWithoutLoot_StillGrantQuarterXpAndFullProgress()
        {
            yield return StartRunnerAndSpawnParticipants();
            NetworkObject collapseReinforcement =
                SpawnSlime(Vector3.up * 3f, EnemyPopulationOrigin.Reinforcement, emptyLoot: true);
            Assert.That((bool)collapseReinforcement.GetComponent<EnemyCharacter>().EnemyLootDisabled, Is.True,
                "Precondition: empty loot override.");

            RewardState before = Capture();
            yield return KillWithOneAssist(collapseReinforcement);

            AssertRewardedOnce(before, Capture(), ReinforcementSlimeKillExperience, ReinforcementSlimeAssistExperience, "Reinforcement enemy spawned without loot");
            Assert.That(collapseReinforcement.GetComponent<EnemyCharacter>().CorpseLootContainerId.IsValid, Is.False,
                "Collapse reinforcement without loot must not spawn a corpse container.");
        }

        [UnityTest]
        public IEnumerator MissionProgressSource_OfAReinforcementEqualsThatOfAnEncounterEnemy()
        {
            // Only the registered source is observable here (see the class remarks). DamageResolver has no origin check on it.
            yield return StartRunnerAndSpawnParticipants();
            NetworkObject encounterEnemy = SpawnSlime(Vector3.up * 3f, EnemyPopulationOrigin.Bootstrap);
            NetworkObject reinforcement = SpawnSlime(Vector3.up * 6f, EnemyPopulationOrigin.Reinforcement);
            EntityRegistry registry = _runner.GetComponent<EntityRegistry>();

            Assert.That(registry.TryGetMissionProgressDefeatSource(
                new EntityId(unchecked((int)encounterEnemy.Id.Raw)), out IMissionProgressDefeatSource encounterSource), Is.True);
            Assert.That(registry.TryGetMissionProgressDefeatSource(
                new EntityId(unchecked((int)reinforcement.Id.Raw)), out IMissionProgressDefeatSource reinforcementSource), Is.True);

            Assert.That(reinforcementSource.TargetId, Is.EqualTo(encounterSource.TargetId));
            Assert.That(reinforcementSource.ZoneId, Is.EqualTo(encounterSource.ZoneId));
            Assert.That(reinforcementSource.DefeatProgressAmount, Is.EqualTo(encounterSource.DefeatProgressAmount));
            Assert.That(reinforcementSource.DefeatProgressAmount, Is.GreaterThan(0));
        }

        // ---- A4: one defeat is rewarded once (S5, D4) -------------------------------------------------------

        [UnityTest]
        public IEnumerator FatalHitsAfterTheDefeat_OfAReinforcement_DoNotRewardAgain()
        {
            yield return StartRunnerAndSpawnParticipants();
            NetworkObject reinforcement = SpawnSlime(Vector3.up * 3f, EnemyPopulationOrigin.Reinforcement);
            yield return KillWithOneAssist(reinforcement);
            RewardState afterDefeat = Capture();
            Assert.That(reinforcement.GetComponent<EnemyCharacter>().IsAlive, Is.False);

            yield return ResolveDamage(reinforcement, _secondPlayer, 1000f);
            Assert.That(_damageDriver.LastResult.IsApplied, Is.False, "A defeated enemy takes no further damage.");
            yield return ResolveDamage(reinforcement, _firstPlayer, 1000f);
            Assert.That(_damageDriver.LastResult.IsApplied, Is.False);

            AssertSameState(afterDefeat, Capture());
            Assert.That((bool)reinforcement.GetComponent<KillExperienceSource>().IsGranted, Is.True);
        }

        [UnityTest]
        public IEnumerator TwoFatalHitsInTheSameTick_OnAReinforcement_RewardOnlyTheFirst()
        {
            yield return StartRunnerAndSpawnParticipants();
            NetworkObject reinforcement = SpawnSlime(Vector3.up * 3f, EnemyPopulationOrigin.Reinforcement);
            DamageResolver resolver = reinforcement.GetComponent<DamageResolver>();
            EntityId targetId = reinforcement.GetComponent<EnemyCharacter>().Id;
            RewardState before = Capture();
            DamageResult first = default;
            DamageResult second = default;

            yield return InTick(runner =>
            {
                first = resolver.Resolve(FatalRequest(_firstPlayer, targetId, reinforcement, runner.Tick));
                second = resolver.Resolve(FatalRequest(_secondPlayer, targetId, reinforcement, runner.Tick));
            });

            Assert.That(first.IsApplied && first.IsFatal, Is.True);
            Assert.That(second.IsApplied, Is.False, "The second hit of the tick finds the enemy already defeated.");
            RewardState after = Capture();
            Assert.That(after.FirstKillExperience - before.FirstKillExperience, Is.EqualTo(ReinforcementSlimeKillExperience));
            Assert.That(after.SecondKillExperience - before.SecondKillExperience, Is.Zero);
            Assert.That(after.FirstPveKills - before.FirstPveKills, Is.EqualTo(1));
            Assert.That(after.PoolProgress - before.PoolProgress, Is.EqualTo(SlimeDefeatProgress));
            Assert.That(after.AppliedContributions - before.AppliedContributions, Is.EqualTo(1));
        }

        // ---- A5: the origin survives a state copy (Host Migration restore, state-copy level) ----------------

        [UnityTest]
        public IEnumerator RestoreSpawn_KeepsTheReinforcementOriginAndRegistersItInThePopulationTracker()
        {
            yield return StartRunnerAndSpawnParticipants();
            PvePopulationTracker tracker = _runner.GetComponent<NetworkSpawnManager>().PopulationTracker;
            const int sourceThreatCost = 2;
            NetworkObject source = SpawnSlime(Vector3.up * 3f, EnemyPopulationOrigin.Reinforcement, threatCost: sourceThreatCost);
            EnemyCharacter sourceCharacter = source.GetComponent<EnemyCharacter>();
            int reinforcementsBefore = tracker.GetActivePopulationByOrigin(EnemyPopulationOrigin.Reinforcement);
            int reinforcementThreatBefore = tracker.GetActiveThreatByOrigin(EnemyPopulationOrigin.Reinforcement);
            int bootstrapBefore = tracker.GetActivePopulationByOrigin(EnemyPopulationOrigin.Bootstrap);
            Assert.That(reinforcementsBefore, Is.EqualTo(1), "Precondition: the source registered as a Reinforcement.");

            // HostMigrationSnapshotRestorer copies the state in onBeforeSpawned, before Spawned(); the origin is never reassigned.
            NetworkObject restored = _runner.Spawn(
                LoadPrefab(GreenSlimePrefabGuid),
                Vector3.up * 6f,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) => instance.GetComponent<EnemyCharacter>().CopyStateFrom(sourceCharacter));

            EnemyCharacter restoredCharacter = restored.GetComponent<EnemyCharacter>();
            Assert.That(restoredCharacter.PopulationOrigin, Is.EqualTo(EnemyPopulationOrigin.Reinforcement));
            Assert.That(restoredCharacter.ThreatCost, Is.EqualTo(sourceThreatCost));
            Assert.That(tracker.GetActivePopulationByOrigin(EnemyPopulationOrigin.Reinforcement), Is.EqualTo(reinforcementsBefore + 1),
                "Spawned() registers the restored enemy with the copied origin.");
            Assert.That(tracker.GetActiveThreatByOrigin(EnemyPopulationOrigin.Reinforcement),
                Is.EqualTo(reinforcementThreatBefore + sourceThreatCost));
            Assert.That(tracker.GetActivePopulationByOrigin(EnemyPopulationOrigin.Bootstrap), Is.EqualTo(bootstrapBefore));
        }

        [UnityTest]
        public IEnumerator StateCopyOfADefeatedReinforcement_KeepsOriginAndDeath_AndIsNotRewardedAgain()
        {
            yield return StartRunnerAndSpawnParticipants();
            NetworkObject defeated = SpawnSlime(Vector3.up * 3f, EnemyPopulationOrigin.Reinforcement);
            yield return KillWithOneAssist(defeated);
            RewardState afterDefeat = Capture();

            // A fresh enemy receives the whole state of the defeated one, as the restorer copies every behaviour of the object.
            NetworkObject restored = SpawnSlime(Vector3.up * 6f, EnemyPopulationOrigin.Bootstrap);
            restored.GetComponent<EnemyCharacter>().CopyStateFrom(defeated.GetComponent<EnemyCharacter>());
            restored.GetComponent<KillExperienceSource>().CopyStateFrom(defeated.GetComponent<KillExperienceSource>());
            restored.GetComponent<CombatContributionTracker>().CopyStateFrom(defeated.GetComponent<CombatContributionTracker>());

            Assert.That(restored.GetComponent<EnemyCharacter>().PopulationOrigin, Is.EqualTo(EnemyPopulationOrigin.Reinforcement));
            Assert.That(restored.GetComponent<EnemyCharacter>().IsAlive, Is.False, "The copied Health keeps it defeated.");
            Assert.That((bool)restored.GetComponent<KillExperienceSource>().IsGranted, Is.True);
            Assert.That((bool)restored.GetComponent<KillExperienceSource>().IsAssistResolutionCompleted, Is.True);

            yield return ResolveDamage(restored, _secondPlayer, 1000f);

            Assert.That(_damageDriver.LastResult.IsApplied, Is.False);
            AssertSameState(afterDefeat, Capture());
        }

        // ---- Assertions ---------------------------------------------------------------------------------------

        /// <summary>Killer +kill XP and +1 kill, assister +assist XP and +1 assist, team pool +10.</summary>
        private static void AssertRewardedOnce(
            RewardState before,
            RewardState after,
            long expectedKillXp,
            long expectedAssistXp,
            string enemy)
        {
            Assert.That(after.FirstKillExperience - before.FirstKillExperience, Is.EqualTo(expectedKillXp), $"{enemy}: killer kill XP");
            Assert.That(after.FirstAssistExperience - before.FirstAssistExperience, Is.Zero, $"{enemy}: killer assist XP");
            Assert.That(after.FirstPveKills - before.FirstPveKills, Is.EqualTo(1), $"{enemy}: killer kill count");
            Assert.That(after.SecondKillExperience - before.SecondKillExperience, Is.Zero, $"{enemy}: assister kill XP");
            Assert.That(after.SecondAssistExperience - before.SecondAssistExperience, Is.EqualTo(expectedAssistXp), $"{enemy}: assister assist XP");
            Assert.That(after.SecondPveAssists - before.SecondPveAssists, Is.EqualTo(1), $"{enemy}: assister assist count");
            Assert.That(after.PoolProgress - before.PoolProgress, Is.EqualTo(SlimeDefeatProgress), $"{enemy}: Expedition Progress");
            Assert.That(after.AppliedContributions - before.AppliedContributions, Is.EqualTo(1), $"{enemy}: progress contributions");
        }

        private static void AssertSameState(RewardState expected, RewardState actual)
        {
            Assert.That(actual.FirstKillExperience, Is.EqualTo(expected.FirstKillExperience));
            Assert.That(actual.FirstAssistExperience, Is.EqualTo(expected.FirstAssistExperience));
            Assert.That(actual.FirstPveKills, Is.EqualTo(expected.FirstPveKills));
            Assert.That(actual.SecondKillExperience, Is.EqualTo(expected.SecondKillExperience));
            Assert.That(actual.SecondAssistExperience, Is.EqualTo(expected.SecondAssistExperience));
            Assert.That(actual.SecondPveAssists, Is.EqualTo(expected.SecondPveAssists));
            Assert.That(actual.PoolProgress, Is.EqualTo(expected.PoolProgress));
            Assert.That(actual.AppliedContributions, Is.EqualTo(expected.AppliedContributions));
        }

        // ---- Fixture ------------------------------------------------------------------------------------------

        private readonly struct RewardState
        {
            public RewardState(
                ExpeditionExperienceSnapshot first,
                int firstPveKills,
                ExpeditionExperienceSnapshot second,
                int secondPveAssists,
                int poolProgress,
                int appliedContributions)
            {
                FirstKillExperience = first.KillExperience;
                FirstAssistExperience = first.AssistExperience;
                FirstPveKills = firstPveKills;
                SecondKillExperience = second.KillExperience;
                SecondAssistExperience = second.AssistExperience;
                SecondPveAssists = secondPveAssists;
                PoolProgress = poolProgress;
                AppliedContributions = appliedContributions;
            }

            public long FirstKillExperience { get; }
            public long FirstAssistExperience { get; }
            public int FirstPveKills { get; }
            public long SecondKillExperience { get; }
            public long SecondAssistExperience { get; }
            public int SecondPveAssists { get; }
            public int PoolProgress { get; }
            public int AppliedContributions { get; }
        }

        private RewardState Capture()
        {
            PlayerExpeditionExperienceLedger first = _firstParticipant.GetComponent<PlayerExpeditionExperienceLedger>();
            PlayerExpeditionExperienceLedger second = _secondParticipant.GetComponent<PlayerExpeditionExperienceLedger>();
            Assert.That(_teamProgress.TryGetProgress(_team, out int poolProgress, out _), Is.True);
            return new RewardState(
                first.Snapshot,
                first.PveKillCount,
                second.Snapshot,
                second.PveAssistCount,
                poolProgress,
                _teamProgress.AppliedContributionCount);
        }

        /// <summary>The second player contributes without killing; the first player lands the fatal hit.</summary>
        private IEnumerator KillWithOneAssist(NetworkObject enemy)
        {
            yield return ResolveDamage(enemy, _secondPlayer, 1f);
            Assert.That(_damageDriver.LastResult.IsApplied && !_damageDriver.LastResult.IsFatal, Is.True, "The contribution hit is not fatal.");
            yield return ResolveDamage(enemy, _firstPlayer, 1000f);
            Assert.That(_damageDriver.LastResult.IsApplied && _damageDriver.LastResult.IsFatal, Is.True, "The killing hit is fatal.");
        }

        private IEnumerator StartRunnerAndSpawnParticipants()
        {
            var runnerObject = new GameObject("CollapseReinforcementRewardBaselineRunner");
            _runner = runnerObject.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            runnerObject.AddComponent<EntityRegistry>();
            _teamProgress = PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            // Both avatars are the Duo of Team 1 in the frozen launch roster.
            Assert.That(RaidTeamId.TryCreate(1, out _team), Is.True);
            // Kill and assist sources resolve participants from the runner's tracked roster.
            Assert.That(runnerObject.AddComponent<NetworkSpawnManager>().InitializeForRunner(_runner,
                default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, CreateDuoLaunch(_team)), Is.True);
            _damageDriver = runnerObject.AddComponent<EnemyFatalDamageSimulationDriver>();
            _tickDriver = runnerObject.AddComponent<ExtractionProgressSimulationDriver>();

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-376-rewards-{Guid.NewGuid():N}",
                SceneManager = runnerObject.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = runnerObject.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted)
            {
                yield return null;
            }

            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            (_firstParticipant, _firstPlayer) = SpawnParticipantAndAvatar(FirstProfile, Vector3.left, 1);
            (_secondParticipant, _secondPlayer) = SpawnParticipantAndAvatar(SecondProfile, Vector3.right, 2);
            yield return null;
        }

        private static RaidLaunchContext CreateDuoLaunch(RaidTeamId team)
        {
            var first = new ProfileId(FirstProfile);
            var roster = new[]
            {
                new RaidLaunchParticipant(first, team),
                new RaidLaunchParticipant(new ProfileId(SecondProfile), team)
            };
            Assert.That(RaidCode.TryParse("123456", out RaidCode code), Is.True);
            Assert.That(RaidLaunchContext.TryCreate(code, first, roster, first, 1, out RaidLaunchContext launch), Is.True);
            return launch;
        }

        private (NetworkRaidParticipant participant, NetworkObject avatar) SpawnParticipantAndAvatar(
            string profileId,
            Vector3 position,
            int participantId)
        {
            PlayerRef fakePlayer = PlayerRef.FromEncoded(participantId);
            NetworkObject participantObject = _runner.Spawn(
                LoadPrefab(ParticipantPrefabGuid),
                position,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize(
                        profileId,
                        CreateParticipantId(participantId),
                        ProgressionBalanceDefaults.InitialCharacterAttributeState,
                        ExperienceCurve.InitialLevel,
                        0,
                        "task-376-generation"));
            NetworkRaidParticipant participant = participantObject.GetComponent<NetworkRaidParticipant>();
            _runner.GetComponent<NetworkSpawnManager>().Test_RegisterParticipant(fakePlayer, participantObject);

            NetworkObject avatar = _runner.Spawn(
                LoadPrefab(PlayerPrefabGuid),
                position,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participantObject));
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            return (participant, avatar);
        }

        private static RaidParticipantId CreateParticipantId(int value)
        {
            Assert.That(RaidParticipantId.TryCreate(value, out RaidParticipantId participantId), Is.True);
            return participantId;
        }

        /// <summary>
        /// Spawns a Green Slime with the origin and threat cost the production spawn path stamps in onBeforeSpawned. Loot is the
        /// prefab's own, or the empty override of <c>disableLoot</c> (a Collapse spawn).
        /// </summary>
        private NetworkObject SpawnSlime(
            Vector3 position,
            EnemyPopulationOrigin origin,
            int threatCost = 1,
            bool emptyLoot = false)
        {
            NetworkObject enemy = _runner.Spawn(
                LoadPrefab(GreenSlimePrefabGuid),
                position,
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, instance) =>
                {
                    var character = instance.GetComponent<EnemyCharacter>();
                    character.PopulationOrigin = origin;
                    character.ThreatCost = threatCost;
                    if (emptyLoot)
                    {
                        character.EnemyLootDisabled = true;
                    }
                });
            Assert.That(enemy, Is.Not.Null);
            return enemy;
        }

        private static DamageRequest FatalRequest(NetworkObject attacker, EntityId targetId, NetworkObject target, int tick) =>
            new DamageRequest(
                attacker.GetComponent<PlayerCharacter>().Id,
                targetId,
                1000f,
                DamageType.TrueDamage,
                Vector2.down,
                target.transform.position,
                tick);

        private IEnumerator ResolveDamage(NetworkObject target, NetworkObject attacker, float amount)
        {
            int tick = _runner.Tick;
            _damageDriver.Target = target.GetComponent<EnemyCharacter>();
            _damageDriver.Resolver = target.GetComponent<DamageResolver>();
            _damageDriver.AttackerId = attacker.GetComponent<PlayerCharacter>().Id;
            _damageDriver.DamageAmount = amount;
            _damageDriver.IsRequested = true;
            while (_damageDriver.IsRequested && _runner.Tick < tick + 20)
            {
                yield return null;
            }

            Assert.That(_damageDriver.IsRequested, Is.False, "Damage request did not execute.");
        }

        private IEnumerator InTick(Action<NetworkRunner> action)
        {
            _tickDriver.ClearException();
            _tickDriver.PendingAction = action;
            int frames = 120;
            while (_tickDriver.PendingAction != null && frames-- > 0)
            {
                yield return null;
            }

            Assert.That(_tickDriver.PendingAction, Is.Null, "The action did not run in a simulation tick.");
            Assert.That(_tickDriver.LastException, Is.Null, _tickDriver.LastException?.ToString());
        }

        private NetworkObject LoadPrefab(string guid)
        {
            NetworkPrefabId prefabId = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            Assert.That(prefabId.IsValid, Is.True, guid);
            NetworkObject prefab = _runner.Config.PrefabTable.Load(prefabId, true);
            Assert.That(prefab, Is.Not.Null, guid);
            return prefab;
        }
    }
}
#endif
