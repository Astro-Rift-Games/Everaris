#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode
{
    /// <summary>
    /// Two-team Raid roster for PvP targeting tests (TASK-324). Team 1: <see cref="Caster"/> and
    /// <see cref="Teammate"/>; team 2: <see cref="Rival"/>. Installs the runner's <see cref="NetworkSpawnManager"/>
    /// with that launch so <see cref="RaidInitialAffiliationSnapshot"/> resolves real initial affiliations.
    /// </summary>
    internal sealed class PvpTestRoster
    {
        public const int Caster = 0;
        public const int Rival = 1;
        public const int Teammate = 2;

        private readonly RaidLaunchContext _launch;
        private readonly RaidLaunchParticipant[] _roster;

        private PvpTestRoster(RaidLaunchContext launch, RaidLaunchParticipant[] roster)
        {
            _launch = launch;
            _roster = roster;
        }

        public static PvpTestRoster Install(NetworkRunner runner)
        {
            Assert.That(RaidCode.TryParse("324324", out var code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out var casterTeam), Is.True);
            Assert.That(RaidTeamId.TryCreate(2, out var rivalTeam), Is.True);
            var host = new ProfileId("task324-caster");
            var roster = new[]
            {
                new RaidLaunchParticipant(host, casterTeam),
                new RaidLaunchParticipant(new ProfileId("task324-rival"), rivalTeam),
                new RaidLaunchParticipant(new ProfileId("task324-teammate"), casterTeam)
            };
            Assert.That(RaidLaunchContext.TryCreate(code, host, roster, host, 1, out var launch), Is.True);
            var manager = runner.GetComponent<NetworkSpawnManager>() ?? runner.gameObject.AddComponent<NetworkSpawnManager>();
            Assert.That(manager.InitializeForRunner(runner, default, default, Array.Empty<NetworkPrefabRef>(),
                SessionStartupContext.FreshSession, launch), Is.True);
            return new PvpTestRoster(launch, roster);
        }

        public RaidParticipantId ParticipantId(int index)
        {
            Assert.That(RaidParticipantIdAssignment.TryResolve(_launch.ParticipantProfileIds,
                _roster[index].ProfileId, out var id), Is.True);
            return id;
        }

        /// <summary>Spawns the participant for <paramref name="index"/> and an avatar linked to it.</summary>
        public PlayerCharacter SpawnLinkedAvatar(NetworkRunner runner, NetworkObject participantPrefab,
            NetworkObject playerPrefab, int index, Vector3 position)
        {
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
            RaidParticipantId id = ParticipantId(index);
            var participant = runner.Spawn(participantPrefab, onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<NetworkRaidParticipant>().Initialize($"task324-{index}", id, attributes,
                        ExperienceCurve.InitialLevel, 0, "task324-test"))
                .GetComponent<NetworkRaidParticipant>();
            var avatar = runner.Spawn(playerPrefab, position, Quaternion.identity, inputAuthority: null,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            Physics2D.SyncTransforms();
            return avatar.GetComponent<PlayerCharacter>();
        }
    }
}
#endif
