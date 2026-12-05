using System;
using System.Collections.Generic;

/// <summary>
/// Pure grouping of Town Raid preparation members into the teams the panel shows.
/// While the roster is mutable the teams follow Town parties (provisional); once the State Authority
/// froze the cohort every member carries a team ordinal and the teams follow it instead.
/// </summary>
public static class TownRaidPreparationTeamRules
{
    /// <summary>
    /// Groups <paramref name="members"/> into teams: the local member's team first, then the other teams
    /// in order of their first member's position in the roster.
    /// </summary>
    public static IReadOnlyList<TownRaidPreparationTeam> Group(
        IReadOnlyList<TownRaidPreparationPresentation.Member> members)
    {
        if (members == null || members.Count == 0) return Array.Empty<TownRaidPreparationTeam>();

        int count = members.Count;
        bool frozen = false;
        for (int index = 0; index < count; index++) frozen |= members[index].TeamOrdinal > 0;

        // Teams are numbered by first appearance; keys are positive for shared groups and negative
        // for members that stand alone, so independent members never merge.
        var teamOfMember = new int[count];
        var teamKeys = new int[count];
        int teamCount = 0;
        int localTeam = -1;
        for (int index = 0; index < count; index++)
        {
            int key = KeyOf(members[index], index, frozen);
            int team = Array.IndexOf(teamKeys, key, 0, teamCount);
            if (team < 0)
            {
                team = teamCount++;
                teamKeys[team] = key;
            }

            teamOfMember[index] = team;
            if (members[index].IsLocal) localTeam = team;
        }

        // Display order: the local team first, the rest keep their first-appearance order.
        var displayOrder = new int[teamCount];
        int next = 0;
        if (localTeam >= 0) displayOrder[localTeam] = next++;
        for (int team = 0; team < teamCount; team++)
        {
            if (team != localTeam) displayOrder[team] = next++;
        }

        var sizes = new int[teamCount];
        for (int index = 0; index < count; index++) sizes[displayOrder[teamOfMember[index]]]++;

        var grouped = new TownRaidPreparationPresentation.Member[teamCount][];
        for (int team = 0; team < teamCount; team++)
        {
            grouped[team] = new TownRaidPreparationPresentation.Member[sizes[team]];
            sizes[team] = 0;
        }

        for (int index = 0; index < count; index++)
        {
            int team = displayOrder[teamOfMember[index]];
            grouped[team][sizes[team]++] = members[index];
        }

        var teams = new TownRaidPreparationTeam[teamCount];
        for (int team = 0; team < teamCount; team++)
        {
            teams[team] = new TownRaidPreparationTeam(KindOf(grouped[team], frozen), grouped[team]);
        }

        return Array.AsReadOnly(teams);
    }

    private static int KeyOf(TownRaidPreparationPresentation.Member member, int index, bool frozen)
    {
        int shared = frozen ? member.TeamOrdinal : member.PartyId;
        return shared > 0 ? shared : -(index + 1);
    }

    /// <summary>
    /// Once the cohort is frozen a team is exactly the members the State Authority fixed together: two make a Duo, one a
    /// Solo, whatever the Town parties look like now. While the roster is mutable a team is a Duo when two members share
    /// it or when its Town party has two members (even if only one of them joined this preparation).
    /// </summary>
    private static TownRaidPreparationTeamKind KindOf(TownRaidPreparationPresentation.Member[] members, bool frozen)
    {
        if (members.Length >= TownPartyRules.MaxMembers) return TownRaidPreparationTeamKind.Duo;
        if (frozen) return TownRaidPreparationTeamKind.Solo;
        for (int index = 0; index < members.Length; index++)
        {
            if (members[index].PartySize >= TownPartyRules.MaxMembers) return TownRaidPreparationTeamKind.Duo;
        }

        return TownRaidPreparationTeamKind.Solo;
    }
}
