using System;
using System.Collections.Generic;

/// <summary>
/// The value of every conventional gem by size (Doc 25 section 8), the per-gem magnitude of the three special gems (Doc 25
/// section 9, <see cref="SpecialValues"/>) plus the caps of the combined totals. Immutable pure C#
/// data: the Doc 25 numbers are baselines that playtests may tune (Doc 25 section 14), so the runtime reads them from a
/// table built by <see cref="GemEffectConfig"/> and never from literals at the point of use. <see cref="Default"/> is the
/// Doc 25 sections 8 and 9 baseline and lets tests and tools work without any asset.
/// <para>
/// Values are flat amounts for Fortaleza (HP), Energía (Stamina) and Maná, and fractions (0.04 is +4%) for every other gem.
/// Non-conventional types and undefined sizes have no effect: <see cref="GetValue"/> returns zero for them.
/// </para>
/// </summary>
public sealed class GemEffectTable
{
    public const int ConventionalTypeCount = 9;
    public const int SizeCount = 4;

    // Doc 25 section 8, one row per conventional type in GemType order (Swiftness..Focus): Fragment, Shard, Gem, Perfect.
    private static readonly float[][] BaselineByType =
    {
        new[] { 0.04f, 0.07f, 0.09f, 0.10f },   // Rapidez: attack speed
        new[] { 10f, 18f, 25f, 30f },           // Fortaleza: max HP
        new[] { 0.02f, 0.035f, 0.045f, 0.05f }, // Protección Física
        new[] { 0.02f, 0.035f, 0.045f, 0.05f }, // Protección Mágica
        new[] { 0.03f, 0.05f, 0.065f, 0.08f },  // Guardián: block Stamina cost reduction
        new[] { 10f, 18f, 25f, 30f },           // Energía: max Stamina
        new[] { 20f, 36f, 48f, 60f },           // Maná: max Mana
        new[] { 0.02f, 0.035f, 0.045f, 0.05f }, // Agilidad: sprint speed
        new[] { 0.03f, 0.05f, 0.065f, 0.08f }   // Concentración: ability Mana cost reduction
    };

    private static readonly GemSize[] Sizes = { GemSize.Fragment, GemSize.Shard, GemSize.Gem, GemSize.Perfect };

    private readonly float[] _values;
    private readonly GemEffectValue[] _entries;

    private GemEffectTable(float[] values, GemEffectValue[] entries, GemEffectCaps caps, GemSpecialEffectValues specialValues)
    {
        _values = values;
        _entries = entries;
        Caps = caps;
        SpecialValues = specialValues;
    }

    /// <summary>The Doc 25 section 8 baseline values and caps.</summary>
    public static GemEffectTable Default { get; } = CreateDefault();

    public GemEffectCaps Caps { get; }

    /// <summary>The per-gem magnitude of Estabilidad, Sanación and Recuperación (Doc 25 section 9).</summary>
    public GemSpecialEffectValues SpecialValues { get; }

    /// <summary>All 36 values (nine conventional types by four sizes) in stable order: by type, then by size.</summary>
    public IReadOnlyList<GemEffectValue> Values => _entries;

    /// <summary>
    /// A fresh array of the Doc 25 baseline values, for assets and tools that start from the baseline and then tune it.
    /// </summary>
    public static GemEffectValue[] CreateDefaultValues()
    {
        var entries = new GemEffectValue[ConventionalTypeCount * SizeCount];
        for (int type = 0; type < ConventionalTypeCount; type++)
        for (int size = 0; size < SizeCount; size++)
            entries[type * SizeCount + size] = new GemEffectValue((GemType)(type + 1), Sizes[size], BaselineByType[type][size]);
        return entries;
    }

    /// <summary>
    /// The configured value of a gem, or zero for a non-conventional type or an undefined size. Flat gems return an amount,
    /// the others a fraction.
    /// </summary>
    public float GetValue(GemType type, GemSize size) =>
        TryIndex(type, size, out int index) ? _values[index] : 0f;

    /// <summary>True for the gems whose value is an absolute amount (Fortaleza, Energía, Maná) instead of a fraction.</summary>
    public static bool IsFlatEffect(GemType type) =>
        type == GemType.Fortitude || type == GemType.Energy || type == GemType.Mana;

    /// <summary>
    /// Builds a table from one value per conventional type and size. Rejects a missing, duplicated or non-conventional
    /// entry, a negative or non-finite value, a fraction above 1 and invalid caps, leaving no partial table.
    /// </summary>
    public static bool TryCreate(IReadOnlyList<GemEffectValue> values, GemEffectCaps caps, out GemEffectTable table, out string error) =>
        TryCreate(values, caps, GemSpecialEffectValues.Default, out table, out error);

    /// <summary>
    /// The same table with the per-gem magnitude of the special gems, which must be finite fractions between 0 and 1.
    /// </summary>
    public static bool TryCreate(IReadOnlyList<GemEffectValue> values, GemEffectCaps caps, GemSpecialEffectValues specialValues,
        out GemEffectTable table, out string error)
    {
        table = null;
        if (!caps.TryValidate(out error)) return false;
        if (!specialValues.TryValidate(out error)) return false;
        if (values == null || values.Count != ConventionalTypeCount * SizeCount)
        {
            error = $"A gem effect table needs exactly {ConventionalTypeCount * SizeCount} values (one per conventional type and size), not '{values?.Count ?? 0}'.";
            return false;
        }

        var byIndex = new float[ConventionalTypeCount * SizeCount];
        var seen = new bool[byIndex.Length];
        var entries = new GemEffectValue[byIndex.Length];
        foreach (GemEffectValue entry in values)
        {
            if (!TryIndex(entry.Type, entry.Size, out int index))
            {
                error = $"Gem effect value '{entry.Type}' at size '{entry.Size}' is not a conventional gem and size.";
                return false;
            }

            if (seen[index])
            {
                error = $"Gem effect value '{entry.Type}' at size '{entry.Size}' is defined more than once.";
                return false;
            }

            if (float.IsNaN(entry.Value) || float.IsInfinity(entry.Value) || entry.Value < 0f)
            {
                error = $"Gem effect value '{entry.Type}' at size '{entry.Size}' must be a finite number of at least 0, not '{entry.Value}'.";
                return false;
            }

            if (!IsFlatEffect(entry.Type) && entry.Value > 1f)
            {
                error = $"Gem effect value '{entry.Type}' at size '{entry.Size}' is a fraction and cannot exceed 1, not '{entry.Value}'.";
                return false;
            }

            seen[index] = true;
            byIndex[index] = entry.Value;
            entries[index] = entry;
        }

        table = new GemEffectTable(byIndex, entries, caps, specialValues);
        error = null;
        return true;
    }

    private static GemEffectTable CreateDefault()
    {
        bool created = TryCreate(CreateDefaultValues(), GemEffectCaps.Default, out GemEffectTable table, out string error);
        if (!created) throw new InvalidOperationException($"The Doc 25 baseline gem effect table is invalid: {error}");
        return table;
    }

    private static bool TryIndex(GemType type, GemSize size, out int index)
    {
        index = -1;
        if (GemCatalogRules.GetFamily(type) != GemFamily.Conventional) return false;
        int sizeIndex = (int)size - (int)GemSize.Fragment;
        if (sizeIndex < 0 || sizeIndex >= SizeCount) return false;
        index = ((int)type - (int)GemType.Swiftness) * SizeCount + sizeIndex;
        return true;
    }
}
