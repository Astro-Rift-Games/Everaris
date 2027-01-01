using System.Collections.Generic;

/// <summary>A titled group of rows of the controls screen.</summary>
public sealed class ControlReferenceSection
{
    public ControlReferenceSection(string title, params ControlReferenceEntry[] entries)
    {
        Title = title;
        Entries = entries;
    }

    public string Title { get; }
    public IReadOnlyList<ControlReferenceEntry> Entries { get; }
}
