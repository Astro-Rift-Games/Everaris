using System;
using System.Collections.Generic;

/// <summary>
/// One provisional (or, once the cohort is frozen, fixed) Raid team as the preparation panel shows it.
/// Immutable projection; see <see cref="TownRaidPreparationTeamRules"/> for how members are grouped.
/// </summary>
public readonly struct TownRaidPreparationTeam
{
    private readonly TownRaidPreparationPresentation.Member[] _members;

    public TownRaidPreparationTeamKind Kind { get; }

    /// <summary>Members of this team that are part of the preparation, in roster order.</summary>
    public IReadOnlyList<TownRaidPreparationPresentation.Member> Members =>
        _members ?? (IReadOnlyList<TownRaidPreparationPresentation.Member>)Array.Empty<TownRaidPreparationPresentation.Member>();

    public int ReadyCount { get; }
    public bool ContainsLocal { get; }

    /// <summary>True when the team has at least one member and all of them are Ready.</summary>
    public bool AllReady => _members != null && _members.Length > 0 && ReadyCount == _members.Length;

    public TownRaidPreparationTeam(TownRaidPreparationTeamKind kind, TownRaidPreparationPresentation.Member[] members)
    {
        Kind = kind;
        _members = members ?? Array.Empty<TownRaidPreparationPresentation.Member>();
        int ready = 0;
        bool local = false;
        for (int index = 0; index < _members.Length; index++)
        {
            if (_members[index].IsReady) ready++;
            local |= _members[index].IsLocal;
        }

        ReadyCount = ready;
        ContainsLocal = local;
    }
}
