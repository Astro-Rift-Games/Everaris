#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Provisional team grouping for the Town Raid preparation panel: Town parties while the roster
    /// is mutable, the State Authority team ordinals once the cohort is frozen.
    /// </summary>
    public sealed class TownRaidPreparationTeamRulesTests
    {
        private static readonly ProfileId A = new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        private static readonly ProfileId B = new("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        private static readonly ProfileId C = new("cccccccccccccccccccccccccccccccc");
        private static readonly ProfileId D = new("dddddddddddddddddddddddddddddddd");

        [Test]
        public void NullOrEmptyRoster_ProducesNoTeams()
        {
            Assert.That(TownRaidPreparationTeamRules.Group(null), Is.Empty);
            Assert.That(TownRaidPreparationTeamRules.Group(new List<TownRaidPreparationPresentation.Member>()), Is.Empty);
        }

        [Test]
        public void Mutable_MembersWithoutTownParty_AreIndependentSoloTeams()
        {
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Mutable(A, local: true),
                Mutable(B),
                Mutable(C)
            });

            Assert.That(teams.Count, Is.EqualTo(3));
            foreach (TownRaidPreparationTeam team in teams)
            {
                Assert.That(team.Kind, Is.EqualTo(TownRaidPreparationTeamKind.Solo));
                Assert.That(team.Members.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void Mutable_MembersSharingATownParty_FormOneDuoTeam()
        {
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Mutable(A, local: true),
                Mutable(B, partyId: 7, partySize: 2),
                Mutable(C, partyId: 7, partySize: 2)
            });

            Assert.That(teams.Count, Is.EqualTo(2));
            Assert.That(teams[1].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Duo));
            Assert.That(teams[1].Members.Count, Is.EqualTo(2));
            Assert.That(teams[1].Members[0].ProfileId, Is.EqualTo(B));
            Assert.That(teams[1].Members[1].ProfileId, Is.EqualTo(C));
        }

        [Test]
        public void LocalTeamIsFirst_OthersFollowRosterFirstAppearanceOrder()
        {
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Mutable(A),
                Mutable(B, local: true, partyId: 5, partySize: 2),
                Mutable(C, partyId: 9, partySize: 2),
                Mutable(D, partyId: 5, partySize: 2)
            });

            Assert.That(teams.Count, Is.EqualTo(3));
            Assert.That(teams[0].ContainsLocal, Is.True);
            Assert.That(teams[0].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Duo));
            Assert.That(teams[0].Members[0].ProfileId, Is.EqualTo(B));
            Assert.That(teams[0].Members[1].ProfileId, Is.EqualTo(D));
            Assert.That(teams[1].Members[0].ProfileId, Is.EqualTo(A));
            Assert.That(teams[2].Members[0].ProfileId, Is.EqualTo(C));
            Assert.That(teams[1].ContainsLocal, Is.False);
            Assert.That(teams[2].ContainsLocal, Is.False);
        }

        [Test]
        public void Mutable_DuoWhosePartnerIsNotInThisPreparation_StaysADuoWithOneMember()
        {
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Mutable(A, local: true),
                Mutable(B, partyId: 9, partySize: 2)
            });

            Assert.That(teams.Count, Is.EqualTo(2));
            Assert.That(teams[1].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Duo));
            Assert.That(teams[1].Members.Count, Is.EqualTo(1));
        }

        [Test]
        public void Mutable_SoloTownParty_IsSolo()
        {
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Mutable(A, local: true, partyId: 3, partySize: 1)
            });

            Assert.That(teams.Count, Is.EqualTo(1));
            Assert.That(teams[0].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Solo));
        }

        [Test]
        public void ReadyCounts_AndAllReadyFlag_ArePerTeam()
        {
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Mutable(A, local: true, partyId: 4, partySize: 2, ready: true),
                Mutable(B, partyId: 4, partySize: 2, ready: false),
                Mutable(C, ready: true),
                Mutable(D, ready: false)
            });

            Assert.That(teams.Count, Is.EqualTo(3));
            Assert.That(teams[0].ReadyCount, Is.EqualTo(1));
            Assert.That(teams[0].AllReady, Is.False);
            Assert.That(teams[1].ReadyCount, Is.EqualTo(1));
            Assert.That(teams[1].AllReady, Is.True);
            Assert.That(teams[2].ReadyCount, Is.Zero);
            Assert.That(teams[2].AllReady, Is.False);
        }

        [Test]
        public void Frozen_GroupsByTeamOrdinal_NotByTownParty()
        {
            // The frozen cohort is authoritative: the ordinals win even if the Town parties changed after freeze.
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Frozen(A, teamOrdinal: 1, local: true, partyId: 0, partySize: 0),
                Frozen(B, teamOrdinal: 2, partyId: 3, partySize: 2),
                Frozen(C, teamOrdinal: 1, partyId: 3, partySize: 2),
                Frozen(D, teamOrdinal: 2, partyId: 0, partySize: 0)
            });

            Assert.That(teams.Count, Is.EqualTo(2));
            Assert.That(teams[0].ContainsLocal, Is.True);
            Assert.That(teams[0].Members[0].ProfileId, Is.EqualTo(A));
            Assert.That(teams[0].Members[1].ProfileId, Is.EqualTo(C));
            Assert.That(teams[0].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Duo));
            Assert.That(teams[1].Members[0].ProfileId, Is.EqualTo(B));
            Assert.That(teams[1].Members[1].ProfileId, Is.EqualTo(D));
        }

        [Test]
        public void Frozen_TwoMembersOfOneOrdinalWithoutTownParty_AreADuo()
        {
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Frozen(A, teamOrdinal: 1, local: true),
                Frozen(B, teamOrdinal: 1)
            });

            Assert.That(teams.Count, Is.EqualTo(1));
            Assert.That(teams[0].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Duo));
        }

        [Test]
        public void Frozen_OneMemberTeamIsSoloEvenWhenItsTownPartyHasTwoMembers()
        {
            // The Town Duo split before the freeze (the partner left or never joined): the fixed team is a Solo.
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Frozen(A, teamOrdinal: 1, local: true, partyId: 3, partySize: 2),
                Frozen(B, teamOrdinal: 2, partyId: 0, partySize: 0)
            });

            Assert.That(teams.Count, Is.EqualTo(2));
            Assert.That(teams[0].Members.Count, Is.EqualTo(1));
            Assert.That(teams[0].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Solo));
            Assert.That(teams[1].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Solo));
        }

        [Test]
        public void Frozen_MemberWithoutCapturedOrdinalInAFrozenRoster_IsSoloEvenWithATwoMemberTownParty()
        {
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Frozen(A, teamOrdinal: 1, local: true),
                Frozen(B, teamOrdinal: 0, partyId: 5, partySize: 2)
            });

            Assert.That(teams[1].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Solo));
        }

        [Test]
        public void Frozen_MemberWithoutCapturedOrdinal_IsItsOwnSoloTeam()
        {
            IReadOnlyList<TownRaidPreparationTeam> teams = TownRaidPreparationTeamRules.Group(new[]
            {
                Frozen(A, teamOrdinal: 1, local: true),
                Frozen(B, teamOrdinal: 0),
                Frozen(C, teamOrdinal: 0)
            });

            Assert.That(teams.Count, Is.EqualTo(3));
            Assert.That(teams[1].Members.Count, Is.EqualTo(1));
            Assert.That(teams[2].Members.Count, Is.EqualTo(1));
        }

        [Test]
        public void TryCreate_ProjectsTeamsFromTheTownPartyResolver_WhileWaiting()
        {
            TownRaidPreparationSnapshot snapshot = WaitingSnapshot(A, B, C);
            var parties = new Dictionary<ProfileId, (int id, int size)>
            {
                [B] = (11, 2),
                [C] = (11, 2)
            };

            bool Resolve(ProfileId profileId, out int partyId, out int partySize)
            {
                bool found = parties.TryGetValue(profileId, out (int id, int size) party);
                partyId = found ? party.id : 0;
                partySize = found ? party.size : 0;
                return found;
            }

            Assert.That(TownRaidPreparationPresentation.TryCreate(
                snapshot, B, null, null, Resolve, default, out TownRaidPreparationPresentation presentation), Is.True);

            Assert.That(presentation.Teams.Count, Is.EqualTo(2));
            Assert.That(presentation.Teams[0].ContainsLocal, Is.True);
            Assert.That(presentation.Teams[0].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Duo));
            Assert.That(presentation.Teams[0].Members.Count, Is.EqualTo(2));
            Assert.That(presentation.Teams[1].Members[0].ProfileId, Is.EqualTo(A));
        }

        [Test]
        public void TryCreate_WithoutResolver_TreatsEveryMemberAsSolo()
        {
            TownRaidPreparationSnapshot snapshot = WaitingSnapshot(A, B);

            Assert.That(TownRaidPreparationPresentation.TryCreate(snapshot, A, out TownRaidPreparationPresentation presentation), Is.True);

            Assert.That(presentation.Teams.Count, Is.EqualTo(2));
            Assert.That(presentation.Teams[0].Members[0].ProfileId, Is.EqualTo(A));
        }

        [Test]
        public void TryCreate_FrozenSnapshot_GroupsBySnapshotTeamOrdinals()
        {
            RaidCode.TryParse("100001", out RaidCode code);
            var snapshot = new TownRaidPreparationSnapshot(
                code,
                A,
                TownRaidPreparationState.Launching,
                new[]
                {
                    new TownRaidPreparationMember(A, true, launchRevision: 1, teamOrdinal: 1),
                    new TownRaidPreparationMember(B, true, launchRevision: 1, teamOrdinal: 2),
                    new TownRaidPreparationMember(C, true, launchRevision: 1, teamOrdinal: 1)
                },
                snapshotRevision: 3,
                launchRevision: 1,
                frozenMemberCount: 3);

            Assert.That(TownRaidPreparationPresentation.TryCreate(snapshot, C, out TownRaidPreparationPresentation presentation), Is.True);

            Assert.That(presentation.Teams.Count, Is.EqualTo(2));
            Assert.That(presentation.Teams[0].ContainsLocal, Is.True);
            Assert.That(presentation.Teams[0].Members.Count, Is.EqualTo(2));
            Assert.That(presentation.Teams[0].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Duo));
            Assert.That(presentation.Teams[1].Members[0].ProfileId, Is.EqualTo(B));
        }

        private static TownRaidPreparationPresentation.Member Mutable(
            ProfileId profileId, bool local = false, int partyId = 0, int partySize = 0, bool ready = false) =>
            new(profileId, local, profileId.Value, false, ready, null, false,
                teamOrdinal: 0, partyId: partyId, partySize: partySize);

        private static TownRaidPreparationPresentation.Member Frozen(
            ProfileId profileId, int teamOrdinal, bool local = false, int partyId = 0, int partySize = 0) =>
            new(profileId, local, profileId.Value, false, true, null, false,
                teamOrdinal: teamOrdinal, partyId: partyId, partySize: partySize);

        private static TownRaidPreparationSnapshot WaitingSnapshot(ProfileId host, params ProfileId[] others)
        {
            RaidCode.TryParse("100001", out RaidCode code);
            var members = new List<TownRaidPreparationMember> { new(host, false) };
            foreach (ProfileId other in others) members.Add(new TownRaidPreparationMember(other, false));
            return new TownRaidPreparationSnapshot(code, host, TownRaidPreparationState.Waiting, members, 1);
        }
    }
}
#endif
