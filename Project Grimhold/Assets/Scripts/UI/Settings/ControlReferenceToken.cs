/// <summary>One piece of a control: a key drawn as a keycap, or the plain text that joins two keys.</summary>
public readonly struct ControlReferenceToken
{
    public ControlReferenceToken(string text, bool isKey)
    {
        Text = text;
        IsKey = isKey;
    }

    public string Text { get; }
    public bool IsKey { get; }

    public static ControlReferenceToken Key(string text) => new(text, true);
    public static ControlReferenceToken Joiner(string text) => new(text, false);
}
