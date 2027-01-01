#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Networking
{
    /// <summary>
    /// TASK-403 S2 and S3 on a real single-peer runner and the productive prefabs: what the replacement Host does with restored
    /// participants nobody rebound, and which one it takes for the departed Host after a chained migration.
    /// The restore itself and the Photon migration are not exercised here.
    /// </summary>
    public sealed class HostMigrationRosterSealPlayModeTests
    {
        private const string MatchControllerPrefabPath = "Assets/Prefabs/NetworkMatchController.prefab";
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string GenerationId = "task-403";
        private static readonly LootId Bone = new("RES_WITHERED_BONE");
        private static readonly ProfileId FirstHost = new("a-first-host");
        private static readonly ProfileId SecondHost = new("b-second-host");
        private static readonly ProfileId Survivor = new("c-survivor");

        private NetworkRunner _runner;
        private NetworkSpawnManager _manager;
        private NetworkMatchController _match;
        private RaidLaunchContext _launch;
        private ExtractionProgressSimulationDriver _driver;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            var holder = new GameObject(nameof(HostMigrationRosterSealPlayModeTests));
            _runner = holder.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            holder.AddComponent<EntityRegistry>();
            PlayModeRunnerComposition.AddTeamExtractionProgress(_runner);
            _driver = holder.AddComponent<ExtractionProgressSimulationDriver>();

            RaidCode.TryParse("123456", out RaidCode code);
            var participants = new List<RaidLaunchParticipant>();
            foreach (ProfileId profile in new[] { FirstHost, SecondHost, Survivor })
            {
                RaidTeamId.TryCreate(participants.Count + 1, out RaidTeamId team);
                participants.Add(new RaidLaunchParticipant(profile, team));
            }

            Assert.That(RaidLaunchContext.TryCreate(code, FirstHost, participants, Survivor, 1, out _launch), Is.True);
            _manager = holder.AddComponent<NetworkSpawnManager>();
            Assert.That(_manager.InitializeForRunner(_runner, default, default, Array.Empty<NetworkPrefabRef>(),
                SessionStartupContext.HostMigrationResume, _launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"task-403-seal-{Guid.NewGuid():N}",
                SceneManager = holder.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = holder.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());

            var prefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(MatchControllerPrefabPath);
            _match = _runner.Spawn(prefab).GetComponent<NetworkMatchController>();
            _match.InitializeRaidGeneration(GenerationId);
            Assert.That(_manager.MatchController, Is.SameAs(_match));
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner == null) yield break;
            if (_runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) UnityEngine.Object.DestroyImmediate(_runner.gameObject);
        }

        [UnityTest]
        public IEnumerator AbortedParticipantWithACorpse_LeavesItsLootInTheRoom()
        {
            Restored gone = Spawn(SecondHost);
            yield return null;
            yield return Execute(() =>
            {
                Grant(gone.Avatar, Bone, 3);
                Assert.That(gone.Avatar.GetComponent<PlayerCorpseGenerationController>()
                    .TryConvertInventoryToCorpseLoot(_runner.Tick), Is.True);
                Assert.That(gone.Participant.TryAbortForClosure(), Is.True);
            });

            yield return Execute(() => SealUnrecovered(gone));
            yield return null;

            Assert.That(gone.Participant == null || !gone.Participant.Object, Is.True, "The participation is closed.");
            Assert.That(gone.Avatar != null && gone.Avatar.IsValid, Is.True, "The lootable corpse stays in the room.");
            Assert.That(gone.Avatar.GetComponent<NetworkLootContainer>().GetLootAmount(Bone), Is.EqualTo(3));
            Assert.That(gone.Avatar.InputAuthority, Is.EqualTo(PlayerRef.None));
        }

        [UnityTest]
        public IEnumerator AbortedParticipantWithoutACorpse_LeavesNoBodyBehind()
        {
            Restored gone = Spawn(SecondHost);
            yield return null;
            yield return Execute(() => Assert.That(gone.Participant.TryAbortForClosure(), Is.True));

            yield return Execute(() => SealUnrecovered(gone));
            yield return null;

            Assert.That(gone.Avatar == null || !gone.Avatar.IsValid, Is.True);
        }

        [UnityTest]
        public IEnumerator RaidingParticipantPastTheWindow_IsClosedWithItsInventoryAndTheOthersKeepTheirs()
        {
            Restored late = Spawn(SecondHost);
            Restored present = Spawn(Survivor);
            yield return null;
            yield return Execute(() =>
            {
                Grant(late.Avatar, Bone, 3);
                Grant(present.Avatar, Bone, 2);
                Invoke("InitializeHostMigrationRoster", Roster(late, present));
                ((ICollection<ProfileId>)Profiles("_hostMigrationUnresolvedProfiles")).Remove(Survivor);
                Invoke("FinalizeUnrecoveredHostMigrationProfiles");
            });
            yield return null;

            Assert.That(late.Participant == null || !late.Participant.Object, Is.True, "The participation is closed.");
            Assert.That(late.Avatar == null || !late.Avatar.IsValid, Is.True, "Its inventory leaves with the avatar.");
            Assert.That(UnityEngine.Object.FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None), Is.Empty);
            Assert.That(present.Participant.State, Is.EqualTo(RaidParticipantState.Raiding));
            Assert.That(present.Avatar.GetComponent<PlayerLootReceiver>().GetLootAmount(Bone), Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator ChainedMigration_DoesNotWaitForTheIntermediateHostAndRecordsTheNewOne()
        {
            Assert.That(RaidParticipantIdAssignment.TryResolve(_launch.ParticipantProfileIds, SecondHost, out RaidParticipantId second), Is.True);
            Assert.That(RaidParticipantIdAssignment.TryResolve(_launch.ParticipantProfileIds, Survivor, out RaidParticipantId survivor), Is.True);
            Restored intermediate = Spawn(SecondHost);
            Restored local = Spawn(Survivor);
            yield return null;

            yield return Execute(() =>
            {
                _match.SetOperationalHost(second);
                Invoke("InitializeHostMigrationRoster", Roster(intermediate, local));
            });

            Assert.That(Profiles("_hostMigrationEligibleProfiles"), Is.EquivalentTo(new[] { Survivor }));
            Assert.That(Profiles("_hostMigrationUnresolvedProfiles"), Is.EquivalentTo(new[] { SecondHost, Survivor }));
            Assert.That(_match.OperationalHostParticipantId, Is.EqualTo(survivor), "The next migration must know this Host.");
        }

        [UnityTest]
        public IEnumerator ChainedMigrationBeforeTheSeal_TreatsBothHostsAsDeparted()
        {
            Assert.That(RaidParticipantIdAssignment.TryResolve(_launch.ParticipantProfileIds, SecondHost, out RaidParticipantId second), Is.True);
            Restored first = Spawn(FirstHost);
            Restored intermediate = Spawn(SecondHost);
            Restored local = Spawn(Survivor);
            yield return null;

            yield return Execute(() =>
            {
                _match.SetOperationalHost(second);
                Invoke("InitializeHostMigrationRoster", Roster(first, intermediate, local));
            });

            Assert.That(Profiles("_hostMigrationEligibleProfiles"), Is.EquivalentTo(new[] { Survivor }));
        }

        /// <summary>
        /// A corpse whose participant already left (an Abandon, or an earlier seal) is in the next snapshot with a link to an object
        /// that is not: it must not fail the restore for everybody, and it stays lootable.
        /// </summary>
        [UnityTest]
        public IEnumerator NextMigration_RestoresAnOrphanCorpse_ThatASurvivorCanLoot()
        {
            Restored gone = Spawn(SecondHost);
            Restored survivor = Spawn(Survivor);
            yield return null;
            yield return Execute(() =>
            {
                Grant(gone.Avatar, Bone, 3);
                Assert.That(gone.Avatar.GetComponent<PlayerCorpseGenerationController>()
                    .TryConvertInventoryToCorpseLoot(_runner.Tick), Is.True);
                Assert.That(gone.Participant.TryAbortForClosure(), Is.True);
                SealUnrecovered(gone);
            });
            yield return null;

            yield return Execute(() =>
            {
                ApplyRestoreFixups(gone.Avatar, survivor.Avatar, survivor.Participant.Object, _match.Object);
                Invoke("InitializeHostMigrationRoster", Roster(survivor));
            });

            Assert.That(gone.Avatar.GetComponent<RaidAvatarParticipantLink>().ParticipantId.IsValid, Is.False, "The stale link is dropped.");
            Assert.That(survivor.Avatar.GetComponent<RaidAvatarParticipantLink>().ParticipantId, Is.EqualTo(survivor.Participant.Object.Id));
            var corpse = gone.Avatar.GetComponent<NetworkLootContainer>();
            var looter = survivor.Avatar.GetComponent<PlayerLootReceiver>();
            yield return Execute(() => Assert.That(LootTransferTransaction.Execute(corpse, looter,
                new LootTransferRequest(corpse.Id, looter.Id, Bone, 3, _runner.Tick)).Success, Is.True));
            Assert.That(looter.GetLootAmount(Bone), Is.EqualTo(3));
            Assert.That(corpse.GetLootAmount(Bone), Is.Zero);
        }

        [UnityTest]
        public IEnumerator Restore_StillRejectsALivingAvatarWithoutItsParticipant()
        {
            Restored broken = Spawn(SecondHost);
            yield return null;

            yield return Execute(() => Assert.Throws<InvalidOperationException>(() => ApplyRestoreFixups(broken.Avatar)));
        }

        // ---- helpers ------------------------------------------------------------------------------------------------------

        private sealed class Restored
        {
            public ProfileId Profile;
            public NetworkRaidParticipant Participant;
            public NetworkObject Avatar;
        }

        private Restored Spawn(ProfileId profile)
        {
            Assert.That(RaidParticipantIdAssignment.TryResolve(_launch.ParticipantProfileIds, profile, out RaidParticipantId id), Is.True);
            NetworkObject participant = _runner.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize(profile.Value, id,
                    ProgressionBalanceDefaults.InitialCharacterAttributeState, ExperienceCurve.InitialLevel, 0, GenerationId));
            NetworkObject avatar = _runner.Spawn(Load(PlayerGuid), new Vector3(id.Value * 3f, 0f), Quaternion.identity,
                onBeforeSpawned: (_, instance) => instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant));
            var restored = new Restored
            {
                Profile = profile,
                Participant = participant.GetComponent<NetworkRaidParticipant>(),
                Avatar = avatar
            };
            Assert.That(restored.Participant.TrySetCurrentAvatar(avatar), Is.True);
            return restored;
        }

        private void SealUnrecovered(params Restored[] restored)
        {
            Invoke("InitializeHostMigrationRoster", Roster(restored));
            Invoke("FinalizeUnrecoveredHostMigrationProfiles");
        }

        /// <summary>Runs the production fixups over objects that stand for the restored snapshot, each under its own previous id.</summary>
        private void ApplyRestoreFixups(params NetworkObject[] snapshot)
        {
            const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
            var restorer = _runner.gameObject.AddComponent<HostMigrationSnapshotRestorer>();
            var restored = (Dictionary<NetworkId, NetworkObject>)typeof(HostMigrationSnapshotRestorer)
                .GetField("_restoredDynamicObjects", members).GetValue(restorer);
            foreach (NetworkObject entry in snapshot) restored.Add(entry.Id, entry);
            try
            {
                typeof(HostMigrationSnapshotRestorer).GetMethod("ApplyEntityIdFixups", members).Invoke(restorer, null);
            }
            catch (TargetInvocationException exception)
            {
                throw exception.InnerException;
            }
        }

        private static Dictionary<ProfileId, NetworkObject> Roster(params Restored[] restored)
        {
            var roster = new Dictionary<ProfileId, NetworkObject>();
            foreach (Restored entry in restored) roster.Add(entry.Profile, entry.Participant.Object);
            return roster;
        }

        private void Grant(NetworkObject avatar, LootId lootId, int amount)
        {
            var receiver = avatar.GetComponent<PlayerLootReceiver>();
            var request = new LootTransferRequest(new EntityId(int.MaxValue), receiver.Id, lootId, amount, _runner.Tick);
            RaidLootOriginTransfer origins = RaidLootOriginTransfer.Dungeon(amount);
            Assert.That(receiver.ValidateRaidLootOriginReceive(request, origins), Is.EqualTo(LootTransferFailureReason.None));
            receiver.CommitRaidLootReceive(request, origins);
        }

        private NetworkObject Load(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private IEnumerable<ProfileId> Profiles(string field) =>
            (IEnumerable<ProfileId>)typeof(NetworkSpawnManager)
                .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_manager);

        private void Invoke(string method, params object[] arguments)
        {
            try
            {
                typeof(NetworkSpawnManager).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_manager, arguments);
            }
            catch (TargetInvocationException exception)
            {
                throw exception.InnerException;
            }
        }

        private IEnumerator Execute(Action action)
        {
            _driver.ClearException();
            _driver.PendingAction = _ => action();
            float deadline = Time.realtimeSinceStartup + 8f;
            while (_driver.PendingAction != null && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(_driver.PendingAction, Is.Null, "No simulation tick executed the test action.");
            Assert.That(_driver.LastException, Is.Null, _driver.LastException?.ToString());
        }
    }
}
#endif
