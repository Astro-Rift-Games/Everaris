#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>Shared Waiting-state presentation builders for the panel rule tests.</summary>
    internal static class TownRaidPreparationFixtures
    {
        public static ProfileId P(int index) => new("profile-" + index);

        /// <summary>
        /// Waiting (or Launching) roster whose Host is member 0. <paramref name="party"/> maps a member index to
        /// its Town party (id, size); members it does not map stand alone.
        /// </summary>
        public static TownRaidPreparationPresentation Build(
            int count,
            int local,
            Func<int, bool> ready,
            Func<int, (int partyId, int size)> party = null,
            TownRaidPreparationPresentation.WeaponReadiness weapon = TownRaidPreparationPresentation.WeaponReadiness.Ready,
            TownRaidPreparationState state = TownRaidPreparationState.Waiting,
            bool friendlyFire = false,
            Func<int, bool> acknowledged = null,
            Func<int, int> teamOrdinal = null)
        {
            RaidCode.TryParse("482913", out RaidCode code);
            var members = new TownRaidPreparationMember[count];
            for (int index = 0; index < count; index++)
            {
                members[index] = new TownRaidPreparationMember(P(index), ready(index));
            }

            bool launching = state == TownRaidPreparationState.Launching;
            if (launching)
            {
                for (int index = 0; index < count; index++)
                {
                    members[index] = members[index].WithLaunchRevision(1)
                        .WithTeamOrdinal(teamOrdinal != null ? teamOrdinal(index) : index + 1)
                        .WithLaunchAcknowledged(acknowledged != null && acknowledged(index));
                }
            }

            var snapshot = new TownRaidPreparationSnapshot(
                code, P(0), state, members, 1, launching ? 1 : 0, launching ? count : 0, friendlyFire);

            bool Name(ProfileId id, out string name)
            {
                name = "Member " + id.Value.Substring("profile-".Length);
                return true;
            }

            bool Party(ProfileId id, out int partyId, out int size)
            {
                partyId = 0;
                size = 0;
                if (party == null) return false;
                (int id, int size) entry = party(int.Parse(id.Value.Substring("profile-".Length)));
                partyId = entry.id;
                size = entry.size;
                return partyId > 0;
            }

            Assert.That(TownRaidPreparationPresentation.TryCreate(
                snapshot, P(local), Name, null, Party, weapon, out TownRaidPreparationPresentation presentation), Is.True);
            return presentation;
        }
    }

    /// <summary>Header, ready row and team box texts of the Waiting-state preparation panel.</summary>
    public sealed class TownRaidPreparationPanelRulesTests
    {
        private static readonly Func<int, bool> None = _ => false;
        private static readonly Func<int, bool> All = _ => true;

        [Test]
        public void Subtitle_NamesTheRaidCapacity()
        {
            Assert.That(TownRaidPreparationPanelRules.Subtitle(16),
                Is.EqualTo("Preparación en el Pueblo · Expedición de hasta 16 participantes"));
        }

        [TestCase(true, "Sos el Host: vos iniciás")]
        [TestCase(false, "Solo el Host puede iniciar")]
        public void HostCaption_SaysWhoStartsTheExpedition(bool localIsHost, string expected)
        {
            Assert.That(TownRaidPreparationPanelRules.HostCaption(localIsHost), Is.EqualTo(expected));
        }

        [TestCase("482913", "482 913")]
        [TestCase("100002", "100 002")]
        [TestCase("12345", "12345")]
        [TestCase("", "")]
        [TestCase(null, "")]
        public void FormatCode_SplitsASixDigitCodeInTwoGroupsForReading(string code, string expected)
        {
            Assert.That(TownRaidPreparationPanelRules.FormatCode(code), Is.EqualTo(expected));
        }

        [Test]
        public void HostName_IsTheHostMembersDisplayName()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(3, 2, None);

            Assert.That(TownRaidPreparationPanelRules.HostName(presentation), Is.EqualTo("Member 0"));
        }

        [Test]
        public void ReadySummary_CountsReadyMembersOutOfTheRoster()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(16, 0, i => i < 10);

            Assert.That(TownRaidPreparationPanelRules.ReadyCount(presentation), Is.EqualTo(10));
            Assert.That(TownRaidPreparationPanelRules.ReadySummary(10, 16), Is.EqualTo("10 de 16 listos"));
            Assert.That(TownRaidPreparationPanelRules.CapacityText(16), Is.EqualTo("16 / 16"));
            Assert.That(TownRaidPreparationPanelRules.CapacityText(4), Is.EqualTo("4 / 16"));
        }

        [Test]
        public void ReadySegments_OneSegmentPerMemberWithTheLocalTeamFirst()
        {
            // Local is member 3, a Duo with member 5; members 1 and 2 are ready, the rest are not.
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(
                6, 3,
                i => i == 1 || i == 2 || i == 5,
                i => i == 3 || i == 5 ? (7, 2) : (0, 0));

            bool[] segments = TownRaidPreparationPanelRules.ReadySegments(presentation);

            // Order: local team (3, 5), then roster order (0, 1, 2, 4).
            Assert.That(segments, Is.EqualTo(new[] { false, true, false, true, true, false }));
        }

        [TestCase(1, 1, "Listo", TownRaidPreparationTone.Ready)]
        [TestCase(1, 0, "Preparando", TownRaidPreparationTone.Pending)]
        [TestCase(2, 2, "Listos", TownRaidPreparationTone.Ready)]
        [TestCase(2, 1, "1 de 2", TownRaidPreparationTone.Pending)]
        [TestCase(2, 0, "Preparando", TownRaidPreparationTone.Pending)]
        public void TeamState_SummarisesReadinessOfTheTeamBox(int size, int ready, string text, TownRaidPreparationTone tone)
        {
            // Member 0 is the local Host; the team under test is made of the next members.
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(
                1 + size, 0,
                i => i >= 1 && i - 1 < ready,
                i => size == 2 && i >= 1 ? (9, 2) : (0, 0));
            TownRaidPreparationTeam team = presentation.Teams[1];

            Assert.That(team.Members.Count, Is.EqualTo(size));
            Assert.That(TownRaidPreparationPanelRules.TeamStateText(team), Is.EqualTo(text));
            Assert.That(TownRaidPreparationPanelRules.TeamStateTone(team), Is.EqualTo(tone));
        }

        [Test]
        public void TeamState_DuoWhosePartnerDidNotJoinCountsOnlyTheMembersInThePreparation()
        {
            // Only one member of the Duo joined this preparation: the box stays labelled Dúo, but its header state
            // counts the members that are present, so a ready lone member reads "Listo", not "1 de 2".
            TownRaidPreparationPresentation ready = TownRaidPreparationFixtures.Build(
                2, 0, i => i == 1, i => i == 1 ? (9, 2) : (0, 0));
            TownRaidPreparationPresentation notReady = TownRaidPreparationFixtures.Build(
                2, 0, _ => false, i => i == 1 ? (9, 2) : (0, 0));

            Assert.That(ready.Teams[1].Kind, Is.EqualTo(TownRaidPreparationTeamKind.Duo));
            Assert.That(ready.Teams[1].Members.Count, Is.EqualTo(1));
            Assert.That(TownRaidPreparationPanelRules.TeamKindLabel(ready.Teams[1].Kind), Is.EqualTo("Dúo"));
            Assert.That(TownRaidPreparationPanelRules.TeamStateText(ready.Teams[1]), Is.EqualTo("Listo"));
            Assert.That(TownRaidPreparationPanelRules.TeamStateTone(ready.Teams[1]), Is.EqualTo(TownRaidPreparationTone.Ready));
            Assert.That(TownRaidPreparationPanelRules.TeamStateText(notReady.Teams[1]), Is.EqualTo("Preparando"));
            Assert.That(TownRaidPreparationPanelRules.TeamStateTone(notReady.Teams[1]), Is.EqualTo(TownRaidPreparationTone.Pending));
        }

        [Test]
        public void TeamState_DuoWithBothMembersPresentShowsOneOfTwoWhenOnlyOneIsReady()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(
                3, 0, i => i == 1, i => i >= 1 ? (9, 2) : (0, 0));

            Assert.That(presentation.Teams[1].Members.Count, Is.EqualTo(2));
            Assert.That(TownRaidPreparationPanelRules.TeamStateText(presentation.Teams[1]), Is.EqualTo("1 de 2"));
        }

        [Test]
        public void FrozenTeam_OfOneMemberReadsSoloEvenIfItsTownPartyHadTwo()
        {
            // Launching: the State Authority fixed one team per member; member 1's Town Duo no longer matters.
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(
                2, 1, _ => true, i => i == 1 ? (9, 2) : (0, 0), state: TownRaidPreparationState.Launching);

            Assert.That(TownRaidPreparationPanelRules.LocalTeamKindLabel(presentation), Is.EqualTo("Solo"));
            Assert.That(TownRaidPreparationPanelRules.TeamStateText(presentation.Teams[0]), Is.EqualTo("Listo"));
            Assert.That(TownRaidPreparationPanelRules.OtherTeamsSummary(presentation), Is.EqualTo("1 equipo · 1 solo"));
        }

        // Escape (the input-driven close) must never close the panel while the launch locks it, and the press is still
        // consumed so the pause menu does not open behind a panel that says there is nothing to do.
        [TestCase(false, false, TownRaidPreparationInputClose.NotHandled)]
        [TestCase(false, true, TownRaidPreparationInputClose.NotHandled)]
        [TestCase(true, false, TownRaidPreparationInputClose.Close)]
        [TestCase(true, true, TownRaidPreparationInputClose.Blocked)]
        public void InputClose_ClosesAnOpenPanelExceptWhileTheLaunchLocksIt(
            bool panelOpen, bool launchLocked, TownRaidPreparationInputClose expected)
        {
            Assert.That(TownRaidPreparationPanelRules.ResolveInputClose(panelOpen, launchLocked), Is.EqualTo(expected));
        }

        [TestCase(TownRaidPreparationTeamKind.Solo, "Solo")]
        [TestCase(TownRaidPreparationTeamKind.Duo, "Dúo")]
        public void TeamKindLabel_UsesTheSpanishTeamNames(TownRaidPreparationTeamKind kind, string expected)
        {
            Assert.That(TownRaidPreparationPanelRules.TeamKindLabel(kind), Is.EqualTo(expected));
        }

        [Test]
        public void OtherTeamsSummary_CountsTeamsWithoutTheLocalOne()
        {
            // Local Duo (0, 1), then 5 Duos (2..11) and 4 Solos (12..15).
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(
                16, 0, All, i => i < 12 ? (1 + i / 2, 2) : (0, 0));

            Assert.That(TownRaidPreparationPanelRules.OtherTeamsSummary(presentation),
                Is.EqualTo("9 equipos · 5 dúos, 4 solos"));
        }

        [Test]
        public void OtherTeamsSummary_OmitsAKindThatDoesNotOccurAndSingularisesOne()
        {
            Assert.That(TownRaidPreparationPanelRules.OtherTeamsSummary(
                TownRaidPreparationFixtures.Build(4, 0, All)), Is.EqualTo("3 equipos · 3 solos"));
            Assert.That(TownRaidPreparationPanelRules.OtherTeamsSummary(
                TownRaidPreparationFixtures.Build(2, 0, All)), Is.EqualTo("1 equipo · 1 solo"));
            Assert.That(TownRaidPreparationPanelRules.OtherTeamsSummary(
                TownRaidPreparationFixtures.Build(3, 0, All, i => i >= 1 ? (4, 2) : (0, 0))),
                Is.EqualTo("1 equipo · 1 dúo"));
        }

        [Test]
        public void OtherTeamsSummary_WithoutOtherTeamsSaysSo()
        {
            Assert.That(TownRaidPreparationPanelRules.OtherTeamsSummary(
                TownRaidPreparationFixtures.Build(1, 0, All)), Is.EqualTo("Sin otros equipos"));
        }

        [Test]
        public void LocalTeamKind_IsSoloOrDuoFromTheLocalTeam()
        {
            TownRaidPreparationPresentation solo = TownRaidPreparationFixtures.Build(3, 1, All);
            TownRaidPreparationPresentation duo = TownRaidPreparationFixtures.Build(
                3, 1, All, i => i <= 1 ? (3, 2) : (0, 0));

            Assert.That(TownRaidPreparationPanelRules.LocalTeamKindLabel(solo), Is.EqualTo("Solo"));
            Assert.That(TownRaidPreparationPanelRules.LocalTeamKindLabel(duo), Is.EqualTo("Dúo"));
        }

        [Test]
        public void MemberStateText_MarksTheLocalMemberAndColoursByReadiness()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(2, 1, i => i == 0);
            TownRaidPreparationPresentation.Member remote = presentation.Members[0];
            TownRaidPreparationPresentation.Member local = presentation.Members[1];

            Assert.That(TownRaidPreparationPanelRules.MemberStateText(remote), Is.EqualTo("Listo"));
            Assert.That(TownRaidPreparationPanelRules.MemberStateText(local), Is.EqualTo("Preparando · vos"));
            Assert.That(TownRaidPreparationPanelRules.MemberStateTone(remote), Is.EqualTo(TownRaidPreparationTone.Ready));
            Assert.That(TownRaidPreparationPanelRules.MemberStateTone(local), Is.EqualTo(TownRaidPreparationTone.Pending));
        }

        [Test]
        public void SixteenSoloRoster_ProducesFifteenOtherTeams()
        {
            TownRaidPreparationPresentation presentation = TownRaidPreparationFixtures.Build(16, 0, None);

            Assert.That(presentation.Teams.Count, Is.EqualTo(16));
            Assert.That(TownRaidPreparationPanelRules.OtherTeamsSummary(presentation), Is.EqualTo("15 equipos · 15 solos"));
            Assert.That(TownRaidPreparationPanelRules.ReadySegments(presentation), Has.Length.EqualTo(16));
        }
    }
}
#endif
