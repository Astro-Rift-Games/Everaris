/// <summary>Semantic colour tone of a preparation status (never a raw colour: the text style maps it).</summary>
public enum TownRaidPreparationTone
{
    /// <summary>Informational, neither good nor bad (Host name, Friendly Fire, unknown readiness).</summary>
    Neutral,

    /// <summary>Satisfied: Listo, weapon equipped, everybody ready.</summary>
    Ready,

    /// <summary>Waiting on somebody: Preparando, partial teams, partner still in the Dungeon.</summary>
    Pending,

    /// <summary>A blocking problem: missing weapon, rejected action.</summary>
    Failed
}
