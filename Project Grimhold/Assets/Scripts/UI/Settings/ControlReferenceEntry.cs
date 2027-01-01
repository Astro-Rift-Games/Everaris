using System.Collections.Generic;

/// <summary>One row of the controls screen: what to press and what it does.</summary>
public sealed class ControlReferenceEntry
{
    public ControlReferenceEntry(string description, params ControlReferenceToken[] tokens)
    {
        Description = description;
        Tokens = tokens;
    }

    public string Description { get; }
    public IReadOnlyList<ControlReferenceToken> Tokens { get; }
}
