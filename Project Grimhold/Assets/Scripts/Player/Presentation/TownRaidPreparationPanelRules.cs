using System.Collections.Generic;

/// <summary>
/// Deterministic texts and orderings of the Waiting-state preparation panel: header, ready row and team boxes.
/// Pure; the view only applies them.
/// </summary>
public static class TownRaidPreparationPanelRules
{
    public const string Title = "Tablón de la expedición";
    public const string CodeLabel = "CÓDIGO DE LA RAID";
    public const string CopyLabel = "Copiar";
    public const string CloseLabel = "Cerrar";
    public const string HostLabel = "Host de la Raid";
    public const string LocalTeamTitle = "Tu equipo";
    public const string OtherTeamsTitle = "LOS DEMÁS EQUIPOS";
    public const string CapacityLabel = "en la Raid";
    public const string NoOtherTeams = "Sin otros equipos";

    /// <summary>Appended to the local player's name wherever the panel lists people ("Aldric · vos").</summary>
    public const string LocalMarker = " · vos";

    public static string Subtitle(int maxMembers) =>
        $"Preparación en el Pueblo · Expedición de hasta {maxMembers} participantes";

    /// <summary>Six-digit codes read better as two groups of three ("482 913"); anything else is shown as is.</summary>
    public static string FormatCode(string code)
    {
        if (string.IsNullOrEmpty(code)) return string.Empty;
        return code.Length == RaidCode.Length ? code.Substring(0, 3) + " " + code.Substring(3) : code;
    }

    public static string HostCaption(bool localIsHost) =>
        localIsHost ? "Sos el Host: vos iniciás" : "Solo el Host puede iniciar";

    public static string HostName(in TownRaidPreparationPresentation presentation)
    {
        if (presentation.Members == null) return string.Empty;
        for (int index = 0; index < presentation.Members.Count; index++)
        {
            if (presentation.Members[index].IsHost) return presentation.Members[index].DisplayName;
        }

        return string.Empty;
    }

    public static int ReadyCount(in TownRaidPreparationPresentation presentation)
    {
        if (presentation.Members == null) return 0;
        int ready = 0;
        for (int index = 0; index < presentation.Members.Count; index++)
        {
            if (presentation.Members[index].IsReady) ready++;
        }

        return ready;
    }

    public static string ReadySummary(int ready, int total) => $"{ready} de {total} listos";

    public static string CapacityText(int count) => $"{count} / {TownRaidPreparationRules.MaxMembers}";

    /// <summary>One flag per member, in team order (the local team first), for the ready progress row.</summary>
    public static bool[] ReadySegments(in TownRaidPreparationPresentation presentation)
    {
        IReadOnlyList<TownRaidPreparationTeam> teams = presentation.Teams;
        int total = presentation.Members?.Count ?? 0;
        var segments = new bool[total];
        int next = 0;
        for (int team = 0; teams != null && team < teams.Count && next < total; team++)
        {
            IReadOnlyList<TownRaidPreparationPresentation.Member> members = teams[team].Members;
            for (int member = 0; member < members.Count && next < total; member++)
            {
                segments[next++] = members[member].IsReady;
            }
        }

        return segments;
    }

    public static string TeamKindLabel(TownRaidPreparationTeamKind kind) =>
        kind == TownRaidPreparationTeamKind.Duo ? "Dúo" : "Solo";

    public static string LocalTeamKindLabel(in TownRaidPreparationPresentation presentation)
    {
        IReadOnlyList<TownRaidPreparationTeam> teams = presentation.Teams;
        return teams != null && teams.Count > 0 && teams[0].ContainsLocal
            ? TeamKindLabel(teams[0].Kind)
            : TeamKindLabel(TownRaidPreparationTeamKind.Solo);
    }

    /// <summary>
    /// Header state of a team box, counting only the members that are part of the preparation: "Listos" when both
    /// members of a pair are ready, "Listo" when the one member present is ready (a Duo whose partner did not join keeps
    /// its "Dúo" label but is not held back by the missing partner), "k de 2" while one of two present members is ready,
    /// otherwise "Preparando".
    /// </summary>
    public static string TeamStateText(in TownRaidPreparationTeam team)
    {
        int present = team.Members.Count;
        if (team.AllReady) return present >= TownPartyRules.MaxMembers ? "Listos" : "Listo";
        if (present >= TownPartyRules.MaxMembers && team.ReadyCount > 0) return $"{team.ReadyCount} de {present}";
        return TownRaidPreparationMemberCardRules.StateLabel(false);
    }

    public static TownRaidPreparationTone TeamStateTone(in TownRaidPreparationTeam team) =>
        team.AllReady ? TownRaidPreparationTone.Ready : TownRaidPreparationTone.Pending;

    /// <summary>
    /// What the input-driven close (Escape) does with the panel: nothing when it is not open, close it, or, while the
    /// launch locks it, swallow the press so neither the panel closes nor the pause menu opens behind it.
    /// </summary>
    public static TownRaidPreparationInputClose ResolveInputClose(bool panelOpen, bool launchLocked)
    {
        if (!panelOpen) return TownRaidPreparationInputClose.NotHandled;
        return launchLocked ? TownRaidPreparationInputClose.Blocked : TownRaidPreparationInputClose.Close;
    }

    /// <summary>Summary of the teams other than the local one: "9 equipos · 5 dúos, 4 solos".</summary>
    public static string OtherTeamsSummary(in TownRaidPreparationPresentation presentation)
    {
        int duos = 0;
        int solos = 0;
        IReadOnlyList<TownRaidPreparationTeam> teams = presentation.Teams;
        for (int index = 0; teams != null && index < teams.Count; index++)
        {
            if (teams[index].ContainsLocal) continue;
            if (teams[index].Kind == TownRaidPreparationTeamKind.Duo) duos++;
            else solos++;
        }

        int total = duos + solos;
        if (total == 0) return NoOtherTeams;

        string teamCount = total == 1 ? "1 equipo" : $"{total} equipos";
        string duoText = duos == 1 ? "1 dúo" : $"{duos} dúos";
        string soloText = solos == 1 ? "1 solo" : $"{solos} solos";
        if (duos == 0) return $"{teamCount} · {soloText}";
        if (solos == 0) return $"{teamCount} · {duoText}";
        return $"{teamCount} · {duoText}, {soloText}";
    }

    /// <summary>"Listo" / "Preparando", with " · vos" appended for the local member.</summary>
    public static string MemberStateText(in TownRaidPreparationPresentation.Member member)
    {
        string state = TownRaidPreparationMemberCardRules.StateLabel(member.IsReady);
        return member.IsLocal ? state + LocalMarker : state;
    }

    public static TownRaidPreparationTone MemberStateTone(in TownRaidPreparationPresentation.Member member) =>
        member.IsReady ? TownRaidPreparationTone.Ready : TownRaidPreparationTone.Pending;
}
