/// <summary>The single status line of the preparation footer.</summary>
public readonly struct TownRaidPreparationFooterStatus
{
    public string Text { get; }
    public TownRaidPreparationTone Tone { get; }

    public TownRaidPreparationFooterStatus(string text, TownRaidPreparationTone tone)
    {
        Text = text;
        Tone = tone;
    }
}
