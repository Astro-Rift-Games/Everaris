using System;

/// <summary>One of the 55 gem catalog definitions: contract id, Spanish name and Doc 25 section 13 placeholder values.</summary>
public readonly struct GemCatalogEntry : IEquatable<GemCatalogEntry>
{
    public GemType Type { get; }
    public GemSize Size { get; }
    public string Id { get; }
    public string DisplayName { get; }
    public int ObjectValue { get; }
    public int SellValuePerUnit { get; }

    public GemCatalogEntry(GemType type, GemSize size, string id, string displayName, int objectValue, int sellValuePerUnit)
    {
        Type = type;
        Size = size;
        Id = id;
        DisplayName = displayName;
        ObjectValue = objectValue;
        SellValuePerUnit = sellValuePerUnit;
    }

    public bool Equals(GemCatalogEntry other) =>
        Type == other.Type && Size == other.Size && Id == other.Id && DisplayName == other.DisplayName &&
        ObjectValue == other.ObjectValue && SellValuePerUnit == other.SellValuePerUnit;

    public override bool Equals(object obj) => obj is GemCatalogEntry other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Type, Size, Id);
}
