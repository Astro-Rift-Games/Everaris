/// <summary>One line of the "PARA INICIAR LA EXPEDICIÓN" checklist.</summary>
public readonly struct TownRaidPreparationChecklistItem
{
    public string Text { get; }
    public TownRaidPreparationTone Tone { get; }

    public TownRaidPreparationChecklistItem(string text, TownRaidPreparationTone tone)
    {
        Text = text;
        Tone = tone;
    }
}
