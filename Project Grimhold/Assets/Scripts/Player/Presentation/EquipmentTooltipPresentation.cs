using System;
using System.Collections.Generic;

/// <summary>Result of resolving one catalog definition for inventory tooltip presentation.</summary>
public enum EquipmentTooltipPresentationStatus : byte
{
    UnresolvedDefinition = 0,
    FunctionalStatistics = 1,
    NoEquipmentStatistics = 2,
    InvalidEquipmentConfiguration = 3
}

/// <summary>One line of a tooltip property block: a label and its value. An empty label is a note shown without one.</summary>
public readonly struct EquipmentTooltipProperty : IEquatable<EquipmentTooltipProperty>
{
    public string Label { get; }
    public string Value { get; }
    public bool IsNote => Label.Length == 0;

    public EquipmentTooltipProperty(string label, string value)
    {
        Label = label ?? string.Empty;
        Value = value ?? string.Empty;
    }

    public bool Equals(EquipmentTooltipProperty other) =>
        string.Equals(Label, other.Label, StringComparison.Ordinal) && string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object obj) => obj is EquipmentTooltipProperty other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Label, Value);
}

/// <summary>
/// The structure of a hierarchical tooltip, kept next to the flat text so no view parses it back: the subtitle (type and state
/// lines), the ordered properties (gem effect lines included), the requirements, the description and the value. An empty
/// string means the section is absent.
/// </summary>
public sealed class EquipmentTooltipDetails : IEquatable<EquipmentTooltipDetails>
{
    private static readonly IReadOnlyList<EquipmentTooltipProperty> NoProperties = Array.Empty<EquipmentTooltipProperty>();

    public string Subtitle { get; }
    public IReadOnlyList<EquipmentTooltipProperty> Properties { get; }
    public string Requirements { get; }
    public string Description { get; }
    public string Value { get; }

    public EquipmentTooltipDetails(
        string subtitle,
        IReadOnlyList<EquipmentTooltipProperty> properties = null,
        string requirements = null,
        string description = null,
        string value = null)
    {
        Subtitle = subtitle ?? string.Empty;
        Properties = properties ?? NoProperties;
        Requirements = requirements ?? string.Empty;
        Description = description ?? string.Empty;
        Value = value ?? string.Empty;
    }

    /// <summary>The same sections with <paramref name="prefix"/> joined in front of the subtitle (the Quick Slot name before the item type).</summary>
    public EquipmentTooltipDetails WithSubtitlePrefix(string prefix) =>
        string.IsNullOrEmpty(prefix)
            ? this
            : new EquipmentTooltipDetails(
                Subtitle.Length == 0 ? prefix : $"{prefix} · {Subtitle}", Properties, Requirements, Description, Value);

    /// <summary>Value equality: every section is equal and the properties are equal element by element, in order.</summary>
    public bool Equals(EquipmentTooltipDetails other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        if (!string.Equals(Subtitle, other.Subtitle, StringComparison.Ordinal) ||
            !string.Equals(Requirements, other.Requirements, StringComparison.Ordinal) ||
            !string.Equals(Description, other.Description, StringComparison.Ordinal) ||
            !string.Equals(Value, other.Value, StringComparison.Ordinal) ||
            Properties.Count != other.Properties.Count)
        {
            return false;
        }

        for (int i = 0; i < Properties.Count; i++)
        {
            if (!Properties[i].Equals(other.Properties[i])) return false;
        }

        return true;
    }

    public override bool Equals(object obj) => Equals(obj as EquipmentTooltipDetails);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Subtitle);
        hash.Add(Requirements);
        hash.Add(Description);
        hash.Add(Value);
        for (int i = 0; i < Properties.Count; i++) hash.Add(Properties[i]);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Immutable, disposable presentation value for an inventory equipment tooltip.
/// It contains resolved display values (including confirmed Town instance damage), never owns gameplay state.
/// <see cref="Body"/> is the flat text that single-block hosts show; <see cref="Details"/> is the same content as structured
/// fields for hierarchical views, and is null for a flat-only presentation.
/// </summary>
public readonly struct EquipmentTooltipPresentation
{
    public EquipmentTooltipPresentationStatus Status { get; }
    public string Title { get; }
    public string Body { get; }
    public EquipmentTooltipDetails Details { get; }
    /// <summary>Numeric statistics of an equipment piece, for the comparison on hover; null for anything else.</summary>
    public EquipmentStatSheet Stats { get; }
    /// <summary>Set only while the tooltip shows a piece next to the equipped one.</summary>
    public EquipmentTooltipComparison Comparison { get; }
    public bool HasDetails => Details != null;
    public bool CanShow => Status != EquipmentTooltipPresentationStatus.UnresolvedDefinition;

    public EquipmentTooltipPresentation(
        EquipmentTooltipPresentationStatus status,
        string title,
        string body,
        EquipmentTooltipDetails details = null,
        EquipmentStatSheet stats = null,
        EquipmentTooltipComparison comparison = null)
    {
        Status = status;
        Title = title ?? string.Empty;
        Body = body ?? string.Empty;
        Details = details;
        Stats = stats;
        Comparison = comparison;
    }

    public EquipmentTooltipPresentation WithStats(EquipmentStatSheet stats) => new(Status, Title, Body, Details, stats, Comparison);

    public EquipmentTooltipPresentation WithComparison(EquipmentTooltipComparison comparison) =>
        new(Status, Title, Body, Details, Stats, comparison);
}
